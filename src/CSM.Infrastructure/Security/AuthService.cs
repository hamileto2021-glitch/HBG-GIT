using System.Security.Cryptography;
using System.Text;
using CSM.Application.Auth;
using CSM.Application.Auth.Dtos;
using CSM.Application.Common.Email;
using CSM.Application.Common.Exceptions;
using CSM.Application.Common.Security;
using CSM.Domain.Entities.Identity;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using CSM.Infrastructure.Email;

namespace CSM.Infrastructure.Security;

public sealed class AuthService : IAuthService
{
    private const int MaxFailedLoginAttempts = 5;

    private static readonly TimeSpan LockoutDuration =
        TimeSpan.FromMinutes(15);

    private readonly ApplicationDbContext _dbContext;
    private readonly GoogleIdentity? _google;
    private readonly MfaService _mfa;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITokenService _tokenService;
    private readonly JwtSettings _jwtSettings;
    private readonly AccountAlerts? _alerts;
    private readonly IEmailSender _emailSender;
    private readonly PasswordResetSettings _passwordResetSettings;

    public AuthService(
        ApplicationDbContext dbContext,
        IPasswordHasher passwordHasher,
        MfaService mfa,
        ITokenService tokenService,
        IOptions<JwtSettings> jwtOptions,
        IEmailSender emailSender,
        IOptions<PasswordResetSettings> passwordResetOptions,
        AccountAlerts? alerts = null, GoogleIdentity? google = null)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _mfa = mfa;
        _tokenService = tokenService;
        _jwtSettings = jwtOptions.Value;
        _emailSender = emailSender;
        _google = google;
        _alerts = alerts;
        _passwordResetSettings = passwordResetOptions.Value;
    }

    public async Task<AuthResponse> LoginAsync(
        LoginRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        GoogleIdentity.Identity? identity = null;
        if (request.GoogleCredential != null || request.GoogleTicket != null)
        {
            if (_google == null || (identity = await _google.Verify(request.GoogleCredential,
                request.GoogleTicket, null, cancellationToken)) == null)
                throw new AuthenticationException("Google verification failed.");
        }
        var normalizedEmail = identity == null ? NormalizeEmail(request.Email) : "";
        var subject = identity?.Subject;

        var user = await _dbContext.Users
            .Include(x => x.Company)
            .Include(x => x.UserRoles)
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => subject == null ? x.NormalizedEmail == normalizedEmail : x.GoogleSubject == subject,
                cancellationToken);

        if (user is null || (identity != null && (user.GoogleSubject != subject ||
            !string.Equals(user.VerifiedGmail, identity.Email, StringComparison.OrdinalIgnoreCase))))
        {
            throw new AuthenticationException(
                "Invalid email or password.");
        }

        var utcNow = DateTime.UtcNow;

        if (!user.IsActive ||
            (user.CompanyId.HasValue &&
             (user.Company is null || !user.Company.IsActive)))
        {
            throw new AuthenticationException(
                "This account or its company is inactive.");
        }

        if (user.LockedUntilUtc.HasValue &&
            user.LockedUntilUtc.Value > utcNow)
        {
            throw new AuthenticationException(
                "This account is temporarily locked.");
        }

        if ((identity == null && !_passwordHasher.Verify(request.Password, user.PasswordHash)) ||
            (_mfa.Status(user).Enabled && !_mfa.Verify(user, request.Code)))
        {
            user.FailedLoginAttempts++;

            if (user.FailedLoginAttempts >= MaxFailedLoginAttempts)
            {
                user.LockedUntilUtc =
                    utcNow.Add(LockoutDuration);

                user.FailedLoginAttempts = 0;
            }

            _dbContext.LoginHistoryEntries.Add(
                new LoginHistoryEntry
                {
                    UserId = user.Id,
                    OccurredAtUtc = utcNow,
                    Succeeded = false,
                    IpAddress = ipAddress,
                    DeviceName = request.DeviceName,
                    FailureReason = "Invalid sign-in details or verification code."
                });

            await _dbContext.SaveChangesAsync(cancellationToken);

            throw new AuthenticationException(
                "Invalid sign-in details or verification code.");
        }

        user.FailedLoginAttempts = 0;
        user.LockedUntilUtc = null;
        user.LastLoginAtUtc = utcNow;

        var roles = GetRoles(user);

        var response = CreateTokenPair(
            user,
            roles,
            ipAddress,
            request.DeviceName,
            utcNow);

        try { await _dbContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            throw new AuthenticationException("Sign-in details changed. Try again with a new code.");
        }

        return response;
    }

    public async Task<AuthResponse> RefreshAsync(
        RefreshTokenRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            throw new AuthenticationException(
                "Refresh token is required.");
        }

        var utcNow = DateTime.UtcNow;

        var tokenHash =
            _tokenService.HashRefreshToken(
                request.RefreshToken);

        var storedToken = await _dbContext.RefreshTokens
            .IgnoreQueryFilters()
            .Include(x => x.User)
                .ThenInclude(x => x.Company)
            .Include(x => x.User)
                .ThenInclude(x => x.UserRoles)
                    .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.TokenHash == tokenHash,
                cancellationToken);

        if (storedToken is null ||
            storedToken.IsDeleted)
        {
            throw new AuthenticationException(
                "Invalid refresh token.");
        }

        if (storedToken.RevokedAtUtc.HasValue)
        {
            await RevokeActiveTokenFamilyAsync(
                storedToken.UserId,
                ipAddress,
                "Refresh token reuse detected.",
                utcNow,
                cancellationToken);

            throw new AuthenticationException(
                "Refresh token reuse detected. Please sign in again.");
        }

        if (storedToken.ExpiresAtUtc <= utcNow)
        {
            throw new AuthenticationException(
                "Refresh token has expired.");
        }

        var user = storedToken.User;

        if (!user.IsActive || user.IsDeleted ||
            (user.CompanyId.HasValue &&
             (user.Company is null || !user.Company.IsActive)))
        {
            throw new AuthenticationException(
                "This account or its company is inactive.");
        }

        var roles = GetRoles(user);

        var rawRefreshToken =
            _tokenService.GenerateRefreshToken();

        var newTokenHash =
            _tokenService.HashRefreshToken(
                rawRefreshToken);

        storedToken.RevokedAtUtc = utcNow;
        storedToken.RevokedByIp = ipAddress;
        storedToken.RevocationReason =
            "Rotated during refresh.";
        storedToken.ReplacedByTokenHash =
            newTokenHash;
        storedToken.ConcurrencyToken =
            Guid.NewGuid();

        var newRefreshToken = new RefreshToken
        {
            UserId = user.Id,
            SessionId = storedToken.SessionId,
            TokenHash = newTokenHash,
            ExpiresAtUtc =
                utcNow.AddDays(
                    _jwtSettings.RefreshTokenDays),
            CreatedByIp = ipAddress,
            DeviceName = request.DeviceName
        };

        _dbContext.RefreshTokens.Add(newRefreshToken);

        var accessToken =
            _tokenService.GenerateAccessToken(
                user,
                roles,
                storedToken.SessionId);

        try
        {
            await _dbContext.SaveChangesAsync(
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new AuthenticationException(
                "Refresh token has already been used. Please sign in again.");
        }

        return BuildResponse(
            user,
            roles,
            accessToken,
            rawRefreshToken,
            utcNow);
    }

    public async Task LogoutAsync(
        LogoutRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return;
        }

        var tokenHash =
            _tokenService.HashRefreshToken(
                request.RefreshToken);

        var token = await _dbContext.RefreshTokens
            .SingleOrDefaultAsync(
                x => x.TokenHash == tokenHash,
                cancellationToken);

        if (token is null ||
            token.RevokedAtUtc.HasValue)
        {
            return;
        }

        token.RevokedAtUtc = DateTime.UtcNow;
        token.RevokedByIp = ipAddress;
        token.RevocationReason = "User logout.";

        await _dbContext.SaveChangesAsync(
            cancellationToken);
    }


public async Task<IReadOnlyList<UserSessionResponse>> GetSessionsAsync(
    Guid userId,
    string? currentRefreshToken,
    CancellationToken cancellationToken = default)
{
    var utcNow = DateTime.UtcNow;

    string? currentTokenHash = null;

    if (!string.IsNullOrWhiteSpace(currentRefreshToken))
    {
        currentTokenHash =
            _tokenService.HashRefreshToken(currentRefreshToken);
    }

    var sessions = await _dbContext.RefreshTokens
        .AsNoTracking()
        .Where(x =>
            x.UserId == userId &&
            !x.IsDeleted &&
            !x.RevokedAtUtc.HasValue &&
            x.ExpiresAtUtc > utcNow)
        .OrderByDescending(x => x.CreatedAtUtc)
        .Select(x => new UserSessionResponse(
            x.Id,
            x.DeviceName,
            x.CreatedByIp,
            x.CreatedAtUtc,
            x.ExpiresAtUtc,
            currentTokenHash != null &&
                x.TokenHash == currentTokenHash))
        .ToListAsync(cancellationToken);

    return sessions;
}



public async Task<bool> RevokeSessionAsync(
    Guid userId,
    Guid sessionId,
    string? ipAddress,
    string? currentRefreshToken,
    CancellationToken cancellationToken = default)
{
    var session = await _dbContext.RefreshTokens
        .SingleOrDefaultAsync(
            x => x.Id == sessionId &&
                 x.UserId == userId &&
                 !x.IsDeleted,
            cancellationToken);

    if (session is null || session.RevokedAtUtc.HasValue)
    {
        return false;
    }

    // Never revoke the refresh-token session used by this request.
    if (!string.IsNullOrWhiteSpace(currentRefreshToken))
    {
        var currentTokenHash =
            _tokenService.HashRefreshToken(currentRefreshToken);

        if (string.Equals(
                session.TokenHash,
                currentTokenHash,
                StringComparison.Ordinal))
        {
            return false;
        }
    }

    session.RevokedAtUtc = DateTime.UtcNow;
    session.RevokedByIp = ipAddress;
    session.RevocationReason = "Session revoked by user.";

    await _dbContext.SaveChangesAsync(cancellationToken);

    return true;
}


public async Task<int> RevokeOtherSessionsAsync(
    Guid userId,
    string? currentRefreshToken,
    string? ipAddress,
    CancellationToken cancellationToken = default)
{
    // Fail safely if the current refresh token is unavailable.
    if (string.IsNullOrWhiteSpace(currentRefreshToken))
    {
        return 0;
    }

    var currentTokenHash =
        _tokenService.HashRefreshToken(currentRefreshToken);

    var utcNow = DateTime.UtcNow;

    var activeSessions = await _dbContext.RefreshTokens
        .Where(x =>
            x.UserId == userId &&
            !x.IsDeleted &&
            !x.RevokedAtUtc.HasValue &&
            x.ExpiresAtUtc > utcNow)
        .ToListAsync(cancellationToken);

    // Do not revoke anything unless the current session is verified.
    var currentSessionExists = activeSessions.Any(x =>
        string.Equals(
            x.TokenHash,
            currentTokenHash,
            StringComparison.Ordinal));

    if (!currentSessionExists)
    {
        return 0;
    }

    var otherSessions = activeSessions
        .Where(x => !string.Equals(
            x.TokenHash,
            currentTokenHash,
            StringComparison.Ordinal))
        .ToList();

    foreach (var session in otherSessions)
    {
        session.RevokedAtUtc = utcNow;
        session.RevokedByIp = ipAddress;
        session.RevocationReason =
            "All other sessions revoked by user.";
    }

    if (otherSessions.Count > 0)
    {
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    return otherSessions.Count;
}



    private AuthResponse CreateTokenPair(
        User user,
        IReadOnlyCollection<string> roles,
        string? ipAddress,
        string? deviceName,
        DateTime utcNow)
    {
        var sessionId = Guid.NewGuid();

        var accessToken =
            _tokenService.GenerateAccessToken(
                user,
                roles,
                sessionId);

        var rawRefreshToken =
            _tokenService.GenerateRefreshToken();

        var refreshToken = new RefreshToken
        {
            UserId = user.Id,
            SessionId = sessionId,
            TokenHash =
                _tokenService.HashRefreshToken(
                    rawRefreshToken),

            ExpiresAtUtc =
                utcNow.AddDays(
                    _jwtSettings.RefreshTokenDays),

            CreatedByIp = ipAddress,
            DeviceName = deviceName
        };

        _dbContext.RefreshTokens.Add(refreshToken);
        _dbContext.LoginHistoryEntries.Add(
            new LoginHistoryEntry
            {
                UserId = user.Id,
                OccurredAtUtc = utcNow,
                Succeeded = true,
                IpAddress = ipAddress,
                DeviceName = deviceName
            });

        return BuildResponse(
            user,
            roles,
            accessToken,
            rawRefreshToken,
            utcNow);
    }

    private AuthResponse BuildResponse(
        User user,
        IReadOnlyCollection<string> roles,
        string accessToken,
        string refreshToken,
        DateTime utcNow)
    {
        return new AuthResponse(
            accessToken,
            refreshToken,
            utcNow.AddMinutes(
                _jwtSettings.AccessTokenMinutes),
            user.Id,
            user.CompanyId,
            user.EmployeeId,
            user.Email,
            $"{user.FirstName} {user.LastName}".Trim(),
            user.MustChangePassword,
            roles);
    }

    private async Task RevokeActiveTokenFamilyAsync(
        Guid userId,
        string? ipAddress,
        string reason,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var activeTokens =
            await _dbContext.RefreshTokens
                .Where(x =>
                    x.UserId == userId &&
                    x.RevokedAtUtc == null &&
                    x.ExpiresAtUtc > utcNow)
                .ToListAsync(cancellationToken);

        foreach (var token in activeTokens)
        {
            token.RevokedAtUtc = utcNow;
            token.RevokedByIp = ipAddress;
            token.RevocationReason = reason;
        }

        await _dbContext.SaveChangesAsync(
            cancellationToken);
    }

    private static IReadOnlyCollection<string> GetRoles(
        User user)
    {
        return user.UserRoles
            .Where(x =>
                !x.IsDeleted &&
                !x.Role.IsDeleted)
            .Select(x => x.Role.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string NormalizeEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        return email.Trim().ToUpperInvariant();
    }

    public async Task ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CurrentPassword))
        {
            throw new AuthenticationException(
                "Current password is required.");
        }

        if (string.IsNullOrWhiteSpace(request.NewPassword))
        {
            throw new AuthenticationException(
                "New password is required.");
        }

        if (request.NewPassword != request.ConfirmNewPassword)
        {
            throw new AuthenticationException(
                "New password and confirmation do not match.");
        }

        ValidatePassword(request.NewPassword);

        var user = await _dbContext.Users
            .SingleOrDefaultAsync(
                x => x.Id == userId,
                cancellationToken);

        if (user is null || !user.IsActive)
        {
            throw new AuthenticationException(
                "User account was not found or is inactive.");
        }

        if (!_passwordHasher.Verify(
                request.CurrentPassword,
                user.PasswordHash))
        {
            throw new AuthenticationException(
                "Current password is incorrect.");
        }

        if (_passwordHasher.Verify(
                request.NewPassword,
                user.PasswordHash))
        {
            throw new AuthenticationException(
                "New password must be different from the current password.");
        }

        user.PasswordHash =
            _passwordHasher.Hash(request.NewPassword);

        user.MustChangePassword = false;
        user.FailedLoginAttempts = 0;
        user.LockedUntilUtc = null;

        var utcNow = DateTime.UtcNow;

        var activeTokens =
            await _dbContext.RefreshTokens
                .Where(x =>
                    x.UserId == user.Id &&
                    x.RevokedAtUtc == null &&
                    x.ExpiresAtUtc > utcNow)
                .ToListAsync(cancellationToken);

        foreach (var token in activeTokens)
        {
            token.RevokedAtUtc = utcNow;
            token.RevokedByIp = ipAddress;
            token.RevocationReason = "Password changed.";
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        if (_alerts != null) await _alerts.SecurityAsync(user.Id, "Your HBG password was changed.");
    }


    public async Task RequestPasswordResetAsync(
        ForgotPasswordRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        // Do not create unusable reset tokens before the public URL is configured.
        if (string.IsNullOrWhiteSpace(_passwordResetSettings.PublicWebUrl))
        {
            return;
        }

        var normalizedEmail = NormalizeEmail(request.Email);
        if (normalizedEmail.Length == 0)
        {
            return;
        }

        var user = await _dbContext.Users
            .SingleOrDefaultAsync(
                x => x.NormalizedEmail == normalizedEmail && x.IsActive,
                cancellationToken);

        // Keep the public response identical for unknown and inactive accounts.
        if (user is null)
        {
            return;
        }

        var utcNow = DateTime.UtcNow;
        var previousTokens = await _dbContext.PasswordResetTokens
            .Where(x =>
                x.UserId == user.Id &&
                x.UsedAtUtc == null &&
                x.ExpiresAtUtc > utcNow)
            .ToListAsync(cancellationToken);

        foreach (var previousToken in previousTokens)
        {
            previousToken.UsedAtUtc = utcNow;
        }

        var rawToken = Convert.ToHexString(
            RandomNumberGenerator.GetBytes(32));

        var tokenHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

        _dbContext.PasswordResetTokens.Add(new PasswordResetToken
        {
            UserId = user.Id,
            TokenHash = tokenHash,
            ExpiresAtUtc = utcNow.AddMinutes(30),
            RequestedByIp = ipAddress
        });

        await _dbContext.SaveChangesAsync(cancellationToken);

        var resetUrl = _passwordResetSettings.PublicWebUrl.TrimEnd('/')
            + "/reset-password?token="
            + Uri.EscapeDataString(rawToken);

        var safeResetUrl = System.Net.WebUtility.HtmlEncode(resetUrl);

        var htmlBody = $"""
            <p>A password reset was requested for your HBG Construction account.</p>
            <p><a href="{safeResetUrl}">Reset your password</a></p>
            <p>This link expires in 30 minutes and can only be used once.</p>
            <p>If you did not request this, you can ignore this email.</p>
            """;

        await _emailSender.SendAsync(
            string.IsNullOrWhiteSpace(user.VerifiedGmail) ? user.Email : user.VerifiedGmail,
            "HBG Construction - Password Reset",
            htmlBody,
            cancellationToken);
    }

    public async Task ResetPasswordAsync(
        ResetPasswordRequest request,
        string? ipAddress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Token))
        {
            throw new AuthenticationException("The password reset token is invalid or expired.");
        }

        if (string.IsNullOrWhiteSpace(request.NewPassword))
        {
            throw new AuthenticationException("New password is required.");
        }

        if (request.NewPassword != request.ConfirmNewPassword)
        {
            throw new AuthenticationException("New password and confirmation do not match.");
        }

        ValidatePassword(request.NewPassword);

        var tokenHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(request.Token.Trim())));
        var utcNow = DateTime.UtcNow;

        Guid resetAccount = default;
        await _dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                // Reset tracked state before a retry so entities from a failed
                // transaction cannot suppress updates in the next attempt.
                _dbContext.ChangeTracker.Clear();

                await using var transaction =
                    await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var resetToken = await _dbContext.PasswordResetTokens
            .SingleOrDefaultAsync(
                x => x.TokenHash == tokenHash &&
                     x.UsedAtUtc == null &&
                     x.ExpiresAtUtc > utcNow,
                cancellationToken);

        if (resetToken is null)
        {
            throw new AuthenticationException("The password reset token is invalid or expired.");
        }

        var user = await _dbContext.Users
            .SingleOrDefaultAsync(
                x => x.Id == resetToken.UserId && x.IsActive,
                cancellationToken);

        if (user is null)
        {
            throw new AuthenticationException("The password reset token is invalid or expired.");
        }

        // Conditional update makes token consumption one-time, including concurrent requests.
        var consumed = await _dbContext.PasswordResetTokens
            .Where(x =>
                x.Id == resetToken.Id &&
                x.UsedAtUtc == null &&
                x.ExpiresAtUtc > utcNow)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.UsedAtUtc, utcNow),
                cancellationToken);

        if (consumed != 1)
        {
            throw new AuthenticationException("The password reset token is invalid or expired.");
        }

        if (_passwordHasher.Verify(request.NewPassword, user.PasswordHash))
        {
            throw new AuthenticationException(
                "New password must be different from the current password.");
        }

        user.PasswordHash = _passwordHasher.Hash(request.NewPassword);
        user.MustChangePassword = false;
        user.FailedLoginAttempts = 0;
        user.LockedUntilUtc = null;

        var activeRefreshTokens = await _dbContext.RefreshTokens
            .Where(x =>
                x.UserId == user.Id &&
                x.RevokedAtUtc == null &&
                x.ExpiresAtUtc > utcNow)
            .ToListAsync(cancellationToken);

        foreach (var refreshToken in activeRefreshTokens)
        {
            refreshToken.RevokedAtUtc = utcNow;
            refreshToken.RevokedByIp = ipAddress;
            refreshToken.RevocationReason = "Password reset.";
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                resetAccount = user.Id;
                });
        if (_alerts != null) await _alerts.SecurityAsync(resetAccount, "Your HBG password was reset.");
    }

private static void ValidatePassword(string password)
    {
        if (string.IsNullOrEmpty(password) ||
            password.Length != 6 ||
            password.Any(ch => ch < '0' || ch > '9'))
        {
            throw new AuthenticationException(
                "Password must be exactly 6 digits.");
        }
    }
                }
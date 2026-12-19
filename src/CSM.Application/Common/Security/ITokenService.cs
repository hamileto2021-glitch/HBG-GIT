using CSM.Domain.Entities.Identity;

namespace CSM.Application.Common.Security;

public interface ITokenService
{
    string GenerateAccessToken(
        User user,
        IReadOnlyCollection<string> roles,
        Guid sessionId);

    string GenerateRefreshToken();

    string HashRefreshToken(string refreshToken);
}
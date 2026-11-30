using CSM.Application.Common.Exceptions;
using CSM.Application.Notifications;
using CSM.Application.Notifications.Dtos;
using CSM.Domain.Entities.Identity;
using CSM.Domain.Constants;
using CSM.Domain.Entities.Notifications;
using CSM.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSM.Infrastructure.Services;

public sealed class NotificationService : INotificationService
{
    private readonly ApplicationDbContext _dbContext;

    public NotificationService(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyCollection<NotificationResponse>> GetAllAsync(
        Guid currentUserId,
        bool? isRead,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var query = _dbContext.Notifications
            .AsNoTracking()
            .Where(
                x =>
                    x.RecipientUserId == currentUserId &&
                    (actor.CompanyId == null || x.CompanyId == actor.CompanyId));

        if (isRead.HasValue)
        {
            query = query.Where(
                x => x.IsRead == isRead.Value);
        }

        return await query
            .OrderByDescending(x => x.CreatedAtUtc)
            .Select(
                x =>
                    new NotificationResponse(
                        x.Id,
                        x.RecipientUserId,
                        x.Title,
                        x.Message,
                        x.Severity,
                        x.IsRead,
                        x.ReadAtUtc,
                        x.SourceEntityType,
                        x.SourceEntityId,
                        x.LinkUrl,
                        x.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<int> GetUnreadCountAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        return await _dbContext.Notifications
            .AsNoTracking()
            .CountAsync(
                x =>
                    x.RecipientUserId == currentUserId &&
                    (actor.CompanyId == null || x.CompanyId == actor.CompanyId) &&
                    !x.IsRead,
                cancellationToken);
    }

    public async Task<NotificationResponse> CreateAsync(
        Guid currentUserId,
        CreateNotificationRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var recipient = await _dbContext.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x =>
                    x.Id == request.RecipientUserId &&
                    x.IsActive &&
                    !x.IsDeleted,
                cancellationToken);

        var recipientIsSuperAdmin =
            recipient?.UserRoles.Any(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted &&
                string.Equals(
                    userRole.Role.Name,
                    AppRoles.SuperAdmin,
                    StringComparison.OrdinalIgnoreCase)) == true;

        if (recipient is null ||
            (!recipient.CompanyId.HasValue && !recipientIsSuperAdmin))
        {
            throw new NotificationManagementException(
                "Notification recipient was not found in an active company.");
        }

        if (request.CompanyId == Guid.Empty)
        {
            throw new NotificationManagementException(
                "A valid notification company is required.");
        }

        if (!IsSuperAdmin(actor) &&
            actor.CompanyId != request.CompanyId)
        {
            throw new NotificationManagementException(
                "Current user is not authorized for this notification company.");
        }

        if (recipient.CompanyId.HasValue &&
            recipient.CompanyId.Value != request.CompanyId)
        {
            throw new NotificationManagementException(
                "Notification recipient was not found in the current company.");
        }

        var companyId = request.CompanyId;

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new NotificationManagementException(
                "Notification title is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Message))
        {
            throw new NotificationManagementException(
                "Notification message is required.");
        }

        var notification = new Notification
        {
            CompanyId = companyId,
            RecipientUserId = recipient.Id,
            Title = request.Title.Trim(),
            Message = request.Message.Trim(),
            Severity = request.Severity,
            SourceEntityType =
                string.IsNullOrWhiteSpace(request.SourceEntityType)
                    ? null
                    : request.SourceEntityType.Trim(),
            SourceEntityId = request.SourceEntityId,
            IsRead = false,
            LinkUrl = string.IsNullOrWhiteSpace(request.LinkUrl)
                ? null
                : request.LinkUrl.Trim()
        };

        _dbContext.Notifications.Add(notification);

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return ToResponse(notification);
    }

    public async Task<NotificationResponse> MarkReadAsync(
        Guid currentUserId,
        Guid notificationId,
        MarkNotificationReadRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var notification = await _dbContext.Notifications
            .SingleOrDefaultAsync(
                x =>
                    x.Id == notificationId &&
                    x.RecipientUserId == currentUserId &&
                    (actor.CompanyId == null || x.CompanyId == actor.CompanyId),
                cancellationToken);

        if (notification is null)
        {
            throw new NotificationManagementException(
                "Notification was not found.");
        }

        notification.IsRead = request.IsRead;
        notification.ReadAtUtc =
            request.IsRead
                ? DateTime.UtcNow
                : null;

        await _dbContext.SaveChangesAsync(
            cancellationToken);

        return ToResponse(notification);
    }

    public async Task<int> MarkAllAsReadAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default)
    {
        var actor = await GetActorAsync(
            currentUserId,
            cancellationToken);

        var now = DateTime.UtcNow;

        return await _dbContext.Notifications
            .Where(
                x =>
                    x.RecipientUserId == currentUserId &&
                    (actor.CompanyId == null || x.CompanyId == actor.CompanyId) &&
                    !x.IsRead)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.IsRead, true)
                    .SetProperty(x => x.ReadAtUtc, now),
                cancellationToken);
    }

    private async Task<User> GetActorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.Users
            .IgnoreQueryFilters()
            .Include(x => x.UserRoles.Where(userRole =>
                !userRole.IsDeleted &&
                !userRole.Role.IsDeleted))
                .ThenInclude(x => x.Role)
            .SingleOrDefaultAsync(
                x => x.Id == userId &&
                     x.IsActive &&
                     !x.IsDeleted,
                cancellationToken)
            ?? throw new NotificationManagementException(
                "Authenticated user was not found or is inactive.");
    }

    private static bool IsSuperAdmin(User actor) =>
        actor.UserRoles.Any(userRole =>
            !userRole.IsDeleted &&
            !userRole.Role.IsDeleted &&
            string.Equals(
                userRole.Role.Name,
                AppRoles.SuperAdmin,
                StringComparison.OrdinalIgnoreCase));

    private static NotificationResponse ToResponse(
        Notification notification)
    {
        return new NotificationResponse(
            notification.Id,
            notification.RecipientUserId,
            notification.Title,
            notification.Message,
            notification.Severity,
            notification.IsRead,
            notification.ReadAtUtc,
            notification.SourceEntityType,
            notification.SourceEntityId,
            notification.LinkUrl,
            notification.CreatedAtUtc);
    }
}

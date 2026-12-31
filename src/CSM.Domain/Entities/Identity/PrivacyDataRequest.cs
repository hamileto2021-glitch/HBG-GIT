
using CSM.Domain.Common;

namespace CSM.Domain.Entities.Identity;

public sealed class PrivacyDataRequest : AuditableEntity
{
    // Null only for personal requests from a global SuperAdmin.
    public Guid? CompanyId { get; set; }

    public Guid UserId { get; set; }

    public string RequestType { get; set; } = string.Empty;

    public string Status { get; set; } = "Submitted";

    public string? Description { get; set; }

    public DateTime RequestedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? CompletedAtUtc { get; set; }

    public string? ResolutionNotes { get; set; }
}

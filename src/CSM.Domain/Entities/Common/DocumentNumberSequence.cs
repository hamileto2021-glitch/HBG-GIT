using CSM.Domain.Common;

namespace CSM.Domain.Entities.Common;

public sealed class DocumentNumberSequence : TenantEntity
{
    public string DocumentType { get; set; } = string.Empty;
    public int Period { get; set; }
    public long LastNumber { get; set; }
}

using CSM.Domain.Common;

namespace CSM.Domain.Entities.Procurement;

public sealed class MaterialCategory : TenantEntity
{
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

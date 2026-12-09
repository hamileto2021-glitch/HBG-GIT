using CSM.Domain.Common;

namespace CSM.Domain.Entities.Equipment;

public class EquipmentRentalCost : TenantEntity
{
    public Guid EquipmentId { get; set; }

    public global::CSM.Domain.Entities.Procurement.Equipment Equipment { get; set; } = null!;

    public Guid SiteId { get; set; }

    public string SiteName { get; set; } = string.Empty;

    public DateTime RentalStartDate { get; set; }

    public DateTime RentalEndDate { get; set; }

    public decimal RentalRate { get; set; }

    public string RentalRateUnit { get; set; } = "Day";

    public decimal TotalCost { get; set; }

    public string CurrencyCode { get; set; } = "ETB";

    public string? SupplierName { get; set; }

    public string? InvoiceNumber { get; set; }

    public string? Remarks { get; set; }
}

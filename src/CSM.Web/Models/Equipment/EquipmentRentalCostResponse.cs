namespace CSM.Web.Models.Equipment;

public sealed class EquipmentRentalCostResponse
{
    public Guid Id { get; set; }
    public Guid EquipmentId { get; set; }
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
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

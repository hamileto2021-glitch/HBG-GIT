namespace CSM.Web.Models.Equipment;

public sealed class CreateEquipmentRentalCostRequest
{
    public Guid EquipmentId { get; set; }
    public Guid SiteId { get; set; }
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

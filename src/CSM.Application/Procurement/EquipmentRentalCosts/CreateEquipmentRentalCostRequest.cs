using System;
using System.ComponentModel.DataAnnotations;

namespace CSM.Application.Procurement.EquipmentRentalCosts;

public sealed class CreateEquipmentRentalCostRequest
{
    [Required]
    public Guid EquipmentId { get; set; }

    [Required]
    public Guid SiteId { get; set; }

    [Required]
    public DateTime RentalStartDate { get; set; }

    [Required]
    public DateTime RentalEndDate { get; set; }

    [Range(0.01, 999999999)]
    public decimal RentalRate { get; set; }

    [Required]
    [MaxLength(30)]
    public string RentalRateUnit { get; set; } = "Day";

    [Range(0.01, 999999999)]
    public decimal TotalCost { get; set; }

    [Required]
    [StringLength(3, MinimumLength = 3)]
    public string CurrencyCode { get; set; } = "ETB";

    [MaxLength(200)]
    public string? SupplierName { get; set; }

    [MaxLength(100)]
    public string? InvoiceNumber { get; set; }

    [MaxLength(500)]
    public string? Remarks { get; set; }
}

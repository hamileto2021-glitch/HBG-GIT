using System;

namespace CSM.Application.Procurement.EquipmentRentalCosts;

public sealed record EquipmentRentalCostResponse(
    Guid Id,
    Guid EquipmentId,
    string EquipmentCode,
    string EquipmentName,
    Guid SiteId,
    string SiteName,
    DateTime RentalStartDate,
    DateTime RentalEndDate,
    decimal RentalRate,
    string RentalRateUnit,
    decimal TotalCost,
    string CurrencyCode,
    string? SupplierName,
    string? InvoiceNumber,
    string? Remarks);

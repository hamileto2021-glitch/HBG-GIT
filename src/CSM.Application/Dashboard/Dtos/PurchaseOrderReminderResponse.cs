namespace CSM.Application.Dashboard.Dtos;

public sealed record PurchaseOrderReminderResponse(
    Guid PurchaseOrderId,
    string PurchaseOrderNumber,
    string VendorName,
    string? SiteName,
    decimal OutstandingAmount,
    int RemainingMaterialLineCount,
    decimal TotalRemainingQuantity,
    IReadOnlyCollection<string> RemainingMaterialNames
);

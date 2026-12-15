namespace CSM.Application.Projects.DailyProgressTaskEntries.Dtos;

public sealed record CreateDailyProgressTaskEntryWithEquipmentRequest(
    CreateDailyProgressTaskEntryRequest TaskEntry,
    IReadOnlyList<CreateDailyProgressEquipmentItemRequest> EquipmentEntries);

public sealed record CreateDailyProgressEquipmentItemRequest(
    Guid EquipmentId,
    decimal HoursUsed,
    string? OperatorName,
    string? Remarks);

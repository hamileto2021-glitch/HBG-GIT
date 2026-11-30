namespace CSM.Application.Procurement.Materials.Dtos;

public sealed record CreateMaterialUnitRequest(
    string Name,
    Guid? CompanyId);

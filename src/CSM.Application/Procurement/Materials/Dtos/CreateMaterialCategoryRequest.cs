namespace CSM.Application.Procurement.Materials.Dtos;

public sealed record CreateMaterialCategoryRequest(
    string Name,
    Guid? CompanyId);

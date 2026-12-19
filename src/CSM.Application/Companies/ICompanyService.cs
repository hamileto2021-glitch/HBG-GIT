using CSM.Application.Companies.Dtos;

namespace CSM.Application.Companies;

public interface ICompanyService
{
    Task<IReadOnlyCollection<CompanyResponse>> GetAllAsync(
        Guid currentUserId,
        CancellationToken cancellationToken = default);

    Task<CompanyResponse> GetByIdAsync(
        Guid currentUserId,
        Guid companyId,
        CancellationToken cancellationToken = default);

    Task<CompanyResponse> CreateAsync(
        Guid currentUserId,
        CreateCompanyRequest request,
        CancellationToken cancellationToken = default);

    Task<CompanyResponse> UpdateAsync(
        Guid currentUserId,
        Guid companyId,
        UpdateCompanyRequest request,
        CancellationToken cancellationToken = default);

    Task SetActiveStatusAsync(
        Guid currentUserId,
        Guid companyId,
        bool isActive,
        CancellationToken cancellationToken = default);
}
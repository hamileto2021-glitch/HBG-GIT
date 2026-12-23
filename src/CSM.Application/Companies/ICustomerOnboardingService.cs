using CSM.Application.Companies.Dtos;

namespace CSM.Application.Companies;

public interface ICustomerOnboardingService
{
    Task<ProvisionCustomerResponse> ProvisionAsync(
        Guid currentUserId,
        ProvisionCustomerRequest request,
        CancellationToken cancellationToken = default);
}

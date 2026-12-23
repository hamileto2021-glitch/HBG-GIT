using CSM.Application.Users.Dtos;

namespace CSM.Application.Companies.Dtos;

public sealed record ProvisionCustomerResponse(
    CompanyResponse Company,
    UserResponse Administrator);

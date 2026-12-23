namespace CSM.Application.Companies.Dtos;

public sealed record ProvisionCustomerRequest(
    string Code,
    string Name,
    string? LegalName,
    string? TaxIdentificationNumber,
    string? RegistrationNumber,
    string? PhoneNumber,
    string? Email,
    string? Address,
    string? City,
    string? Country,
    string BaseCurrencyCode,
    string AdministratorEmail,
    string AdministratorFirstName,
    string AdministratorLastName,
    string AdministratorPhoneNumber,
    string TemporaryPassword);

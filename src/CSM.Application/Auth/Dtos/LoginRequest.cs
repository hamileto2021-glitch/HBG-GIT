namespace CSM.Application.Auth.Dtos;

public sealed record LoginRequest(
    string Email,
    string Password,
    string? DeviceName,
    string? Code = null,
    string? GoogleCredential = null,
    string? GoogleTicket = null);
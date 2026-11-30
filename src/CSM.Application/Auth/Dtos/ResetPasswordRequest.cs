namespace CSM.Application.Auth.Dtos;

public sealed record ResetPasswordRequest(
    string Token,
    string NewPassword,
    string ConfirmNewPassword);

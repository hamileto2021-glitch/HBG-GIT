using System.ComponentModel.DataAnnotations;

namespace CSM.Web.Models.Auth;

public sealed class ResetPasswordRequest
{
    [Required]
    [RegularExpression(@"^[0-9]{6}$", ErrorMessage = "Password must be exactly 6 digits.")]
    public string NewPassword { get; set; } = string.Empty;

    [Required]
    [Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
    public string ConfirmNewPassword { get; set; } = string.Empty;

    [Required]
    public string Token { get; set; } = string.Empty;
}

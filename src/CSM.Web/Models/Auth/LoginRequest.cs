namespace CSM.Web.Models.Auth;

public class LoginRequest
{
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? GoogleCredential { get; set; }
    public string? GoogleTicket { get; set; }
    public string? Code { get; set; }
}
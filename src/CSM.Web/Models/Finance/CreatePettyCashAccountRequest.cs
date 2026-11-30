namespace CSM.Web.Models.Finance;

public sealed class CreatePettyCashAccountRequest
{
    public Guid? ConstructionSiteId { get; set; }
    public Guid? CompanyId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public decimal OpeningBalance { get; set; }
}

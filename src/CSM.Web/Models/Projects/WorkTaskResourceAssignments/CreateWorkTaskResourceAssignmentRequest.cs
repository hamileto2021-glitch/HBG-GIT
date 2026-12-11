namespace CSM.Web.Models.Projects.WorkTaskResourceAssignments;

public sealed class CreateWorkTaskResourceAssignmentRequest
{
    public Guid WorkTaskId { get; set; }
    public Guid EmployeeId { get; set; }
    public string Role { get; set; } = string.Empty;
    public decimal PlannedHours { get; set; }
    public decimal ActualHours { get; set; }
    public DateOnly AssignedDate { get; set; }
    public string? Remarks { get; set; }
}

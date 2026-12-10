namespace CSM.Web.Models.Projects;

public sealed class CreateProjectMilestoneRequest
{
    public Guid ProjectId { get; set; }
    public Guid? ProjectPhaseId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public DateOnly PlannedDate { get; set; }
}

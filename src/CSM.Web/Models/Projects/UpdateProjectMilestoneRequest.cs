namespace CSM.Web.Models.Projects;

public sealed class UpdateProjectMilestoneRequest
{
    public Guid? ProjectPhaseId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public DateOnly PlannedDate { get; set; }
}

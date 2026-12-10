namespace CSM.Web.Models.Projects;

public sealed class ProjectMilestone
{
    public Guid Id { get; set; }
    public string MilestoneNumber { get; set; } = "";
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? ProjectPhaseId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public DateOnly PlannedDate { get; set; }
    public DateOnly? CompletedDate { get; set; }
    public bool IsCompleted { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

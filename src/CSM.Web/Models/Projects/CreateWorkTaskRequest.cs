using System.ComponentModel.DataAnnotations;

namespace CSM.Web.Models.Projects;

public class CreateWorkTaskRequest : IValidatableObject
{
    public Guid ProjectId { get; set; }

    public Guid? ProjectPhaseId { get; set; }

    public Guid? MilestoneId { get; set; }

    [Required(ErrorMessage = "Task number is required.")]
    [StringLength(50, ErrorMessage = "Task number cannot exceed 50 characters.")]
    public string TaskNumber { get; set; } = string.Empty;

    [Required(ErrorMessage = "Task title is required.")]
    [StringLength(200, ErrorMessage = "Task title cannot exceed 200 characters.")]
    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    public DateOnly? PlannedStartDate { get; set; }

    public DateOnly? PlannedEndDate { get; set; }

    public Priority Priority { get; set; } = Priority.Medium;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (PlannedStartDate.HasValue &&
            PlannedEndDate.HasValue &&
            PlannedEndDate.Value < PlannedStartDate.Value)
        {
            yield return new ValidationResult(
                "Planned end date cannot be earlier than planned start date.",
                [nameof(PlannedEndDate)]);
        }
    }
}

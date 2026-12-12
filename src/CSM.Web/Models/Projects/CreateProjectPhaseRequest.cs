using System.ComponentModel.DataAnnotations;

namespace CSM.Web.Models.Projects;

public class CreateProjectPhaseRequest : IValidatableObject
{
    public Guid ProjectId { get; set; }

    [Required(ErrorMessage = "Phase number is required.")]
    [StringLength(50, ErrorMessage = "Phase number cannot exceed 50 characters.")]
    public string PhaseNumber { get; set; } = "";

    [Required(ErrorMessage = "Phase name is required.")]
    [StringLength(200, ErrorMessage = "Phase name cannot exceed 200 characters.")]
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "Sequence must be greater than zero.")]
    public int Sequence { get; set; }

    public DateOnly? PlannedStartDate { get; set; }
    public DateOnly? PlannedEndDate { get; set; }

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

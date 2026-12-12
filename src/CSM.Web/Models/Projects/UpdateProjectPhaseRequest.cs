using System.ComponentModel.DataAnnotations;

namespace CSM.Web.Models.Projects;

public class UpdateProjectPhaseRequest : IValidatableObject
{
    [Required(ErrorMessage = "Phase name is required.")]
    [StringLength(200, ErrorMessage = "Phase name cannot exceed 200 characters.")]
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "Sequence must be greater than zero.")]
    public int Sequence { get; set; }

    public DateOnly? PlannedStartDate { get; set; }
    public DateOnly? PlannedEndDate { get; set; }
    public DateOnly? ActualStartDate { get; set; }
    public DateOnly? ActualEndDate { get; set; }
    public decimal ProgressPercentage { get; set; }
    public string Status { get; set; } = "Planning";

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (PlannedStartDate.HasValue &&
            PlannedEndDate.HasValue &&
            PlannedEndDate.Value < PlannedStartDate.Value)
        {
            yield return new ValidationResult(
                "Planned finish cannot be earlier than planned start.",
                [nameof(PlannedEndDate)]);
        }
    }
}

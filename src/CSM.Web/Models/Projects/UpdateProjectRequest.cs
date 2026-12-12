using System.ComponentModel.DataAnnotations;

namespace CSM.Web.Models.Projects;

public class UpdateProjectRequest : IValidatableObject
{
    [Required(ErrorMessage = "Project name is required.")]
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335",
        ErrorMessage = "Contract value cannot be negative.")]
    public decimal ContractValue { get; set; }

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

using System.ComponentModel.DataAnnotations;

namespace CSM.Web.Models.Projects;

public class CreateProjectRequest : IValidatableObject
{
    public Guid ConstructionSiteId { get; set; }

    [Required(ErrorMessage = "Project code is required.")]
    public string ProjectCode { get; set; } = string.Empty;

    [Required(ErrorMessage = "Project name is required.")]
    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public DateOnly? PlannedStartDate { get; set; }

    public DateOnly? PlannedEndDate { get; set; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335",
        ErrorMessage = "Contract value cannot be negative.")]
    public decimal ContractValue { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ConstructionSiteId == Guid.Empty)
        {
            yield return new ValidationResult(
                "Please select a construction site.",
                [nameof(ConstructionSiteId)]);
        }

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

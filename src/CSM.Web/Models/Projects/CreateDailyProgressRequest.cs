using System.ComponentModel.DataAnnotations;

namespace CSM.Web.Models.Projects;

public class CreateDailyProgressRequest
{
    public Guid ProjectId { get; set; }

    public Guid TaskId { get; set; }

    public DateOnly LogDate { get; set; }

    [Range(typeof(decimal), "0", "100")]
    public decimal ProgressPercentage { get; set; }

    [Range(0, int.MaxValue)]
    public int LabourCount { get; set; }

    public decimal EquipmentHours { get; set; }

    [Required(ErrorMessage = "Work performed is required.")]
    public string WorkDescription { get; set; } = "";

    public string? Remarks { get; set; }
}
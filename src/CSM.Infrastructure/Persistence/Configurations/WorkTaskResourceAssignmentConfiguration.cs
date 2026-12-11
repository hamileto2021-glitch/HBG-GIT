using CSM.Domain.Entities.Projects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CSM.Infrastructure.Persistence.Configurations;

public sealed class WorkTaskResourceAssignmentConfiguration
    : IEntityTypeConfiguration<WorkTaskResourceAssignment>
{
    public void Configure(EntityTypeBuilder<WorkTaskResourceAssignment> builder)
    {
        builder.ToTable("WorkTaskResourceAssignments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Role).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Remarks).HasMaxLength(500);
        builder.Property(x => x.PlannedHours).HasPrecision(10, 2);
        builder.Property(x => x.ActualHours).HasPrecision(10, 2);

        builder.HasOne(x => x.WorkTask)
            .WithMany(x => x.ResourceAssignments)
            .HasForeignKey(x => x.WorkTaskId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Employee)
            .WithMany()
            .HasForeignKey(x => x.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.CompanyId, x.WorkTaskId, x.EmployeeId, x.AssignedDate })
            .IsUnique()
            .HasFilter("\"IsDeleted\" = FALSE");

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}

using CSM.Domain.Entities.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CSM.Infrastructure.Persistence.Configurations;

public class PettyCashTransactionConfiguration :
    IEntityTypeConfiguration<PettyCashTransaction>
{
    public void Configure(EntityTypeBuilder<PettyCashTransaction> builder)
    {
        builder.ToTable("PettyCashTransactions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ReferenceNumber)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(x => x.TransactionType)
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.Amount).HasPrecision(19, 4);
        builder.Property(x => x.BalanceBefore).HasPrecision(19, 4);
        builder.Property(x => x.BalanceAfter).HasPrecision(19, 4);

        builder.Property(x => x.Description)
            .HasMaxLength(1000)
            .IsRequired();

        builder.Property(x => x.Remarks)
            .HasMaxLength(2000);

        builder.HasOne(x => x.PettyCashAccount)
            .WithMany(x => x.Transactions)
            .HasForeignKey(x => x.PettyCashAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.CostCode)
            .WithMany()
            .HasForeignKey(x => x.CostCodeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.CreatedByUser)
            .WithMany()
            .HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.ApprovedByUser)
            .WithMany()
            .HasForeignKey(x => x.ApprovedByUserId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

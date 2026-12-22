using CSM.Domain.Entities.Finance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CSM.Infrastructure.Persistence.Configurations;

public class PettyCashAccountConfiguration :
    IEntityTypeConfiguration<PettyCashAccount>
{
    public void Configure(EntityTypeBuilder<PettyCashAccount> builder)
    {
        builder.Property(x => x.OpeningBalance).HasPrecision(19, 4);
        builder.Property(x => x.CurrentBalance).HasPrecision(19, 4);
    }
}

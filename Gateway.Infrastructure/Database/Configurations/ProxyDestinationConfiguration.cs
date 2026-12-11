using Gateway.Domain.ProxyConfig;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Gateway.Infrastructure.Database.Configurations {
    public sealed class ProxyDestinationConfiguration : IEntityTypeConfiguration<ProxyDestination> {
        public void Configure(EntityTypeBuilder<ProxyDestination> b) {
            b.ToTable("ProxyDestinations");
            b.HasKey(x => x.Id);
            // El Id se genera en el dominio (Guid.NewGuid()); sin esto EF trata a una entidad hija nueva
            // agregada a una colección como existente y hace un UPDATE que no afecta filas.
            b.Property(x => x.Id).ValueGeneratedNever();

            b.Property(x => x.DestinationId).IsRequired().HasMaxLength(200);
            b.Property(x => x.Address).IsRequired().HasMaxLength(2000);
            b.Property(x => x.IsActive).IsRequired();

            b.HasIndex("ProxyClusterId");
        }
    }
}

using Gateway.Domain.ProxyConfig;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Gateway.Infrastructure.Database.Configurations {
    public sealed class ProxyConfigRootConfiguration : IEntityTypeConfiguration<ProxyConfigRoot> {
        public void Configure(EntityTypeBuilder<ProxyConfigRoot> b) {
            b.ToTable("ProxyConfigs");
            b.HasKey(x => x.Id);
            // El Id se genera en el dominio (Guid.NewGuid()); sin esto EF trata a una entidad hija nueva
            // agregada a una colección como existente y hace un UPDATE que no afecta filas.
            b.Property(x => x.Id).ValueGeneratedNever();

            b.Property(x => x.Version).IsRequired();
            b.Property(x => x.IsActive).IsRequired();
            b.Property(x => x.CreatedAt).IsRequired();

            b.HasMany(x => x.Routes)
                .WithOne()
                .HasForeignKey("ProxyConfigId")
                .OnDelete(DeleteBehavior.Cascade);

            b.HasMany(x => x.Clusters)
                 .WithOne()
                 .HasForeignKey(x => x.ProxyConfigId)
                 .OnDelete(DeleteBehavior.Cascade);

        }
    }
}

using Gateway.Domain.ProxyConfig;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Gateway.Infrastructure.Database.Configurations {
    public sealed class ProxyRouteConfiguration : IEntityTypeConfiguration<ProxyRoute> {
        public void Configure(EntityTypeBuilder<ProxyRoute> b) {
            b.ToTable("ProxyRoutes");
            b.HasKey(x => x.Id);
            // El Id se genera en el dominio (Guid.NewGuid()); sin esto EF trata a una entidad hija nueva
            // agregada a una colección como existente y hace un UPDATE que no afecta filas.
            b.Property(x => x.Id).ValueGeneratedNever();

            b.Property(x => x.RouteId).IsRequired().HasMaxLength(200);
            b.Property(x => x.ClusterId).IsRequired().HasMaxLength(200);
            b.Property(x => x.PathMatch).IsRequired().HasMaxLength(500);
            b.Property(x => x.AuthorizationPolicy).HasMaxLength(200);
            b.Property(x => x.IsActive).IsRequired();

            b.HasMany(x => x.Transforms)
                .WithOne()
                .HasForeignKey("ProxyRouteId")
                .OnDelete(DeleteBehavior.Cascade);

            b.HasIndex("ProxyConfigId");
            b.HasIndex(x => x.RouteId).IsUnique(false);
        }
    }
}

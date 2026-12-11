using Gateway.Domain.ProxyConfig;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Gateway.Infrastructure.Database.Configurations {
    public sealed class RouteTransformConfiguration : IEntityTypeConfiguration<RouteTransform> {
        public void Configure(EntityTypeBuilder<RouteTransform> b) {
            b.ToTable("RouteTransforms");
            b.HasKey(x => x.Id);
            // El Id se genera en el dominio (Guid.NewGuid()); sin esto EF trata a una entidad hija nueva
            // agregada a una colección como existente y hace un UPDATE que no afecta filas.
            b.Property(x => x.Id).ValueGeneratedNever();

            b.Property(x => x.Key).IsRequired().HasMaxLength(100);
            b.Property(x => x.Value).IsRequired().HasMaxLength(2000);

            b.HasIndex("ProxyRouteId");
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class CaveWatchConfiguration : IEntityTypeConfiguration<CaveWatch>
{
    public void Configure(EntityTypeBuilder<CaveWatch> builder)
    {
        builder.ToTable("cave_watches");
        builder.HasKey(x => new { x.UserId, x.CaveFeatureId });
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        // A watch goes with the account and with the cave.
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Cave>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.Cascade);

        // Who watches a cave is asked when its map is updated.
        builder.HasIndex(x => x.CaveFeatureId, "ix_cave_watches_cave_feature_id")
            .HasDatabaseName("ix_cave_watches_cave_feature_id");
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class TerrainFlowResultConfiguration : IEntityTypeConfiguration<TerrainFlowResult>
{
    public void Configure(EntityTypeBuilder<TerrainFlowResult> builder)
    {
        builder.ToTable("terrain_flow_results", t => t.HasCheckConstraint(
            "ck_terrain_flow_results_sizes", "cell_meters > 0 AND margin_meters >= 0 AND shallow_meters >= 0"));
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Depressions).HasConversion<short>();
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.Summary).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.Property(x => x.ErrorCode).HasMaxLength(100);
        builder.Property(x => x.Message).HasMaxLength(500);

        // Who may read a run is asked of its area every time, so one over an area that is gone
        // could be shown to nobody.
        builder.HasOne<Feature>().WithMany().HasForeignKey(x => x.AreaFeatureId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.RequestedByUserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ProcessingJob>().WithMany().HasForeignKey(x => x.ProcessingJobId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.AreaFeatureId).HasDatabaseName("ix_terrain_flow_results_area_feature_id");
        builder.HasIndex(x => x.RequestedByUserId).HasDatabaseName("ix_terrain_flow_results_requested_by_user_id");
        builder.HasIndex(x => x.ProcessingJobId).HasDatabaseName("ix_terrain_flow_results_processing_job_id");
    }
}

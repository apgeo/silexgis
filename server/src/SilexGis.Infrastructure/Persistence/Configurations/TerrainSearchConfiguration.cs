// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class TerrainSearchConfiguration : IEntityTypeConfiguration<TerrainSearch>
{
    public void Configure(EntityTypeBuilder<TerrainSearch> builder)
    {
        builder.ToTable("terrain_searches", t => t.HasCheckConstraint(
            "ck_terrain_searches_cell_meters", "cell_meters > 0"));
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<short>();
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.Parameters).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.Property(x => x.ToolVersion).HasMaxLength(100);
        builder.Property(x => x.ErrorCode).HasMaxLength(100);
        builder.Property(x => x.Message).HasMaxLength(500);

        // Who may read a search is asked of its area every time, so it does not outlive the area.
        builder.HasOne<Feature>().WithMany().HasForeignKey(x => x.AreaFeatureId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.RequestedByUserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ProcessingJob>().WithMany().HasForeignKey(x => x.ProcessingJobId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<ImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.AreaFeatureId).HasDatabaseName("ix_terrain_searches_area_feature_id");
        builder.HasIndex(x => x.RequestedByUserId).HasDatabaseName("ix_terrain_searches_requested_by_user_id");
        builder.HasIndex(x => x.ProcessingJobId).HasDatabaseName("ix_terrain_searches_processing_job_id");
        builder.HasIndex(x => x.ImportBatchId).HasDatabaseName("ix_terrain_searches_import_batch_id");
    }
}

public sealed class TerrainCandidateConfiguration : IEntityTypeConfiguration<TerrainCandidate>
{
    public void Configure(EntityTypeBuilder<TerrainCandidate> builder)
    {
        builder.ToTable("terrain_candidates");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<short>();
        builder.Property(x => x.State).HasConversion<short>();
        builder.Property(x => x.Outline).HasColumnType("geometry(Polygon, 4326)");
        builder.Property(x => x.LowestPoint).HasColumnType("geometry(Point, 4326)");

        builder.HasOne<TerrainSearch>().WithMany().HasForeignKey(x => x.TerrainSearchId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<TerrainCandidate>().WithMany().HasForeignKey(x => x.ParentId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.DecidedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Feature>().WithMany().HasForeignKey(x => x.FeatureId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<ImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.TerrainSearchId, x.Number }).IsUnique()
            .HasDatabaseName("ux_terrain_candidates_terrain_search_id_number");
        builder.HasIndex(x => x.ParentId).HasDatabaseName("ix_terrain_candidates_parent_id");
        builder.HasIndex(x => x.DecidedByUserId).HasDatabaseName("ix_terrain_candidates_decided_by_user_id");
        builder.HasIndex(x => x.FeatureId).HasDatabaseName("ix_terrain_candidates_feature_id");
        builder.HasIndex(x => x.ImportBatchId).HasDatabaseName("ix_terrain_candidates_import_batch_id");
        builder.HasIndex(x => x.Outline).HasMethod("gist").HasDatabaseName("ix_terrain_candidates_outline");
        builder.HasIndex(x => x.LowestPoint).HasMethod("gist").HasDatabaseName("ix_terrain_candidates_lowest_point");
    }
}

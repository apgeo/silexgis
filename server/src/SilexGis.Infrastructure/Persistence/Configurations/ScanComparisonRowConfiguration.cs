// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class ScanComparisonRowConfiguration : IEntityTypeConfiguration<ScanComparisonRow>
{
    public const int HashLength = 64;
    public const int ErrorCodeLength = 64;

    public void Configure(EntityTypeBuilder<ScanComparisonRow> builder)
    {
        builder.ToTable("scan_comparisons");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.PlacementHash).HasMaxLength(HashLength);
        builder.Property(x => x.LineHash).HasMaxLength(HashLength);
        builder.Property(x => x.RunningOf).HasMaxLength(HashLength);
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.ErrorCode).HasMaxLength(ErrorCodeLength);
        builder.Property(x => x.Figures).HasColumnType("jsonb");
        builder.Property(x => x.Stations).HasColumnType("jsonb");

        // It says something about two things of one cave, and nothing once either is gone.
        builder.HasOne<Feature>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SurveyModel>().WithMany().HasForeignKey(x => x.ScanModelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SurveyModel>().WithMany().HasForeignKey(x => x.LineModelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.RequestedBy).OnDelete(DeleteBehavior.SetNull);

        // Named at declaration, every one: a second unnamed index over a column edits the first.
        // One comparison for a scan and a line plot, also when two people ask at the same moment.
        builder.HasIndex(x => new { x.ScanModelId, x.LineModelId }, "ux_scan_comparisons_scan_line")
            .HasDatabaseName("ux_scan_comparisons_scan_line")
            .HasFilter("line_model_id IS NOT NULL")
            .IsUnique();
        builder.HasIndex(x => x.ScanModelId, "ix_scan_comparisons_scan_model_id")
            .HasDatabaseName("ix_scan_comparisons_scan_model_id");
        builder.HasIndex(x => x.LineModelId, "ix_scan_comparisons_line_model_id")
            .HasDatabaseName("ix_scan_comparisons_line_model_id");
        builder.HasIndex(x => x.CaveFeatureId, "ix_scan_comparisons_cave_feature_id")
            .HasDatabaseName("ix_scan_comparisons_cave_feature_id");
        builder.HasIndex(x => x.RequestedBy, "ix_scan_comparisons_requested_by")
            .HasDatabaseName("ix_scan_comparisons_requested_by");
    }
}

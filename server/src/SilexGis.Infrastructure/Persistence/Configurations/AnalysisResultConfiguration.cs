// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class AnalysisResultConfiguration : IEntityTypeConfiguration<AnalysisResult>
{
    public void Configure(EntityTypeBuilder<AnalysisResult> builder)
    {
        builder.ToTable("analysis_results");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasMaxLength(60);
        builder.Property(x => x.Fingerprint).HasMaxLength(64);
        builder.Property(x => x.Result).HasColumnType("jsonb");

        // A result says where things are, so it does not outlive either of the features it is about.
        builder.HasOne<Feature>().WithMany().HasForeignKey(x => x.SubjectId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Feature>().WithMany().HasForeignKey(x => x.OtherSubjectId)
            .OnDelete(DeleteBehavior.Cascade);

        // One row per question: the upsert that replaces an outdated answer relies on it, and a
        // result about one feature has no second one, which has to count as equal here.
        builder.HasIndex(x => new { x.Kind, x.SubjectId, x.OtherSubjectId })
            .IsUnique()
            .AreNullsDistinct(false)
            .HasDatabaseName("ux_analysis_results_kind_subjects");
        builder.HasIndex(x => x.SubjectId).HasDatabaseName("ix_analysis_results_subject_id");
        builder.HasIndex(x => x.OtherSubjectId).HasDatabaseName("ix_analysis_results_other_subject_id");
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class KarstAnalysisConfiguration : IEntityTypeConfiguration<KarstAnalysis>
{
    public void Configure(EntityTypeBuilder<KarstAnalysis> builder)
    {
        builder.ToTable("karst_analyses");
        builder.Property(x => x.Id).ValueGeneratedNever();

        // On the measured network, not on the model: a new reading deletes that row, and what was
        // computed over the old network has to go with it in the same statement.
        builder.HasOne(x => x.Topology).WithMany().HasForeignKey(x => x.SurveyModelId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.RequestedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<ProcessingJob>().WithMany().HasForeignKey(x => x.ProcessingJobId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.Property(x => x.Kind).HasMaxLength(60);
        builder.Property(x => x.Parameters).HasColumnType("jsonb");
        builder.Property(x => x.Result).HasColumnType("jsonb");
        builder.Property(x => x.Elements).HasColumnType("jsonb");
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.FailureCode).HasMaxLength(60);
        builder.Property(x => x.KarstnetVersion).HasMaxLength(40);

        // Asking twice for the same thing is one run, also when two people ask at the same moment.
        builder.HasIndex(x => new { x.SurveyModelId, x.Kind, x.Parameters }).IsUnique();
    }
}

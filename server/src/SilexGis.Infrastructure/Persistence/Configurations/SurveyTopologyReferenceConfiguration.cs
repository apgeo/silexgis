// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class SurveyTopologyReferenceConfiguration : IEntityTypeConfiguration<SurveyTopologyReference>
{
    public void Configure(EntityTypeBuilder<SurveyTopologyReference> builder)
    {
        builder.ToTable("survey_topology_references");
        builder.HasKey(x => x.SurveyModelId);

        // On the measured row, not on the model: a new reading deletes that row, and the check of
        // the old figures has to go with it in the same statement.
        builder.HasOne(x => x.Topology)
            .WithOne()
            .HasForeignKey<SurveyTopologyReference>(x => x.SurveyModelId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(x => x.KarstnetVersion).HasMaxLength(40);
        builder.Property(x => x.FailureCode).HasMaxLength(60);
        builder.Property(x => x.Differences).HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
        builder.HasIndex(x => x.Outcome);
    }
}

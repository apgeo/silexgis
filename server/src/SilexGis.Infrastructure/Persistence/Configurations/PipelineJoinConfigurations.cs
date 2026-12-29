// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class PipelineJoinConfiguration : IEntityTypeConfiguration<PipelineJoin>
{
    public void Configure(EntityTypeBuilder<PipelineJoin> builder)
    {
        builder.ToTable("pipeline_joins");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.State).HasConversion<short>();
        builder.Property(x => x.BaseRef).HasMaxLength(PipelineRunConfiguration.RefLength);
        builder.Property(x => x.BaseSha).HasMaxLength(PipelineProjectConfiguration.CommitLength);
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.Request).HasColumnType("jsonb");
        builder.Property(x => x.Summary).HasColumnType("jsonb");
        builder.Property(x => x.ChangeSetSha256).HasMaxLength(PipelineStepRunConfiguration.HashLength);
        builder.Property(x => x.ErrorCode).HasMaxLength(PipelineProjectConfiguration.CodeLength);

        // A join means nothing without the project it joins to, the survey it joins or the person it
        // is for: it goes with each of them. Its files and its trial builds are then swept.
        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SurveyUpload>().WithMany().HasForeignKey(x => x.SurveyUploadId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.RequestedBy).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineRun>().WithMany().HasForeignKey(x => x.BaseRunId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineProjectId, x.RequestedBy }, "ix_pipeline_joins_project_requester")
            .HasDatabaseName("ix_pipeline_joins_project_requester");
        builder.HasIndex(x => x.ExpiresAt, "ix_pipeline_joins_expires_at")
            .HasDatabaseName("ix_pipeline_joins_expires_at");
        builder.HasIndex(x => x.SurveyUploadId, "ix_pipeline_joins_survey_upload_id")
            .HasDatabaseName("ix_pipeline_joins_survey_upload_id");
        builder.HasIndex(x => x.RequestedBy, "ix_pipeline_joins_requested_by")
            .HasDatabaseName("ix_pipeline_joins_requested_by");
        builder.HasIndex(x => x.BaseRunId, "ix_pipeline_joins_base_run_id")
            .HasDatabaseName("ix_pipeline_joins_base_run_id");
    }
}

public sealed class PipelineJoinStationConfiguration : IEntityTypeConfiguration<PipelineJoinStation>
{
    public const int NameLength = 300;
    public const int FileLength = 1024;

    public void Configure(EntityTypeBuilder<PipelineJoinStation> builder)
    {
        builder.ToTable("pipeline_join_stations");
        builder.Property(x => x.Id).UseIdentityByDefaultColumn();
        builder.Property(x => x.Side).HasConversion<short>();
        builder.Property(x => x.Name).HasMaxLength(NameLength);
        builder.Property(x => x.Path).HasMaxLength(NameLength);
        builder.Property(x => x.File).HasMaxLength(FileLength);
        builder.Property(x => x.Hint).HasConversion<short?>();

        builder.HasOne<PipelineJoin>().WithMany().HasForeignKey(x => x.JoinId).OnDelete(DeleteBehavior.Cascade);

        // One side's list is read a page at a time in the order it was written, and one station is
        // looked up by the path a viewer reports it under.
        builder.HasIndex(x => new { x.JoinId, x.Side, x.Id }, "ix_pipeline_join_stations_join_side_id")
            .HasDatabaseName("ix_pipeline_join_stations_join_side_id");
        builder.HasIndex(x => new { x.JoinId, x.Side, x.Path }, "ix_pipeline_join_stations_join_side_path")
            .HasDatabaseName("ix_pipeline_join_stations_join_side_path");
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class PipelineProjectConfiguration : IEntityTypeConfiguration<PipelineProject>
{
    public const int NameLength = 200;
    public const int UrlLength = 2000;
    public const int BranchLength = 200;
    public const int UsernameLength = 200;
    public const int CommitLength = 64;
    public const int CodeLength = 100;

    public void Configure(EntityTypeBuilder<PipelineProject> builder)
    {
        builder.ToTable("pipeline_projects");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<short>();
        builder.Property(x => x.Name).HasMaxLength(NameLength);
        builder.Property(x => x.RepositoryUrl).HasMaxLength(UrlLength);
        builder.Property(x => x.Branch).HasMaxLength(BranchLength);
        builder.Property(x => x.Username).HasMaxLength(UsernameLength);
        builder.Property(x => x.Definition).HasColumnType("jsonb");
        builder.Property(x => x.LastSeenCommit).HasMaxLength(CommitLength);
        builder.Property(x => x.PollErrorCode).HasMaxLength(CodeLength);

        // A project goes with its cave. The survey it built into stays when the project goes:
        // its versions are the cave's survey, and the project was only how they arrived.
        builder.HasOne<Cave>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CaveSurvey>().WithMany().HasForeignKey(x => x.CaveSurveyId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.CaveFeatureId, "ix_pipeline_projects_cave_feature_id")
            .HasDatabaseName("ix_pipeline_projects_cave_feature_id");
        builder.HasIndex(x => x.CaveSurveyId, "ix_pipeline_projects_cave_survey_id")
            .HasDatabaseName("ix_pipeline_projects_cave_survey_id");
    }
}

public sealed class PipelineRunConfiguration : IEntityTypeConfiguration<PipelineRun>
{
    public const int RefLength = 300;
    public const int SchemaLength = 100;
    public const int MessageLength = 1000;

    public void Configure(EntityTypeBuilder<PipelineRun> builder)
    {
        builder.ToTable("pipeline_runs");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Trigger).HasConversion<short>();
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.Ref).HasMaxLength(RefLength);
        builder.Property(x => x.CommitSha).HasMaxLength(PipelineProjectConfiguration.CommitLength);
        builder.Property(x => x.Plan).HasColumnType("jsonb");
        builder.Property(x => x.PlanSchema).HasMaxLength(SchemaLength);
        builder.Property(x => x.ErrorCode).HasMaxLength(PipelineProjectConfiguration.CodeLength);
        builder.Property(x => x.ErrorMessage).HasMaxLength(MessageLength);

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);

        // The upload a run became outlives the run's own record only if the run is removed; an
        // upload taken back leaves the run saying what it built, without the link.
        builder.HasOne<SurveyUpload>().WithMany().HasForeignKey(x => x.SurveyUploadId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineProjectId, x.CreatedAt }, "ix_pipeline_runs_project_created")
            .HasDatabaseName("ix_pipeline_runs_project_created");
        builder.HasIndex(x => x.SurveyUploadId, "ix_pipeline_runs_survey_upload_id")
            .HasDatabaseName("ix_pipeline_runs_survey_upload_id");

        // One build of a project at a time, held by the database: two requests that both found the
        // project idle cannot both queue one (queued = 0, running = 1).
        builder.HasIndex(x => x.PipelineProjectId, "ux_pipeline_runs_one_active")
            .HasDatabaseName("ux_pipeline_runs_one_active")
            .HasFilter("status IN (0, 1)")
            .IsUnique();
    }
}

public sealed class PipelineStepRunConfiguration : IEntityTypeConfiguration<PipelineStepRun>
{
    public const int StepIdLength = 100;
    public const int StepTypeLength = 100;
    public const int HashLength = 64;
    public const int WorkerLength = 200;
    public const int ToolVersionLength = 200;

    public void Configure(EntityTypeBuilder<PipelineStepRun> builder)
    {
        builder.ToTable("pipeline_step_runs");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.StepId).HasMaxLength(StepIdLength);
        builder.Property(x => x.StepType).HasMaxLength(StepTypeLength);
        builder.Property(x => x.DependsOn).HasColumnType("text[]").HasDefaultValueSql("'{}'::text[]");
        builder.Property(x => x.ParamsHash).HasMaxLength(HashLength);
        builder.Property(x => x.Worker).HasMaxLength(WorkerLength);
        builder.Property(x => x.ToolVersion).HasMaxLength(ToolVersionLength);
        builder.Property(x => x.ErrorCode).HasMaxLength(PipelineProjectConfiguration.CodeLength);
        builder.Property(x => x.Resources).HasColumnType("jsonb");

        builder.HasOne<PipelineRun>().WithMany().HasForeignKey(x => x.PipelineRunId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.PipelineRunId, x.StepId }, "ux_pipeline_step_runs_run_step")
            .HasDatabaseName("ux_pipeline_step_runs_run_step")
            .IsUnique();
    }
}

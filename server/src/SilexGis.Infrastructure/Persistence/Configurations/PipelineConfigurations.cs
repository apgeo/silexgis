// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class PipelineProjectConfiguration : IEntityTypeConfiguration<PipelineProject>
{
    public const int NameLength = 200;
    public const int UrlLength = 2000;
    public const int BranchLength = 200;
    public const int UsernameLength = 200;
    public const int CommitLength = 64;
    public const int CodeLength = 100;
    public const int TemplateReferenceLength = 90;

    public void Configure(EntityTypeBuilder<PipelineProject> builder)
    {
        // No route about a link is open to a visitor without an account, so a public audience
        // would promise something nothing can honour.
        // A link to a repository on the installation's own git server stores no token: it is fetched
        // with a credential only the server's administration holds.
        builder.ToTable("pipeline_projects", t =>
        {
            t.HasCheckConstraint("ck_pipeline_projects_visibility", $"visibility <> {(short)Visibility.Public}");
            t.HasCheckConstraint("ck_pipeline_projects_hosted_without_token", "hosted_repository IS NULL OR protected_token IS NULL");
        });
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Kind).HasConversion<short>();
        builder.Property(x => x.Name).HasMaxLength(NameLength);
        builder.Property(x => x.RepositoryUrl).HasMaxLength(UrlLength);
        builder.Property(x => x.Branch).HasMaxLength(BranchLength);
        builder.Property(x => x.Username).HasMaxLength(UsernameLength);
        builder.Property(x => x.Definition).HasColumnType("jsonb");
        builder.Property(x => x.LastSeenCommit).HasMaxLength(CommitLength);
        builder.Property(x => x.PollErrorCode).HasMaxLength(CodeLength);
        builder.Property(x => x.Visibility).HasConversion<short>();
        builder.Property(x => x.Template).HasMaxLength(TemplateReferenceLength);
        builder.Property(x => x.WatchPausedCode).HasMaxLength(CodeLength);
        builder.Property(x => x.PublishMode).HasConversion<short>();
        builder.Property(x => x.AutoPublishPowers).HasDefaultValueSql("'{}'::text[]");
        builder.Property(x => x.PublishPausedCode).HasMaxLength(PipelinePublicationConfiguration.CodeLength);
        builder.Property(x => x.EventEndpoints).HasColumnType("jsonb");

        // A fact about the past, as the account that asked for a build is: no key to the account.
        builder.Property(x => x.CommandsAllowed).HasDefaultValue(false);

        // A project goes with its cave. The survey it built into stays when the project goes:
        // its versions are the cave's survey, and the project was only how they arrived.
        builder.HasOne<Cave>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CaveSurvey>().WithMany().HasForeignKey(x => x.CaveSurveyId).OnDelete(DeleteBehavior.SetNull);

        // The owner is restricted and the club is set-null, as on every owned row: an account that
        // owns a link is not deleted from under it — automatic builds act as that account — while a
        // club that dissolves leaves its links standing without one.
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CavingGroup>().WithMany().HasForeignKey(x => x.CavingGroupId).OnDelete(DeleteBehavior.SetNull);

        // Automatic publishing runs in a named account's name and holds the account as a publisher's
        // survey versions do: an account somebody publishes as is not deleted from under the link,
        // which would otherwise read "automatic, by nobody" until its next release paused. Whoever
        // deletes it is told to switch that publishing off or have somebody else take it over first.
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.AutoPublishBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.AutoPublishBy, "ix_pipeline_projects_auto_publish_by")
            .HasDatabaseName("ix_pipeline_projects_auto_publish_by");

        builder.HasIndex(x => x.OwnerUserId, "ix_pipeline_projects_owner_user_id")
            .HasDatabaseName("ix_pipeline_projects_owner_user_id");
        builder.HasIndex(x => x.CavingGroupId, "ix_pipeline_projects_caving_group_id")
            .HasDatabaseName("ix_pipeline_projects_caving_group_id");
        builder.HasIndex(x => x.Template, "ix_pipeline_projects_template")
            .HasDatabaseName("ix_pipeline_projects_template");
        builder.HasIndex(x => x.CaveFeatureId, "ix_pipeline_projects_cave_feature_id")
            .HasDatabaseName("ix_pipeline_projects_cave_feature_id");
        builder.HasIndex(x => x.CaveSurveyId, "ix_pipeline_projects_cave_survey_id")
            .HasDatabaseName("ix_pipeline_projects_cave_survey_id");

        // Several links may build one hosted repository. The repository outlives them, and its row is
        // not removed from under a link that names it.
        builder.Property(x => x.HostedRepository).HasMaxLength(GitHostedRepositoryConfiguration.NameLength);
        builder.Property(x => x.ProtectBranch).HasDefaultValue(false);
        builder.Property(x => x.TagPublications).HasDefaultValue(true).HasSentinel(true);
        builder.HasOne<GitHostedRepository>().WithMany().HasForeignKey(x => x.HostedRepository).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(x => x.HostedRepository, "ix_pipeline_projects_hosted_repository")
            .HasDatabaseName("ix_pipeline_projects_hosted_repository");
    }
}

public sealed class PipelineProjectStoreStateConfiguration : IEntityTypeConfiguration<PipelineProjectStoreState>
{
    public void Configure(EntityTypeBuilder<PipelineProjectStoreState> builder)
    {
        builder.ToTable("pipeline_project_store_states", t =>
            t.HasCheckConstraint("ck_pipeline_project_store_states_level", "level >= 0 AND level <= 3"));

        // One row per repository: two passes racing to record the same crossing collide on the key
        // instead of both telling it. The row goes with its repository.
        builder.HasKey(x => x.PipelineProjectId);
        builder.Property(x => x.PipelineProjectId).ValueGeneratedNever();
        builder.HasOne<PipelineProject>().WithOne().HasForeignKey<PipelineProjectStoreState>(x => x.PipelineProjectId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PipelineRunConfiguration : IEntityTypeConfiguration<PipelineRun>
{
    /// <summary>A W3C trace context is always this long: version, trace, span and flags.</summary>
    public const int TraceParentLength = 55;

    public const int RefLength = 300;
    public const int SchemaLength = 100;
    public const int MessageLength = 1000;
    public const int KeptNoteLength = 300;

    public void Configure(EntityTypeBuilder<PipelineRun> builder)
    {
        // A trial's scale is one a build draws at, as the request's check holds it.
        builder.ToTable("pipeline_runs", t => t.HasCheckConstraint(
            "ck_pipeline_runs_trial_scale", "trial_scale IS NULL OR (trial_scale >= 50 AND trial_scale <= 100000)"));
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Trigger).HasConversion<short>();
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.Ref).HasMaxLength(RefLength);
        builder.Property(x => x.CommitSha).HasMaxLength(PipelineProjectConfiguration.CommitLength);
        builder.Property(x => x.Plan).HasColumnType("jsonb");
        builder.Property(x => x.PlanSchema).HasMaxLength(SchemaLength);
        builder.Property(x => x.ErrorCode).HasMaxLength(PipelineProjectConfiguration.CodeLength);
        builder.Property(x => x.ErrorMessage).HasMaxLength(MessageLength);
        builder.Property(x => x.DefinitionHash).HasMaxLength(PipelineStepRunConfiguration.HashLength);
        builder.Property(x => x.DefinitionSource).HasConversion<short?>();
        builder.Property(x => x.Problems).HasColumnType("jsonb");
        builder.Property(x => x.RetryFromStep).HasMaxLength(PipelineStepRunConfiguration.StepIdLength);
        builder.Property(x => x.KeptNote).HasMaxLength(KeptNoteLength);
        builder.Property(x => x.TraceParent).HasMaxLength(TraceParentLength);
        builder.Property(x => x.JoinTrial).HasDefaultValue(false);
        builder.Property(x => x.JoinChangeSet).HasMaxLength(PipelineStepRunConfiguration.HashLength);

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);

        // A retry names the run it ran again; deleting that run by retention takes the link only.
        builder.HasOne<PipelineRun>().WithMany().HasForeignKey(x => x.RetryOfRunId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(x => x.RetryOfRunId, "ix_pipeline_runs_retry_of_run_id")
            .HasDatabaseName("ix_pipeline_runs_retry_of_run_id");

        // A join's trial builds are removed with it by whoever removes the join. Where the row went
        // with its survey instead, the build is left a trial of nothing for the sweep to find.
        builder.HasOne<PipelineJoin>().WithMany().HasForeignKey(x => x.JoinId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(x => x.JoinId, "ix_pipeline_runs_join_id")
            .HasDatabaseName("ix_pipeline_runs_join_id")
            .HasFilter("join_id IS NOT NULL");

        // The upload a run became outlives the run's own record only if the run is removed; an
        // upload taken back leaves the run saying what it built, without the link.
        builder.HasOne<SurveyUpload>().WithMany().HasForeignKey(x => x.SurveyUploadId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineProjectId, x.CreatedAt }, "ix_pipeline_runs_project_created")
            .HasDatabaseName("ix_pipeline_runs_project_created");
        builder.HasIndex(x => x.SurveyUploadId, "ix_pipeline_runs_survey_upload_id")
            .HasDatabaseName("ix_pipeline_runs_survey_upload_id");

        // The release a build recorded, or found standing; a release goes only with its link.
        builder.HasOne<PipelineRelease>().WithMany().HasForeignKey(x => x.ReleaseId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(x => x.ReleaseId, "ix_pipeline_runs_release_id")
            .HasDatabaseName("ix_pipeline_runs_release_id");

        // The kept builds of a project, counted against their limit and listed apart.
        builder.HasIndex(x => x.PipelineProjectId, "ix_pipeline_runs_kept")
            .HasDatabaseName("ix_pipeline_runs_kept")
            .HasFilter("kept_at IS NOT NULL");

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
    public const int PlacementLength = 100;
    public const int TargetLength = 40;
    public const int ResourceClassLength = 20;
    public const int ProgressMessageLength = 300;
    public const int ProgressCodeLength = StepProgressCodes.MaxLength;
    public const int ToolEnvironmentLength = 100;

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
        builder.Property(x => x.Placement).HasMaxLength(PlacementLength);
        builder.Property(x => x.TargetId).HasMaxLength(TargetLength);
        builder.Property(x => x.ResourceClass).HasMaxLength(ResourceClassLength);
        builder.Property(x => x.Cancellable).HasDefaultValue(false);
        builder.Property(x => x.InputHashes).HasColumnType("jsonb");
        builder.Property(x => x.ReuseKey).HasMaxLength(HashLength);
        builder.Property(x => x.ErrorMessage).HasMaxLength(PipelineRunConfiguration.MessageLength);
        builder.Property(x => x.ResultData).HasColumnType("jsonb");
        builder.Property(x => x.ProgressMessage).HasMaxLength(ProgressMessageLength);
        builder.Property(x => x.ProgressCode).HasMaxLength(ProgressCodeLength);
        builder.Property(x => x.ToolEnvironment).HasMaxLength(ToolEnvironmentLength);
        builder.Property(x => x.LogBytes).HasDefaultValue(0L);
        builder.Property(x => x.LogTruncated).HasDefaultValue(false);
        builder.Property(x => x.Reused).HasDefaultValue(false);

        builder.HasOne<PipelineRun>().WithMany().HasForeignKey(x => x.PipelineRunId).OnDelete(DeleteBehavior.Cascade);

        // A reused step names the step that stood in for it; that step's run going with retention
        // leaves this one standing, with the link gone.
        builder.HasOne<PipelineStepRun>().WithMany().HasForeignKey(x => x.ReusedFromStepRunId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineRunId, x.StepId }, "ux_pipeline_step_runs_run_step")
            .HasDatabaseName("ux_pipeline_step_runs_run_step")
            .IsUnique();
        builder.HasIndex(x => x.ReusedFromStepRunId, "ix_pipeline_step_runs_reused_from")
            .HasDatabaseName("ix_pipeline_step_runs_reused_from");

        // Reuse looks for a succeeded step by its key; only those are worth an index entry.
        builder.HasIndex(x => x.ReuseKey, "ix_pipeline_step_runs_reuse_key")
            .HasDatabaseName("ix_pipeline_step_runs_reuse_key")
            .HasFilter("status = 2 AND reuse_key IS NOT NULL");
    }
}

public sealed class PipelineStepAttemptConfiguration : IEntityTypeConfiguration<PipelineStepAttempt>
{
    public void Configure(EntityTypeBuilder<PipelineStepAttempt> builder)
    {
        builder.ToTable("pipeline_step_attempts");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.Worker).HasMaxLength(PipelineStepRunConfiguration.WorkerLength);
        builder.Property(x => x.TimedOut).HasDefaultValue(false);
        builder.Property(x => x.ErrorCode).HasMaxLength(PipelineProjectConfiguration.CodeLength);
        builder.Property(x => x.ErrorMessage).HasMaxLength(PipelineRunConfiguration.MessageLength);
        builder.Property(x => x.Resources).HasColumnType("jsonb");

        builder.HasOne<PipelineStepRun>().WithMany().HasForeignKey(x => x.PipelineStepRunId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.PipelineStepRunId, x.Attempt }, "ux_pipeline_step_attempts_step_attempt")
            .HasDatabaseName("ux_pipeline_step_attempts_step_attempt")
            .IsUnique();
    }
}

public sealed class PipelineStepLogConfiguration : IEntityTypeConfiguration<PipelineStepLog>
{
    public void Configure(EntityTypeBuilder<PipelineStepLog> builder)
    {
        builder.ToTable("pipeline_step_logs");
        builder.Property(x => x.Id).UseIdentityByDefaultColumn();

        builder.HasOne<PipelineStepRun>().WithMany().HasForeignKey(x => x.PipelineStepRunId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.PipelineStepRunId, x.ByteOffset }, "ux_pipeline_step_logs_step_offset")
            .HasDatabaseName("ux_pipeline_step_logs_step_offset")
            .IsUnique();
    }
}

public sealed class PipelineArtefactConfiguration : IEntityTypeConfiguration<PipelineArtefact>
{
    public const int PortLength = 40;
    public const int KindLength = 50;
    public const int PathLength = 260;

    public void Configure(EntityTypeBuilder<PipelineArtefact> builder)
    {
        builder.ToTable("pipeline_artefacts");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Port).HasMaxLength(PortLength);
        builder.Property(x => x.Kind).HasMaxLength(KindLength);
        builder.Property(x => x.Path).HasMaxLength(PathLength);
        builder.Property(x => x.Sha256).HasMaxLength(PipelineStepRunConfiguration.HashLength);
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.OutputId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);

        builder.HasOne<PipelineRun>().WithMany().HasForeignKey(x => x.PipelineRunId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineStepRun>().WithMany().HasForeignKey(x => x.PipelineStepRunId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.PipelineRunId, "ix_pipeline_artefacts_run")
            .HasDatabaseName("ix_pipeline_artefacts_run");
        builder.HasIndex(x => new { x.PipelineStepRunId, x.Port, x.Path }, "ux_pipeline_artefacts_step_port_path")
            .HasDatabaseName("ux_pipeline_artefacts_step_port_path")
            .IsUnique();
        builder.HasIndex(x => x.Sha256, "ix_pipeline_artefacts_sha256")
            .HasDatabaseName("ix_pipeline_artefacts_sha256");
    }
}

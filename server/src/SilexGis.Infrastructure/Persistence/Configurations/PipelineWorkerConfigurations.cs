// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class PipelineWorkerConfiguration : IEntityTypeConfiguration<PipelineWorker>
{
    public const int NameMaxLength = 100;
    public const int NoteMaxLength = 500;
    public const int SoftwareMaxLength = 100;

    public void Configure(EntityTypeBuilder<PipelineWorker> builder)
    {
        builder.ToTable("pipeline_workers", t => t.HasCheckConstraint(
            "ck_pipeline_workers_max_concurrent", $"max_concurrent BETWEEN 1 AND {PipelineWorker.MaxConcurrentLimit}"));
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(NameMaxLength);
        builder.Property(x => x.TokenPrefix).HasMaxLength(WorkerTokens.PrefixLength);
        builder.Property(x => x.Capabilities).HasColumnType("text[]");
        builder.Property(x => x.SandboxNote).HasMaxLength(NoteMaxLength);
        builder.Property(x => x.Software).HasMaxLength(SoftwareMaxLength);
        builder.Property(x => x.Announcement).HasColumnType("jsonb");
        builder.Property(x => x.NotOffered).HasColumnType("jsonb");

        // The defaults of a row somebody writes by hand. A switch that is on by default is still
        // written when it is off: for a bool the value left out is the one the default gives.
        builder.Property(x => x.ExactLocations).HasDefaultValue(false);
        builder.Property(x => x.SandboxAttested).HasDefaultValue(false);
        builder.Property(x => x.OnDemand).HasDefaultValue(false);
        builder.Property(x => x.MaxConcurrent).HasDefaultValue(1);
        builder.Property(x => x.Enabled).HasDefaultValue(true);

        // An operator's account going leaves the worker, which is then offered nothing.
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.OperatorUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // The lookup every call a worker makes.
        builder.HasIndex(x => x.TokenHash, "ux_pipeline_workers_token_hash")
            .HasDatabaseName("ux_pipeline_workers_token_hash").IsUnique();

        // One name for one machine among those still let in; a withdrawn worker's name is free again.
        builder.HasIndex(x => x.Name, "ux_pipeline_workers_name_active")
            .HasDatabaseName("ux_pipeline_workers_name_active")
            .IsUnique().HasFilter("revoked_at IS NULL");
        builder.HasIndex(x => x.OperatorUserId, "ix_pipeline_workers_operator_user_id")
            .HasDatabaseName("ix_pipeline_workers_operator_user_id");
    }
}

public sealed class PipelineWorkerTaskConfiguration : IEntityTypeConfiguration<PipelineWorkerTask>
{
    public const int CapabilityLength = 40;
    public const int ClosedAsLength = 20;

    public void Configure(EntityTypeBuilder<PipelineWorkerTask> builder)
    {
        builder.ToTable("pipeline_worker_tasks");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Capability).HasMaxLength(CapabilityLength);
        builder.Property(x => x.StepType).HasMaxLength(PipelineStepRunConfiguration.StepTypeLength);
        builder.Property(x => x.ResourceClass).HasMaxLength(PipelineStepRunConfiguration.ResourceClassLength);
        builder.Property(x => x.Sandbox).HasColumnType("jsonb");
        builder.Property(x => x.Inputs).HasColumnType("jsonb");
        builder.Property(x => x.Downloads).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.Property(x => x.State).HasConversion<short>();
        builder.Property(x => x.ClosedAs).HasMaxLength(ClosedAsLength);
        builder.Property(x => x.OutputBytes).HasDefaultValue(0L);
        builder.Property(x => x.OutputFiles).HasDefaultValue(0);
        builder.Property(x => x.Outputs).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.Property(x => x.ReservedBytes).HasDefaultValue(0L);
        builder.Property(x => x.UploadsOpen).HasDefaultValue(0);
        builder.Property(x => x.Outcome).HasColumnType("jsonb");
        builder.Property(x => x.LogBytes).HasDefaultValue(0L);

        // Every time of a task is compared on the database's clock, the offer's among them.
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        // A task lives as long as its step. The attempt, the build and the link are copied facts.
        builder.HasOne<PipelineStepRun>().WithMany().HasForeignKey(x => x.StepRunId).OnDelete(DeleteBehavior.Cascade);

        // A worker is withdrawn, never deleted.
        builder.HasOne<PipelineWorker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.AttemptId, "ux_pipeline_worker_tasks_attempt")
            .HasDatabaseName("ux_pipeline_worker_tasks_attempt").IsUnique();
        builder.HasIndex(x => new { x.State, x.Capability, x.CreatedAt }, "ix_pipeline_worker_tasks_offered")
            .HasDatabaseName("ix_pipeline_worker_tasks_offered");
        builder.HasIndex(x => x.StepRunId, "ix_pipeline_worker_tasks_step_run")
            .HasDatabaseName("ix_pipeline_worker_tasks_step_run");
        builder.HasIndex(x => x.WorkerId, "ix_pipeline_worker_tasks_worker")
            .HasDatabaseName("ix_pipeline_worker_tasks_worker");
    }
}

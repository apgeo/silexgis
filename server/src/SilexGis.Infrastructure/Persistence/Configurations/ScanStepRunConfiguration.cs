// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class ScanStepRunConfiguration : IEntityTypeConfiguration<ScanStepRun>
{
    public const int StepIdLength = 64;
    public const int DirectoryLength = 120;
    public const int WorkerLength = 16;
    public const int ToolLength = 100;
    public const int ErrorCodeLength = 64;

    public void Configure(EntityTypeBuilder<ScanStepRun> builder)
    {
        builder.ToTable("scan_step_runs");
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.StepId).HasMaxLength(StepIdLength);
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.ParamsHash).HasMaxLength(ScanArtifactConfiguration.HashLength);
        builder.Property(x => x.InputArtifactIds).HasColumnType("uuid[]").HasDefaultValueSql("'{}'::uuid[]");
        builder.Property(x => x.Directory).HasMaxLength(DirectoryLength);
        builder.Property(x => x.Worker).HasMaxLength(WorkerLength);
        builder.Property(x => x.Tool).HasMaxLength(ToolLength);
        builder.Property(x => x.ToolVersion).HasMaxLength(ToolLength);
        builder.Property(x => x.ErrorCode).HasMaxLength(ErrorCodeLength);

        // The rows are the upload's and go with it. The job they name has no key: a queue row is
        // the queue's to delete, and these say how a run went after it is gone.
        builder.HasOne<SurveyUpload>().WithMany().HasForeignKey(x => x.SurveyUploadId).OnDelete(DeleteBehavior.Cascade);

        // Named at declaration, both: a second unnamed index over a column edits the first.
        builder.HasIndex(x => new { x.SurveyUploadId, x.IssuedAt }, "ix_scan_step_runs_upload_issued_at")
            .HasDatabaseName("ix_scan_step_runs_upload_issued_at");

        // A run does one step at a time, and an upload has one run at a time: the database holds
        // the runs to it, so two processes that both think a scan is theirs cannot both issue.
        builder.HasIndex(x => x.SurveyUploadId, "ux_scan_step_runs_running")
            .HasDatabaseName("ux_scan_step_runs_running")
            .IsUnique()
            .HasFilter($"status = {(short)ScanStepRunStatus.Running}");

        // A worker does one step at a time, whosever scan it is of. A second one left for it would
        // lie there unstarted, and be taken for a sign that the worker is not running. Rows without
        // a worker do not meet in it.
        builder.HasIndex(x => x.Worker, "ux_scan_step_runs_worker")
            .HasDatabaseName("ux_scan_step_runs_worker")
            .IsUnique()
            .HasFilter($"status = {(short)ScanStepRunStatus.Running}");
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Persistence.Configurations;

// No foreign keys on purpose: the log outlives what it names, and pruning it by age must not
// cascade anywhere. Every index is named, so two over one column never collapse into one.

public sealed class ActivityOperationConfiguration : IEntityTypeConfiguration<ActivityOperation>
{
    public void Configure(EntityTypeBuilder<ActivityOperation> builder)
    {
        builder.ToTable("activity_operations");
        builder.Property(x => x.Id).UseIdentityByDefaultColumn();
        builder.Property(x => x.Name).HasMaxLength(120);
        builder.HasIndex(x => x.Name).IsUnique().HasDatabaseName("ux_activity_operations_name");
    }
}

public sealed class ActivityContextConfiguration : IEntityTypeConfiguration<ActivityContext>
{
    public void Configure(EntityTypeBuilder<ActivityContext> builder)
    {
        builder.ToTable("activity_contexts");
        builder.Property(x => x.Id).UseIdentityByDefaultColumn();
        builder.Property(x => x.Browser).HasMaxLength(40);
        builder.Property(x => x.BrowserVersion).HasMaxLength(20);
        builder.Property(x => x.Os).HasMaxLength(40);
        builder.Property(x => x.ClientVersion).HasMaxLength(50);
        builder.Property(x => x.Language).HasMaxLength(20);
        builder.HasIndex(x => x.Hash).IsUnique().HasDatabaseName("ux_activity_contexts_hash");
    }
}

public sealed class ActivitySessionConfiguration : IEntityTypeConfiguration<ActivitySession>
{
    public void Configure(EntityTypeBuilder<ActivitySession> builder)
    {
        builder.ToTable("activity_sessions");
        builder.Property(x => x.Id).UseIdentityByDefaultColumn();
        builder.Property(x => x.VisitorKey).HasMaxLength(32);
        builder.HasIndex(x => new { x.UserId, x.StartedAt }).IsDescending(false, true)
            .HasDatabaseName("ix_activity_sessions_user_started");
        builder.HasIndex(x => new { x.SignInSession, x.LastAt }).HasFilter("sign_in_session IS NOT NULL")
            .HasDatabaseName("ix_activity_sessions_sign_in");
        builder.HasIndex(x => new { x.VisitorKey, x.LastAt }).HasFilter("visitor_key IS NOT NULL")
            .HasDatabaseName("ix_activity_sessions_visitor");
        builder.HasIndex(x => x.LastAt).HasDatabaseName("ix_activity_sessions_last_at");
    }
}

public sealed class ActivityEventConfiguration : IEntityTypeConfiguration<ActivityEvent>
{
    public void Configure(EntityTypeBuilder<ActivityEvent> builder)
    {
        builder.ToTable("activity_events");
        builder.Property(x => x.Id).UseIdentityByDefaultColumn();
        builder.Property(x => x.TargetType).HasMaxLength(40);
        builder.Property(x => x.TargetKey).HasMaxLength(64);
        builder.Property(x => x.ProblemCode).HasMaxLength(80);
        builder.Property(x => x.Data).HasColumnType("jsonb");
        builder.HasIndex(x => x.At).HasDatabaseName("ix_activity_events_at");
        builder.HasIndex(x => new { x.SessionId, x.At }).HasDatabaseName("ix_activity_events_session_at");
        builder.HasIndex(x => new { x.TargetType, x.TargetId, x.At }).HasFilter("target_id IS NOT NULL")
            .HasDatabaseName("ix_activity_events_target");
        builder.HasIndex(x => x.TraceId).HasFilter("trace_id IS NOT NULL")
            .HasDatabaseName("ix_activity_events_trace");
        builder.HasIndex(x => x.ChangeSetId).HasFilter("change_set_id IS NOT NULL")
            .HasDatabaseName("ix_activity_events_change_set");
    }
}

public sealed class ActivityErrorConfiguration : IEntityTypeConfiguration<ActivityError>
{
    public void Configure(EntityTypeBuilder<ActivityError> builder)
    {
        builder.ToTable("activity_errors");
        builder.Property(x => x.Id).UseIdentityByDefaultColumn();
        builder.Property(x => x.Fingerprint).HasMaxLength(64);
        builder.Property(x => x.Name).HasMaxLength(200);
        builder.Property(x => x.Message).HasMaxLength(2000);
        builder.Property(x => x.Frame).HasMaxLength(500);
        builder.HasIndex(x => x.Fingerprint).IsUnique().HasDatabaseName("ux_activity_errors_fingerprint");
    }
}

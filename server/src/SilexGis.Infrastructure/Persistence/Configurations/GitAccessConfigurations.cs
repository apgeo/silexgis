// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class GitAccountConfiguration : IEntityTypeConfiguration<GitAccount>
{
    public void Configure(EntityTypeBuilder<GitAccount> builder)
    {
        builder.ToTable("git_accounts");
        builder.HasKey(x => x.UserId);
        builder.Property(x => x.UserId).ValueGeneratedNever();
        builder.Property(x => x.Username).HasMaxLength(GitAccountRules.UsernameMaxLength);
        builder.Property(x => x.State).HasConversion<short>();

        // The account goes with the person's SilexGIS account; the git server's own account is
        // closed by the reconciliation, which finds it no longer named by any row.
        builder.HasOne<SilexGisUser>().WithOne().HasForeignKey<GitAccount>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.Username).IsUnique().HasDatabaseName("ux_git_accounts_username");
        builder.HasIndex(x => x.RemoteId).IsUnique().HasFilter("remote_id IS NOT NULL")
            .HasDatabaseName("ux_git_accounts_remote_id");
    }
}

public sealed class GitTokenConfiguration : IEntityTypeConfiguration<GitToken>
{
    public const int LastEightLength = 8;

    public void Configure(EntityTypeBuilder<GitToken> builder)
    {
        builder.ToTable("git_tokens");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(GitTokenRules.LabelMaxLength);
        builder.Property(x => x.LastEight).HasColumnType("char(8)").HasMaxLength(LastEightLength);
        builder.Property(x => x.Access).HasConversion<short>();

        builder.HasOne<GitAccount>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.UserId).HasDatabaseName("ix_git_tokens_user_id");
        builder.HasIndex(x => new { x.UserId, x.Name }).IsUnique().HasFilter("revoked_at IS NULL")
            .HasDatabaseName("ux_git_tokens_user_id_name");
        builder.HasIndex(x => x.ExpiresAt).HasFilter("revoked_at IS NULL")
            .HasDatabaseName("ix_git_tokens_expires_at");
    }
}

public sealed class GitHostedRepositoryConfiguration : IEntityTypeConfiguration<GitHostedRepository>
{
    public const int NameLength = 100;

    public void Configure(EntityTypeBuilder<GitHostedRepository> builder)
    {
        builder.ToTable("git_hosted_repositories");
        builder.HasKey(x => x.Name);
        builder.Property(x => x.Name).HasMaxLength(NameLength).ValueGeneratedNever();
        builder.Property(x => x.State).HasConversion<short>();

        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(x => x.CreatedBy).HasDatabaseName("ix_git_hosted_repositories_created_by");
    }
}

public sealed class GitHostedRepositoryCaveConfiguration : IEntityTypeConfiguration<GitHostedRepositoryCave>
{
    public void Configure(EntityTypeBuilder<GitHostedRepositoryCave> builder)
    {
        builder.ToTable("git_hosted_repository_caves");
        builder.HasKey(x => new { x.RepositoryName, x.CaveFeatureId });
        builder.Property(x => x.RepositoryName).HasMaxLength(GitHostedRepositoryConfiguration.NameLength);

        // The cave is deliberately no foreign key: a cave's row going away must not take it out of
        // the set a repository is held to. A cave nobody can place any more leaves the repository
        // with no readers, which is closed rather than open.
        builder.HasOne<GitHostedRepository>().WithMany().HasForeignKey(x => x.RepositoryName).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.CaveFeatureId).HasDatabaseName("ix_git_hosted_repository_caves_cave_feature_id");
    }
}

public sealed class GitServerStateConfiguration : IEntityTypeConfiguration<GitServerState>
{
    public const int VersionLength = 40;
    public const int CodeLength = 80;

    public void Configure(EntityTypeBuilder<GitServerState> builder)
    {
        builder.ToTable("git_server_state", t =>
            t.HasCheckConstraint("ck_git_server_state_one_row", $"id = {GitServerState.SingleId}"));
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.VersionSeen).HasMaxLength(VersionLength);
        builder.Property(x => x.LastSyncError).HasMaxLength(CodeLength);
        builder.Property(x => x.Findings).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.Property(x => x.SyncAlertLevel).HasDefaultValue((short)0);
    }
}

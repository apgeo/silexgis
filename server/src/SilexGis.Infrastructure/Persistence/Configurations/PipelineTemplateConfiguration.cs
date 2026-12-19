// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

public sealed class PipelineTemplateConfiguration : IEntityTypeConfiguration<PipelineTemplateVersion>
{
    /// <summary><c>local/</c> and a name of up to forty characters.</summary>
    public const int NameLength = 81;
    public const int KindLength = 40;
    public const int TitleLength = 200;
    public const int DescriptionLength = 2000;
    public const int HashLength = 64;

    public void Configure(EntityTypeBuilder<PipelineTemplateVersion> builder)
    {
        // The names SilexGIS ships live in code under their own prefix; a row is always the
        // installation's, so a row can never stand in for a shipped template of the same name.
        builder.ToTable("pipeline_templates", t =>
        {
            t.HasCheckConstraint("ck_pipeline_templates_name", "name LIKE 'local/%'");
            t.HasCheckConstraint("ck_pipeline_templates_version", "version BETWEEN 1 AND 9999");
        });
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(NameLength);
        builder.Property(x => x.Kind).HasMaxLength(KindLength);
        builder.Property(x => x.Title).HasMaxLength(TitleLength);
        builder.Property(x => x.Description).HasMaxLength(DescriptionLength);

        // Text, not jsonb: jsonb keeps an object's keys in its own order (shorter first), and the
        // order the author wrote an inputs schema's properties in is the order its form asks them.
        // The three are written as the author wrote them and only ever read whole; what a version
        // means is compared through its content hash, which is taken over the canonical form.
        builder.Property(x => x.InputsSchema).HasColumnType("text");
        builder.Property(x => x.Body).HasColumnType("text");
        builder.Property(x => x.Example).HasColumnType("text");
        builder.Property(x => x.ContentHash).HasMaxLength(HashLength).IsFixedLength();
        builder.Property(x => x.State).HasConversion<short>();
        builder.Property(x => x.CopiedFrom).HasMaxLength(PipelineProjectConfiguration.TemplateReferenceLength);

        // A template is the installation's, not its author's: no account's deletion waits for it.
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(x => x.CreatedBy, "ix_pipeline_templates_created_by")
            .HasDatabaseName("ix_pipeline_templates_created_by");

        builder.HasIndex(x => new { x.Name, x.Version }, "ux_pipeline_templates_name_version")
            .HasDatabaseName("ux_pipeline_templates_name_version")
            .IsUnique();

        // One draft per name at a time: a new version is made from the newest, and two drafts of
        // one name would leave nobody able to say which of them the next version is.
        builder.HasIndex(x => x.Name, "ux_pipeline_templates_one_draft")
            .HasDatabaseName("ux_pipeline_templates_one_draft")
            .HasFilter($"state = {(short)PipelineTemplateState.Draft}")
            .IsUnique();
    }
}

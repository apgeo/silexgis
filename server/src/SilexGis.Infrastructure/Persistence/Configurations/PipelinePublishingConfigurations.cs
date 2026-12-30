// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

// The tables of releases and publishing. Every one of them goes with its link: unlinking a
// repository removes its releases, publications, stages, slots and target bindings, and purging a
// cave removes its links. Where one of these tables names another and must not lose it silently,
// the key is NO ACTION rather than RESTRICT: PostgreSQL checks RESTRICT at once, in trigger order,
// so a stage still naming a release that the same cascading delete is removing would refuse the
// link's delete; NO ACTION is checked when the statement ends, after the cascades have run.

public sealed class PipelineReleaseConfiguration : IEntityTypeConfiguration<PipelineRelease>
{
    public const int TemplateLength = 100;

    public void Configure(EntityTypeBuilder<PipelineRelease> builder)
    {
        builder.ToTable("pipeline_releases");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.SourceRef).HasMaxLength(250);
        builder.Property(x => x.CommitSha).HasMaxLength(PipelineProjectConfiguration.CommitLength);
        builder.Property(x => x.DefinitionHash).HasMaxLength(PipelineStepRunConfiguration.HashLength);
        builder.Property(x => x.DefinitionSource).HasConversion<short>();
        builder.Property(x => x.Template).HasMaxLength(TemplateLength);
        builder.Property(x => x.Tools).HasColumnType("jsonb");
        builder.Property(x => x.Figures).HasColumnType("jsonb");
        builder.Property(x => x.Missing).HasColumnType("jsonb");
        builder.Property(x => x.Checks).HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
        builder.Property(x => x.Stages).HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
        builder.Property(x => x.Origin).HasConversion<short>();

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);

        // The build that recorded it may be removed by retention; the release stays as history.
        builder.HasOne<PipelineRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineProjectId, x.Number }, "ux_pipeline_releases_project_number")
            .HasDatabaseName("ux_pipeline_releases_project_number")
            .IsUnique();
        builder.HasIndex(x => new { x.PipelineProjectId, x.CreatedAt }, "ix_pipeline_releases_project_created")
            .HasDatabaseName("ix_pipeline_releases_project_created")
            .IsDescending(false, true);
        builder.HasIndex(x => x.RunId, "ix_pipeline_releases_run_id")
            .HasDatabaseName("ix_pipeline_releases_run_id");
    }
}

public sealed class PipelineReleaseOutputConfiguration : IEntityTypeConfiguration<PipelineReleaseOutput>
{
    public const int ExportLength = 40;
    public const int PathLength = 1024;

    public void Configure(EntityTypeBuilder<PipelineReleaseOutput> builder)
    {
        builder.ToTable("pipeline_release_outputs");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.OutputId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.Export).HasMaxLength(ExportLength);
        builder.Property(x => x.Path).HasMaxLength(PathLength);
        builder.Property(x => x.Sha256).HasMaxLength(PipelineStepRunConfiguration.HashLength);
        builder.Property(x => x.Publish).HasColumnType("jsonb");

        builder.HasOne<PipelineRelease>().WithMany().HasForeignKey(x => x.PipelineReleaseId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.PipelineReleaseId, x.TargetId, x.OutputId, x.Part }, "ux_pipeline_release_outputs_file")
            .HasDatabaseName("ux_pipeline_release_outputs_file")
            .IsUnique();

        // "Are this release's files still there" is asked by hash.
        builder.HasIndex(x => x.Sha256, "ix_pipeline_release_outputs_sha256")
            .HasDatabaseName("ix_pipeline_release_outputs_sha256");
    }
}

public sealed class PipelineStageConfiguration : IEntityTypeConfiguration<PipelineStage>
{
    public const int NameLength = 40;

    public void Configure(EntityTypeBuilder<PipelineStage> builder)
    {
        builder.ToTable("pipeline_stages");
        builder.HasKey(x => new { x.PipelineProjectId, x.Name });
        builder.Property(x => x.Name).HasMaxLength(NameLength);

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Cave>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineRelease>().WithMany().HasForeignKey(x => x.PipelineReleaseId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<PipelinePublication>().WithMany().HasForeignKey(x => x.PipelinePublicationId).OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(x => x.CaveFeatureId, "ix_pipeline_stages_cave_feature_id")
            .HasDatabaseName("ix_pipeline_stages_cave_feature_id");
        builder.HasIndex(x => x.PipelineReleaseId, "ix_pipeline_stages_release_id")
            .HasDatabaseName("ix_pipeline_stages_release_id");
        builder.HasIndex(x => x.PipelinePublicationId, "ix_pipeline_stages_publication_id")
            .HasDatabaseName("ix_pipeline_stages_publication_id");
    }
}

public sealed class PipelineStageMoveConfiguration : IEntityTypeConfiguration<PipelineStageMove>
{
    public void Configure(EntityTypeBuilder<PipelineStageMove> builder)
    {
        builder.ToTable("pipeline_stage_moves");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(PipelineStageConfiguration.NameLength);

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Cave>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineRelease>().WithMany().HasForeignKey(x => x.PipelineReleaseId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.MovedBy).OnDelete(DeleteBehavior.SetNull);

        // Where a stage points is its newest move; the ids are made in time order.
        builder.HasIndex(x => new { x.PipelineProjectId, x.Name, x.Id }, "ix_pipeline_stage_moves_project_name")
            .HasDatabaseName("ix_pipeline_stage_moves_project_name");
        builder.HasIndex(x => x.PipelineReleaseId, "ix_pipeline_stage_moves_release_id")
            .HasDatabaseName("ix_pipeline_stage_moves_release_id");
        builder.HasIndex(x => x.CaveFeatureId, "ix_pipeline_stage_moves_cave_feature_id")
            .HasDatabaseName("ix_pipeline_stage_moves_cave_feature_id");
        builder.HasIndex(x => x.MovedBy, "ix_pipeline_stage_moves_moved_by")
            .HasDatabaseName("ix_pipeline_stage_moves_moved_by");
    }
}

public sealed class PipelinePublicationConfiguration : IEntityTypeConfiguration<PipelinePublication>
{
    public const int CodeLength = 80;

    public const int TagNameLength = 100;

    public void Configure(EntityTypeBuilder<PipelinePublication> builder)
    {
        builder.Property(x => x.TagName).HasMaxLength(TagNameLength);
        builder.Property(x => x.TagErrorCode).HasMaxLength(CodeLength);
        builder.ToTable("pipeline_publications");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Stage).HasMaxLength(PipelineStageConfiguration.NameLength);
        builder.Property(x => x.Targets).HasColumnType("character varying(40)[]");
        builder.Property(x => x.Kind).HasConversion<short>();
        builder.Property(x => x.Mode).HasConversion<short>();
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.ErrorCode).HasMaxLength(CodeLength);
        builder.Property(x => x.Staged).HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
        builder.Property(x => x.Result).HasColumnType("jsonb");

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineRelease>().WithMany().HasForeignKey(x => x.PipelineReleaseId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<PipelineRelease>().WithMany().HasForeignKey(x => x.PreviousReleaseId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.PublishedBy).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineProjectId, x.Stage, x.Number }, "ux_pipeline_publications_project_stage_number")
            .HasDatabaseName("ux_pipeline_publications_project_stage_number")
            .IsUnique();

        // One publication of a link at a time, held by the database: two requests that both found
        // the link idle cannot both start one (applying = 0).
        builder.HasIndex(x => x.PipelineProjectId, "ux_pipeline_publications_one_applying")
            .HasDatabaseName("ux_pipeline_publications_one_applying")
            .HasFilter("status = 0")
            .IsUnique();

        // Live for a target is the newest applied publication whose targets hold it.
        builder.HasIndex(x => x.Targets, "ix_pipeline_publications_targets")
            .HasDatabaseName("ix_pipeline_publications_targets")
            .HasMethod("gin");
        builder.HasIndex(x => x.PipelineReleaseId, "ix_pipeline_publications_release_id")
            .HasDatabaseName("ix_pipeline_publications_release_id");
        builder.HasIndex(x => x.PreviousReleaseId, "ix_pipeline_publications_previous_release_id")
            .HasDatabaseName("ix_pipeline_publications_previous_release_id");
        builder.HasIndex(x => x.PublishedBy, "ix_pipeline_publications_published_by")
            .HasDatabaseName("ix_pipeline_publications_published_by");
    }
}

public sealed class PipelinePublicationOutputConfiguration : IEntityTypeConfiguration<PipelinePublicationOutput>
{
    public void Configure(EntityTypeBuilder<PipelinePublicationOutput> builder)
    {
        builder.ToTable("pipeline_publication_outputs");
        builder.HasKey(x => new { x.PipelinePublicationId, x.TargetId, x.OutputId, x.Role });
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.OutputId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.Role).HasConversion<short>();
        builder.Property(x => x.Outcome).HasConversion<short>();
        builder.Property(x => x.Code).HasMaxLength(PipelinePublicationConfiguration.CodeLength);
        builder.Property(x => x.Sha256).HasMaxLength(PipelineStepRunConfiguration.HashLength);

        builder.HasOne<PipelinePublication>().WithMany().HasForeignKey(x => x.PipelinePublicationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineSlot>().WithMany().HasForeignKey(x => x.PipelineSlotId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.PipelineSlotId, "ix_pipeline_publication_outputs_slot_id")
            .HasDatabaseName("ix_pipeline_publication_outputs_slot_id");
    }
}

public sealed class PipelineSlotConfiguration : IEntityTypeConfiguration<PipelineSlot>
{
    public void Configure(EntityTypeBuilder<PipelineSlot> builder)
    {
        // A slot names at most one thing, of the kind its role says; and a slot is never a download.
        builder.ToTable("pipeline_slots", t => t.HasCheckConstraint(
            "ck_pipeline_slots_entity_matches_role",
            "role IN (0, 1, 2, 3) "
            + "AND num_nonnulls(survey_model_id, document_id, georeferenced_map_id, geofile_id) <= 1 "
            + "AND (survey_model_id IS NULL OR role = 0) AND (document_id IS NULL OR role = 1) "
            + "AND (georeferenced_map_id IS NULL OR role = 2) AND (geofile_id IS NULL OR role = 3)"));
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.OutputId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.Role).HasConversion<short>();
        builder.Property(x => x.LastSha256).HasMaxLength(PipelineStepRunConfiguration.HashLength);

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Cave>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.Cascade);

        // A thing somebody deleted is made again by the next publication; until then the slot
        // names nothing.
        builder.HasOne<SurveyModel>().WithMany().HasForeignKey(x => x.SurveyModelId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<GeoreferencedMap>().WithMany().HasForeignKey(x => x.GeoreferencedMapId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Geofile>().WithMany().HasForeignKey(x => x.GeofileId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<PipelineRelease>().WithMany().HasForeignKey(x => x.LastReleaseId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<PipelinePublication>().WithMany().HasForeignKey(x => x.LastPublicationId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineProjectId, x.TargetId, x.OutputId, x.Role }, "ux_pipeline_slots_live_key")
            .HasDatabaseName("ux_pipeline_slots_live_key")
            .HasFilter("retired_at IS NULL")
            .IsUnique();
        builder.HasIndex(x => x.PipelineProjectId, "ix_pipeline_slots_project_id")
            .HasDatabaseName("ix_pipeline_slots_project_id");
        builder.HasIndex(x => x.CaveFeatureId, "ix_pipeline_slots_cave_feature_id")
            .HasDatabaseName("ix_pipeline_slots_cave_feature_id");
        builder.HasIndex(x => x.SurveyModelId, "ix_pipeline_slots_survey_model_id")
            .HasDatabaseName("ix_pipeline_slots_survey_model_id");
        builder.HasIndex(x => x.DocumentId, "ix_pipeline_slots_document_id")
            .HasDatabaseName("ix_pipeline_slots_document_id");
        builder.HasIndex(x => x.GeoreferencedMapId, "ix_pipeline_slots_georeferenced_map_id")
            .HasDatabaseName("ix_pipeline_slots_georeferenced_map_id");
        builder.HasIndex(x => x.GeofileId, "ix_pipeline_slots_geofile_id")
            .HasDatabaseName("ix_pipeline_slots_geofile_id");
        builder.HasIndex(x => x.LastReleaseId, "ix_pipeline_slots_last_release_id")
            .HasDatabaseName("ix_pipeline_slots_last_release_id");
        builder.HasIndex(x => x.LastPublicationId, "ix_pipeline_slots_last_publication_id")
            .HasDatabaseName("ix_pipeline_slots_last_publication_id");
    }
}

public sealed class PipelineSavedDocumentConfiguration : IEntityTypeConfiguration<PipelineSavedDocument>
{
    public void Configure(EntityTypeBuilder<PipelineSavedDocument> builder)
    {
        builder.ToTable("pipeline_saved_documents");

        // One document an output is saved to at a time: the one the next saving offers.
        builder.HasKey(x => new { x.PipelineProjectId, x.TargetId, x.OutputId });
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.OutputId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.LastSha256).HasMaxLength(PipelineStepRunConfiguration.HashLength);

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Cave>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.SavedBy).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.CaveFeatureId, "ix_pipeline_saved_documents_cave_feature_id")
            .HasDatabaseName("ix_pipeline_saved_documents_cave_feature_id");
        builder.HasIndex(x => x.DocumentId, "ix_pipeline_saved_documents_document_id")
            .HasDatabaseName("ix_pipeline_saved_documents_document_id");
        builder.HasIndex(x => x.SavedBy, "ix_pipeline_saved_documents_saved_by")
            .HasDatabaseName("ix_pipeline_saved_documents_saved_by");
    }
}

public sealed class PipelineProjectScanConfiguration : IEntityTypeConfiguration<PipelineProjectScan>
{
    public void Configure(EntityTypeBuilder<PipelineProjectScan> builder)
    {
        builder.ToTable("pipeline_project_scans");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(PipelineNames.MaxLength);
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);

        // The scan itself is no foreign key: whoever may push writes the id, and it may be of nothing.
        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.LinkedBy).OnDelete(DeleteBehavior.SetNull);

        // A name is one of the definition's or one of the people's; the two are written apart.
        builder.HasIndex(x => new { x.PipelineProjectId, x.FromFile, x.Name }, "ux_pipeline_project_scans_name")
            .HasDatabaseName("ux_pipeline_project_scans_name")
            .IsUnique();
        builder.HasIndex(x => x.LinkedBy, "ix_pipeline_project_scans_linked_by")
            .HasDatabaseName("ix_pipeline_project_scans_linked_by");
    }
}

public sealed class PipelineProjectTargetConfiguration : IEntityTypeConfiguration<PipelineProjectTarget>
{
    public void Configure(EntityTypeBuilder<PipelineProjectTarget> builder)
    {
        builder.ToTable("pipeline_project_targets");
        builder.HasKey(x => new { x.PipelineProjectId, x.TargetId });
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);

        // The key fires only on a purge: a cave in the bin keeps its row, and restoring it brings
        // the binding back as it was.
        builder.HasOne<Cave>().WithMany().HasForeignKey(x => x.CaveFeatureId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<CaveSurvey>().WithMany().HasForeignKey(x => x.CaveSurveyId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.BoundBy).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.CaveFeatureId, "ix_pipeline_project_targets_cave_feature_id")
            .HasDatabaseName("ix_pipeline_project_targets_cave_feature_id");
        builder.HasIndex(x => x.CaveSurveyId, "ix_pipeline_project_targets_cave_survey_id")
            .HasDatabaseName("ix_pipeline_project_targets_cave_survey_id");
        builder.HasIndex(x => x.BoundBy, "ix_pipeline_project_targets_bound_by")
            .HasDatabaseName("ix_pipeline_project_targets_bound_by");
    }
}

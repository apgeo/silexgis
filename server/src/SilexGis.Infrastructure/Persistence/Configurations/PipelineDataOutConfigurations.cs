// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence.Configurations;

// The tables of what leaves a linked repository: its events and their deliveries to outside
// addresses, the addresses themselves, its public shares, and the evidence of its survey data with
// what people bound it to. Everything of a link goes with the link. Where one of these tables names
// another the key cascades or sets null, never RESTRICT: PostgreSQL checks RESTRICT at once, in
// trigger order, so a row still naming one that the same cascading delete is removing would refuse
// the link's delete. A key to an account sets null: none of these rows holds an account.

public sealed class PipelineEventConfiguration : IEntityTypeConfiguration<PipelineEvent>
{
    public const int TypeLength = 40;

    public void Configure(EntityTypeBuilder<PipelineEvent> builder)
    {
        // A check names one address and no link; every other event a link and no address.
        builder.ToTable("pipeline_events", t => t.HasCheckConstraint(
            "ck_pipeline_events_ping",
            "(type = 'ping') = (pipeline_project_id IS NULL) AND (type = 'ping') = (endpoint_id IS NOT NULL)"));
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Type).HasMaxLength(TypeLength);
        builder.Property(x => x.Facts).HasColumnType("jsonb");

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineWebhookEndpoint>().WithMany().HasForeignKey(x => x.EndpointId).OnDelete(DeleteBehavior.Cascade);

        // The router claims what has not been routed yet, oldest id first; the link's own list
        // reads newest first; the prune reads by age. The unrouted index is keyed by the id the
        // router orders by, not by the column its filter already says is empty.
        builder.HasIndex(x => x.Id, "ix_pipeline_events_unrouted")
            .HasDatabaseName("ix_pipeline_events_unrouted")
            .HasFilter("routed_at IS NULL");
        builder.HasIndex(x => new { x.PipelineProjectId, x.CreatedAt }, "ix_pipeline_events_project_created")
            .HasDatabaseName("ix_pipeline_events_project_created")
            .IsDescending(false, true);
        builder.HasIndex(x => x.CreatedAt, "ix_pipeline_events_created_at")
            .HasDatabaseName("ix_pipeline_events_created_at");
        builder.HasIndex(x => x.EndpointId, "ix_pipeline_events_endpoint_id")
            .HasDatabaseName("ix_pipeline_events_endpoint_id");
    }
}

public sealed class PipelineWebhookEndpointConfiguration : IEntityTypeConfiguration<PipelineWebhookEndpoint>
{
    public const int KeyLength = 40;
    public const int NameLength = 200;
    public const int UrlLength = 2000;
    public const int CodeLength = 80;

    public void Configure(EntityTypeBuilder<PipelineWebhookEndpoint> builder)
    {
        builder.ToTable("pipeline_webhook_endpoints", t =>
        {
            // The secret before a change signs only for a time, so the two are set together.
            t.HasCheckConstraint(
                "ck_pipeline_webhook_endpoints_previous_secret",
                "(protected_previous_secret IS NULL) = (previous_secret_until IS NULL)");

            // A club's address names its club; the installation's names none.
            t.HasCheckConstraint(
                "ck_pipeline_webhook_endpoints_scope",
                $"scope IN ({(short)PipelineWebhookScope.Club}, {(short)PipelineWebhookScope.Installation}) "
                + $"AND (scope = {(short)PipelineWebhookScope.Club}) = (caving_group_id IS NOT NULL)");
        });
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Key).HasMaxLength(KeyLength);
        builder.Property(x => x.Name).HasMaxLength(NameLength);
        builder.Property(x => x.Url).HasMaxLength(UrlLength);
        builder.Property(x => x.Events)
            .HasColumnType("character varying(40)[]")
            .HasDefaultValueSql("'{release.published}'::character varying(40)[]");
        builder.Property(x => x.Scope).HasConversion<short>();
        builder.Property(x => x.ProtectedCaves).HasDefaultValue(false);

        // Always written by the application, which defaults it on; the database's default is for a
        // row written by hand.
        builder.Property(x => x.Active).HasDefaultValue(true).ValueGeneratedNever();
        builder.Property(x => x.PausedCode).HasMaxLength(CodeLength);
        builder.Property(x => x.ConsecutiveFailures).HasDefaultValue(0);

        // A club that dissolves takes its addresses with it: they were defined for its repositories.
        builder.HasOne<CavingGroup>().WithMany().HasForeignKey(x => x.CavingGroupId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.Key, "ux_pipeline_webhook_endpoints_key")
            .HasDatabaseName("ux_pipeline_webhook_endpoints_key")
            .IsUnique();
        builder.HasIndex(x => x.CavingGroupId, "ix_pipeline_webhook_endpoints_caving_group_id")
            .HasDatabaseName("ix_pipeline_webhook_endpoints_caving_group_id");
        builder.HasIndex(x => x.CreatedBy, "ix_pipeline_webhook_endpoints_created_by")
            .HasDatabaseName("ix_pipeline_webhook_endpoints_created_by");
        builder.HasIndex(x => x.UpdatedBy, "ix_pipeline_webhook_endpoints_updated_by")
            .HasDatabaseName("ix_pipeline_webhook_endpoints_updated_by");
    }
}

public sealed class PipelineWebhookDeliveryConfiguration : IEntityTypeConfiguration<PipelineWebhookDelivery>
{
    public void Configure(EntityTypeBuilder<PipelineWebhookDelivery> builder)
    {
        builder.ToTable("pipeline_webhook_deliveries");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.Attempts).HasDefaultValue(0);
        builder.Property(x => x.ErrorCode).HasMaxLength(PipelineWebhookEndpointConfiguration.CodeLength);

        builder.HasOne<PipelineEvent>().WithMany().HasForeignKey(x => x.PipelineEventId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineWebhookEndpoint>().WithMany().HasForeignKey(x => x.PipelineWebhookEndpointId).OnDelete(DeleteBehavior.Cascade);

        // One delivery of an event to an address, however often it is routed.
        builder.HasIndex(x => new { x.PipelineEventId, x.PipelineWebhookEndpointId }, "ux_pipeline_webhook_deliveries_event_endpoint")
            .HasDatabaseName("ux_pipeline_webhook_deliveries_event_endpoint")
            .IsUnique();

        // The worker claims the oldest due delivery; an address's page lists its own, newest first.
        builder.HasIndex(x => new { x.Status, x.NotBefore, x.Id }, "ix_pipeline_webhook_deliveries_due")
            .HasDatabaseName("ix_pipeline_webhook_deliveries_due");
        builder.HasIndex(x => new { x.PipelineWebhookEndpointId, x.CreatedAt }, "ix_pipeline_webhook_deliveries_endpoint_created")
            .HasDatabaseName("ix_pipeline_webhook_deliveries_endpoint_created")
            .IsDescending(false, true);
    }
}

public sealed class PipelineShareConfiguration : IEntityTypeConfiguration<PipelineShare>
{
    public const int TitleLength = 200;
    public const int TextLength = 2000;
    public const int TokenProtectedLength = 1000;

    public void Configure(EntityTypeBuilder<PipelineShare> builder)
    {
        builder.ToTable("pipeline_shares", t =>
        {
            t.HasCheckConstraint("ck_pipeline_shares_audience", $"audience = {(short)PipelineShareAudience.Public}");

            // Who acknowledged is never without when. The other way round is allowed: the account
            // may be deleted afterwards, and the record of the moment stays.
            t.HasCheckConstraint(
                "ck_pipeline_shares_acknowledged",
                "protected_acknowledged_by IS NULL OR protected_acknowledged_at IS NOT NULL");
        });
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.TokenHash).HasMaxLength(PipelineStepRunConfiguration.HashLength);
        builder.Property(x => x.TokenProtected).HasMaxLength(TokenProtectedLength);
        builder.Property(x => x.Title).HasMaxLength(TitleLength);
        builder.Property(x => x.Text).HasMaxLength(TextLength);
        builder.Property(x => x.Audience).HasConversion<short>().HasDefaultValue(PipelineShareAudience.Public);
        builder.Property(x => x.ProtectedCaves).HasColumnType("uuid[]").HasDefaultValueSql("'{}'::uuid[]");
        builder.Property(x => x.HeldCaves).HasColumnType("uuid[]").HasDefaultValueSql("'{}'::uuid[]");

        // A person changing the share and an administrator opening it may each have read it before the
        // other wrote: without this the second save would open to the public files the administrator
        // never saw. With it the second is told that the share changed.
        builder.Property(x => x.UpdatedAt).IsConcurrencyToken();

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.OpenedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.RevokedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.ProtectedAcknowledgedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.TokenHash, "ux_pipeline_shares_token_hash")
            .HasDatabaseName("ux_pipeline_shares_token_hash")
            .IsUnique();

        // A plain index rather than one over live shares only: the link's delete looks its shares
        // up by this key, withdrawn ones included.
        builder.HasIndex(x => x.PipelineProjectId, "ix_pipeline_shares_project_id")
            .HasDatabaseName("ix_pipeline_shares_project_id");
        builder.HasIndex(x => x.OpenedBy, "ix_pipeline_shares_opened_by")
            .HasDatabaseName("ix_pipeline_shares_opened_by");
        builder.HasIndex(x => x.RevokedBy, "ix_pipeline_shares_revoked_by")
            .HasDatabaseName("ix_pipeline_shares_revoked_by");
        builder.HasIndex(x => x.ProtectedAcknowledgedBy, "ix_pipeline_shares_protected_acknowledged_by")
            .HasDatabaseName("ix_pipeline_shares_protected_acknowledged_by");
        builder.HasIndex(x => x.CreatedBy, "ix_pipeline_shares_created_by")
            .HasDatabaseName("ix_pipeline_shares_created_by");
    }
}

public sealed class PipelineShareItemConfiguration : IEntityTypeConfiguration<PipelineShareItem>
{
    public const int SlugLength = 40;
    public const int LabelLength = 200;

    public void Configure(EntityTypeBuilder<PipelineShareItem> builder)
    {
        builder.ToTable("pipeline_share_items");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Slug).HasMaxLength(SlugLength);
        builder.Property(x => x.Label).HasMaxLength(LabelLength);
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.OutputId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.OpenedSha256).HasMaxLength(PipelineStepRunConfiguration.HashLength);

        builder.HasOne<PipelineShare>().WithMany().HasForeignKey(x => x.PipelineShareId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelinePublication>().WithMany().HasForeignKey(x => x.PipelinePublicationId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.PipelineShareId, x.Slug }, "ux_pipeline_share_items_share_slug")
            .HasDatabaseName("ux_pipeline_share_items_share_slug")
            .IsUnique();
        builder.HasIndex(x => x.PipelinePublicationId, "ix_pipeline_share_items_publication_id")
            .HasDatabaseName("ix_pipeline_share_items_publication_id");
    }
}

public sealed class PipelineDataStateConfiguration : IEntityTypeConfiguration<PipelineDataState>
{
    public const int CodeLength = 80;

    public void Configure(EntityTypeBuilder<PipelineDataState> builder)
    {
        builder.ToTable("pipeline_data_states");
        builder.HasKey(x => new { x.PipelineProjectId, x.TargetId });
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.Status).HasConversion<short>();
        builder.Property(x => x.ErrorCode).HasMaxLength(CodeLength);
        builder.Property(x => x.Sha256).HasMaxLength(PipelineStepRunConfiguration.HashLength).IsFixedLength();
        builder.Property(x => x.Counts).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
        builder.Property(x => x.DrawnSha256).HasMaxLength(PipelineStepRunConfiguration.HashLength).IsFixedLength();
        builder.Property(x => x.DrawnError).HasMaxLength(CodeLength);

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.AllowedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<PipelinePublication>().WithMany().HasForeignKey(x => x.PipelinePublicationId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SurveyModel>().WithMany().HasForeignKey(x => x.FilterModelId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SurveyModel>().WithMany().HasForeignKey(x => x.StationsModelId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SurveyModel>().WithMany().HasForeignKey(x => x.DrawnModelId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.AllowedBy, "ix_pipeline_data_states_allowed_by")
            .HasDatabaseName("ix_pipeline_data_states_allowed_by");
        builder.HasIndex(x => x.PipelinePublicationId, "ix_pipeline_data_states_publication_id")
            .HasDatabaseName("ix_pipeline_data_states_publication_id");
        builder.HasIndex(x => x.FilterModelId, "ix_pipeline_data_states_filter_model_id")
            .HasDatabaseName("ix_pipeline_data_states_filter_model_id");
        builder.HasIndex(x => x.StationsModelId, "ix_pipeline_data_states_stations_model_id")
            .HasDatabaseName("ix_pipeline_data_states_stations_model_id");
        builder.HasIndex(x => x.DrawnModelId, "ix_pipeline_data_states_drawn_model_id")
            .HasDatabaseName("ix_pipeline_data_states_drawn_model_id");
    }
}

public sealed class PipelineSurveyPersonConfiguration : IEntityTypeConfiguration<PipelineSurveyPerson>
{
    public const int NameLength = 200;

    public void Configure(EntityTypeBuilder<PipelineSurveyPerson> builder)
    {
        builder.ToTable("pipeline_survey_people");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.NameKey).HasMaxLength(NameLength);
        builder.Property(x => x.Given).HasMaxLength(NameLength);
        builder.Property(x => x.Surname).HasMaxLength(NameLength);
        builder.Property(x => x.Match).HasConversion<short>();
        builder.Property(x => x.MatchRung).HasConversion<short?>();
        builder.Property(x => x.State).HasConversion<short>();

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);

        // A roster person deleted or merged away leaves the survey's name standing, unbound.
        builder.HasOne<Caver>().WithMany().HasForeignKey(x => x.CaverId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Caver>().WithMany().HasForeignKey(x => x.ProposedCaverId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.DecidedBy).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineProjectId, x.NameKey }, "ux_pipeline_survey_people_project_name")
            .HasDatabaseName("ux_pipeline_survey_people_project_name")
            .IsUnique();
        builder.HasIndex(x => x.CaverId, "ix_pipeline_survey_people_caver_id")
            .HasDatabaseName("ix_pipeline_survey_people_caver_id");
        builder.HasIndex(x => x.ProposedCaverId, "ix_pipeline_survey_people_proposed_caver_id")
            .HasDatabaseName("ix_pipeline_survey_people_proposed_caver_id");
        builder.HasIndex(x => x.DecidedBy, "ix_pipeline_survey_people_decided_by")
            .HasDatabaseName("ix_pipeline_survey_people_decided_by");
    }
}

public sealed class PipelineSurveySessionConfiguration : IEntityTypeConfiguration<PipelineSurveySession>
{
    public const int KeyLength = 500;
    public const int SurveyLength = 400;

    public void Configure(EntityTypeBuilder<PipelineSurveySession> builder)
    {
        builder.ToTable("pipeline_survey_sessions");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.SessionKey).HasMaxLength(KeyLength);
        builder.Property(x => x.SurveyFullName).HasMaxLength(SurveyLength);
        builder.Property(x => x.SurveyTitle).HasMaxLength(SurveyLength);
        builder.Property(x => x.Title).HasMaxLength(SurveyLength);
        builder.Property(x => x.LengthM).HasPrecision(12, 2);
        builder.Property(x => x.SurfaceLengthM).HasPrecision(12, 2);
        builder.Property(x => x.DuplicateLengthM).HasPrecision(12, 2);
        builder.Property(x => x.State).HasConversion<short>();

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<TripLog>().WithMany().HasForeignKey(x => x.TripLogId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.DecidedBy).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.PipelineProjectId, x.TargetId, x.SessionKey }, "ux_pipeline_survey_sessions_key")
            .HasDatabaseName("ux_pipeline_survey_sessions_key")
            .IsUnique();
        builder.HasIndex(x => new { x.PipelineProjectId, x.TargetId, x.TopoDate }, "ix_pipeline_survey_sessions_date")
            .HasDatabaseName("ix_pipeline_survey_sessions_date");
        builder.HasIndex(x => x.TripLogId, "ix_pipeline_survey_sessions_trip_log_id")
            .HasDatabaseName("ix_pipeline_survey_sessions_trip_log_id");
        builder.HasIndex(x => x.DecidedBy, "ix_pipeline_survey_sessions_decided_by")
            .HasDatabaseName("ix_pipeline_survey_sessions_decided_by");
    }
}

public sealed class PipelineSurveySessionPersonConfiguration : IEntityTypeConfiguration<PipelineSurveySessionPerson>
{
    public void Configure(EntityTypeBuilder<PipelineSurveySessionPerson> builder)
    {
        builder.ToTable("pipeline_survey_session_people");
        builder.HasKey(x => new { x.PipelineSurveySessionId, x.PipelineSurveyPersonId, x.Role });
        builder.Property(x => x.Role).HasConversion<short>();

        builder.HasOne<PipelineSurveySession>().WithMany().HasForeignKey(x => x.PipelineSurveySessionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<PipelineSurveyPerson>().WithMany().HasForeignKey(x => x.PipelineSurveyPersonId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.PipelineSurveyPersonId, "ix_pipeline_survey_session_people_person_id")
            .HasDatabaseName("ix_pipeline_survey_session_people_person_id");
    }
}

public sealed class PipelineStationBindingConfiguration : IEntityTypeConfiguration<PipelineStationBinding>
{
    /// <summary>The longest text kept of what a surveyor wrote; the reader of the list cuts at it.</summary>
    public const int LeadTextLength = 500;

    public void Configure(EntityTypeBuilder<PipelineStationBinding> builder)
    {
        builder.ToTable("pipeline_station_bindings");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.TargetId).HasMaxLength(PipelineStepRunConfiguration.TargetLength);
        builder.Property(x => x.Kind).HasConversion<short>();
        builder.Property(x => x.Source).HasConversion<short>().HasDefaultValue(PipelineStationSource.Station);
        builder.Property(x => x.StationName).HasMaxLength(PipelineSurveySessionConfiguration.SurveyLength);
        builder.Property(x => x.LeadText).HasMaxLength(LeadTextLength);
        builder.Property(x => x.ExploredM).HasPrecision(12, 2);
        builder.Property(x => x.SurveyLabel).HasMaxLength(PipelineSurveySessionConfiguration.SurveyLength);
        builder.Property(x => x.State).HasConversion<short>();

        builder.HasOne<PipelineProject>().WithMany().HasForeignKey(x => x.PipelineProjectId).OnDelete(DeleteBehavior.Cascade);

        // A deleted entrance or point leaves the binding standing, bound to nothing, for a person to reopen.
        builder.HasOne<Feature>().WithMany().HasForeignKey(x => x.FeatureId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<SilexGisUser>().WithMany().HasForeignKey(x => x.DecidedBy).OnDelete(DeleteBehavior.SetNull);

        // A flagged station is one row by its name. Drawn continuations are not: several stand at one
        // station, and what tells two of them apart is decided when their list is read. That index then
        // no longer answers for a whole link's rows, so a plain one does.
        builder.HasIndex(x => new { x.PipelineProjectId, x.TargetId, x.Kind, x.StationName }, "ux_pipeline_station_bindings_station")
            .HasDatabaseName("ux_pipeline_station_bindings_station")
            .HasFilter("source = 0")
            .IsUnique();
        builder.HasIndex(x => new { x.PipelineProjectId, x.TargetId }, "ix_pipeline_station_bindings_target")
            .HasDatabaseName("ix_pipeline_station_bindings_target");
        builder.HasIndex(x => x.FeatureId, "ix_pipeline_station_bindings_feature_id")
            .HasDatabaseName("ix_pipeline_station_bindings_feature_id");
        builder.HasIndex(x => x.DecidedBy, "ix_pipeline_station_bindings_decided_by")
            .HasDatabaseName("ix_pipeline_station_bindings_decided_by");
    }
}

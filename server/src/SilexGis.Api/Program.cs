// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;
using SilexGis.Api.Auth;
using SilexGis.Api.Common;
using SilexGis.Api.Common.Graph;
using SilexGis.Api.Common.Targets;
using SilexGis.Api.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using SilexGis.Api.Features.About;
using SilexGis.Api.Features.Admin;
using SilexGis.Api.Features.Attachments;
using SilexGis.Api.Features.AccessHistory;
using SilexGis.Api.Features.ActivityLog;
using SilexGis.Api.Features.Audit;
using SilexGis.Api.Features.Review;
using SilexGis.Api.Features.Diagnostics;
using SilexGis.Api.Features.Cabinets;
using SilexGis.Api.Features.Checklists;
using SilexGis.Api.Features.Crs;
using SilexGis.Api.Features.Calendar;
using SilexGis.Api.Features.Catalogue;
using SilexGis.Api.Features.CavePotential;
using SilexGis.Api.Features.Caves;
using SilexGis.Api.Features.Dashboard;
using SilexGis.Api.Features.AnnotatedTexts;
using SilexGis.Api.Features.Documents;
using SilexGis.Api.Features.Events;
using SilexGis.Api.Features.Expeditions;
using SilexGis.Api.Features.WorkAreas;
using SilexGis.Api.Features.Export;
using SilexGis.Api.Features.Files;
using SilexGis.Api.Features.Geofiles;
using SilexGis.Api.Features.GeoreferencedMaps;
using SilexGis.Api.Features.Graph;
using SilexGis.Api.Features.History;
using SilexGis.Api.Features.Import;
using SilexGis.Api.Features.Jobs;
using SilexGis.Api.Features.Karstnet;
using SilexGis.Api.Features.Map;
using SilexGis.Api.Features.MapViews;
using SilexGis.Api.Features.SavedFilters;
using SilexGis.Api.Features.FeatureSets;
using SilexGis.Api.Features.Permissions;
using SilexGis.Api.Features.Photos;
using SilexGis.Api.Features.PhotoLibraries;
using SilexGis.Api.Features.MapLayers;
using SilexGis.Api.Features.Basemap;
using SilexGis.Api.Features.GitAccess;
using SilexGis.Api.Features.Me;
using SilexGis.Api.Features.Notifications;
using SilexGis.Api.Features.Features;
using SilexGis.Api.Features.Filters;
using SilexGis.Api.Features.Flybys;
using SilexGis.Api.Features.RenderNodes;
using SilexGis.Api.Features.ResLinks;
using SilexGis.Api.Features.FeatureShares;
using SilexGis.Api.Features.QrLanding;
using SilexGis.Api.Features.ScanProfiles;
using SilexGis.Api.Features.Search;
using SilexGis.Api.Features.Statistics;
using SilexGis.Api.Features.Sync;
using SilexGis.Api.Features.Storage;
using SilexGis.Api.Features.TestData;
using SilexGis.Api.Features.PipelineWorkers;
using SilexGis.Api.Features.PipelineJoins;
using SilexGis.Api.Features.Pipelines;
using SilexGis.Api.Features.SurveyUploads;
using SilexGis.Api.Features.Tags;
using SilexGis.Api.Features.Taxonomies;
using SilexGis.Api.Features.Terrain;
using SilexGis.Api.Features.TerrainFlow;
using SilexGis.Api.Features.TerrainSearches;
using SilexGis.Api.Features.Cavers;
using SilexGis.Api.Features.CavingGroups;
using SilexGis.Api.Features.TripLogs;
using SilexGis.Api.Features.TripTracking;
using SilexGis.Api.Features.Uploads;
using SilexGis.Api.Features.Users;
using SilexGis.Api.Features.Watches;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Calendar;
using SilexGis.Domain.Notifications;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.RasterMaps;

Log.Logger = new LoggerConfiguration()
    // On the bootstrap logger as well as on the configured one, and that is not belt and braces:
    // `preserveStaticLogger` below leaves this logger in place as `Log.Logger`, and the request
    // log is written through it — so an enricher added only to the configured logger never sees
    // the one event that carries a live credential by design.
    .Enrich.With(new CredentialScrubbingEnricher())
    // The trace id ends each line, as in the configured logger's template: it is the reference an
    // error answer carries, so a line in the console can be found from what a person reports.
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj} {TraceId}{NewLine}{Exception}")
    .CreateBootstrapLogger();

try
{
    // Run by the Windows service manager, the process starts in the system directory, so the
    // application's own files (settings, the map-layer catalogue) are found by its own location
    // instead; everywhere else the content root is the ordinary one.
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
    });

    // Tells the Windows service manager when the application has started and lets it stop it
    // cleanly. It does nothing anywhere else — not on Linux, not in a console, not under IIS.
    builder.Services.AddWindowsService();

    // SILEXGIS__{Section}__{Key} environment variables override appsettings.
    builder.Configuration.AddEnvironmentVariables("SILEXGIS__");

    // preserveStaticLogger keeps the bootstrap logger above in place rather than freezing it into
    // the configured one. Without it, a process that builds more than one host — which is every
    // parallel test run — fails the second build with "the logger is already frozen", surfacing as
    // a nondeterministic test failure with nothing to connect it to logging. The cost is that the
    // seeder warnings and the fatal below keep writing through the bootstrap console sink, so those
    // specific lines do not honour Serilog:MinimumLevel or any non-console sink configured later.
    // Read once, here, because the log pipeline below and the tracing and metrics further down
    // both depend on it. Null — nothing registered, nothing exported — unless a collector is named.
    var telemetry = Telemetry.Read(builder.Configuration);
    builder.Services.AddSilexGisTelemetry(telemetry);

    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .WriteToTelemetry(telemetry)
        // Some of this application's addresses are the whole of a caller's claim — a follow link
        // for a published trip, a share token, a signed delivery URL — so an unscrubbed request
        // log is a list of live credentials. Applied as an enricher rather than by wording the
        // request-logging template around the path, because the path is attached to the event as a
        // property whether or not a template renders it: a text sink would look clean while a JSON
        // sink went on writing the token. Added after the configured enrichers so it is the last
        // word on the property, whatever an installation's own configuration put there.
        .Enrich.With(new CredentialScrubbingEnricher()), preserveStaticLogger: true);

    // Contract hygiene: enums as strings; strict numbers — the web
    // default (AllowReadingFromString) would advertise every numeric as "number | string"
    // in the OpenAPI document and poison the generated TS client.
    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.Converters.Add(
            new System.Text.Json.Serialization.JsonStringEnumConverter(SilexGis.Api.Common.RouteEnums.WireNaming));
        options.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict;

        // A filter read from a body is held to the rules a link and a stored row are: a member the
        // shape has no default for must be present (a left-out operator or number is not quietly
        // read as "equals" or 0), and a discriminator is found wherever it sits among an object's
        // members, as it must be for a document that went through a jsonb column. A polymorphic
        // object that names no shape at all is a malformed body rather than a server fault.
        options.SerializerOptions.AllowOutOfOrderMetadataProperties = true;
        // A record saved whole (a settings section) is held to every yes/no and number being
        // sent, so a member left out is refused rather than saved as false or 0.
        options.SerializerOptions.TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.WithAddedModifier(
            System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.WithAddedModifier(
                System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.WithAddedModifier(
                    options.SerializerOptions.TypeInfoResolver ?? new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
                    SilexGis.Domain.Filters.FilterDocument.RequireAuthoredMembers),
                SilexGis.Api.Common.PolymorphicBodies.RefuseShapelessObjects),
            SilexGis.Api.Common.CompleteBodies.RequireValueMembers);
    });

    // A request the framework cannot bind — a body naming a word an enum does not have, a null
    // where the shape has no room for one, a query value that is not what the handler declares —
    // fails before any filter or validator runs. The framework's default is to throw on that in
    // development and to answer an empty 400 in production; it is made to throw everywhere, so
    // that one handler turns every such failure into the 400 Problem Details with a stable code
    // that the rest of the contract promises. Without the handler the throw would be a bare 500.
    builder.Services.PostConfigure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(
        options => options.ThrowOnBadRequest = true);
    builder.Services.AddExceptionHandler<SilexGis.Api.Common.BindingProblemHandler>();
    // A deadlock the database broke up, or a serialization failure, is a collision with another
    // request rather than a fault: answered as a conflict the client may send again.
    builder.Services.AddExceptionHandler<SilexGis.Api.Common.TransientDatabaseConflictHandler>();

    // A large upload passes three independent ceilings before a handler sees it: the request
    // body limit, the multipart form limit, and the reverse proxy's own cap. The first two
    // are set here from the same configured maximum the upload endpoints enforce, because a
    // body cut off by either never reaches the code that could explain why. The proxy's cap
    // lives in the deployment configuration and has to be at least as large. The request
    // body limit stays per-endpoint — raising it globally would let every JSON route accept
    // half a gigabyte — while the multipart limit is safe to set once, since a body has
    // already been bounded by the time the form reader runs.
    var filesOptions = builder.Configuration.GetSection(SilexGis.Infrastructure.Files.FilesOptions.SectionName)
        .Get<SilexGis.Infrastructure.Files.FilesOptions>() ?? new SilexGis.Infrastructure.Files.FilesOptions();
    // The multipart ceiling is process-wide, so it has to clear the largest upload any route
    // accepts — not only the configurable one. The raster routes accept a fixed ceiling of
    // their own, and lowering the configurable limit must not silently cut those off at a
    // size no message anywhere names. Whichever is larger wins.
    var multipartBodyLengthLimit = Math.Max(
        filesOptions.MaxRequestBodyBytes, SilexGis.Api.Common.RasterUploadLimits.MaxRequestBytes);
    builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(
        options => options.MultipartBodyLengthLimit = multipartBodyLengthLimit);

    // A refusal the framework writes on its own — the status-code pages filling in a 401 or a 429
    // that was sent with no body — gets the same stable code every refusal of this API carries,
    // so a client never has to tell a refusal apart by its status alone.
    builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
    {
        if (!context.ProblemDetails.Extensions.ContainsKey("code")
            && SilexGis.Api.Common.CommonFailures.CodeFor(context.HttpContext.Response.StatusCode) is { } code)
        {
            context.ProblemDetails.Extensions["code"] = code;
        }

        // The activity log keeps the code an answer carried, whichever writer wrote it.
        if (context.ProblemDetails.Extensions.TryGetValue("code", out var written) && written is string stable)
        {
            context.HttpContext.Items[SilexGis.Api.ActivityLog.ActivityItems.ProblemCode] = stable;
        }
    });
    builder.Services.AddSingleton<SilexGis.Api.ActivityLog.ActivityVisitors>();
    builder.Services.AddSingleton<SilexGis.Api.ActivityLog.ActivitySearches>();
    builder.Services.AddSingleton<SilexGis.Api.ActivityLog.ActivityRecorder>();
    builder.Services.AddOpenApi(options =>
    {
        options.AddDocumentTransformer<SilexGis.Api.Common.BearerSecurityDocumentTransformer>();
        options.AddOperationTransformer<SilexGis.Api.Common.AnonymousRouteSecurityOperationTransformer>();
        options.AddOperationTransformer<SilexGis.Api.Common.OperationNameTransformer>();
        options.AddOperationTransformer<SilexGis.Api.Common.ParameterWordsTransformer>();
        options.AddSchemaTransformer<SilexGis.Api.Common.ProblemSchemaTransformer>();
        options.AddSchemaTransformer<SilexGis.Api.Common.ValidatorPresenceSchemaTransformer>();
        options.AddDocumentTransformer<SilexGis.Api.Common.EnumSchemaTransformer>();
    });
    builder.Services.AddSilexGisPersistence(builder.Configuration);
    builder.Services.AddSilexGisGeodata(builder.Configuration);
    builder.Services.AddSilexGisAuth(builder.Configuration);
    builder.Services.AddSilexGisNotifications();

    // Data-protection keys persist to disk so file-access tokens (and cookies) survive
    // restarts and container recreation; deployments mount a volume at Keys:Path.
    var keysPath = SilexGis.Api.Common.KeysDirectory.Resolve(builder.Configuration);
    Directory.CreateDirectory(keysPath);
    builder.Services.AddDataProtection()
        .SetApplicationName("silexgis")
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath));
    builder.Services.AddSingleton<SilexGis.Infrastructure.Settings.ISettingsSecretProtector, SilexGis.Api.Features.Admin.SettingsSecretProtector>();
    builder.Services.AddSingleton<SilexGis.Infrastructure.Pipelines.IPipelineTokenProtector, SilexGis.Api.Features.Pipelines.PipelineTokenProtector>();
    builder.Services.AddSingleton<SilexGis.Infrastructure.Pipelines.Events.IWebhookSecretProtector, SilexGis.Api.Features.Pipelines.WebhookSecretProtector>();
    builder.Services.AddSingleton<SilexGis.Infrastructure.Pipelines.Sharing.IPipelineShareTokenProtector, SilexGis.Api.Features.Pipelines.PipelineShareTokenProtector>();
    builder.Services.AddSingleton<IFileAccessTokenService, FileAccessTokenService>();
    builder.Services.AddSingleton<ITerrainRasterTokenService, TerrainRasterTokenService>();
    builder.Services.AddSingleton<ICavePotentialRasterTokenService, CavePotentialRasterTokenService>();
    builder.Services.AddSingleton<ITerrainFlowRasterTokenService, TerrainFlowRasterTokenService>();
    builder.Services.AddSingleton<IUnsubscribeTokens, UnsubscribeTokenService>();
    // Its own protection purpose, so a token minted for a picture held in a neighbouring photo
    // library can never be redeemed against this application's own stored files.
    builder.Services.AddSingleton<ILibraryPhotoTokenService, LibraryPhotoTokenService>();
    // Whether a neighbouring photo library may be talked to at all, decided in one place for every
    // route that reaches one. Scoped rather than long-lived because the answer includes a stored
    // setting an administrator can change while the application is running.
    builder.Services.AddScoped<PhotoLibraryGate>();
    // What making a flyby's Blender bundle reads with: the download and the render on the server.
    builder.Services.AddScoped<FlybyBundleServices>();
    builder.Services.AddScoped<SilexGis.Api.Features.PipelineJoins.PipelineJoinMapping>();
    builder.Services.AddHealthChecks()
        .AddDbContextCheck<SilexGisDbContext>("database");
    builder.Services.AddOptions<AboutOptions>()
        .BindConfiguration(AboutOptions.SectionName);
    builder.Services.AddOptions<AccessOptions>()
        .BindConfiguration(AccessOptions.SectionName);
    // The grid, for the services below the endpoint layer that decide spatial questions (the
    // filter's spatial conditions); read from the same option every endpoint snaps with.
    builder.Services.AddSingleton(sp => new SilexGis.Domain.Geo.LocationProtectionGrid(
        sp.GetRequiredService<IOptions<AccessOptions>>().Value.LocationGridMeters));
    // Checked while starting: a ceiling below a metre would refuse every distance condition, one
    // past a thousand kilometres would make every one of them visit the whole table.
    builder.Services.AddOptions<SilexGis.Infrastructure.Filters.FilterOptions>()
        .BindConfiguration(SilexGis.Infrastructure.Filters.FilterOptions.SectionName)
        .Validate(
            o => SilexGis.Domain.Filters.SpatialConditions.IsUsableMaxRadius(o.MaxRadiusMeters),
            $"Filters:MaxRadiusMeters must be a distance from {SilexGis.Domain.Filters.SpatialConditions.MinRadiusMeters:0} "
            + $"to {SilexGis.Domain.Filters.SpatialConditions.LargestMaxRadiusMeters:0} metres.")
        .ValidateOnStart();
    builder.Services.AddOptions<MapOptions>()
        .BindConfiguration(MapOptions.SectionName)
        .Validate(
            o => o.ClusterMaxZoom is >= 0 and <= MapOptions.HighestZoom,
            $"Map:ClusterMaxZoom must be a zoom from 0 to {MapOptions.HighestZoom}.")
        .Validate(
            o => o.KarstIndexMaxAreas >= 1,
            "Map:KarstIndexMaxAreas must be at least 1.")
        .Validate(
            o => o.SelectionMax is >= 1 and <= MapOptions.SelectionMaxCeiling,
            $"Map:SelectionMax must be from 1 to {MapOptions.SelectionMaxCeiling}.")
        .Validate(
            o => MapOptions.TryParseDensityBands(o.DensityFixedBands, out _),
            $"Map:DensityFixedBands must be 1 to {MapOptions.DensityFixedBandsMaxBounds} positive numbers of caves "
            + "per square kilometre, each larger than the last, separated by commas (for example 1,5,20).")
        .ValidateOnStart();
    builder.Services.AddOptions<MapLayerOptions>()
        .BindConfiguration(MapLayerOptions.SectionName);
    builder.Services.AddOptions<TerrainOptions>()
        .BindConfiguration(TerrainOptions.SectionName);
    // Checked while starting rather than when first used: an unresolvable working system would
    // otherwise surface as a projection error inside whichever request first asked a question in
    // metres, which could be weeks after the value was mistyped.
    builder.Services.AddOptions<SpatialOptions>()
        .BindConfiguration(SpatialOptions.SectionName)
        .ValidateOnStart();
    builder.Services.AddSingleton<IValidateOptions<SpatialOptions>, SpatialOptionsValidator>();
    builder.Services.AddOptions<SyncOptions>()
        .BindConfiguration(SyncOptions.SectionName);
    // Checked while starting, like the working coordinate system above and for the same reason
    // turned up a notch: these periods are read on anonymous routes that answer every refusal
    // alike, so a lifetime of zero or less would not fail anywhere — links would simply read
    // "not found" to the people they were handed to, at or before the midnight their trip ends.
    builder.Services.AddOptions<TripTrackingOptions>()
        // Before the binding, and it has to be: a period written as no period at all (3h) fails
        // the binding itself, with a message naming a configuration path, and the check after it
        // is never reached. Asked first, it is refused under the name the operator typed.
        .Configure<IConfiguration>((_, configuration) => TripTrackingOptionsValidator.RefuseUnreadablePeriods(configuration))
        .BindConfiguration(TripTrackingOptions.SectionName)
        .ValidateOnStart();
    builder.Services.AddSingleton<IValidateOptions<TripTrackingOptions>, TripTrackingOptionsValidator>();
    // Bound beside the live tracking settings and deliberately in a section of its own: these
    // govern the second of a published trip's two lifetimes — how long it stays readable after it
    // is over — and one class holding both would leave a careless read between them.
    builder.Services.AddOptions<TripPastTrackOptions>()
        .BindConfiguration(TripPastTrackOptions.SectionName)
        .ValidateOnStart();
    builder.Services.AddSingleton<IValidateOptions<TripPastTrackOptions>, TripPastTrackOptionsValidator>();
    // The sizes bounded answers are cut at, each a backstop that says when it bit: settings so an
    // installation can move them and a test can lower them to where they bite.
    builder.Services.AddOptions<SilexGis.Api.Features.TripLogs.TripListOptions>()
        .BindConfiguration(SilexGis.Api.Features.TripLogs.TripListOptions.SectionName);
    builder.Services.AddOptions<SilexGis.Api.Features.Calendar.CalendarOptions>()
        .BindConfiguration(SilexGis.Api.Features.Calendar.CalendarOptions.SectionName);
    builder.Services.AddOptions<SilexGis.Api.Features.Expeditions.ExpeditionMapOptions>()
        .BindConfiguration(SilexGis.Api.Features.Expeditions.ExpeditionMapOptions.SectionName);
    // A camp's surface log: how long a finished watch stays on it and how many trips it carries.
    // Checked while starting, unlike the sizes above, because a wrong value here does not fail —
    // it answers an empty log, which a coordinator reads as "nobody is underground".
    builder.Services.AddOptions<ExpeditionSurfaceLogOptions>()
        .BindConfiguration(ExpeditionSurfaceLogOptions.SectionName)
        .ValidateOnStart();
    builder.Services.AddSingleton<IValidateOptions<ExpeditionSurfaceLogOptions>, ExpeditionSurfaceLogOptionsValidator>();
    builder.Services.AddScoped<IUserContextAccessor, UserContextAccessor>();
    builder.Services.AddScoped<AdminTestSendThrottle>();
builder.Services.AddScoped<GroupAnnouncementThrottle>();
    builder.Services.AddScoped<IAccessContextAccessor, AccessContextAccessor>();
    builder.Services.AddScoped<SilexGis.Infrastructure.Import.IHeldBatchHandler, SilexGis.Api.Features.Sync.SyncHeldBatchHandler>();
    builder.Services.AddScoped<SilexGis.Infrastructure.Import.IHeldBatchHandler, SilexGis.Api.Features.Import.VectorHeldImportHandler>();
    builder.Services.AddScoped<SilexGis.Infrastructure.Import.IHeldBatchHandler, SilexGis.Api.Features.Import.PhotoHeldImportHandler>();
    builder.Services.AddScoped<SilexGis.Infrastructure.Import.IHeldBatchHandler, SilexGis.Api.Features.Catalogue.CatalogueHeldImportHandler>();
    builder.Services.AddScoped<SilexGis.Infrastructure.Import.IHeldBatchHandler, SilexGis.Api.Features.Import.TripHeldImportHandler>();
    builder.Services.AddScoped<SilexGis.Infrastructure.Import.IHeldBatchHandler, SilexGis.Api.Features.Import.SpeleolocHeldImportHandler>();
    builder.Services.AddScoped<SilexGis.Infrastructure.Trips.ITripRosterAnnouncer, SilexGis.Api.Features.TripLogs.TripRosterAnnouncer>();
    // Told when a follow link is minted, so the people a published page names are not the last
    // to know. Registered concretely: it is called from one place and substituted by nothing, so an
    // interface would be ceremony rather than a seam.
    builder.Services.AddScoped<SilexGis.Api.Features.TripTracking.TripPublicationAnnouncer>();
    builder.Services.AddScoped<SilexGis.Api.Features.SurveyUploads.SurveyUploadPublicLinkService>();
    builder.Services.AddScoped<SilexGis.Infrastructure.Surveys.ISurveyUploadLinkIssuer>(
        sp => sp.GetRequiredService<SilexGis.Api.Features.SurveyUploads.SurveyUploadPublicLinkService>());
    // A trip's tracking journal for whatever is printed about the trip outside the tracking
    // screen. An interface because the asker is another feature area, which may not reach into
    // this one: it asks, and tracking answers with its own reads, so one rule decides what of a
    // place a reader is told wherever it is told.
    builder.Services.AddScoped<ITripTrackingJournal, SilexGis.Api.Features.TripTracking.TripTrackingJournalReads>();
    // The stations of the survey a trip was followed in, with their depths, for the same asker
    // and for the same reason — and gated where tracking gates a survey: a cave's whole station
    // vocabulary leaves in one piece or not at all.
    builder.Services.AddScoped<ITripSurveyStations, SilexGis.Api.Features.TripTracking.TripSurveyStationReads>();
    // The roster and caving-group writes ask whether filling a trustee caving group hands an
    // account more than the caller holds; the permission area answers with its own rule judgement.
    builder.Services.AddScoped<ITrusteeRightsBound, SilexGis.Api.Features.Permissions.TrusteeRightsBound>();
    // Whether a password published in the sample settings file is still in use.
    builder.Services.AddScoped<SamplePasswordCheck>();
    // The settings page names the groups every new account joins; whether its caller could hand
    // those groups to an account directly is the permission area's judgement.
    builder.Services.AddScoped<IDefaultMembershipBound, SilexGis.Api.Features.Permissions.DefaultMembershipBound>();
    // A trip leaving a camp, and a camp being deleted, take away the rules the camp's sharing wrote
    // on its trips; lifting a deny among them is bounded by the permission area's own judgement.
    builder.Services.AddScoped<IRuleRemovalBound, SilexGis.Api.Features.Permissions.RuleRemovalBound>();
    // Why a published page was refused and how much the published surface is read, for the
    // operator: a log event and counters, and nothing in any response. One for the application's
    // lifetime because it owns the counters.
    builder.Services.AddSingleton<PublicTripDiagnostics>();
    // One resolver per resource-link target world; the directory is what the link
    // surface fans out through for display, the picker feed and the authoring floor.
    builder.Services.AddScoped<IResLinkTargetResolver, FeatureTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, DocumentTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, TripLogTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, CaverTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, CavingGroupTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, MapViewTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, CabinetTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, SurveyModelTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, GeofileTargetResolver>();
    builder.Services.AddScoped<IResLinkTargetResolver, ExpeditionTargetResolver>();
    builder.Services.AddScoped<ResLinkTargetDirectory>();
    // The relations graph: one edge source per relation family, each living beside the route
    // whose answer it mirrors, and one display resolver per node type for the backstop pass.
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.ResLinks.ResLinkGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.Features.FeatureLinkGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.Features.HierarchyGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.Attachments.AttachmentGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.TripLogs.TripParticipantGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.Expeditions.ExpeditionGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.Cabinets.CabinetGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.Tags.TagGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.CavingGroups.GroupMembershipGraphSource>();
    builder.Services.AddScoped<IGraphEdgeSource, SilexGis.Api.Features.Caves.SurveyModelGraphSource>();
    builder.Services.AddScoped<IGraphNodeResolver, GraphTargetNodeResolver>();
    builder.Services.AddScoped<IGraphNodeResolver, GraphTagNodeResolver>();
    builder.Services.AddScoped<IGraphNodeResolver, SilexGis.Api.Features.ResLinks.ResLinkGraphNodeResolver>();
    builder.Services.AddScoped<PipelineWorkerView>();
    builder.Services.AddScoped<SilexGis.Api.Features.Graph.GraphNeighbourhoodService>();
    builder.Services.AddScoped<SilexGis.Api.Features.Graph.GraphSearchService>();
    // Credential-guessing protection: per-IP fixed window on the auth surface.
    // Limit is configurable for installations behind shared NATs.
    //
    // Each of the per-minute limits below is read through PerMinuteLimit, which refuses the start on a
    // value that is not positive: the limiter would otherwise accept it here and throw on the
    // first request to the surface, which is a server error on every sign-in or every published
    // page with nothing to connect it to a setting.
    var authPermitLimit = PerMinuteLimit.Read(builder.Configuration, "Auth:RateLimitPerMinute", 60);
    // Abuse and cost control on the printed-code landing route, and deliberately not a
    // confidentiality control: a printed code is short and reproducible outside this server, so
    // its space is exhaustible at any rate a person would tolerate. What makes that pointless is
    // that a resolving code discloses nothing but the installation's own name. A window of its
    // own so that a group scanning labels from behind one connection cannot spend the sign-in
    // allowance of everyone else behind it.
    var qrPermitLimit = PerMinuteLimit.Read(builder.Configuration, "Qr:RateLimitPerMinute", 60);
    // Cost control on the published-trip surface, which is anonymous, read from the database on
    // every request, and backs a whole envelope folded out of a trip's report log — see PublicTripRateLimits for why it is a window
    // of its own and why it is not a confidentiality control.
    var publicTripPermitLimit = PerMinuteLimit.Read(
        builder.Configuration, PublicTripRateLimits.ConfigurationKey, PublicTripRateLimits.DefaultPerMinute);
    // Cost control on the calendar feed, keyed on the feed's own token rather than on the
    // address — see CalendarFeedRateLimits for why a surface polled by calendar services for ever
    // cannot share the address-keyed shape above.
    var calendarFeedPermitLimit = PerMinuteLimit.Read(
        builder.Configuration, CalendarFeedRateLimits.ConfigurationKey, CalendarFeedRateLimits.DefaultPerMinute);
    // Cost control on a shared map view and the data it draws: anonymous, a spatial query per
    // request, and asked again on every pan — see SharedViewRateLimits.
    var sharedViewPermitLimit = PerMinuteLimit.Read(
        builder.Configuration, SharedViewRateLimits.ConfigurationKey, SharedViewRateLimits.DefaultPerMinute);
    // Cost control on the public page of a survey upload's results: anonymous, and read again every
    // few seconds while the run it watches is going — see PublicSurveyUploadRateLimits.
    var publicSurveyUploadPermitLimit = PerMinuteLimit.Read(
        builder.Configuration,
        SilexGis.Api.Features.SurveyUploads.PublicSurveyUploadRateLimits.ConfigurationKey,
        SilexGis.Api.Features.SurveyUploads.PublicSurveyUploadRateLimits.DefaultPerMinute);
    // Cost control on a public share of a repository's files: anonymous, the gate asked of every
    // request. The page and its files are counted apart — one file fetched in ranges by a download
    // manager or a PDF reader is many requests, which a page's window would cut off mid-file.
    var publicBuildSharePermitLimit = PerMinuteLimit.Read(
        builder.Configuration,
        SilexGis.Api.Features.Pipelines.PipelinePublicShareEndpoints.PageLimitKey,
        new SilexGis.Infrastructure.Pipelines.PipelineOptions().PublicSharingRateLimitPerMinute);
    var publicBuildShareFilePermitLimit = PerMinuteLimit.Read(
        builder.Configuration,
        SilexGis.Api.Features.Pipelines.PipelinePublicShareEndpoints.FileLimitKey,
        new SilexGis.Infrastructure.Pipelines.PipelineOptions().PublicSharingFileRateLimitPerMinute);
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        // Adds a header and a count and writes no body: the refusal's problem document is written
        // afterwards by the status-code pages, and a body written here would replace it.
        options.OnRejected = (context, _) =>
        {
            PublicTripRateLimits.Rejected(context);
            SilexGis.Api.Features.Pipelines.PublicBuildShareLimits.Rejected(context);
            return ValueTask.CompletedTask;
        };
        options.AddPolicy("auth", context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = authPermitLimit,
                    QueueLimit = 0,
                }));
        options.AddPolicy(PublicQrEndpoints.RateLimitPolicy, context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = qrPermitLimit,
                    QueueLimit = 0,
                }));
        // Per account, which is what the route is limited to; the address is a fallback for a
        // request that reached the limiter without one and is refused afterwards anyway.
        options.AddPolicy(SilexGis.Api.Features.Diagnostics.ClientErrorEndpoints.RateLimitPolicy, context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                (context.User.FindFirst("sub") ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier))?.Value is { } subject
                    ? "user:" + subject
                    : "address:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = SilexGis.Api.Features.Diagnostics.ClientErrorEndpoints.PerMinute,
                    QueueLimit = 0,
                }));
        options.AddPolicy(PublicTripRateLimits.PolicyName, context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = publicTripPermitLimit,
                    QueueLimit = 0,
                }));
        options.AddPolicy(SilexGis.Api.Features.SurveyUploads.PublicSurveyUploadRateLimits.PolicyName, context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = publicSurveyUploadPermitLimit,
                    QueueLimit = 0,
                }));
        options.AddPolicy(SilexGis.Api.Features.Pipelines.PipelinePublicShareEndpoints.PagePolicy, context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = publicBuildSharePermitLimit,
                    QueueLimit = 0,
                }));
        options.AddPolicy(SilexGis.Api.Features.Pipelines.PipelinePublicShareEndpoints.FilePolicy, context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = publicBuildShareFilePermitLimit,
                    QueueLimit = 0,
                }));
        options.AddPolicy(SharedViewRateLimits.PolicyName, context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = sharedViewPermitLimit,
                    QueueLimit = 0,
                }));
        options.AddPolicy(CalendarFeedRateLimits.PolicyName, context =>
            System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                // The token's stored form rather than the token, so the limiter's own table never
                // holds a live credential; an address with no token at all falls back to the
                // caller, which is the only thing left to key on.
                context.Request.RouteValues[CalendarFeedRateLimits.TokenRouteValue] is string token
                    && CalendarFeedTokens.IsPlausible(token)
                    ? "token:" + CalendarFeedTokens.Hash(token)
                    : "address:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = calendarFeedPermitLimit,
                    QueueLimit = 0,
                }));
    });

    // AccessService / IAccessService / FeatureProtection / FullAdminGuard are registered
    // by AddSilexGisPersistence — they live in Infrastructure since the supertype cutover.
    builder.Services.AddValidatorsFromAssemblyContaining<Program>();

    // JSON bodies are compressed by the API itself, so the development path (the Vite proxy talking
    // straight to Kestrel) and a deployment whose front server does not compress carry the same
    // bytes as one that does. Only the two JSON types are listed on purpose: an image, a derived
    // file, a spreadsheet or a terrain tile is either compressed already or must reach the client
    // byte for byte, and a streamed response must not be buffered into a compressor. Not enabled
    // for HTTPS: a response that mixes a secret with text the caller chose is readable by its
    // compressed length, and behind a TLS-terminating proxy the forwarded scheme is https, so
    // that proxy keeps compressing as it always did. A response that already carries a
    // Content-Encoding is left alone by the middleware, so the two never stack.
    builder.Services.AddResponseCompression(options =>
    {
        options.EnableForHttps = false;
        options.MimeTypes = ["application/json", "application/problem+json"];
        options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
        options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
    });

    var app = builder.Build();

    // Built once now, because building it is what proves that every kind a link can point at has
    // somebody to display it and to decide who may read it. Left to the first request, a kind
    // forgotten above would be a server error for whoever asked.
    using (var scope = app.Services.CreateScope())
    {
        _ = scope.ServiceProvider.GetRequiredService<ResLinkTargetDirectory>();
    }

    // The API always sits behind a reverse proxy (nginx `web` service / Vite dev proxy); honor
    // its scheme so OIDC issuer and redirects are right, and walk X-Forwarded-For back to the
    // caller so the per-address limiters above key on the caller and not on the proxy. How many
    // proxies there are, and which networks they speak from, is configuration — see
    // TrustedProxies for why "any peer, one hop" is not safe under the TLS overlay.
    var proxies = TrustedProxies.Read(builder.Configuration);
    app.UseForwardedHeaders(proxies);
    // Says so in the log, at most once an hour, when what the walk above arrived at looks like one
    // of this installation's own proxies rather than a caller. It reads and never writes: which
    // address a request is counted under is decided above and is the same with or without it.
    app.UseMiddleware<ProxyHopsCheck>(proxies);

    // Two answers every response gives, whatever produced it: it is never to be reinterpreted as
    // another type (an uploaded file served back must not be run as a script or a page), and a link
    // followed from here shares the origin, not the full address, with another site. Set when the
    // response starts so that it holds for error pages and for responses a handler wrote itself;
    // assigned rather than appended, so a handler that states its own value keeps the last word.
    // Framing is deliberately not here: who may frame what is the web server's rule, since the
    // published-trip pages are the one exception and only it knows the operator's list.
    app.Use(static (context, next) =>
    {
        context.Response.OnStarting(static state =>
        {
            var headers = ((HttpContext)state).Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            return Task.CompletedTask;
        }, context);
        return next(context);
    });

    // Outside the exception handler and the status pages so that the problem documents they write
    // are compressed like any other JSON answer.
    app.UseResponseCompression();
    // The activity log reads each request when it is over, so it sits outside the exception
    // handler: the answer it keeps is the one the caller got, a failure's 500 included.
    app.UseMiddleware<SilexGis.Api.ActivityLog.ActivityCaptureMiddleware>();
    app.UseExceptionHandler();
    app.UseStatusCodePages();
    // The completion line names the address the request was made to, and on this application some
    // of those addresses are the whole of a caller's claim — a published trip's follow link, a
    // share token. Replacing the property here rather than wording it out of the message template
    // is the difference that matters: the path is attached to the event whether or not a template
    // renders it, so a template that simply did not mention it would look clean in the console and
    // go on writing the token in a field of any structured sink an installation adds.
    //
    // Everything else the default writes is kept exactly as it was — the method, the status and the
    // elapsed time — so this is the same line it always was with the credential replaced by a short
    // handle that can be matched back to the share row. See CredentialUrlScrubber.
    app.UseSerilogRequestLogging(options =>
        options.GetMessageTemplateProperties = (context, path, elapsedMs, statusCode) =>
        [
            new LogEventProperty("RequestMethod", new ScalarValue(context.Request.Method)),
            new LogEventProperty("RequestPath", new ScalarValue(CredentialUrlScrubber.Scrub(path))),
            new LogEventProperty("StatusCode", new ScalarValue(statusCode)),
            new LogEventProperty("Elapsed", new ScalarValue(elapsedMs)),
        ]);

    app.UseAuthentication();
    // Between the two on purpose: a personal access key is kept to the routes that declare its
    // purpose before any route's own authorization is asked.
    app.UseMiddleware<SilexGis.Api.Auth.AccessKeyRouteGate>();
    app.UseAuthorization();
    app.UseRateLimiter();

    app.MapOpenApi(); // /openapi/v1.json — the contract the TS client is generated from.

    // Liveness: process is up (no dependency checks). Readiness: all registered checks.
    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
    app.MapHealthChecks("/health/ready");

    app.MapConnectEndpoints();

    // Default-deny: everything under /api/v1 requires a bearer token unless an endpoint is
    // explicitly on the anonymous allow-list.
    var api = app.MapGroup("/api/v1").RequireAuthorization();
    ((IEndpointConventionBuilder)api).Finally(SilexGis.Api.Common.CommonFailures.Declare);
    api.MapAboutEndpoints();
    api.MapAuthEndpoints();
    api.MapTwoFactorChallengeEndpoints();
    api.MapExternalAuthEndpoints();
    api.MapMeEndpoints();
    api.MapMeAddressEndpoints();
    api.MapMeEmailEndpoints();
    api.MapMePhoneEndpoints();
    api.MapMeCredentialEndpoints();
    api.MapMeNotificationEndpoints();
    api.MapMePreferenceEndpoints();
    api.MapMeLocaleEndpoints();
    api.MapUiDefaultsEndpoints();
    api.MapMeDataExportEndpoints();
    api.MapMeCapabilityEndpoints();
    api.MapMeCalendarFeedEndpoints();
    api.MapMeAccessKeyEndpoints();
    api.MapMeWithheldLayerEndpoints();
    api.MapGitAccessEndpoints();
    api.MapGitServerAdminEndpoints();
    api.MapMeSurveyUploadPreferenceEndpoints();
    api.MapNotificationInboxEndpoints();
    api.MapNotificationConfigEndpoints();
    api.MapNotificationHealthEndpoints();
    api.MapUnsubscribeEndpoints();
    api.MapMfaEndpoints();
    api.MapTaxonomyEndpoints();
    api.MapFeatureTypeEndpoints();
    api.MapClientErrorEndpoints();
    api.MapMapLayerEndpoints();
    api.MapMapLayerDocumentEndpoints();
    api.MapBasemapEndpoints();
    api.MapCaveEndpoints();
    api.MapCaveExternalIdEndpoints();
    api.MapCaveDepthPlaceEndpoints();
    api.MapEntranceEndpoints();
    api.MapSurveyModelEndpoints();
    api.MapSurveyModelTileEndpoints();
    api.MapSurveySourceEndpoints();
    api.MapSurveyCompilationEndpoints();
    api.MapCenterlineEndpoints();
    api.MapCaveSurveyStatisticsEndpoints();
    api.MapCaveCrossSectionEndpoints();
    api.MapCavePatternEndpoints();
    api.MapCaveTopologyEndpoints();
    api.MapCaveHypsometryEndpoints();
    api.MapCaveOverburdenEndpoints();
    api.MapFeaturePassagesEndpoints();
    api.MapEntranceAltitudeEndpoints();
    api.MapCaveSystemFiguresEndpoints();
    api.MapCaveDepthProfileEndpoints();
    api.MapCaveWatchEndpoints();
    api.MapCaveStructureComparisonEndpoints();
    api.MapStructuralStereonetEndpoints();
    api.MapCaveClosestApproachEndpoints();
    api.MapCrsEndpoints();
    api.MapFeatureEndpoints();
    api.MapFeatureMorphometryEndpoints();
    api.MapAreaKarstStatisticsEndpoints();
    api.MapAreaSystemFiguresEndpoints();
    api.MapAreaTerrainStatisticsEndpoints();
    api.MapFilterEndpoints();
    api.MapFeatureHierarchyEndpoints();
    api.MapFeatureLinkEndpoints();
    api.MapFeatureShareEndpoints();
    api.MapCaveQrPublicationEndpoints();
    api.MapMapDataEndpoints();
    api.MapMapDensityEndpoints();
    api.MapMapKarstIndexEndpoints();
    api.MapMapPassageDepthEndpoints();
    api.MapMapPointPatternEndpoints();
    api.MapMapCaveMeshEndpoints();
    api.MapMapCaveScanEndpoints();
    api.MapFlybyBlenderBundleEndpoints();
    api.MapFlybyRenderEndpoints();
    api.MapRenderNodeEndpoints();
    api.MapRenderNodeAdminEndpoints();
    api.MapPipelineWorkerEndpoints();
    api.MapPipelineWorkerAdminEndpoints();
    api.MapSearchEndpoints();
    api.MapDashboardEndpoints();
    api.MapCalendarEndpoints();
    api.MapCalendarFeedEndpoints();
    api.MapGeofileEndpoints();
    api.MapTermRuleEndpoints();
    api.MapStagedImportEndpoints();
    api.MapPhotoImportEndpoints();
    api.MapImportBatchEndpoints();
    api.MapUploadReviewEndpoints();
    api.MapCatalogueEndpoints();
    api.MapTripImportEndpoints();
    api.MapSpeleolocImportEndpoints();
    api.MapPhotoLibraryEndpoints();
    api.MapPhotoLibraryBrowseEndpoints();
    api.MapPhotoLibraryAlbumEndpoints();
    api.MapPhotoLibrarySearchEndpoints();
    api.MapPhotoLibraryFeatureEndpoints();
    api.MapJobEndpoints();
    api.MapExportEndpoints();
    api.MapFileEndpoints();
    api.MapUploadBatchEndpoints();
    api.MapDocumentEndpoints();
    api.MapAnnotatedTextEndpoints();
    api.MapDocumentTypeEndpoints();
    api.MapDocumentCommentEndpoints();
    api.MapCabinetEndpoints();
    api.MapAttachmentEndpoints();
    api.MapPhotoEndpoints();
    api.MapAlbumEndpoints();
    api.MapPublicPhotoEndpoints();
    api.MapPublicQrEndpoints();
    api.MapResLinkEndpoints();
    api.MapGraphEndpoints();
    api.MapResLinkRelationTypeEndpoints();
    api.MapGeoreferencedMapEndpoints();
    api.MapTripLogEndpoints();
    api.MapTripInvitationEndpoints();
    api.MapTripTrackingEndpoints();
    api.MapTripTrackEndpoints();
    api.MapTrackingCsvImportEndpoints();
    api.MapTripTrackingPictureEndpoints();
    api.MapTripTrackingPublicationEndpoints();
    api.MapPublishedLinksAdminEndpoints();
    api.MapSurveyModelTrackedTripsEndpoints();
    api.MapTripPastTrackEndpoints();
    api.MapTripLiveSiblingEndpoints();
    api.MapExpeditionSurfaceLogEndpoints();
    api.MapTripChecklistEndpoints();
    api.MapTripAttentionEndpoints();
    api.MapTripRecordingEndpoints();
    api.MapChecklistEndpoints();
    api.MapExpeditionEndpoints();
    api.MapEventEndpoints();
    api.MapEventSeriesEndpoints();
    api.MapEventInvitationEndpoints();
    api.MapExpeditionReportEndpoints();
    api.MapWorkAreaEndpoints();
    api.MapExpeditionMapEndpoints();
    api.MapExpeditionLeadsEndpoints();
    api.MapExpeditionRosterEndpoints();
    api.MapReportTemplateEndpoints();
    api.MapTripTypeEndpoints();
    api.MapTripParticipantRoleEndpoints();
    api.MapExpeditionRosterRoleEndpoints();
    api.MapTripStatisticsEndpoints();
    api.MapRegistryStatisticsEndpoints();
    api.MapRegistryTimelineEndpoints();
    api.MapTagEndpoints();
    api.MapAuditEndpoints();
    api.MapActivityLogEndpoints();
    api.MapActivityPageEndpoints();
    api.MapAccessHistoryEndpoints();
    api.MapHistoryEndpoints();
    api.MapObjectAccessEndpoints();
    api.MapExpeditionSharingEndpoints();
    api.MapPermissionGroupEndpoints();
    api.MapFeatureSetEndpoints();
    api.MapCavingGroupEndpoints();
    api.MapCavingGroupAnnouncementEndpoints();
    api.MapCaverEndpoints();
    api.MapUserEndpoints();
    api.MapUserAdminEndpoints();
    api.MapMapViewEndpoints();
    api.MapSavedFilterEndpoints();
    api.MapCavePotentialModelEndpoints();
    api.MapCavePotentialResultEndpoints();
    api.MapTerrainFlowEndpoints();
    api.MapTerrainCatchmentEndpoints();
    api.MapTerrainSearchEndpoints();
    api.MapAdminSettingsEndpoints();
    api.MapAdminTemplateEndpoints();
    api.MapTerrainBuildEndpoints();
    api.MapTerrainProbeEndpoints();
    api.MapTerrainProfileEndpoints();
    api.MapTerrainDerivativeEndpoints();
    api.MapSyncEndpoints();
    api.MapSurveyUploadEndpoints();
    api.MapPipelineEndpoints();
    api.MapPipelineAdminEndpoints();
    api.MapPipelineJoinEndpoints();
    api.MapKarstnetAdminEndpoints();
    api.MapKarstAnalysisEndpoints();
    api.MapProcessingProfileEndpoints();
    api.MapStorageEndpoints();
    api.MapStorageReportEndpoints();
    api.MapTestDataEndpoints();

    if (app.Configuration.GetValue("Db:AutoMigrate", true))
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        // A database the old migration chain built is moved onto the single baseline first, so the
        // migrator does not try to create its tables again.
        if (await MigrationBaseline.AdoptAsync(db) == MigrationBaseline.Outcome.Adopted)
        {
            Log.Information("The database's migration history was moved onto {Baseline}", MigrationBaseline.BaselineId);
        }

        await db.Database.MigrateAsync();
        await TaxonomySeeder.SeedAsync(db);
        await ProcessingProfileSeeder.SeedAsync(db);
        // Pins carried across from the table phones' pins were kept in arrive with their pixels
        // only; the fraction the browser draws them at is worked out here, by the one conversion
        // there is, rather than by a copy of it in the migration. Nothing to do on every later start.
        await new PlacePointStore(db).RefreshFramesAsync(null);
        // The year read off each cave's discovery text, for the caves written before it was kept.
        if (await SilexGis.Infrastructure.Features.DiscoveryYearBackfill.RunAsync(db) is > 0 and var dated)
        {
            Log.Information("Discovery year brought into step with the discovery text of {Count} cave(s)", dated);
        }

        await MapLayerStartup.SeedAsync(app.Environment.ContentRootPath, scope.ServiceProvider, db);
        await TermRuleSeeder.SeedAsync(db);
        // Permission groups must exist before the bootstrap admin joins Full Administrators.
        await PermissionGroupSeeder.SeedAsync(db);
        await IdentitySeeder.SeedAsync(scope.ServiceProvider, app.Configuration);
        await TestLoginSeeder.SeedAsync(scope.ServiceProvider);

        // The checklist the product ships, owned by the bootstrap administrator and published to
        // every account. An installation with no administrator yet has nobody to own it, and gets
        // it on the first start after one exists.
        var administrators = await scope.ServiceProvider
            .GetRequiredService<UserManager<SilexGisUser>>().GetUsersInRoleAsync(GlobalRoles.Admin);
        if (administrators.Count > 0)
        {
            await ChecklistSeeder.SeedAsync(db, administrators[0].Id);
        }

        // Registration joins new accounts to these groups by slug; a slug naming no
        // group would silently do nothing per signup, so it is called out once here.
        var configuredDefaults = (await scope.ServiceProvider
            .GetRequiredService<IAppSettingsService>().GetNewAccountsAsync()).GroupSlugs();
        if (configuredDefaults.Count > 0)
        {
            var known = await db.PermissionGroups
                .Where(g => configuredDefaults.Contains(g.Slug))
                .Select(g => g.Slug)
                .ToListAsync();
            foreach (var unknown in configuredDefaults.Except(known))
            {
                Log.Warning(
                    "The permission groups new accounts join name no existing group: {Slug}", unknown);
            }

            // The settings page refuses this one to everybody; a deployment's own configuration is
            // the operator's to write and is honoured, so it is said on every start instead.
            if (configuredDefaults.Contains(SeededPermissionGroups.FullAdministratorsSlug))
            {
                Log.Warning(
                    "Every new account becomes a full administrator: Auth:DefaultPermissionGroups names "
                    + "{Slug}. Take it off unless that is really meant",
                    SeededPermissionGroups.FullAdministratorsSlug);
            }
        }
    }

    // Secrets saved from the settings page before they were encrypted are encrypted now. Outside the
    // block above because an installation that migrates its database by hand has them too.
    using (var scope = app.Services.CreateScope())
    {
        await scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Settings.SettingsSecretsUpgrade>().RunAsync();
    }

    // An elevation model is described by the operator and read by nobody else, so a description
    // that contradicts itself has no symptom until somebody notices every cave sitting off its
    // hillside. Said once, at startup, rather than left to be discovered.
    foreach (var warning in app.Services.GetRequiredService<IOptions<TerrainOptions>>()
                 .Value.ConfigurationWarnings())
    {
        Log.Warning("Terrain configuration: {Warning}", warning);
    }

    // `ancestry-count` / `ancestry-repair [--apply]`: count, and on request rewrite, features whose
    // stored ancestor list, closure rows or effective-protection flag disagree with the containment
    // edges, then exit. For rows written by an earlier faulty version: the scheduled verifier finds
    // them and deliberately never repairs. Numbers only — this runs against real installations.
    // The repair is a dry run unless `--apply` is given, and either way runs in one transaction.
    if (args.Contains("ancestry-count") || args.Contains("ancestry-repair"))
    {
        using var scope = app.Services.CreateScope();
        var repair = scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Features.FeatureDerivedStateRepair>();
        if (args.Contains("ancestry-count"))
        {
            var count = await repair.CountAsync();
            Log.Information(
                "Ancestry count: {Examined} feature(s) examined, {Wrong} wrong — ancestor list {AncestorIds}, "
                + "closure rows {Closure}, protection flag {Protected} (of which shown as unprotected while "
                + "a protected feature contains them: {Unprotected})",
                count.FeaturesExamined, count.FeaturesWrong, count.AncestorIdsWrong, count.ClosureWrong,
                count.ProtectedEffectiveWrong, count.ShownAsUnprotected);
            return;
        }

        var apply = args.Contains("--apply");
        var result = await repair.RepairAsync(apply);
        Log.Information(
            "Ancestry repair ({Mode}): {Wrong} feature(s) wrong before; {Updated} feature row(s) rewritten, "
            + "{Added} closure row(s) added, {Removed} closure row(s) removed; {After} wrong after; {Outcome}",
            apply ? "apply" : "dry run",
            result.Before.FeaturesWrong, result.FeatureRowsUpdated, result.ClosureRowsAdded,
            result.ClosureRowsRemoved, result.After.FeaturesWrong,
            result.Applied ? "committed"
                : apply ? "ROLLED BACK: the count after was not zero, nothing was changed"
                : "rolled back, nothing was changed (run again with --apply to commit)");
        if (apply && !result.Applied)
        {
            Environment.ExitCode = 1;
        }

        return;
    }

    // `centerline-length-repair [--apply]`: rewrite, in place, the stored length of each uploaded
    // centreline the count above calls longer or shorter than its passage, then exit. Only the length
    // column of those rows is written; nothing is added or removed. A dry run unless `--apply` is
    // given, and either way one transaction. Numbers only — this runs against real installations.
    if (args.Contains("centerline-length-repair"))
    {
        using var scope = app.Services.CreateScope();
        var apply = args.Contains("--apply");
        var result = await scope.ServiceProvider
            .GetRequiredService<SilexGis.Infrastructure.Features.CenterlineLengthRepair>().RepairAsync(apply);
        Log.Information(
            "Centreline length repair ({Mode}): {Examined} uploaded centreline(s) measured, {Wrong} differing before "
            + "({Inflated} longer, {Shorter} shorter); {Updated} length(s) rewritten; {WrongAfter} differing after; {Outcome}",
            apply ? "apply" : "dry run",
            result.Before.Examined, result.Before.Inflated + result.Before.Shorter,
            result.Before.Inflated, result.Before.Shorter, result.Updated,
            result.After.Inflated + result.After.Shorter,
            result.Applied ? "committed"
                : apply ? "ROLLED BACK: some length still differed afterwards, nothing was changed"
                : "rolled back, nothing was changed (run again with --apply to commit)");
        if (apply && !result.Applied)
        {
            Environment.ExitCode = 1;
        }

        return;
    }

    // `centerline-length-count`: count uploaded centrelines whose stored length is not the length of
    // the passage they trace (measured over every wall shot by an earlier version), then exit.
    // Changes nothing; numbers only.
    if (args.Contains("centerline-length-count"))
    {
        using var scope = app.Services.CreateScope();
        var count = await scope.ServiceProvider
            .GetRequiredService<SilexGis.Infrastructure.Features.CenterlineLengthAudit>().CountAsync();
        Log.Information(
            "Centreline length count: {Examined} uploaded centreline(s) measured — {Inflated} stored longer "
            + "than the passage, {Shorter} shorter, {Agreeing} agreeing; {NotMeasurable} without a length or a line",
            count.Examined, count.Inflated, count.Shorter, count.Agreeing, count.NotMeasurable);
        return;
    }

    // `dotnet run -- seed-demo [--alongside-real-data]`: load the demo dataset and exit. It refuses
    // on a database holding accounts or content it did not create unless the switch is given.
    if (args.Contains("seed-demo"))
    {
        using var scope = app.Services.CreateScope();
        var seeded = await DemoSeedCommand.RunAsync(scope.ServiceProvider, args);
        switch (seeded.Outcome)
        {
            case DemoSeedOutcome.NoAdministrator:
                Log.Error("seed-demo requires a bootstrap admin (set SILEXGIS__Admin__Email/Password)");
                Environment.ExitCode = 1;
                return;
            case DemoSeedOutcome.RefusedRealData:
                // A code of its own, so a script that runs the command can tell "refused because of
                // real data" from a failure; never zero, which every caller reads as "loaded".
                Environment.ExitCode = DemoSeedCommand.RefusedExitCode;
                Log.Error(
                    "seed-demo refused: this database holds {Foreign} that the demonstration dataset did not "
                    + "create, and the dataset would attach its trips and texts to them. Pass {Switch} if this "
                    + "installation really is meant to have the demo alongside real data",
                    seeded.Foreign!.Describe(),
                    DemoSeedCommand.AlongsideRealDataSwitch);
                return;
            default:
                Log.Information("Demo data seeded (owner: {Email})", seeded.OwnerEmail);
                return;
        }
    }

    // `dotnet run -- generate-test-data [--profile small|default|large|<file.json>] [--seed <n>]
    // [--locale ro|en] [--alongside-existing-data]`: runs the administrators' test-data generator in this process
    // for the bootstrap admin and exits; `remove-test-data <run id>` removes what a run wrote.
    if (args.Contains("generate-test-data") || args.Contains("remove-test-data"))
    {
        using var scope = app.Services.CreateScope();
        var admins = await scope.ServiceProvider.GetRequiredService<UserManager<SilexGisUser>>()
            .GetUsersInRoleAsync(GlobalRoles.Admin);
        Environment.ExitCode = await TestDataCommand.RunAsync(app.Services, args, admins.FirstOrDefault()?.Id);
        return;
    }

    // `dotnet run -- seed-speleoloc-dev`: add the second party the demo dataset lacks — a caving
    // group, a plain account in it that owns nothing, and the administrator alongside — then exit.
    // Without it every object on the installation belongs to the one administrator account, so
    // nothing here can show what location protection actually does.
    if (args.Contains("seed-speleoloc-dev"))
    {
        using var scope = app.Services.CreateScope();
        switch (await SpeleoLocDevSeeder.SeedAsync(scope.ServiceProvider))
        {
            case SpeleoLocDevSeedOutcome.NotPermitted:
                // It creates a login whose password is printed in the installation guide, so it
                // is refused rather than trusted to the operator having read the warning.
                Log.Error(
                    "seed-speleoloc-dev creates a development login and runs only on a "
                    + "development host (set SILEXGIS__SpeleoLocDev__Allow=true to override)");
                return;
            case SpeleoLocDevSeedOutcome.NoAdministrator:
                Log.Error(
                    "seed-speleoloc-dev requires a bootstrap admin (set SILEXGIS__Admin__Email/Password)");
                return;
            default:
                Log.Information(
                    "Development sync data seeded (group: {Group}, member: {Email})",
                    SpeleoLocDevSeeder.GroupName,
                    SpeleoLocDevSeeder.MemberEmail);
                return;
        }
    }

    // An installation that kept a password from the sample settings file is told so at every start,
    // and starts all the same: refusing to would take a working installation down over an update.
    using (var scope = app.Services.CreateScope())
    {
        try
        {
            await scope.ServiceProvider.GetRequiredService<SamplePasswordCheck>().WarnAsync(Log.Logger);
        }
        catch (Exception e)
        {
            Log.Warning(e, "Whether a sample password is still in use could not be checked");
        }
    }

    await app.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "SilexGIS API terminated unexpectedly");
    throw;
}
finally
{
    Log.CloseAndFlush();
}

/// <summary>Exposes the implicit entry-point class to WebApplicationFactory-based tests.</summary>
public partial class Program;


/// <summary>
/// Reading this installation's tile-source catalogue on start, and saying out loud what it found.
/// </summary>
/// <remarks>
/// Every outcome here is announced, including the boring ones, because the catalogue's failures are
/// all invisible on screen: a source withheld for a missing key, an entry dropped for a typo and a
/// source the operator never added at all produce exactly the same thing — a layer list one item
/// shorter than expected — and nobody counts the layer list. The log line is the only place the
/// difference exists.
/// </remarks>
internal static class MapLayerStartup
{
    public static async Task SeedAsync(string contentRoot, IServiceProvider services, SilexGisDbContext db)
    {
        var options = services.GetRequiredService<IOptions<MapLayerOptions>>().Value;
        var path = options.ResolvedCatalogPath(contentRoot);

        string xml;
        try
        {
            xml = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not fatal, and deliberately not. An installation whose catalogue file has gone
            // missing still has every layer it seeded on a previous start, so the map keeps
            // working; refusing to start would turn a cosmetic problem into an outage.
            Log.Warning(ex, "Map layer catalogue could not be read from {Path}; the stored catalogue is unchanged", path);
            return;
        }

        var report = await MapLayerSeeder.SeedAsync(
            xml, options.ApiKeys, services.GetRequiredService<SilexGis.Infrastructure.Geodata.ICrsRegistry>(), db);
        foreach (var problem in report.Problems)
        {
            Log.Warning("Map layer catalogue {Path}: [{Code}] {Problem}", path, problem.Code, problem.Message);
        }

        Log.Information(
            "Map layer catalogue read from {Path}: {Added} added, {Updated} updated, {Withheld} withheld for want of an access key, {SwitchedOff} switched off because their entry is now refused",
            path,
            report.Added,
            report.Updated,
            report.WithheldForMissingKey,
            report.SwitchedOffAsRefused);
    }
}

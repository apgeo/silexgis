// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using SilexGis.Domain;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Email;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Messaging;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Data;
using SilexGis.Infrastructure.Pipelines.Events;
using SilexGis.Infrastructure.Pipelines.Joins;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Sharing;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Settings;
using SilexGis.Infrastructure.Sms;

namespace SilexGis.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// The connection string, with PostgreSQL's JIT compiler switched off for every session it
    /// opens when <paramref name="disableJit"/> is set — and untouched otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set through the session's startup options rather than per statement, so every connection
    /// the application opens is covered — EF's and the raw statements' alike, which share the pool
    /// — and a setting that comes back with a pooled connection cannot be lost by a reset. Options
    /// already in the string are kept, with this one after them.
    /// </para>
    /// <para>
    /// Off by default: the statements measured to pay for JIT switch it off for themselves, inside
    /// their own transaction, whatever this says, and no other route was measured to need it. The
    /// switch is for an installation whose own data makes the planner price other wide questions
    /// high enough to compile them.
    /// </para>
    /// </remarks>
    public static string WithJitSwitch(string connectionString, bool disableJit)
    {
        if (!disableJit)
        {
            return connectionString;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        builder.Options = string.IsNullOrWhiteSpace(builder.Options) ? "-c jit=off" : $"{builder.Options} -c jit=off";
        return builder.ConnectionString;
    }

    public static IServiceCollection AddSilexGisPersistence(
        this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetValue<string>("Db:ConnectionString");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Database connection string is not configured. " +
                "Set Db:ConnectionString (environment: SILEXGIS__Db__ConnectionString).");
        }

        connectionString = WithJitSwitch(connectionString, configuration.GetValue("Db:DisableJit", false));

        // The step fence's sessions: from the same string, never pooled. Made here rather than read
        // back from the context, whose opened connection no longer gives its password.
        services.AddSingleton(Pipelines.Engine.StepFenceConnection.From(connectionString));

        // Defaults for a process with no request behind its work (the seeder, a command-line tool).
        // TryAdd, so a host that has already said who the caller is keeps its answer whichever of
        // the two registration calls runs first; the web host replaces both explicitly as well.
        services.TryAddSingleton<ICurrentUser, AnonymousCurrentUser>();
        services.TryAddSingleton<IRequestOrigin, NoRequestOrigin>();
        // The logical action every history row names. Outside a web host there is no request, so
        // a unit of work starts as a job's; the web host replaces this with one that starts a
        // request's as a web edit.
        services.TryAddScoped<IChangeContext>(_ => new ChangeContext(Domain.Entities.ChangeSource.Job));
        services.AddSingleton<TimestampInterceptor>();
        services.AddSingleton<AuditInterceptor>();
        services.AddSingleton<FeatureAggregateInterceptor>();
        services.AddSingleton<DocumentAggregateInterceptor>();
        services.AddSingleton<UserIdTransactionInterceptor>();
        services.AddSingleton<AccessAnchorCleanupInterceptor>();

        services.AddDbContext<SilexGisDbContext>((sp, options) => options
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .AddInterceptors(
                sp.GetRequiredService<TimestampInterceptor>(),
                // The aggregate touch must run before the audit diff so the bumped
                // feature row is part of the same audit merge.
                sp.GetRequiredService<FeatureAggregateInterceptor>(),
                // Likewise a document's: a new revision or a photo's details move its row.
                sp.GetRequiredService<DocumentAggregateInterceptor>(),
                // The rules naming a row deleted in this save join it before the audit diff
                // is taken, so each one removed is in the trail beside the row that took it.
                sp.GetRequiredService<AccessAnchorCleanupInterceptor>(),
                sp.GetRequiredService<AuditInterceptor>(),
                sp.GetRequiredService<UserIdTransactionInterceptor>()));

        // One typed-property validator serves every kind-keyed schema in the system (feature
        // properties, document metadata, the three sections of a trip report) — the knowledge
        // has a single home.
        services.AddSingleton<ITypedPropertiesValidator, Metadata.JsonSchemaPropertiesValidator>();
        services.AddSingleton<Geodata.ICrsRegistry, Geodata.ProjCrsRegistry>();
        services.AddSingleton<Geodata.ICoordinateProjector, Geodata.ProjCoordinateProjector>();
        services.AddSingleton<Surveys.SurveyMeshConverter>();
        services.AddSingleton<Surveys.SurveyGraphExtractor>();
        services.AddSingleton<Surveys.SurveyCompilationLogReader>();
        services.AddScoped<Features.FeatureWriteService>();
        services.AddScoped<Features.HistoryRestoreService>();
        services.AddScoped<Features.FeatureIntegrityVerifier>();
        services.AddScoped<Features.FeatureDerivedStateRepair>();
        services.AddScoped<Features.CenterlineLengthAudit>();
        services.AddScoped<Features.CenterlineLengthRepair>();
        services.AddScoped<Permissions.AccessOrphanSweep>();
        services.AddScoped<Import.TermRuleSetStore>();
        services.AddScoped<Import.VisibleProximitySearch>();
        services.Configure<Import.ImportLimitOptions>(
            configuration.GetSection(Import.ImportLimitOptions.SectionName));
        services.Configure<Surveys.SurveyUploadOptions>(
            configuration.GetSection(Surveys.SurveyUploadOptions.SectionName));
        services.Configure<Surveys.SurveyCompilerOptions>(
            configuration.GetSection(Surveys.SurveyCompilerOptions.SectionName));
        services.Configure<Pipelines.PipelineOptions>(
            configuration.GetSection(Pipelines.PipelineOptions.SectionName));
        services.Configure<Pipelines.Joins.PipelineJoinOptions>(
            configuration.GetSection(Pipelines.Joins.PipelineJoinOptions.SectionName));
        // Checked while starting: a number of scans at once that does not exist would otherwise be
        // taken for the nearest one that does, and nobody would hear of it.
        services.AddOptions<Scans.ScanOptions>()
            .Bind(configuration.GetSection(Scans.ScanOptions.SectionName))
            .Validate(o => o.RunsAtOnceIsUsable, Scans.ScanOptions.RunsAtOnceRefusal)
            .ValidateOnStart();
        services.Configure<Storage.StorageOptions>(
            configuration.GetSection(Storage.StorageOptions.SectionName));
        services.AddSingleton<Storage.VolumeSpace>();
        services.AddScoped<Storage.StorageFiguresService>();
        services.AddScoped<Storage.StorageAlerts>();
        services.AddScoped<Storage.StorageReportService>();
        services.AddScoped<Import.ImportCandidateService>();
        services.AddScoped<Import.ImportCommitService>();
        services.AddScoped<Import.DeviceSyncUndoService>();
        services.AddScoped<Import.UploadReviewService>();
        services.AddScoped<Import.PhotoCandidateService>();
        services.AddScoped<Import.PhotoCommitService>();
        services.AddScoped<Import.TripCsvFileReader>();
        services.AddScoped<Import.TripImportResolver>();
        services.AddScoped<Import.TripImportCommitService>();
        services.AddScoped<Import.SpeleolocArchiveReader>();
        services.AddScoped<Import.SpeleolocTripImportResolver>();
        services.AddScoped<Trips.TripRecordingConverter>();
        services.AddScoped<Import.SpeleolocTripImportCommitService>();

        // The Romanian community cave catalogue, which this installation reads and imports from.
        // Off unless an operator supplies a key, and absent rather than broken when they have not.
        //
        // The client is a singleton because it *is* the throttle: it holds the one gate every
        // outbound call to that catalogue passes through, so a second instance would be a second
        // allowance and the politeness this feature promises would quietly be per-caller. The
        // handler decompresses, because a cave description there can run to a megabyte of markup.
        services.Configure<Catalogue.SpeologieOptions>(
            configuration.GetSection(Catalogue.SpeologieOptions.SectionName));
        services.AddHttpClient(Catalogue.SpeologieClient.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            });
        services.AddSingleton<Catalogue.SpeologieClient>();
        services.AddScoped<Catalogue.SpeologieImportService>();

        // The international community cave database, which this installation asks for the number
        // it knows a cave by — and asks nothing else. Off unless an operator turns it on: it is
        // the one place a signed-in person's action causes a request to a service nobody here
        // controls, and an operator who has not opted in has not sent anything anywhere.
        //
        // A singleton for the same reason as the client above: it holds the one gate every
        // outbound call passes through, so a second instance would be a second allowance.
        services.Configure<Grottocenter.GrottocenterOptions>(
            configuration.GetSection(Grottocenter.GrottocenterOptions.SectionName));
        services.AddHttpClient(Grottocenter.GrottocenterClient.HttpClientName);
        services.AddSingleton<Grottocenter.GrottocenterClient>();

        // The neighbouring photo libraries: separate products, each with its own database, its own
        // storage and its own accounts, which this installation reads photographs' positions from
        // and proxies their pictures through. Neither is this application's archive, nothing is
        // filed into either, and nothing moves between them or between them and anything else. An
        // installation may run one, both or neither; each is off unless an operator supplies an
        // address and a credential, and absent rather than broken when they have not.
        //
        // Each client is a singleton for the opposite reason from the cave catalogue's above.
        // Nothing here is being rationed: these run on this host, in this deployment, on this
        // operator's own electricity, and spacing requests to them would slow this application's
        // map down for a politeness nobody is owed. There is deliberately no minimum interval
        // between calls and no serialising gate. They outlive a request because of what they hold,
        // and the two hold different things: one keeps the credential its pictures are served under,
        // and the other keeps every located photograph's position, because the library behind it
        // publishes no way to ask what is inside a rectangle and its whole located library is
        // therefore read in one answer and scanned in memory. Both keep the sticky flag that stops
        // asking a library for pictures once one answer suggested it cannot reach its own originals.
        //
        // The transports decompress because both a viewport's worth of positions and a whole
        // library's worth are very compressible JSON.
        services.Configure<PhotoLibraries.PhotoLibraryOptions>(
            configuration.GetSection(PhotoLibraries.PhotoLibraryOptions.SectionName));
        services.Configure<PhotoLibraries.ImmichOptions>(
            configuration.GetSection(PhotoLibraries.ImmichOptions.SectionName));
        services.Configure<PhotoLibraries.PhotoPrismOptions>(
            configuration.GetSection(PhotoLibraries.PhotoPrismOptions.SectionName));

        // Neither library's transport writes its outbound requests to the log. PhotoPrism takes its
        // picture credential as a segment of the picture's own address — the library offers no
        // header for it — so the standard "sending request to <address>" line would put a live credential, good for every
        // picture in the library, into every request log. The other library is treated the same
        // so that a credential added to its addresses later is not logged by default either.
        services.AddHttpClient(PhotoLibraries.ImmichClient.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            })
            .RemoveAllLoggers();
        services.AddHttpClient(PhotoLibraries.PhotoPrismClient.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            })
            .RemoveAllLoggers();

        // Each registered twice: once as itself, so a surface can name the product, and once behind
        // the shared contract, so everything above iterates over "the libraries this installation
        // has" and a further product joining is an addition rather than a rewrite. An installation
        // that configured neither still resolves both — they report themselves absent and open no
        // socket, which is what makes running one, both or none all supported installations.
        // The brake, resolved once for the whole installation rather than per caller: whether a
        // library is being used is a decision about this installation and not about whoever asked.
        services.AddSingleton<PhotoLibraries.IPhotoLibraryBrake, PhotoLibraries.StoredPhotoLibraryBrake>();
        services.AddSingleton<PhotoLibraries.ImmichClient>();
        services.AddSingleton<PhotoLibraries.IPhotoLibrary>(
            sp => sp.GetRequiredService<PhotoLibraries.ImmichClient>());
        services.AddSingleton<PhotoLibraries.PhotoPrismClient>();
        services.AddSingleton<PhotoLibraries.IPhotoLibrary>(
            sp => sp.GetRequiredService<PhotoLibraries.PhotoPrismClient>());
        services.AddScoped<Trips.TripTypeWriteService>();
        services.AddScoped<Trips.TripSectionWriter>();
        services.AddScoped<Trips.TripLogWriteService>();
        services.AddScoped<Documents.DocumentWriteService>();
        services.AddScoped<Documents.DocumentDeletionService>();
        services.AddScoped<Documents.DocumentTypeWriteService>();
        services.AddScoped<Features.FeatureTypeWriteService>();
        services.AddScoped<Documents.CabinetWriteService>();
        services.AddScoped<Documents.AlbumWriteService>();
        services.AddScoped<Documents.UploadAllowanceService>();
        services.AddScoped<Documents.UploadIngestService>();
        services.AddScoped<Documents.UploadBatchService>();
        services.AddScoped<Documents.BulkIngestRunner>();
        services.AddScoped<Documents.ServerDirectorySource>();

        services.AddScoped<Domain.Access.IAccessService, Permissions.AccessService>();
        services.AddScoped<Activity.ProtectedExactReads>();
        services.AddScoped<Permissions.FeatureProtection>();
        services.AddScoped<Permissions.AssociationDisclosure>();
        services.AddScoped<Permissions.PhotoPositionDisclosure>();
        services.AddScoped<Trips.DrawnPointDisclosure>();
        services.AddScoped<Permissions.PlacePointDisclosure>();
        services.AddScoped<Permissions.PlaceStationDisclosure>();
        services.AddScoped<RasterMaps.PlacePointStore>();
        services.AddScoped<PlaceStations.PlaceStationStore>();
        services.AddScoped<Permissions.FullAdminGuard>();
        services.AddScoped<Permissions.AccessExplainer>();

        // The filterable worlds, and the one registry everything asks. Registration order is the
        // order results are shown in, so it is the order a person reads them in rather than an
        // implementation detail. A world added here without a fixture fails the conformance suite.
        // Also by its own type: every other world with a position resolves its anchors through it.
        services.AddScoped<Filters.FeatureFilterWorld>();
        services.AddScoped<Filters.IFilterWorld>(sp => sp.GetRequiredService<Filters.FeatureFilterWorld>());
        services.AddScoped<Filters.IFilterWorld, Filters.TripLogFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.DocumentFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.MapViewFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.GeoreferencedMapFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.CabinetFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.SurveyModelFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.PhotographFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.GeofileFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.SavedFilterFilterWorld>();
        services.AddScoped<Filters.IFilterWorld, Filters.ChecklistFilterWorld>();
        services.AddScoped<Filters.FilterWorldRegistry>();
        services.AddScoped<Filters.SavedFilterReader>();
        services.AddScoped<Filters.SurfaceFilters>();

        return services;
    }

    /// <summary>
    /// Administrator-editable settings, the message templates, and the two delivery channels.
    /// </summary>
    /// <remarks>
    /// The senders are scoped because they read settings through the DbContext. Both fall back to
    /// writing messages to the log when nothing is configured, so an installation with no mail
    /// server and no SMS gateway still works end to end — every flow completes and the operator
    /// can read the links and codes out of the log.
    /// </remarks>
    public static IServiceCollection AddSilexGisMessaging(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddOptions<Sms.SmsGatewayOptions>().BindConfiguration(Sms.SmsGatewayOptions.SectionName);
        // Redirects are not followed: a gateway that answers "go over there" would otherwise
        // carry the request, its authorisation header included, to an address nobody checked.
        // No proxy either: the internal-address check runs on the connection the handler opens,
        // and through a proxy that is the proxy's address rather than the gateway's — so a public
        // proxy would carry a request to a private address straight past it.
        // No logging of the client's own either: many gateways take their key, the number and the
        // text in the address, and the standard "sending request to <address>" line would put all
        // three in the log.
        services.AddHttpClient(Sms.HttpSmsSender.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(sp => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = sp.GetRequiredService<IOptions<Sms.SmsGatewayOptions>>().Value.AllowInternalAddresses
                    ? null
                    : Net.PublicAddressConnector.ConnectAsync,
            })
            .RemoveAllLoggers();

        services.AddSingleton<SettingsSecrets>();
        services.AddScoped<SettingsSecretsUpgrade>();
        services.AddScoped<IAppSettingsService, AppSettingsService>();
        services.AddScoped<MessageTemplateStore>();

        services.AddScoped<LoggingEmailSender>();
        services.AddScoped<SmtpEmailSender>();
        services.AddScoped<IEmailSender>(sp => sp.GetRequiredService<SmtpEmailSender>());
        services.AddScoped<IEmailDelivery>(sp => sp.GetRequiredService<SmtpEmailSender>());

        services.AddScoped<HttpSmsSender>();
        services.AddScoped<ISmsSender>(sp => sp.GetRequiredService<HttpSmsSender>());
        services.AddScoped<ISmsDelivery>(sp => sp.GetRequiredService<HttpSmsSender>());

        services.AddScoped<IMessageDispatcher, MessageDispatcher>();

        return services;
    }

    /// <summary>
    /// Notification routing and delivery: the worker, its clock, and the opt-out tokens it
    /// puts in each message.
    /// </summary>
    /// <remarks>
    /// Deliberately not folded into <see cref="AddSilexGisMessaging"/>, which is called from the
    /// authentication setup — hanging a background sender off the auth wiring would be surprising.
    /// Messaging is the transport; this is the thing that decides what to put on it.
    /// </remarks>
    public static IServiceCollection AddSilexGisNotifications(this IServiceCollection services)
    {
        // The one clock this pipeline reads. Introduced narrowly rather than swept through the
        // solution: what it buys is a test able to assert that a failed send set the next attempt
        // to exactly the backoff ladder's value. It cannot move a claim — whether a row is due is
        // decided by the database's own now(), not by this.
        services.TryAddSingleton(TimeProvider.System);

        // The ways a notification can leave the system. One registration per transport, and the
        // router asks all of them — so a second channel is this list growing by a line, not a
        // branch appearing in the routing pass. In-app is deliberately not here: the notification
        // row's own existence is its in-app presence and nothing about it can fail.
        services.AddScoped<INotificationChannel, EmailNotificationChannel>();
        services.AddScoped<INotificationChannel, SmsNotificationChannel>();
        services.AddScoped<NotificationChannels>();

        services.AddScoped<NotificationOptOut>();
        services.AddScoped<NotificationDeliveryService>();

        // Reading a notification needs the reader's own account row for the language to
        // fall back to, which a feature slice may not touch — so the wording is written out
        // here, on its behalf.
        services.AddScoped<NotificationInboxRenderer>();
        services.AddHostedService<NotificationWorker>();
        return services;
    }

    /// <summary>
    /// File storage, vector format IO (GDAL), the processing-job worker, and the schedules that
    /// queue work for it.
    /// </summary>
    public static IServiceCollection AddSilexGisGeodata(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<FilesOptions>(configuration.GetSection(FilesOptions.SectionName));

        // Laying an office document out needs an office suite, which is a service of its own
        // and far more machinery than a small installation should have to run. It is optional,
        // off unless the operator deploys it, and the converter reports that plainly instead of
        // being absent from the container — so every caller can say "nothing here can do this"
        // rather than crash or stay silent.
        services.Configure<Documents.Conversion.ConversionOptions>(
            configuration.GetSection(Documents.Conversion.ConversionOptions.SectionName));
        services.AddHttpClient(Documents.Conversion.HttpDocumentConverter.HttpClientName);
        services.AddSingleton<Domain.Documents.IDocumentConverter,
            Documents.Conversion.HttpDocumentConverter>();

        services.AddSingleton<IFileStore, LocalFileStore>();
        services.AddSingleton<ThumbnailService>();
        services.AddSingleton<LocationFreeCopyService>();
        services.AddSingleton<PageRenderService>();
        services.AddSingleton<StoredContentRemover>();
        services.AddSingleton<IPhotoGeotagReader, MagickPhotoGeotagReader>();
        services.AddSingleton<IContentMetadataReader, ContentMetadataReader>();
        services.AddScoped<ContentIntake>();
        services.AddOptions<UploadedGeodataOptions>()
            .Bind(configuration.GetSection(UploadedGeodataOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<UploadedGeodataOptions>,
            UploadedGeodataOptionsValidator>();
        services.AddSingleton<IVectorIO, GdalVectorIO>();
        services.AddSingleton<RasterCogService>();
        services.AddOptions<GeoreferencedMapOptions>()
            .Bind(configuration.GetSection(GeoreferencedMapOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<GeoreferencedMapOptions>,
            GeoreferencedMapOptionsValidator>();
        services.AddSingleton<PdfSheetRenderService>();
        services.AddSingleton<MapWarpService>();
        services.AddScoped<MapSheetPublisher>();
        services.AddSingleton<Documents.ISpreadsheetWriter, Documents.XlsxSpreadsheetWriter>();
        services.AddSingleton<Documents.IDocumentWriter, Documents.DocxDocumentWriter>();
        services.Configure<Documents.ReportOptions>(
            configuration.GetSection(Documents.ReportOptions.SectionName));
        services.AddSingleton<Documents.WriteUpPdfConverter>();

        // Readers of stored files' text layers. Stateless, so one of each serves everything;
        // the selector is what turns a stored format into the reader that understands it.
        // First, so that the format this application writes is claimed by the reader that
        // understands it whatever any later reader's media-type test grows to accept.
        services.AddSingleton<Documents.Extraction.ITextExtractor,
            Documents.Extraction.AnnotatedTextExtractor>();
        services.AddSingleton<Documents.Extraction.ITextExtractor,
            Documents.Extraction.PlainTextExtractor>();
        services.AddSingleton<Documents.Extraction.ITextExtractor,
            Documents.Extraction.OpenDocumentTextExtractor>();
        services.AddSingleton<Documents.Extraction.ITextExtractor,
            Documents.Extraction.RichTextExtractor>();
        services.AddSingleton<Documents.Extraction.ITextExtractor,
            Documents.Extraction.PdfTextExtractor>();
        services.AddSingleton<Documents.Extraction.ITextExtractor,
            Documents.Extraction.OfficeOpenXmlTextExtractor>();
        services.AddSingleton<Documents.Extraction.ITextExtractor,
            Documents.Extraction.LegacyOfficeTextExtractor>();
        services.AddSingleton<Documents.Extraction.TextExtractorSelector>();

        services.AddScoped<Documents.AnnotatedTextService>();

        services.AddScoped<IProcessingJobHandler, GeofileImportHandler>();
        services.AddScoped<IProcessingJobHandler, RasterCogHandler>();
        services.AddScoped<IProcessingJobHandler, MapSheetRenderHandler>();
        services.AddScoped<IProcessingJobHandler, MapPlacementWarpHandler>();
        services.AddScoped<IProcessingJobHandler, SurveyMeshHandler>();
        services.AddScoped<IProcessingJobHandler, ScanComparisonHandler>();
        services.AddScoped<IProcessingJobHandler, ReleaseScanComparisonHandler>();
        services.AddScoped<IProcessingJobHandler, SurveyGraphHandler>();
        services.AddScoped<IProcessingJobHandler, SurveyReadingBackfillHandler>();
        services.AddScoped<IProcessingJobHandler, SurveyLegDatesBackfillHandler>();
        services.AddScoped<IProcessingJobHandler, SurveyCompilationHandler>();
        services.AddSingleton<Pipelines.GitRemote>();
        services.AddScoped<IProcessingJobHandler, Pipelines.PipelinePollHandler>();
        services.AddScoped<Pipelines.PipelineOwnerFitness>();

        // The step engine: its catalogue of step types, the store of what steps make, the plan
        // source, the runners and the steps that run inside the application, and the handlers of
        // its two job kinds. Which runner a step goes to is the router's to say.
        services.AddSingleton<SilexGis.Domain.Pipelines.IStepCatalogue, SilexGis.Domain.Pipelines.PipelineStepCatalogue>();
        services.AddSingleton(sp => new Pipelines.Store.PipelineArtefactStore(
            sp.GetRequiredService<IOptions<Pipelines.PipelineOptions>>().Value.StoreRoot(
                sp.GetRequiredService<IOptions<FilesOptions>>().Value.Root)));
        services.AddScoped<Pipelines.Engine.IRunPlanSource, Pipelines.Planning.PipelineDefinitionReader>();
        services.AddScoped<Pipelines.Planning.PipelineTemplateStore>();
        services.AddSingleton<SilexGis.Domain.Pipelines.IStepRunner, Pipelines.Runners.InProcessStepRunner>();
        services.AddSingleton<SilexGis.Domain.Pipelines.IStepRunner, Pipelines.Runners.TherionCompileStepRunner>();
        services.AddSingleton<Pipelines.Engine.StepRouter>();
        services.AddScoped<Pipelines.Engine.IApiStep, Pipelines.Steps.GitFetchStep>();
        services.AddScoped<Pipelines.Engine.IApiStep, Pipelines.Steps.ReleaseRecordStep>();
        services.AddScoped<Pipelines.Engine.IApiStep, Pipelines.Steps.TherionInputsStep>();
        services.AddSingleton<Pipelines.PipelineTelemetry>();
        services.AddScoped<Pipelines.Engine.IApiStep, Pipelines.Steps.JoinApplyStep>();
        services.AddScoped<Pipelines.Engine.IApiStep, Pipelines.Steps.QualityCheckStep>();
        services.AddScoped<Pipelines.Engine.IApiStep, Pipelines.Steps.FilesBundleStep>();
        services.AddScoped<Pipelines.Engine.IApiStep, Pipelines.Steps.SurveyLoopsStep>();
        services.AddScoped<Pipelines.Shell.ShellGate>();
        services.AddScoped<Pipelines.Engine.IApiStep, Pipelines.Shell.RunShellStep>();
        services.AddScoped<Pipelines.Steps.ICheckReader, Pipelines.Steps.TherionLogCheckReader>();
        services.AddScoped<Pipelines.Steps.ICheckReader, Pipelines.Steps.SurveyModelCheckReader>();
        services.AddScoped<Pipelines.Engine.PipelineEngine>();
        services.AddScoped<Pipelines.Engine.StepSeat>();
        services.AddScoped<IProcessingJobHandler, Pipelines.Engine.PipelineStepJobHandler>();
        services.AddScoped<Pipelines.Store.PipelineStoreCaps>();
        services.AddScoped<Pipelines.Store.PipelineProjectStoreAlerts>();
        services.AddScoped<Pipelines.PipelineAudience>();
        services.AddScoped<IProcessingJobHandler, Pipelines.Engine.PipelineRetentionHandler>();

        // Publishing a release into its caves: one registration per part, each in a file of its own.
        services.AddPipelinePublishingRights().AddPipelinePublishingEngine().AddPipelinePublishingGeodata();
        services.AddPipelineData();
        services.AddPipelineEvents();
        services.AddPipelineSharing();
        services.AddPipelineWorkers();
        services.AddPipelineJoins();

        // The installation's own git server, off unless switched on: one registration per part, each
        // in a file of its own.
        services.AddGitServer().AddGitServerAccounts().AddGitServerRepositories();
        services.AddScoped<IProcessingJobHandler, PhotoGeoBackfillHandler>();
        services.AddScoped<IProcessingJobHandler, AccountDataExportHandler>();
        services.AddScoped<IProcessingJobHandler, FeatureIntegrityVerifyHandler>();
        services.AddScoped<IProcessingJobHandler, Storage.StorageCheckHandler>();
        services.AddScoped<IProcessingJobHandler, Storage.StorageReportHandler>();
        services.AddScoped<IProcessingJobHandler, TextExtractionHandler>();
        services.AddScoped<IProcessingJobHandler, TextExtractionBackfillHandler>();
        services.AddScoped<IProcessingJobHandler, AccessHistoryPruneHandler>();
        services.AddScoped<IProcessingJobHandler, Activity.ActivityLogPruneHandler>();
        services.AddScoped<IProcessingJobHandler, DocumentConversionHandler>();
        services.AddScoped<IProcessingJobHandler, DocumentConversionBackfillHandler>();
        services.AddScoped<IProcessingJobHandler, ArchiveExpansionHandler>();
        services.AddScoped<IProcessingJobHandler, DirectoryImportHandler>();
        services.AddScoped<IProcessingJobHandler, ImportCommitHandler>();
        services.AddScoped<IProcessingJobHandler, UploadSessionSweepHandler>();
        services.AddScoped<Surveys.SurveyModelFiles>();
        services.AddScoped<Surveys.SurveyUploadArtefactStore>();
        services.AddScoped<IProcessingJobHandler, SurveyUploadPipelineHandler>();
        services.AddScoped<IProcessingJobHandler, PointCloudPipelineHandler>();
        services.AddSingleton<Scans.ScanWorkerHandoff>();
        services.AddScoped<Scans.ScanStepRuns>();
        Karstnet.KarstnetRegistration.AddKarstnet(services, configuration);
        services.AddScoped<Scans.PointCloudProcessing>();
        services.AddScoped<Scans.ScanSurfaceSaving>();
        services.AddScoped<Scans.ScanStepParameterSchemas>();
        services.AddScoped<Scans.ProcessingProfileResolver>();
        services.AddScoped<IProcessingJobHandler, SurveyUploadSweepHandler>();
        Surveys.SurveyCompilerRegistration.AddSurveyCompiler(services, configuration);

        Analysis.WhiteboxRegistration.AddWhiteboxTools(services, configuration);

        services.AddScoped<IProcessingJobHandler, DocumentPurgeHandler>();
        services.AddScoped<IProcessingJobHandler, CavingGroupAnnouncementHandler>();

        // The terrain chain: the handler that walks a build through the steps, and the directories
        // it works in. The steps themselves are registered as each is built — the walk runs the
        // ones that are there, in order, and stops at the first one nothing implements yet.
        services.Configure<Terrain.TerrainBuildOptions>(
            configuration.GetSection(Terrain.TerrainBuildOptions.SectionName));
        services.AddSingleton<Terrain.TerrainWorkspace>();
        services.AddSingleton<Terrain.TerrainUploads>();
        services.AddScoped<IProcessingJobHandler, TerrainBuildHandler>();
        services.AddScoped<IProcessingJobHandler, TerrainUploadSweepHandler>();

        // The installation's own basemap: the directory it is kept in, the download that cuts a
        // region of a planet build into it, and the list of builds offered. The source's address is
        // configuration; nothing an administrator types becomes an address.
        services.Configure<Basemap.BasemapOptions>(configuration.GetSection(Basemap.BasemapOptions.SectionName));
        services.AddSingleton<Basemap.BasemapStore>();
        services.AddSingleton<Basemap.BasemapCancellation>();
        services.AddSingleton<Basemap.IBasemapExtractor, Basemap.PmtilesCliExtractor>();
        // The list's address is whatever the operator names, a mirror whose address carries its own
        // key included, so the client does not write it to the log.
        services.AddHttpClient(Basemap.ProtomapsBuildList.HttpClientName).RemoveAllLoggers();
        services.AddSingleton<Basemap.IBasemapBuilds, Basemap.ProtomapsBuildList>();
        services.AddScoped<IProcessingJobHandler, BasemapExtractHandler>();
        services.AddHostedService<Basemap.BasemapFirstDownload>();

        // Obtaining the rasters: a client for the open elevation dataset, and the step that copies
        // in what was downloaded or uploaded and lists what a directory the operator named holds —
        // those are read where they are, never copied — plus the one answer every later step asks
        // for "which rasters is this build made from". Scoped because the directory check reads
        // the operator's list as it stands at that moment.
        services.AddHttpClient(Terrain.CopernicusFetcher.HttpClientName);
        services.AddScoped<Terrain.CopernicusFetcher>();
        services.AddScoped<Terrain.TerrainInPlaceSources>();
        services.AddScoped<Terrain.TerrainPreparedSet>();
        services.AddScoped<Terrain.ITerrainPhase, Terrain.TerrainFetchPhase>();

        // Turning those rasters into the one form everything after them reads. Stateless and holding
        // nothing between calls, so one instance serves whoever asks. The step is registered after
        // the one that obtains the rasters because the walk takes the first implementation claiming
        // a given step, so registration order is what decides which one that is.
        services.AddSingleton<Domain.Terrain.ITerrainRasterPreparer, Terrain.GdalTerrainRasterPreparer>();
        services.AddScoped<Terrain.ITerrainPhase, Terrain.TerrainPreparePhase>();

        // Reading heights back out of those rasters. One instance for the application: it keeps
        // datasets open behind a gate only one caller holds at a time, because the raster library's
        // handles fault the whole process rather than throwing when two threads touch one, and
        // reopening a file per point would spend a profile's whole request in header reads.
        // The computed pictures (steepness, facing) are read through the same object: it owns the one
        // gate, and a second reader with a gate of its own would let two threads into the library.
        services.AddSingleton<Terrain.GdalDemSampler>();
        services.AddSingleton<Domain.Terrain.IDemSampleService>(sp => sp.GetRequiredService<Terrain.GdalDemSampler>());
        services.AddSingleton<Domain.Terrain.IDerivativeSampleService>(sp => sp.GetRequiredService<Terrain.GdalDemSampler>());

        // Drawing the ground from those rasters: shaded relief, steepness, facing and the rest. One
        // instance, because it holds nothing between calls — but note that it does not serialise
        // them either, and the raster library's handles fault the whole process rather than throwing
        // when two threads touch one, so whatever drives it either takes one piece of work at a time
        // or holds a gate of its own.
        services.AddSingleton<Domain.Terrain.ITerrainDerivativeComputer, Terrain.GdalDemDerivatives>();
        services.AddSingleton<Terrain.TerrainLandforms>();

        // What ground each of a build's prepared rasters covers, described once and kept beside the
        // build. Scoped because it reads and writes rows.
        services.AddScoped<Terrain.TerrainRasterIndex>();

        // The register of pictures drawn from those rasters, and the job that draws them. Both
        // scoped because they read and write rows; the job kind runs on the terrain worker, which is
        // what keeps a picture from being drawn from rasters a build is in the middle of rewriting.
        services.AddScoped<Terrain.TerrainDerivativeCatalogue>();
        services.AddScoped<Analysis.CavePotentialEvidenceBuilder>();
        services.AddSingleton<Analysis.CavePotentialRasterWriter>();
        services.AddScoped<Analysis.CavePotentialResultAccess>();
        services.AddScoped<IProcessingJobHandler, CavePotentialRunHandler>();
        services.AddSingleton<Terrain.TerrainAreaElevation>();
        services.AddScoped<Terrain.TerrainFlowAnalysis>();
        services.AddScoped<Terrain.TerrainFlowResultAccess>();
        services.AddScoped<IProcessingJobHandler, TerrainFlowRunHandler>();
        services.AddScoped<TerrainSearches.GroundFilling>();
        services.AddScoped<TerrainSearches.TerrainCandidateFinder>();
        services.AddScoped<TerrainSearches.TerrainCandidateDecisions>();
        services.AddScoped<IProcessingJobHandler, TerrainSearchHandler>();
        services.AddScoped<IProcessingJobHandler, TerrainDerivativeHandler>();

        // Turning those rasters into tiles. The program that does that is a command-line tool, run
        // by a service of its own that this application never speaks to directly — the two meet on
        // a directory they share — and that service is optional. So the step is registered whether
        // or not anything is deployed to answer it, and says plainly when nothing is: a step left
        // out of the container instead makes every build stop at the one before it and report
        // success, having made nothing.
        services.AddScoped<Terrain.ITerrainPhase, Terrain.TerrainBakePhase>();

        // Reading the tiles back before anything is allowed to believe in them. Every way a pyramid
        // can be wrong is silent — a damaged tile, a level advertised and empty, tiles held and
        // advertised nowhere all end up drawing plausible ground at the wrong height with no error
        // anywhere — so this step is not optional and is never skipped.
        services.AddScoped<Terrain.ITerrainPhase, Terrain.TerrainValidatePhase>();

        // Moving the checked pyramid to where it is served from, in one rename, into an address of
        // this build's own. Registered last because the walk runs the steps in order and stops at
        // the first one nothing implements: without it a build ends as a success whose tiles sit in
        // a directory nothing serves.
        services.AddScoped<Terrain.ITerrainPhase, Terrain.TerrainPublishPhase>();

        // How a running job says how far it has got, and the clock its retry delays are set by.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IJobProgress, JobProgress>();
        services.AddHostedService<ProcessingJobWorker>();

        // Terrain builds are claimed by a worker of their own against the same table. A worker
        // takes one job at a time with no time limit, and a build runs for minutes to hours, so on
        // the general worker one build would hold up every conversion, reading and sweep behind it
        // for its whole duration.
        services.AddHostedService<TerrainProcessingJobWorker>();
        services.AddHostedService<Karstnet.KarstnetJobWorker>();

        // Scans have a worker of their own too: a run waits for hours on a program outside this
        // process, and neither terrain nor imports have to wait for that.
        // As many as may ever run at once; the claim holds them to the setting. A factory each,
        // because AddHostedService adds a type once however often it is called.
        for (var i = 0; i < Scans.ScanOptions.MostRunsAtOnce; i++)
        {
            services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService, Scans.ScanJobWorker>(
                sp => ActivatorUtilities.CreateInstance<Scans.ScanJobWorker>(sp));
        }

        // Render jobs are claimed by render nodes over HTTP — machines the operator runs a render
        // worker on — and by no worker of this process. Their lane is looked after by a sweep of
        // its own: leases that ran out, renders stopped while nobody was there, films past keeping.
        services.Configure<Rendering.RenderNodeOptions>(configuration.GetSection(Rendering.RenderNodeOptions.SectionName));
        services.AddScoped<Rendering.RenderNodeQueue>();
        services.AddScoped<Rendering.FlybyRenders>();
        services.AddHostedService<Rendering.RenderNodeSweeper>();
        services.AddHostedService<UploadSessionScheduler>();
        services.AddHostedService<SurveyUploadSweepScheduler>();
        services.AddHostedService<TerrainUploadSweepScheduler>();

        services.Configure<DocumentRetentionOptions>(
            configuration.GetSection(DocumentRetentionOptions.SectionName));
        services.AddHostedService<DocumentPurgeScheduler>();

        services.Configure<FeatureIntegrityOptions>(
            configuration.GetSection(FeatureIntegrityOptions.SectionName));
        services.AddHostedService<FeatureIntegrityScheduler>();
        services.AddHostedService<Storage.StorageCheckScheduler>();
        services.AddHostedService<Storage.StorageReportScheduler>();

        services.Configure<AccessHistoryOptions>(
            configuration.GetSection(AccessHistoryOptions.SectionName));
        services.AddScoped<FileAccessRecorder>();
        services.AddHostedService<AccessHistoryScheduler>();
        services.AddHostedService<Pipelines.PipelineScheduler>();
        // As many step workers as the setting asks for, each one serial loop. A factory per index,
        // because AddHostedService adds a type once however often it is called; the index is copied
        // inside the loop, or every worker would be handed the last one.
        var stepWorkers = (configuration.GetSection(Pipelines.PipelineOptions.SectionName).Get<Pipelines.PipelineOptions>()
            ?? new Pipelines.PipelineOptions()).EffectiveStepWorkers;
        for (var i = 0; i < stepWorkers; i++)
        {
            var index = i;
            services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService, Pipelines.Engine.PipelineStepWorker>(
                sp => ActivatorUtilities.CreateInstance<Pipelines.Engine.PipelineStepWorker>(sp, index));
        }

        // The activity log: switches read on every request, a queue a request hands its act to, and
        // the one writer per node that empties it.
        services.Configure<SilexGis.Infrastructure.Activity.ActivityLogOptions>(
            configuration.GetSection(SilexGis.Infrastructure.Activity.ActivityLogOptions.SectionName));
        services.AddSingleton<SilexGis.Infrastructure.Activity.ActivitySwitches>();
        services.AddSingleton<SilexGis.Infrastructure.Activity.ActivityQueue>();
        services.AddHostedService<SilexGis.Infrastructure.Activity.ActivityWriter>();
        services.AddHostedService<SilexGis.Infrastructure.Activity.ActivityLogPruneScheduler>();

        services.Configure<TripCalloutOptions>(
            configuration.GetSection(TripCalloutOptions.SectionName));
        services.AddScoped<IProcessingJobHandler, TripCalloutSweepHandler>();
        services.AddHostedService<TripCalloutScheduler>();

        services.Configure<TripRetentionOptions>(
            configuration.GetSection(TripRetentionOptions.SectionName));
        services.AddScoped<IProcessingJobHandler, TripPurgeHandler>();
        services.Configure<FeatureRetentionOptions>(
            configuration.GetSection(FeatureRetentionOptions.SectionName));
        services.AddScoped<Features.FeatureRetention>();
        services.AddScoped<IProcessingJobHandler, FeaturePurgeHandler>();
        services.AddScoped<IProcessingJobHandler, TripRecordingConvertHandler>();

        // The administrators' test-data generator: both halves of its switch, the run and its removal.
        services.AddOptions<TestData.TestDataOptions>().BindConfiguration(TestData.TestDataOptions.SectionName);
        services.AddScoped<TestData.TestDataAvailability>();
        services.AddScoped<TestData.TestDataService>();
        services.AddSingleton<TestData.TestDataRunner>();
        services.AddSingleton<TestData.TestDataRemoval>();
        services.AddScoped<TestData.TestDataAccountPassword>();
        services.AddScoped<IProcessingJobHandler, TestDataGenerateHandler>();
        services.AddScoped<IProcessingJobHandler, TestDataRemoveHandler>();
        services.AddHostedService<TripPurgeScheduler>();
        services.AddHostedService<FeaturePurgeScheduler>();
        return services;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Frozen;

namespace SilexGis.Api.ActivityLog;

/// <summary>What kind of act a route is, for the activity log.</summary>
public enum ActivityRouteClass
{
    /// <summary>A read. Not kept: reads are what the browser reports as pages opened.</summary>
    Read,

    /// <summary>A route that changes something — every route that is not a GET, unless named below.</summary>
    Changing,

    /// <summary>Not a GET, but only reads: a preview, a query sent as a body, a measurement.</summary>
    ReadShaped,

    /// <summary>Never kept: the machinery of other acts, or so frequent it would bury them.</summary>
    Noise,

    /// <summary>Takes data out of the installation as a file.</summary>
    Export,

    /// <summary>A read of something whose readership is itself worth knowing.</summary>
    Sensitive,

    /// <summary>Signing in and out, which the sign-in code records itself, with what it knows.</summary>
    SignIn,
}

/// <summary>
/// The routes that are not what their method suggests, by operation name. Every route left out
/// is a read when it is a GET and a change otherwise, so a new route is kept as a change until
/// somebody decides it is something else — the safe way round for a log of what people did.
/// </summary>
/// <remarks>
/// By operation name rather than by address because the name is what the contract tests pin and
/// the generated clients call, and it does not move when a path is tidied. A name here that no
/// route has any more fails the activity tests, so the list cannot rot silently.
/// </remarks>
public static class ActivityRoutes
{
    private static readonly FrozenDictionary<string, ActivityRouteClass> Named = new Dictionary<string, ActivityRouteClass>
    {
        // Bodies that ask a question rather than change an answer.
        ["filterQuery"] = ActivityRouteClass.ReadShaped,
        ["filterResolve"] = ActivityRouteClass.ReadShaped,
        ["terrainProbeProbe"] = ActivityRouteClass.ReadShaped,
        ["terrainProbeProbeFeatures"] = ActivityRouteClass.ReadShaped,
        ["terrainProfileProfile"] = ActivityRouteClass.ReadShaped,
        ["basemapEstimate"] = ActivityRouteClass.ReadShaped,
        ["caveExternalIdLookup"] = ActivityRouteClass.ReadShaped,
        ["stagedImportPreview"] = ActivityRouteClass.ReadShaped,
        ["photoImportPreview"] = ActivityRouteClass.ReadShaped,
        ["tripImportPreview"] = ActivityRouteClass.ReadShaped,
        ["speleolocImportPreview"] = ActivityRouteClass.ReadShaped,
        ["previewTripRecordingImport"] = ActivityRouteClass.ReadShaped,
        ["georeferencedMapSheetPreview"] = ActivityRouteClass.ReadShaped,
        ["tripTrackingResolveDepth"] = ActivityRouteClass.ReadShaped,
        ["trackingCsvImportPreview"] = ActivityRouteClass.ReadShaped,
        ["permissionGroupPreview"] = ActivityRouteClass.ReadShaped,
        ["karstLinkExportPreview"] = ActivityRouteClass.ReadShaped,
        ["syncFileLinks"] = ActivityRouteClass.ReadShaped,

        // The parts of an act that is kept as a whole, and the chatter around the screen.
        ["mePreferenceMerge"] = ActivityRouteClass.Noise,
        ["clientErrorReport"] = ActivityRouteClass.Noise,
        ["notificationInboxMarkRead"] = ActivityRouteClass.Noise,
        ["notificationInboxMarkAllRead"] = ActivityRouteClass.Noise,
        ["fileAppendChunk"] = ActivityRouteClass.Noise,
        ["putSurveyUploadFile"] = ActivityRouteClass.Noise,
        ["putSurveyUploadExternalOutput"] = ActivityRouteClass.Noise,
        // A render node is a machine working through a queue, not a person.
        ["renderNodeClaim"] = ActivityRouteClass.Noise,
        ["renderNodeHeartbeat"] = ActivityRouteClass.Noise,
        ["renderNodePutFile"] = ActivityRouteClass.Noise,
        ["renderNodeComplete"] = ActivityRouteClass.Noise,
        ["renderNodeFail"] = ActivityRouteClass.Noise,
        ["renderNodeBundle"] = ActivityRouteClass.Noise,

        // Files out of the installation.
        ["exportExportCaves"] = ActivityRouteClass.Export,
        ["exportExportFeatures"] = ActivityRouteClass.Export,
        ["exportExportGeofileList"] = ActivityRouteClass.Export,
        ["exportExportGeofile"] = ActivityRouteClass.Export,
        ["karstLinkExportExport"] = ActivityRouteClass.Export,
        ["trackingCsvImportExport"] = ActivityRouteClass.Export,
        ["meDataExportDownload"] = ActivityRouteClass.Export,
        ["areaKarstStatisticsAreaStatisticsCsv"] = ActivityRouteClass.Export,
        ["termRuleExport"] = ActivityRouteClass.Export,
        ["georeferencedMapSheetExportAnnotation"] = ActivityRouteClass.Export,
        ["tripLogExport"] = ActivityRouteClass.Export,
        ["tripReportDownload"] = ActivityRouteClass.Export,
        ["tripReportDownloadWithMap"] = ActivityRouteClass.Export,
        ["expeditionReportDownload"] = ActivityRouteClass.Export,
        ["tripStatisticsExportCaver"] = ActivityRouteClass.Export,
        ["tripStatisticsExportCave"] = ActivityRouteClass.Export,
        ["tripStatisticsExportCavingGroup"] = ActivityRouteClass.Export,
        ["tripStatisticsExportExpedition"] = ActivityRouteClass.Export,
        ["registryStatisticsExportDistribution"] = ActivityRouteClass.Export,
        ["registryStatisticsExportCorrelation"] = ActivityRouteClass.Export,
        ["registryStatisticsExportRegions"] = ActivityRouteClass.Export,
        ["syncDownload"] = ActivityRouteClass.Export,
        ["getSurveyUploadExternalBundle"] = ActivityRouteClass.Export,
        ["surveyUploadGeodata"] = ActivityRouteClass.Export,
        ["processingProfileTransferExport"] = ActivityRouteClass.Export,
        ["flybyBlenderBundleDownload"] = ActivityRouteClass.Export,

        // Reads of who did and read what.
        ["auditList"] = ActivityRouteClass.Sensitive,
        ["accessHistoryForDocument"] = ActivityRouteClass.Sensitive,

        // Recorded by the sign-in code itself, which knows what the address alone does not.
        ["authLogin"] = ActivityRouteClass.SignIn,
        ["authLogout"] = ActivityRouteClass.SignIn,
        ["twoFactorChallengeSend"] = ActivityRouteClass.SignIn,
        ["twoFactorChallengeVerify"] = ActivityRouteClass.SignIn,
        ["connectExchange"] = ActivityRouteClass.SignIn,
        ["connectAuthorizeGet"] = ActivityRouteClass.SignIn,
        ["connectAuthorizePost"] = ActivityRouteClass.SignIn,
        ["connectLogoutGet"] = ActivityRouteClass.SignIn,
        ["connectLogoutPost"] = ActivityRouteClass.SignIn,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Every operation named here, for the test that holds the list to the routes.</summary>
    public static IReadOnlyCollection<string> NamedOperations => Named.Keys;

    public static ActivityRouteClass ClassOf(string operation, string method) =>
        Named.TryGetValue(operation, out var named) ? named
        : HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) ? ActivityRouteClass.Read
        : ActivityRouteClass.Changing;
}

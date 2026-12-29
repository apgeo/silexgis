// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>
/// The stable codes of what leaves a linked repository: its public shares, its messages to outside
/// addresses, and the reading and binding of its survey data. Each has its sentence in both languages
/// on the client; renaming one breaks that pairing. The refusals a route shares with publishing —
/// the Publish right among them — keep their own codes.
/// </summary>
public static class DataOutCodes
{
    /// <summary>Public shares of a repository's published files.</summary>
    public static class Share
    {
        /// <summary>The one answer of a public route that refuses, whatever the reason.</summary>
        public const string NotFound = "pipeline_share.not_found";
        public const string SwitchedOff = "pipeline_share.switched_off";
        public const string CaveProtected = "pipeline_share.cave_protected";

        /// <summary>A cave the repository covers is in the bin or no longer exists.</summary>
        public const string CaveGone = "pipeline_share.cave_gone";

        /// <summary>The protected caves the request names are not the ones there are now.</summary>
        public const string ProtectedCavesChanged = "pipeline_share.protected_caves_changed";
        public const string CaveShareRequired = "pipeline_share.cave_share_required";
        public const string AutomaticPublishing = "pipeline_share.automatic_publishing";
        public const string CavesChanged = "pipeline_share.caves_changed";
        public const string ItemNotPublished = "pipeline_share.item_not_published";
        public const string ItemNotShareable = "pipeline_share.item_not_shareable";
        public const string ExpiryInvalid = "pipeline_share.expiry_invalid";
        public const string AcknowledgementRequired = "pipeline_share.acknowledgement_required";
        public const string Closed = "pipeline_share.closed";

        /// <summary>The version a share was made for is not changed afterwards.</summary>
        public const string VersionFixed = "pipeline_share.version_fixed";

        /// <summary>The publication asked for is not one a share can be fixed to.</summary>
        public const string VersionNotAvailable = "pipeline_share.version_not_available";
        public const string NotOpenable = "pipeline_share.not_openable";

        /// <summary>An opening that named a share or files other than the ones there now.</summary>
        public const string ChangedSinceSeen = "pipeline_share.changed_since_seen";
    }

    /// <summary>Outside addresses and the delivery of messages to them.</summary>
    public static class Webhook
    {
        public const string NotFound = "pipeline_webhook.not_found";
        public const string KeyTaken = "pipeline_webhook.key_taken";
        public const string Inactive = "pipeline_webhook.inactive";
        public const string AddressInvalid = "pipeline_webhook.address_invalid";
        public const string AddressInternal = "pipeline_webhook.address_internal";
        public const string ScopeInvalid = "pipeline_webhook.scope_invalid";
        public const string CheckTooSoon = "pipeline_webhook.check_too_soon";

        // Why a delivery ended as it did, or why its address stopped by itself.
        public const string CaveProtected = "pipeline_webhook.cave_protected";
        public const string Paused = "pipeline_webhook.paused";
        public const string SecretUnreadable = "pipeline_webhook.secret_unreadable";
        public const string Redirect = "pipeline_webhook.redirect";
        public const string Gone = "pipeline_webhook.gone";
        public const string Tls = "pipeline_webhook.tls";
        public const string Timeout = "pipeline_webhook.timeout";
        public const string Connect = "pipeline_webhook.connect";
        public const string Dns = "pipeline_webhook.dns";

        /// <summary>An answer's status, as the code of a failure: this, then the status's number.</summary>
        public const string HttpStatusPrefix = "pipeline_webhook.http_";

        /// <summary>The code of a failure that was an answer with <paramref name="status"/>.</summary>
        public static string Http(int status) => HttpStatusPrefix + status.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The reading of a repository's survey data and the acts that bind it.</summary>
    public static class Data
    {
        public const string NotFound = "pipeline_data.not_found";
        public const string KindRequired = "pipeline_data.kind_required";
        public const string RightRequired = "pipeline_data.right_required";
        public const string NothingPublished = "pipeline_data.nothing_published";
        public const string NoModel = "pipeline_data.no_model";
        public const string NotAsked = "pipeline_data.not_asked";
        public const string NotAllowed = "pipeline_data.not_allowed";
        public const string StateChanged = "pipeline_data.state_changed";
        public const string PersonExists = "pipeline_data.person_exists";
        public const string TripNotOfCave = "pipeline_data.trip_not_of_cave";
        public const string NotGeoreferenced = "pipeline_data.not_georeferenced";
        public const string PositionImplausible = "pipeline_data.position_implausible";
        public const string StationGone = "pipeline_data.station_gone";
        public const string WrongCave = "pipeline_data.wrong_cave";

        /// <summary>The drawing names no station of the model near the continuation, so it has no place to be added at.</summary>
        public const string NoStation = "pipeline_data.no_station";
        public const string NameNotAPerson = "pipeline_data.name_not_a_person";

        // Why a reading of the export failed.
        public const string ExportUnreadable = "pipeline_data.export_unreadable";
        public const string ExportTooLarge = "pipeline_data.export_too_large";
        public const string ExportTooSlow = "pipeline_data.export_too_slow";
        public const string ExportEmpty = "pipeline_data.export_empty";
        public const string FilesGone = "pipeline_data.files_gone";
        public const string ReadFailed = "pipeline_data.read_failed";

        // Why the list of continuations drawn on the maps was not read; the export's reading stands.
        public const string DrawnTooLarge = "pipeline_data.drawn_too_large";
        public const string DrawnUnreadable = "pipeline_data.drawn_unreadable";
    }
}

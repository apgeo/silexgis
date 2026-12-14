// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Activity;

/// <summary>What kind of act an activity row records. Stored as smallint; append-only.</summary>
public enum ActivityKind : short
{
    /// <summary>A call that changed something; its changes are in the history under its change set.</summary>
    Action = 0,
    SignedIn = 1,
    SignInFailed = 2,
    SignedOut = 3,
    Export = 4,

    /// <summary>A call refused for lack of permission or for asking too often.</summary>
    Refused = 5,

    /// <summary>A call the server could not complete.</summary>
    Failed = 6,
    Job = 7,
    BrowserError = 8,
    PageOpened = 9,
    SensitiveRead = 10,

    /// <summary>A public or shared page opened, by a visitor or a signed-in account.</summary>
    Visit = 11,
    Search = 12,
}

/// <summary>Which program made the request. Stored as smallint; append-only.</summary>
public enum ActivityClient : short
{
    Web = 0,
    SpeleoLoc = 1,
    TopoDroid = 2,

    /// <summary>A device using a personal access key, when it does not say which app it is.</summary>
    AccessKey = 3,

    /// <summary>The application itself: a background job or a scheduled pass.</summary>
    Server = 4,
    Other = 5,
}

/// <summary>The kind of device a browser reports. Stored as smallint; append-only.</summary>
public enum ActivityDeviceClass : short
{
    Desktop = 0,
    Phone = 1,
    Tablet = 2,
    Other = 3,
}

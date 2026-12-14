// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Activity;

/// <summary>What a browser says about itself, reduced to the few words a log reader needs.</summary>
public sealed record UserAgentFacts(string? Browser, string? BrowserVersion, string? Os, ActivityDeviceClass DeviceClass);

/// <summary>
/// Reads a User-Agent header into a browser, its major version, an operating system and a kind of
/// device. Deliberately small: the activity log wants "Firefox 133 on Windows, a desktop", not a
/// device database, and a list of a dozen known shapes ages more gracefully than a package of
/// thousands that has to be kept current. Anything it does not know is named "Other".
/// </summary>
public static class UserAgentReader
{
    // Order matters: browsers built on another one name it too (Edge and Opera say Chrome, Chrome
    // says Safari), so the more particular names are asked first.
    private static readonly (string Token, string Name)[] Browsers =
    [
        ("Edg/", "Edge"),
        ("EdgA/", "Edge"),
        ("EdgiOS/", "Edge"),
        ("OPR/", "Opera"),
        ("SamsungBrowser/", "Samsung Internet"),
        ("YaBrowser/", "Yandex"),
        ("Vivaldi/", "Vivaldi"),
        ("Firefox/", "Firefox"),
        ("FxiOS/", "Firefox"),
        ("CriOS/", "Chrome"),
        ("Chrome/", "Chrome"),
        ("Version/", "Safari"),
        ("okhttp/", "okhttp"),
        ("Dart/", "Dart"),
        ("curl/", "curl"),
        ("python-requests/", "Python"),
    ];

    public static UserAgentFacts Read(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return new UserAgentFacts(null, null, null, ActivityDeviceClass.Other);
        }

        string? browser = null;
        string? version = null;
        foreach (var (token, name) in Browsers)
        {
            var at = userAgent.IndexOf(token, StringComparison.Ordinal);
            if (at < 0) continue;
            browser = name;
            version = MajorVersion(userAgent, at + token.Length);
            break;
        }

        var os = OsOf(userAgent);
        return new UserAgentFacts(browser ?? "Other", version, os, DeviceOf(userAgent, os));
    }

    private static string? OsOf(string ua) =>
        ua.Contains("Windows", StringComparison.Ordinal) ? "Windows"
        : ua.Contains("Android", StringComparison.Ordinal) ? "Android"
        : ua.Contains("iPhone", StringComparison.Ordinal) || ua.Contains("iPad", StringComparison.Ordinal)
            || ua.Contains("iPod", StringComparison.Ordinal) ? "iOS"
        : ua.Contains("Mac OS X", StringComparison.Ordinal) || ua.Contains("Macintosh", StringComparison.Ordinal) ? "macOS"
        : ua.Contains("CrOS", StringComparison.Ordinal) ? "ChromeOS"
        : ua.Contains("Linux", StringComparison.Ordinal) ? "Linux"
        : null;

    private static ActivityDeviceClass DeviceOf(string ua, string? os)
    {
        if (ua.Contains("iPad", StringComparison.Ordinal) || ua.Contains("Tablet", StringComparison.Ordinal))
        {
            return ActivityDeviceClass.Tablet;
        }

        if (ua.Contains("Mobi", StringComparison.Ordinal) || ua.Contains("iPhone", StringComparison.Ordinal))
        {
            return ActivityDeviceClass.Phone;
        }

        return os switch
        {
            // An Android browser that does not say "Mobile" is a tablet's, by the convention
            // Android browsers follow.
            "Android" => ActivityDeviceClass.Tablet,
            "Windows" or "macOS" or "Linux" or "ChromeOS" => ActivityDeviceClass.Desktop,
            _ => ActivityDeviceClass.Other,
        };
    }

    private static string? MajorVersion(string ua, int start)
    {
        var end = start;
        while (end < ua.Length && char.IsAsciiDigit(ua[end]) && end - start < 6) end++;
        return end > start ? ua[start..end] : null;
    }
}

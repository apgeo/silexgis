// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Export;

/// <summary>
/// How a render bundle shows the photographs taken at stations: how many go in, how large their
/// files are, when they are up and how wide they stand. Each has a default — the values a bundle
/// was always made with — and bounds a request is held to; a request that leaves one out is given
/// the default, so a bundle asked for without any of them is the bundle it always was.
///
/// <para>
/// Which photographs go in is not a setting: one a station, the ones the camera passes nearest
/// first. Neither are the narrowest and the widest a photograph is made, which only keep a
/// picture from vanishing or filling the sky.
/// </para>
/// </summary>
public sealed record FlybyBundlePhotoSettings
{
    /// <summary>How many photographs one bundle shows at most: the ones the camera comes nearest to.</summary>
    public const int DefaultMaxPhotos = 40;

    /// <summary>
    /// The fewest and the most photographs a bundle may be asked to show. Every one is a JPEG in a
    /// zip made in the server's memory; a hundred at the largest size is some tens of megabytes.
    /// </summary>
    public const int MinMaxPhotos = 1;

    /// <inheritdoc cref="MinMaxPhotos"/>
    public const int MaxMaxPhotos = 100;

    /// <summary>
    /// The longest side of a photograph's file, in pixels: enough to fill a frame of the largest
    /// movie a bundle is ordinarily made at.
    /// </summary>
    public const int DefaultLongestSidePx = 2000;

    /// <summary>
    /// The smallest and the largest longest side a request may ask for. The largest is the largest
    /// rendering this application makes of a picture, which the file is made from; below the
    /// smallest a photograph that fills a third of a frame is visibly blurred.
    /// </summary>
    public const int MinLongestSidePx = 320;

    /// <inheritdoc cref="MinLongestSidePx"/>
    public const int MaxLongestSidePx = 2400;

    /// <summary>
    /// How near the camera is while a photograph is shown, in widths of the photograph: two and a
    /// half times the distance it is made to be read from, at the default width.
    /// </summary>
    public const double DefaultNearWidths = 12.5;

    /// <summary>
    /// The bounds of <see cref="NearWidths"/>. Below two a photograph is up only while it nearly
    /// fills the picture; past fifty it is up while it is a speck.
    /// </summary>
    public const double MinNearWidths = 2;

    /// <inheritdoc cref="MinNearWidths"/>
    public const double MaxNearWidths = 50;

    /// <summary>
    /// How long a photograph is in the picture at the least, in seconds. A camera that flies past a
    /// station is near it for a few frames; nobody reads a picture in a fifth of a second, so one
    /// flown past is made larger, to be near enough for this long.
    /// </summary>
    public const double DefaultMinSeconds = 2;

    /// <summary>The bounds of <see cref="MinSeconds"/>: none at all, up to half a minute.</summary>
    public const double MinMinSeconds = 0;

    /// <inheritdoc cref="MinMinSeconds"/>
    public const double MaxMinSeconds = 30;

    /// <summary>How long a photograph takes to appear and to go, in seconds.</summary>
    public const double DefaultFadeSeconds = 0.5;

    /// <summary>The bounds of <see cref="FadeSeconds"/>: at once, up to five seconds.</summary>
    public const double MinFadeSeconds = 0;

    /// <inheritdoc cref="MinFadeSeconds"/>
    public const double MaxFadeSeconds = 5;

    /// <summary>
    /// A photograph's width as a share of the distance it is made to be read from — the nearest the
    /// camera comes to it, or more where the camera flies past: a fifth, about a sixth of the
    /// picture's width there.
    /// </summary>
    public const double DefaultWidthShare = 0.2;

    /// <summary>The bounds of <see cref="WidthShare"/>: a twentieth to the whole distance.</summary>
    public const double MinWidthShare = 0.05;

    /// <inheritdoc cref="MinWidthShare"/>
    public const double MaxWidthShare = 1;

    /// <summary>The longest title written above a photograph, in characters; a longer one is cut and ends in "…".</summary>
    public const int MaxTitleLength = 80;

    /// <summary>The settings a bundle is made with when a request says none of them.</summary>
    public static FlybyBundlePhotoSettings Defaults { get; } = new();

    /// <inheritdoc cref="DefaultMaxPhotos"/>
    public int MaxPhotos { get; init; } = DefaultMaxPhotos;

    /// <inheritdoc cref="DefaultLongestSidePx"/>
    public int LongestSidePx { get; init; } = DefaultLongestSidePx;

    /// <inheritdoc cref="DefaultNearWidths"/>
    public double NearWidths { get; init; } = DefaultNearWidths;

    /// <inheritdoc cref="DefaultMinSeconds"/>
    public double MinSeconds { get; init; } = DefaultMinSeconds;

    /// <inheritdoc cref="DefaultFadeSeconds"/>
    public double FadeSeconds { get; init; } = DefaultFadeSeconds;

    /// <inheritdoc cref="DefaultWidthShare"/>
    public double WidthShare { get; init; } = DefaultWidthShare;

    /// <summary>
    /// Whether a photograph's title is written above it. Off by default: a title may name a place,
    /// and a bundle otherwise says nothing about where its caves are.
    /// </summary>
    public bool Titles { get; init; }

    /// <summary>A title as it is written above its photograph: trimmed, on one line, and cut at <see cref="MaxTitleLength"/>.</summary>
    /// <returns>Null for a title with nothing in it.</returns>
    public static string? TitleText(string? title)
    {
        var line = string.Join(' ', (title ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length == 0)
        {
            return null;
        }

        if (line.Length <= MaxTitleLength)
        {
            return line;
        }

        // Never between the two halves of a character outside the basic plane.
        var cut = char.IsHighSurrogate(line[MaxTitleLength - 2]) ? MaxTitleLength - 2 : MaxTitleLength - 1;
        return line[..cut].TrimEnd() + "…";
    }
}

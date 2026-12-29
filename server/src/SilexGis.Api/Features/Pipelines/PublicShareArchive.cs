// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Text;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Pipelines.Sharing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// Every file of a public share as one zip, written straight to the reader and never assembled first.
/// </summary>
/// <remarks>
/// A zip of large models takes minutes to send, and a share can close, or lose a file, in the middle.
/// So the gate is asked again before each file, by the token, as a single download of that file would
/// ask it: what no longer passes is left out and named in a text at the end. Only a file the share
/// listed when the download began is named: one that left it before is not the reader's to know of. The
/// text gives no reason, because the reason would say something about a cave.
/// </remarks>
public sealed class PublicShareArchive(PipelineShareGate gate, PipelineArtefactStore store)
{
    /// <summary>Fewer files than this are not offered as a zip.</summary>
    public const int FewestFiles = 2;

    public const string ContentType = "application/zip";

    /// <summary>The bytes of the files the share serves now, when it offers a zip of them; null when it does not.</summary>
    public static long? SizeOf(OpenShare share, long maxBytes)
    {
        ArgumentNullException.ThrowIfNull(share);
        var bytes = share.Items.Sum(i => i.File.SizeBytes);
        return share.Items.Count >= FewestFiles && bytes <= maxBytes ? bytes : null;
    }

    /// <summary>The zip's own name, from the share's title.</summary>
    public static string NameOf(OpenShare share)
    {
        ArgumentNullException.ThrowIfNull(share);
        return ShareArchiveNames.Clean(share.Share.Title.Replace('/', ' ').Replace('\\', ' ')) + ".zip";
    }

    /// <summary>Writes the zip of <paramref name="share"/>, as <paramref name="token"/> opened it, to <paramref name="body"/>.</summary>
    public async Task WriteAsync(string token, OpenShare share, long maxBytes, Stream body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(share);
        var names = ShareArchiveNames.Unique(share.Items.Select(i => i.File.Path));
        var left = new List<string>();
        var written = 0L;

        await using var zip = await ZipArchive.CreateAsync(body, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        for (var index = 0; index < share.Items.Count; index++)
        {
            var asked = share.Items[index].Item;
            var (_, now) = await gate.ResolveAsync(token, ct);
            var item = now?.Items.FirstOrDefault(i => i.Item.Slug == asked.Slug);
            await using var source = item is not null && written + item.File.SizeBytes <= maxBytes
                ? PipelineReleaseEndpoints.Open(store, item.File)
                : null;
            if (item is null || source is null)
            {
                left.Add(NameOf(asked));
                continue;
            }

            // Drawings and models are compressed already; stored as they are, the zip costs no time.
            var entry = zip.CreateEntry(names[index], CompressionLevel.NoCompression);
            entry.LastWriteTime = item.PublishedAt.ToUniversalTime();
            await using var target = await entry.OpenAsync(ct);
            await source.CopyToAsync(target, ct);
            written += item.File.SizeBytes;
        }

        if (left.Count > 0)
        {
            var entry = zip.CreateEntry(ShareArchiveNames.NotIncluded, CompressionLevel.Optimal);
            await using var target = await entry.OpenAsync(ct);
            await target.WriteAsync(Encoding.UTF8.GetBytes(Text(left)), ct);
        }
    }

    private static string NameOf(Domain.Entities.PipelineShareItem item) => item.Label ?? item.Slug;

    private static string Text(List<string> left)
    {
        var lines = new StringBuilder();
        lines.Append("These files are no longer shared, or could not be read, and are not in this archive:\r\n");
        foreach (var name in left)
        {
            lines.Append("- ").Append(name.ReplaceLineEndings(" ")).Append("\r\n");
        }

        lines.Append("\r\nFișierele de mai sus nu mai sunt publice sau nu au putut fi citite și nu se află în această arhivă.\r\n");
        return lines.ToString();
    }
}

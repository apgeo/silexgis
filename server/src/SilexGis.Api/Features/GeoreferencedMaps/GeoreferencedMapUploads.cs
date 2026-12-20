// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Geodata;

namespace SilexGis.Api.Features.GeoreferencedMaps;

/// <summary>An uploaded map file that passed the checks: what it is taken in as.</summary>
/// <param name="Extension">Its extension, lower case.</param>
/// <param name="MimeType">The media type it is stored with.</param>
/// <param name="Kind">The kind of file it is stored as.</param>
internal sealed record CheckedMapFile(string Extension, string MimeType, FileKind Kind);

/// <summary>
/// The checks every map file sent by a person passes before its bytes are kept — a new map's and a
/// sheet's replacement alike — and its taking into the file store.
/// </summary>
internal static class GeoreferencedMapUploads
{
    /// <summary>Rasters are big; scanned map sheets regularly exceed the default body limit.</summary>
    private const long MaxUploadBytes = RasterUploadLimits.MaxRasterBytes;

    /// <summary>What the stored-file row holds of the uploaded file's own name.</summary>
    private const int MaxOriginalNameLength = 255;

    /// <summary>
    /// The file's format by its name and, for a sheet, by its first bytes; its size; the length of its
    /// name. Each refusal with the code the upload has always answered.
    /// </summary>
    public static async Task<(CheckedMapFile? File, ProblemHttpResult? Problem)> CheckAsync(IFormFile file, CancellationToken ct)
    {
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension is not (".tif" or ".tiff" or ".pdf" or ".png" or ".jpg" or ".jpeg"))
        {
            return (null, ApiProblems.BadRequest(
                "georeferenced_map.format_unsupported",
                "Upload a GeoTIFF (.tif/.tiff), a map sheet as a portable document (.pdf), or a scan to place by hand (.png/.jpg)."));
        }

        // A portable document or a plain picture is a sheet: drawn, then placed. A GeoTIFF goes
        // straight to conversion, and becomes a sheet only if it turns out to carry no place.
        var (mimeType, kind) = extension switch
        {
            ".pdf" => ("application/pdf", FileKind.Document),
            ".png" => ("image/png", FileKind.Image),
            ".jpg" or ".jpeg" => ("image/jpeg", FileKind.Image),
            _ => ("image/tiff", FileKind.Raster),
        };
        if (GeoreferencedMapSources.IsSheetContent(mimeType) && !await StartsLikeAsync(file, extension, ct))
        {
            return (null, ApiProblems.BadRequest(
                "georeferenced_map.format_unsupported", $"The file is named {extension} but its content is not one."));
        }

        if (file.Length == 0 || file.Length > MaxUploadBytes)
        {
            return (null, ApiProblems.BadRequest("georeferenced_map.size_invalid", "The file is empty or exceeds 512 MB."));
        }

        // Checked before the blob is written: a name the stored-file row cannot hold would
        // otherwise fail the save after the bytes are on disk, answering 500 and leaving a file
        // nothing names.
        if (Path.GetFileName(file.FileName).Length > MaxOriginalNameLength)
        {
            return (null, ApiProblems.BadRequest(
                "georeferenced_map.file_name_too_long",
                $"The file name is longer than {MaxOriginalNameLength} characters; rename the file and upload it again."));
        }

        return (new CheckedMapFile(extension, mimeType, kind), null);
    }

    /// <summary>Writes the file into the file store and reads back its hash.</summary>
    public static async Task<StoredContent> StoreAsync(IFormFile file, CheckedMapFile checkedFile, IFileStore fileStore, CancellationToken ct)
    {
        string storagePath;
        await using (var content = file.OpenReadStream())
        {
            storagePath = await fileStore.SaveAsync(content, checkedFile.Extension, ct);
        }

        string sha256;
        await using (var saved = await fileStore.OpenReadAsync(storagePath, ct))
        {
            sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(saved, ct));
        }

        return new StoredContent(
            storagePath, Path.GetFileName(file.FileName), checkedFile.MimeType, file.Length, sha256, checkedFile.Kind);
    }

    /// <summary>Whether the file starts the way every file of its named format does.</summary>
    private static async Task<bool> StartsLikeAsync(IFormFile file, string extension, CancellationToken ct)
    {
        var head = new byte[1024];
        await using var stream = file.OpenReadStream();
        var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        var bytes = head.AsSpan(0, read);
        return extension switch
        {
            // A portable document may carry a few bytes of junk before its header.
            ".pdf" => bytes.IndexOf("%PDF-"u8) >= 0,
            ".png" => bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
            _ => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]),
        };
    }
}

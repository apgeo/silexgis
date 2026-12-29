// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Import;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Filters;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Geofiles;

public static class GeofileEndpoints
{
    public static RouteGroupBuilder MapGeofileEndpoints(this RouteGroupBuilder api)
    {
        var geofiles = api.MapGroup("/geofiles").WithTags("Geofiles");

        geofiles.MapPost("/", UploadAsync)
            .DisableAntiforgery() // bearer-token API; no cookie-form surface to forge
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(VectorUploadLimits.MaxRequestBytes))
            .WithSummary("Uploads a vector file (multipart) and queues the server-side import.");
        geofiles.MapGet("/", ListAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary(
                "Paged geofile list; visibility-filtered. `filter` (a filter document as a link token) or "
                + "`savedFilterId` narrows it by the geofile world's conditions, applied after visibility "
                + "and counted over the narrowed set. `ready=true` keeps only the imported files — the ones "
                + "the map can draw — and counts only those.");
        geofiles.MapGet("/{id:guid}", GetAsync)
            .WithSummary("Single geofile.");
        geofiles.MapGet("/{id:guid}/status", GetStatusAsync)
            .WithSummary("Import status for polling.");
        geofiles.MapPut("/{id:guid}", UpdateAsync).WithValidation<GeofileUpdateRequest>()
            .WithSummary("Metadata update (Write permission); the file is replaced by a route of its own.");
        geofiles.MapGet("/{id:guid}/columns", GetColumnsAsync)
            .WithSummary("Header of a delimited upload, so a wrong coordinate-column guess can be corrected.");
        geofiles.MapPost("/{id:guid}/reimport", ReimportAsync).WithValidation<GeofileReimportRequest>()
            .WithSummary("Re-reads the upload, optionally with corrected source options (Write permission).");
        geofiles.MapPost("/{id:guid}/file", ReplaceFileAsync)
            .DisableAntiforgery() // bearer-token API; no cookie-form surface to forge
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(VectorUploadLimits.MaxRequestBytes))
            .WithSummary(
                "Reads the layer from another file (multipart) of the same format, in place, and queues its import "
                + "(Write permission): its id, name, style, club, audience and tie to a cave stay. A shapefile needs every "
                + "part and a coordinate system it names.");
        geofiles.MapDelete("/{id:guid}", DeleteAsync)
            .WithSummary("Deletes a geofile with its imported features and stored file.");

        return api;
    }

    /// <summary>What the stored-file row holds of the uploaded file's own name.</summary>
    private const int MaxOriginalNameLength = 255;

    /// <summary>What the geofile row holds of its display name; the update rule allows the same.</summary>
    private const int MaxNameLength = 200;

    private static string Clipped(string value, int length) =>
        value.Length <= length ? value : value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];

    private static async Task<Results<Created<GeofileDto>, UnauthorizedHttpResult, ProblemHttpResult>> UploadAsync(
        IFormFile file,
        GeofileSources sources,
        IFileStore fileStore,
        IUserContextAccessor userAccessor,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        var ctx = await accessAccessor.GetAsync(ct);
        if (user is null || ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!CreateRules.MayCreate(ctx, AccessDomain.Geofiles))
        {
            return ApiProblems.Forbidden(CreateRules.ForbiddenCode);
        }

        if (CheckFile(file) is { } problem)
        {
            return problem;
        }

        var stored = await StoreAsync(file, fileStore, ct);

        // The display name is only a starting point the owner can edit, so a long one is cut to
        // what the column holds rather than refused.
        var name = Clipped(Path.GetFileNameWithoutExtension(file.FileName), MaxNameLength);
        var geofile = await sources.CreateAsync(
            new NewGeofile(stored, name, sources.FormatOf(stored)!.Value, user.UserId), ct);

        return TypedResults.Created($"/api/v1/geofiles/{geofile.Id}", geofile.ToDto());
    }

    /// <summary>
    /// Reads a layer from another file in place. Whoever may write the layer may do it; a layer that
    /// is withheld from the caller is answered as not there, as everywhere.
    /// </summary>
    /// <remarks>
    /// A shapefile is held to more here than at an upload: without its coordinate system the upload
    /// takes the numbers for degrees when they could be, and a layer people already use must not move
    /// to another place because a file was left out of an archive.
    /// </remarks>
    private static async Task<Results<Ok<GeofileDto>, UnauthorizedHttpResult, ProblemHttpResult>> ReplaceFileAsync(
        Guid id,
        IFormFile file,
        HttpContext http,
        SilexGisDbContext db,
        FeatureProtection protection,
        GeofileSources sources,
        ShapefileArchive shapefiles,
        IFileStore fileStore,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        async Task<ProblemHttpResult?> RefusalAsync(Geofile layer) =>
            (await access.DecideAsync(ctx, AccessAction.Write, layer, ct)).Allowed
                ? null
                : (await access.DecideAsync(ctx, AccessAction.Read, layer, ct)).Allowed
                    ? ApiProblems.Forbidden()
                    : ApiProblems.NotFound("geofile.not_found");

        var geofile = await GeofileReads.FindAsync(db, protection, ctx, id, tracked: true, ct);
        if (geofile is null)
        {
            return ApiProblems.NotFound("geofile.not_found");
        }

        if (await RefusalAsync(geofile) is { } refused)
        {
            return refused;
        }

        if (CheckFile(file) is { } problem)
        {
            return problem;
        }

        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.Geofiles, geofile.Id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // The hold read the row again: who may change it, and whether it is shown to them at all, is
        // decided on what it holds now.
        if (await GeofileReads.WithheldAsync(protection, ctx, geofile, ct))
        {
            return ApiProblems.NotFound("geofile.not_found");
        }

        if (await RefusalAsync(geofile) is { } late)
        {
            return late;
        }

        var stored = await StoreAsync(file, fileStore, ct);
        var kept = false;
        try
        {
            if (sources.FormatOf(stored) == GeofileFormat.Shapefile
                && geofile.Format == GeofileFormat.Shapefile
                && shapefiles.Check(fileStore.GetAbsolutePath(stored.StoragePath)) is { } broken)
            {
                return ShapefileRefusal(broken);
            }

            await sources.ReplaceAsync(geofile, stored, ctx.UserId, ct);

            // Kept from here on whatever happens to the commit: a file nothing names costs room, and a
            // layer whose file is gone costs the layer.
            kept = true;
            await hold.AnswerAsync(ct);
            return TypedResults.Ok(geofile.ToDto());
        }
        catch (GeofileSourceRefused refusal)
        {
            return refusal.Code == GeofileSources.ImportInProgressCode
                ? ApiProblems.Conflict(refusal.Code, refusal.Message)
                : ApiProblems.BadRequest(refusal.Code, refusal.Message);
        }
        finally
        {
            // Only a committed replace names the file; one that was refused or failed leaves none behind.
            if (!kept)
            {
                await fileStore.DeleteAsync(stored.StoragePath, CancellationToken.None);
            }
        }
    }

    private static ProblemHttpResult ShapefileRefusal(ShapefileProblem problem) => problem switch
    {
        ShapefileProblem.Incomplete => ApiProblems.BadRequest(
            "geofile.shapefile_incomplete",
            "The archive holds no complete shapefile: every .shp needs its .shx and .dbf beside it, at the top of the archive."),
        ShapefileProblem.NoCoordinateSystem => ApiProblems.BadRequest(
            "geofile.shapefile_no_crs",
            "The shapefile does not say which coordinate system it is in: every .shp needs a .prj file that names one."),
        _ => ApiProblems.BadRequest(
            "geofile.shapefile_not_accepted",
            "The archive cannot be read, or holds more files or more data than a shapefile layer may."),
    };

    /// <summary>What is wrong with an uploaded vector file before a byte of it is kept, or null.</summary>
    private static ProblemHttpResult? CheckFile(IFormFile file)
    {
        if (file.Length == 0)
        {
            return ApiProblems.BadRequest("geofile.file_empty", "The uploaded file is empty.");
        }

        if (file.Length > VectorUploadLimits.MaxVectorBytes)
        {
            return ApiProblems.BadRequest(
                "geofile.file_too_large",
                $"The file is larger than the {VectorUploadLimits.MaxVectorBytes / (1024 * 1024)} MB a vector upload may be.");
        }

        var extension = Path.GetExtension(file.FileName);
        if (GeofileSources.FormatOfExtension(extension) is null)
        {
            return ApiProblems.BadRequest(
                "geofile.format_unsupported",
                $"Unsupported file extension '{extension}'. Supported: {string.Join(", ", GeofileSources.Extensions)}.");
        }

        // Checked before the blob is written: a name the stored-file row cannot hold would
        // otherwise fail the save after the bytes are on disk, answering 500 and leaving a file
        // nothing names.
        if (Path.GetFileName(file.FileName).Length > MaxOriginalNameLength)
        {
            return ApiProblems.BadRequest(
                "geofile.file_name_too_long",
                $"The file name is longer than {MaxOriginalNameLength} characters; rename the file and upload it again.");
        }

        return null;
    }

    /// <summary>Persists an uploaded file and hashes it from disk (uploads can be large; no buffering).</summary>
    private static async Task<StoredContent> StoreAsync(IFormFile file, IFileStore fileStore, CancellationToken ct)
    {
        var extension = Path.GetExtension(file.FileName);
        string storagePath;
        await using (var content = file.OpenReadStream())
        {
            storagePath = await fileStore.SaveAsync(content, extension, ct);
        }

        string sha256;
        await using (var saved = await fileStore.OpenReadAsync(storagePath, ct))
        {
            sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(saved, ct));
        }

        return new StoredContent(
            storagePath,
            Path.GetFileName(file.FileName),
            string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType,
            file.Length,
            sha256,
            FileKind.Vector);
    }

    private static async Task<Results<Ok<PagedResult<GeofileDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        FeatureProtection protection,
        SurfaceFilters surfaceFilters,
        IAccessContextAccessor accessAccessor,
        int? page,
        int? pageSize,
        string? search,
        CancellationToken ct,
        string? filter = null,
        Guid? savedFilterId = null,
        bool? ready = null)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var narrowing = await surfaceFilters.ForAsync<Geofile>(ctx, GeofileFilterWorld.Key, filter, savedFilterId, ct);
        if (narrowing.Refusal is { } refusal)
        {
            return refusal.ToProblem();
        }

        // The filter only intersects what the caller is shown — the walk, less every layer tied to a
        // cave the caller may not place — so the count and the page are taken over those rows alone.
        var query = narrowing.Narrowing!.Apply((await GeofileReads.ShownAsync(db, protection, ctx, ct)).AsNoTracking());

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = LikePatterns.Containing(search);
            query = query.Where(g =>
                EF.Functions.ILike(EF.Functions.Unaccent(g.Name), EF.Functions.Unaccent(pattern), LikePatterns.Escape));
        }

        // The map offers every file it can draw as a layer. Filtering here, before the count and the
        // page, is what lets it walk the pages and get them all; a page taken first and filtered
        // afterwards stopped at however many of the newest uploads fitted on it.
        if (ready == true)
        {
            query = query.Where(g => g.ImportStatus == GeofileImportStatus.Imported);
        }

        var (p, size) = Paging.Normalize(page, pageSize);
        var result = await query.OrderByDescending(g => g.UpdatedAt).ThenByDescending(g => g.Id).ToPagedAsync(p, size, g => g.ToDto(), ct);
        return TypedResults.Ok(result);
    }

    private static async Task<Results<Ok<GeofileDto>, ProblemHttpResult>> GetAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var (geofile, problem) = await LoadReadableAsync(id, db, protection, access, accessAccessor, ct);
        if (problem is not null)
        {
            return problem;
        }

        // The update answers the version it produced; the read hands out the same one, so that a
        // client re-reading after somebody else's change holds the version its next write needs.
        await Concurrency.EmitETagAsync(http, db, VersionedTable.Geofiles, geofile!.Id, ct);
        return TypedResults.Ok(geofile.ToDto());
    }

    private static async Task<Results<Ok<GeofileStatusDto>, ProblemHttpResult>> GetStatusAsync(
        Guid id,
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var (geofile, problem) = await LoadReadableAsync(id, db, protection, access, accessAccessor, ct);
        return problem is not null ? problem : TypedResults.Ok(geofile!.ToStatusDto());
    }

    private static async Task<Results<Ok<GeofileDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        GeofileUpdateRequest request,
        HttpContext http,
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var geofile = await GeofileReads.FindAsync(db, protection, ctx, id, tracked: true, ct);
        if (geofile is null)
        {
            return ApiProblems.NotFound("geofile.not_found");
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Write, geofile, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, geofile, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("geofile.not_found");
        }

        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.Geofiles, geofile.Id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // The hold read the row again; who may change it is decided on what it holds now.
        if (!(await access.DecideAsync(ctx, AccessAction.Write, geofile, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, geofile, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("geofile.not_found");
        }

        if (request.CavingGroupId is not null
            && !CavingGroupBindingRules.MayBind(ctx, AccessDomain.Geofiles, request.CavingGroupId.Value))
        {
            return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
        }

        geofile.Name = request.Name;
        geofile.Description = request.Description;
        geofile.Style = request.Style is { ValueKind: JsonValueKind.Object } s ? s.GetRawText() : null;
        geofile.CavingGroupId = request.CavingGroupId;
        geofile.Visibility = request.Visibility;
        await db.SaveChangesAsync(ct);
        await hold.AnswerAsync(ct);
        return TypedResults.Ok(geofile.ToDto());
    }

    /// <summary>
    /// The header row of a delimited upload. Answering this from the stored file rather than
    /// from remembered parse state means it still works after a failed import, which is the
    /// only moment anybody asks it.
    /// </summary>
    private static async Task<Results<Ok<GeofileColumnsDto>, ProblemHttpResult>> GetColumnsAsync(
        Guid id,
        SilexGisDbContext db,
        FeatureProtection protection,
        IFileStore fileStore,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var (geofile, problem) = await LoadReadableAsync(id, db, protection, access, accessAccessor, ct);
        if (problem is not null)
        {
            return problem;
        }

        if (geofile!.Format != GeofileFormat.Csv)
        {
            return ApiProblems.BadRequest(
                "geofile.not_delimited", "Only a delimited upload has columns to choose between.");
        }

        var file = await db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == geofile.FileId, ct);
        if (file is null)
        {
            return ApiProblems.NotFound("geofile.not_found");
        }

        var options = ReadSourceOptions(geofile);
        try
        {
            var columns = DelimitedVectorReader.ReadHeader(
                fileStore.GetAbsolutePath(file.StoragePath), options?.Delimited?.Delimiter, options?.Delimited?.Encoding);
            return TypedResults.Ok(new GeofileColumnsDto(columns));
        }
        catch (Exception e) when (e is VectorIOException or IOException)
        {
            return ApiProblems.BadRequest("geofile.unreadable", e.Message);
        }
    }

    /// <summary>
    /// Reads the upload again, optionally under corrected source options. The import handler
    /// already replaces the previous rows, so this is a re-queue rather than a second path —
    /// and it is what makes a bad coordinate-column guess recoverable without a fresh upload.
    /// </summary>
    private static async Task<Results<Ok<GeofileStatusDto>, ProblemHttpResult>> ReimportAsync(
        Guid id,
        GeofileReimportRequest? request,
        SilexGisDbContext db,
        FeatureProtection protection,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        var geofile = await GeofileReads.FindAsync(db, protection, ctx, id, tracked: true, ct);
        if (geofile is null || user is null)
        {
            return ApiProblems.NotFound("geofile.not_found");
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Write, geofile, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, geofile, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("geofile.not_found");
        }

        // A file already queued or being read is not queued again: two imports of one geofile
        // would each replace the other's features, and the options of whichever ran last would
        // win without the caller learning which. The row is held while the queue is asked, so two
        // requests at the same moment cannot both hear "nothing queued".
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await GeodataSql.LockGeofileAsync(db, geofile.Id, ct);
        if (await GeodataSql.HasLiveImportAsync(db, geofile.Id, ProcessingJobKinds.GeofileImport, ct))
        {
            return ApiProblems.Conflict(
                "geofile.import_in_progress",
                "The file is still being read; re-import it once this import has finished.");
        }

        if (request?.SourceOptions is { } sourceOptions)
        {
            geofile.SourceOptions = ImportJson.Serialize(sourceOptions);
        }

        geofile.ImportStatus = GeofileImportStatus.Uploaded;
        geofile.ImportError = null;
        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.GeofileImport,
            Payload = JsonSerializer.Serialize(new GeofileImportPayload(geofile.Id), JsonSerializerOptions.Web),
            RequestedBy = user.UserId,
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return TypedResults.Ok(geofile.ToStatusDto());
    }

    private static GeofileSourceOptions? ReadSourceOptions(Geofile geofile)
    {
        if (string.IsNullOrWhiteSpace(geofile.SourceOptions))
        {
            return null;
        }

        try
        {
            return ImportJson.Deserialize<GeofileSourceOptions>(geofile.SourceOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id,
        SilexGisDbContext db,
        FeatureProtection protection,
        DocumentWriteService documents,
        IFileStore fileStore,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var geofile = await GeofileReads.FindAsync(db, protection, ctx, id, tracked: true, ct);
        if (geofile is null)
        {
            return ApiProblems.NotFound("geofile.not_found");
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Delete, geofile, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, geofile, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("geofile.not_found");
        }

        // The rows that point at the geofile by kind and id — files attached to it, tags on it,
        // and its place in a relation — have no foreign key, so nothing removes them unless this
        // does; a dead target must not linger in links as a permanent restricted-looking member.
        // They go in one transaction with the geofile, so a save that fails leaves it whole.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.Geofile, [geofile.Id], ct);

        // Imported features cascade with the geofile row; the upload goes explicitly. The
        // geofile owns its upload outright, so the whole document goes — an imported file has
        // no life of its own once the geofile it produced is gone.
        db.Remove(geofile);
        var removed = await documents.DeleteDocumentOfFileAsync(geofile.FileId, ct);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        foreach (var storedFile in removed)
        {
            await fileStore.DeleteAsync(storedFile.StoragePath, CancellationToken.None);
        }

        return TypedResults.NoContent();
    }

    /// <summary>
    /// Read-gated fetch; unreadable, missing and withheld geofiles — tied to a cave the caller may not
    /// place — are all 404.
    /// </summary>
    private static async Task<(Geofile? Geofile, ProblemHttpResult? Problem)> LoadReadableAsync(
        Guid id, SilexGisDbContext db, FeatureProtection protection, IAccessService access,
        IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var geofile = await GeofileReads.FindAsync(db, protection, ctx, id, tracked: false, ct);
        if (geofile is null || !(await access.DecideAsync(ctx, AccessAction.Read, geofile, ct)).Allowed)
        {
            return (null, ApiProblems.NotFound("geofile.not_found"));
        }

        return (geofile, null);
    }
}

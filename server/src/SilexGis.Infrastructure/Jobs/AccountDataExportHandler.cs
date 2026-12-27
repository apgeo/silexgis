// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Filters;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>Payload contract for <see cref="ProcessingJobKinds.AccountDataExport"/> jobs.</summary>
public sealed record AccountDataExportPayload(Guid ExportId);

/// <summary>
/// Packages one user's personal data into a zip of JSON documents.
/// </summary>
/// <remarks>
/// <para>
/// Personal data only: the profile and its visibility choices, addresses, notification and
/// interface preferences, caving group memberships, and an inventory of the content the user owns —
/// identifiers, names and dates, never geometry.
/// </para>
/// <para>
/// Coordinates are deliberately excluded. Cave locations may only be emitted after the location
/// protection rules are applied with the subject's current grants, and those rules live in a
/// layer this one may not reference. Rather than ship an unprotected dump or break the layering,
/// the archive stays to personal data — the content itself is already exportable through the
/// export endpoints, where the protection does run.
/// </para>
/// <para>
/// A record's name is read as it stands now, so it is given only while the account may still read
/// the record: having made something, or having once taken a copy of it, is not a right to go on
/// learning what it is called. Each is decided as the archive is built, from the account's own
/// access, and what it may no longer read stays in the list as its kind and its date alone.
/// </para>
/// </remarks>
public sealed class AccountDataExportHandler(
    SilexGisDbContext db, IFileStore fileStore, IAccessService access, FeatureProtection protection) : IProcessingJobHandler
{
    /// <summary>How long an archive stays downloadable before it may be swept.</summary>
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions WriteOptions =
        new(JsonSerializerOptions.Web) { WriteIndented = true };

    public string Kind => ProcessingJobKinds.AccountDataExport;

    /// <summary>An export given up by the queue stops reading "running".</summary>
    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        if (AbandonedJob.PayloadOf<AccountDataExportPayload>(job) is not { } payload)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        await db.AccountDataExports
            .Where(e => e.Id == payload.ExportId
                && (e.Status == AccountExportStatus.Running || e.Status == AccountExportStatus.Queued))
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, AccountExportStatus.Failed)
                .SetProperty(e => e.Error, AbandonedJob.Reason)
                .SetProperty(e => e.CompletedAt, now), ct);
    }

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<AccountDataExportPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Empty account-data-export payload.");

        var export = await db.AccountDataExports.FirstOrDefaultAsync(e => e.Id == payload.ExportId, ct)
            ?? throw new InvalidOperationException($"Account data export {payload.ExportId} no longer exists.");

        export.Status = AccountExportStatus.Running;
        await db.SaveChangesAsync(ct);

        try
        {
            // The subject comes from the stored row, never from the payload.
            var (storagePath, sizeBytes) = await BuildArchiveAsync(export.UserId, ct);

            export.StoragePath = storagePath;
            export.SizeBytes = sizeBytes;
            export.Status = AccountExportStatus.Ready;
            export.Error = null;
            export.CompletedAt = DateTimeOffset.UtcNow;
            export.ExpiresAt = DateTimeOffset.UtcNow.Add(Retention);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e)
        {
            export.Status = AccountExportStatus.Failed;
            export.Error = e.Message;
            export.CompletedAt = DateTimeOffset.UtcNow;
            // Recorded even when the job was cancelled, or the row would sit on Running forever.
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<(string StoragePath, long SizeBytes)> BuildArchiveAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);

        var addresses = await db.UserAddresses.AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderBy(a => a.SortOrder)
            .ToListAsync(ct);

        var notifications = await db.UserNotificationPreferences.AsNoTracking()
            .Where(p => p.UserId == userId)
            .ToListAsync(ct);

        // The caves this person asked to be told about. Identifiers and dates only: a watch outlives
        // the person's right to read its cave, and the archive must not hand back a name they may
        // no longer be shown.
        var caveWatches = await db.CaveWatches.AsNoTracking()
            .Where(w => w.UserId == userId)
            .OrderBy(w => w.CreatedAt)
            .Select(w => new { CaveId = w.CaveFeatureId, WatchingSince = w.CreatedAt })
            .ToListAsync(ct);

        // Membership belongs to the person, so it is read through their caver row — which is
        // also the account's own roster entry, and part of what this export owes them.
        var caver = await db.Cavers.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == userId, ct);

        var cavingGroups = caver is null
            ? []
            : await db.CavingGroupMemberships.AsNoTracking()
                .Where(m => m.CaverId == caver.Id)
                .Join(db.CavingGroups.AsNoTracking(), m => m.CavingGroupId, g => g.Id, (m, g) => new { g.Id, g.Name, m.Role, m.CreatedAt })
                .ToListAsync(ct);

        // What the account may read now, asked of every record the archive would name.
        var reader = await AccessContextResolver.ResolveAsync(db, userId, ct);

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            await WriteEntryAsync(archive, "account.json", new
            {
                user.Id,
                user.UserName,
                user.Email,
                user.EmailConfirmed,
                user.FirstName,
                user.LastName,
                user.DisplayName,
                user.Bio,
                user.PhoneNumber,
                user.CavingClubId,
                user.Locale,
                user.TimeZone,
                user.AvatarPreset,
                user.CreatedAt,
                user.UpdatedAt,
            }, ct);

            await WriteEntryAsync(archive, "visibility.json", new
            {
                RealName = user.RealNameVisibility.ToString(),
                Bio = user.BioVisibility.ToString(),
                Email = user.EmailVisibility.ToString(),
                Phone = user.PhoneVisibility.ToString(),
                CavingClub = user.CavingClubVisibility.ToString(),
                Address = user.AddressVisibility.ToString(),
                AddressPoint = user.AddressPointVisibility.ToString(),
            }, ct);

            await WriteEntryAsync(archive, "addresses.json", addresses.Select(a => new
            {
                a.Id,
                a.Label,
                a.Country,
                a.City,
                a.AddressText,
                Longitude = a.Geom?.X,
                Latitude = a.Geom?.Y,
                a.CreatedAt,
            }), ct);

            await WriteEntryAsync(archive, "preferences.json", new
            {
                Notifications = notifications
                    .OrderBy(p => p.Category).ThenBy(p => p.Channel)
                    .Select(p => new
                    {
                        Category = p.Category.ToString(),
                        Channel = p.Channel.ToString(),
                        Choice = p.Choice.ToString(),
                    }),
                Interface = JsonSerializer.Deserialize<JsonElement>(user.UiPreferences),
                CaveWatches = caveWatches,
            }, ct);

            await WriteEntryAsync(archive, "caving-groups.json", cavingGroups.Select(g => new
            {
                g.Id,
                g.Name,
                Role = g.Role.ToString(),
                JoinedAt = g.CreatedAt,
            }), ct);

            if (caver is not null)
            {
                await WriteEntryAsync(archive, "caver.json", new
                {
                    caver.Id,
                    caver.FullName,
                    caver.Email,
                    caver.Phone,
                    caver.Notes,
                }, ct);
            }

            await WriteEntryAsync(archive, "git-access.json", await GitAccessAsync(userId, ct), ct);
            await WriteEntryAsync(archive, "content.json", await ContentInventoryAsync(reader, ct), ct);
            await WriteEntryAsync(archive, "reading.json", await ReadingHistoryAsync(reader, ct), ct);
            await WriteReadmeAsync(archive, ct);
        }

        buffer.Position = 0;
        var storagePath = await fileStore.SaveAsync(buffer, ".zip", ct);
        return (storagePath, buffer.Length);
    }

    /// <summary>
    /// What the user has authored, as identifiers and names. No geometry — see the note on the
    /// handler for why coordinates cannot be packaged here. A record the user may no longer read
    /// is its kind and its date.
    /// </summary>
    private async Task<object> ContentInventoryAsync(AccessContext reader, CancellationToken ct)
    {
        var userId = reader.UserId;

        // One inventory over the supertype covers caves, entrances, centerlines and every
        // generic kind (the soft-delete query filter hides deleted rows).
        var features = await db.Features.AsNoTracking()
            .Where(f => f.OwnerUserId == userId)
            .Select(f => new { f.Id, f.Kind, f.Name, f.CreatedAt })
            .ToListAsync(ct);
        var readableFeatures = await db.Features.AsNoTracking()
            .Where(f => f.OwnerUserId == userId)
            .VisibleTo(reader, db.Features, db.FeatureSetMembers)
            .Select(f => f.Id)
            .ToHashSetAsync(ct);

        var trips = await db.TripLogs.AsNoTracking()
            .Where(t => t.OwnerUserId == userId)
            .Select(t => new { t.Id, t.Title, t.TripDate, t.CreatedAt })
            .ToListAsync(ct);
        var readableTrips = await ReadableOwnAsync(db.TripLogs, reader, AccessDomain.TripLogs, ct);

        // A layer is shown by a rule of its own, which also asks about the cave it is tied to.
        var geofiles = await db.Geofiles.AsNoTracking()
            .Where(g => g.OwnerUserId == userId)
            .Select(g => new { g.Id, g.Name, g.CreatedAt })
            .ToListAsync(ct);
        var readableGeofiles = await GeofileReads.ShownIdsAsync(
            db, protection, reader, [.. geofiles.Select(g => g.Id)], ct);

        var mapViews = await db.MapViews.AsNoTracking()
            .Where(v => v.OwnerUserId == userId)
            .Select(v => new { v.Id, v.Name, v.CreatedAt })
            .ToListAsync(ct);
        var readableMapViews = await ReadableOwnAsync(db.MapViews, reader, AccessDomain.MapViews, ct);

        var checklists = await db.Checklists.AsNoTracking()
            .Where(c => c.OwnerUserId == userId)
            .Select(c => new { c.Id, c.Title, c.CreatedAt })
            .ToListAsync(ct);
        var readableChecklists = await ReadableOwnAsync(db.Checklists, reader, AccessDomain.Checklists, ct);

        var events = await db.Events.AsNoTracking()
            .Where(e => e.OwnerUserId == userId)
            .Select(e => new { e.Id, e.Title, e.Kind, e.StartDate, e.CreatedAt })
            .ToListAsync(ct);
        var readableEvents = await ReadableOwnAsync(db.Events, reader, AccessDomain.Events, ct);

        // Uploader identity lives on the revision a file belongs to, so the personal-data
        // export reaches it through that join rather than through the file row. A file is read
        // under the document it belongs to.
        var files = await (from file in db.StoredFiles.AsNoTracking()
                           join version in db.DocumentVersions.AsNoTracking()
                               on file.DocumentVersionId equals version.Id
                           where version.UploadedBy == userId
                           select new { file.Id, file.OriginalName, file.SizeBytes, file.CreatedAt, version.DocumentId })
            .ToListAsync(ct);
        var readableDocuments = await ReadableDocumentsAsync(reader, files.Select(f => f.DocumentId), ct);

        return new
        {
            // A saved filter is the person's own words — a question, not a record — so it travels
            // whole: name, description, the question itself and who it is shared with.
            SavedFilters = await SavedFiltersAsync(userId, ct),
            Features = features.Select(f => readableFeatures.Contains(f.Id)
                ? new { f.Id, Kind = f.Kind.ToString(), f.Name, f.CreatedAt }
                : Unreadable(f.Kind.ToString(), f.CreatedAt)),
            TripLogs = trips.Select(t => readableTrips.Contains(t.Id)
                ? t
                : Unreadable(nameof(TripLog), t.CreatedAt)),
            Geofiles = geofiles.Select(g => readableGeofiles.Contains(g.Id)
                ? g
                : Unreadable(nameof(Geofile), g.CreatedAt)),
            MapViews = mapViews.Select(v => readableMapViews.Contains(v.Id)
                ? v
                : Unreadable(nameof(MapView), v.CreatedAt)),
            Checklists = checklists.Select(c => readableChecklists.Contains(c.Id)
                ? c
                : Unreadable(nameof(Checklist), c.CreatedAt)),
            Events = events.Select(e => readableEvents.Contains(e.Id)
                ? new { e.Id, e.Title, Kind = e.Kind.ToString(), e.StartDate, e.CreatedAt }
                : Unreadable(e.Kind.ToString(), e.CreatedAt)),
            // What this account has confirmed as settled on a trip's list, which is a record of
            // something this person said and therefore theirs to be given a copy of. Only the
            // identities travel: the words of the line belong to whoever wrote the list.
            ChecklistTicks = await db.TripChecklistTicks.AsNoTracking()
                .Where(t => t.TickedByUserId == userId)
                .Select(t => new { t.TripLogId, t.ChecklistId, t.ItemId, t.TickedAt })
                .ToListAsync(ct),
            Files = files.Select(f => readableDocuments.Contains(f.DocumentId)
                ? new { f.Id, f.OriginalName, f.SizeBytes, f.CreatedAt }
                : Unreadable("File", f.CreatedAt)),
        };
    }

    /// <summary>What is said of a record the account may no longer read.</summary>
    private static object Unreadable(string kind, DateTimeOffset createdAt) => new { Kind = kind, CreatedAt = createdAt };

    /// <summary>The rows of one kind the account owns and may still read.</summary>
    private static Task<HashSet<Guid>> ReadableOwnAsync<T>(
        IQueryable<T> rows, AccessContext reader, AccessDomain domain, CancellationToken ct)
        where T : class, IProtectedEntity
    {
        var userId = reader.UserId;
        return rows.AsNoTracking()
            .Where(r => r.OwnerUserId == userId)
            .VisibleTo(reader, domain)
            .Select(r => r.Id)
            .ToHashSetAsync(ct);
    }

    /// <summary>
    /// Of some documents, the ones the account may read. A document in the bin is decided as it
    /// would be outside it: binning takes a document from nobody's record of their own uploads.
    /// </summary>
    private async Task<HashSet<Guid>> ReadableDocumentsAsync(
        AccessContext reader, IEnumerable<Guid> documentIds, CancellationToken ct)
    {
        var ids = documentIds.Distinct().ToList();
        var documents = await db.Documents.AsNoTracking().IgnoreQueryFilters()
            .Where(d => ids.Contains(d.Id))
            .ToListAsync(ct);
        return await DocumentAccessRules.ReadableAsync(db, access, reader, documents, ct);
    }

    /// <summary>
    /// The person's account on the installation's git server and their tokens for it: the name they
    /// chose, the labels they gave, and the dates. Never a token — none is kept to give — and nothing
    /// of the git server's own numbers.
    /// </summary>
    private async Task<object> GitAccessAsync(Guid userId, CancellationToken ct) => new
    {
        Account = await db.GitAccounts.AsNoTracking()
            .Where(a => a.UserId == userId)
            .Select(a => new { a.Username, State = a.State.ToString(), a.CreatedAt })
            .FirstOrDefaultAsync(ct),
        Tokens = await db.GitTokens.AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderBy(t => t.CreatedAt)
            .Select(t => new { t.Name, Access = t.Access.ToString(), t.LastEight, t.CreatedAt, t.ExpiresAt, t.RevokedAt })
            .ToListAsync(ct),
    };

    private async Task<object> SavedFiltersAsync(Guid userId, CancellationToken ct)
    {
        var rows = await (from filter in db.SavedFilters.AsNoTracking()
                          where filter.OwnerUserId == userId
                          join cavingGroup in db.CavingGroups.AsNoTracking()
                              on filter.CavingGroupId equals (Guid?)cavingGroup.Id into groups
                          from cavingGroup in groups.DefaultIfEmpty()
                          orderby filter.Name
                          select new
                          {
                              filter.Id,
                              filter.Name,
                              filter.Description,
                              filter.Document,
                              filter.Visibility,
                              filter.CavingGroupId,
                              CavingGroupName = cavingGroup == null ? null : cavingGroup.Name,
                              filter.CreatedAt,
                              filter.UpdatedAt,
                          })
            .ToListAsync(ct);

        return rows.Select(f => new
        {
            f.Id,
            f.Name,
            f.Description,
            // Re-read and re-written rather than copied, so this archive keeps its promise of no
            // coordinates even for a row somebody wrote an anchor into by hand. A document this
            // version cannot read is named as such rather than reproduced.
            Document = FilterDocument.Deserialize(f.Document) is { } document
                ? JsonSerializer.Deserialize<JsonElement>(FilterDocument.Serialize(document with { Anchor = null }))
                : (JsonElement?)null,
            Audience = new
            {
                Visibility = f.Visibility.ToString(),
                f.CavingGroupId,
                f.CavingGroupName,
            },
            f.CreatedAt,
            f.UpdatedAt,
        }).ToList();
    }

    /// <summary>
    /// The record this installation holds of the user having taken a copy of a document.
    /// It is data about them rather than about the documents, so a request for a copy of
    /// their own data owes it to them even though nobody asked for it to be collected.
    /// Identifiers, times and titles only — the documents themselves are not reproduced,
    /// for the same reason the rest of this archive names records rather than copying them —
    /// and of a document since closed to the account, that one was read and when.
    /// </summary>
    private async Task<object> ReadingHistoryAsync(AccessContext reader, CancellationToken ct)
    {
        var userId = reader.UserId;
        var reads = await (from read in db.FileAccessEvents.AsNoTracking()
                           join document in db.Documents.AsNoTracking() on read.DocumentId equals document.Id
                           where read.UserId == userId
                           orderby read.Id descending
                           select new { read.At, read.DocumentId, document.Title, read.FileId })
            .ToListAsync(ct);
        var readable = await ReadableDocumentsAsync(reader, reads.Select(r => r.DocumentId), ct);
        return reads.Select(r => readable.Contains(r.DocumentId)
            ? (object)r
            : new { Kind = nameof(Document), r.At });
    }

    private static async Task WriteEntryAsync(ZipArchive archive, string name, object value, CancellationToken ct)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await JsonSerializer.SerializeAsync(stream, value, WriteOptions, ct);
    }

    private static async Task WriteReadmeAsync(ZipArchive archive, CancellationToken ct)
    {
        var entry = archive.CreateEntry("README.txt", CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(
            """
            This archive holds the personal data SilexGIS stores about your account:

              account.json      profile fields and the address you sign in with
              visibility.json   who you chose to show each profile field to
              addresses.json    your saved addresses, with coordinates where you set one
              preferences.json  notification and interface settings, and the caves you watch
              caver.json          your entry in the roster of people
              caving-groups.json  the caving groups you belong to
              git-access.json   your account on this installation's git server and your
                                git tokens' names and dates (never a token itself)
              content.json      what you have authored: identifiers, names and dates, and
                                your saved filters in full
              reading.json      when you took a copy of a document, and which one

            A record you may no longer read is listed by its kind and date only, without its
            name or identifier.

            The records you authored are not reproduced here in full. Use the export options on
            the caves, features and trip pages for those — they apply the rules that protect
            sensitive locations, which a bulk copy of the database could not.
            """), ct);
    }
}

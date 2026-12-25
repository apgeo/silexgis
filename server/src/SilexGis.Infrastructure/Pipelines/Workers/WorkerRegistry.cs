// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>Who acts on a worker: an account that may change the settings, and whether it is a full administrator.</summary>
public readonly record struct WorkerKeeper(Guid UserId, bool IsFullAdmin);

/// <summary>A worker to issue.</summary>
/// <param name="OperatorUserId">The account that answers for it; null for the caller.</param>
public sealed record WorkerIssue(
    string Name,
    IReadOnlyList<string> Capabilities,
    Guid? OperatorUserId,
    bool OnDemand,
    int MaxConcurrent,
    bool SandboxAttested,
    string? SandboxNote,
    bool ExactLocations);

/// <summary>What to change of a worker. A member that is null is left as it is; an empty note is no note.</summary>
public sealed record WorkerChange(
    string? Name,
    IReadOnlyList<string>? Capabilities,
    Guid? OperatorUserId,
    bool? OnDemand,
    int? MaxConcurrent,
    bool? Enabled,
    bool? SandboxAttested,
    string? SandboxNote,
    bool? ExactLocations)
{
    /// <summary>Whether it switches the worker off and says nothing else: taking trust away, which is always allowed.</summary>
    public bool OnlySwitchesOff => this == new WorkerChange(null, null, null, null, null, Enabled: false, null, null, null);
}

/// <summary>How an act on a worker ended.</summary>
/// <param name="Worker">The worker as it is now; null when the act was refused.</param>
/// <param name="Token">A new token, in clear, for the one answer that ever holds it.</param>
/// <param name="Refused">Why not, as a code of <see cref="WorkerAdminCodes"/>; null when it was done.</param>
public sealed record WorkerAct(PipelineWorker? Worker, string? Token = null, string? Refused = null)
{
    internal static WorkerAct Refuse(string code) => new(null, null, code);
}

/// <summary>
/// The build workers' records: issuing, changing, a new token, withdrawing, telling whose token a
/// call carries, and what a worker's own calls leave on its row.
/// </summary>
/// <remarks>
/// <para>
/// Every act of a person is decided behind a lock of the row, by the one rule of
/// <see cref="WorkerKeeping"/>, and saved like any other change, so the change history has it under
/// the caller's name. The acts that change whom a machine may be trusted with — its token, its
/// operator, the switch for protected caves, the statement about its set-up — are written as
/// changes of permission as well, with the start of the token, which every record of a download
/// names too: from a download to the token that asked, to who issued it.
/// </para>
/// <para>
/// A withdrawn worker is not there for any of them but withdrawing, which may be asked twice.
/// </para>
/// </remarks>
public sealed class WorkerRegistry(SilexGisDbContext db, TimeProvider clock)
{
    /// <summary>How finely a worker's last call is recorded: a worker with a task calls every few seconds.</summary>
    public static readonly TimeSpan LastSeenResolution = TimeSpan.FromSeconds(10);

    /// <summary>The entity type a worker's changes of permission are filed under.</summary>
    public const string AuditEntityType = nameof(PipelineWorker);

    /// <summary>
    /// The worker whose token <paramref name="bearer"/> is, read without tracking; null for a value
    /// that is no worker's token, one nobody holds, and one withdrawn or replaced — one answer for
    /// all. A worker that is switched off is still known: it is told so, and offered nothing.
    /// </summary>
    public async Task<PipelineWorker?> AuthenticateAsync(string? bearer, CancellationToken ct)
    {
        if (!WorkerTokens.IsPlausible(bearer))
        {
            return null;
        }

        var hash = WorkerTokens.Hash(bearer!);
        return await db.PipelineWorkers.AsNoTracking()
            .FirstOrDefaultAsync(w => w.TokenHash == hash && w.RevokedAt == null, ct);
    }

    /// <summary>
    /// The row of a worker that has already been let in, as it is now; null when it was withdrawn or
    /// given another token since. What a call is decided on is read here, not taken from its start:
    /// a claim is held open for many seconds, and an upload lasts minutes.
    /// </summary>
    public async Task<PipelineWorker?> CurrentAsync(PipelineWorker worker, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return await db.PipelineWorkers.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == worker.Id && w.TokenHash == worker.TokenHash && w.RevokedAt == null, ct);
    }

    /// <summary>Every worker, the withdrawn ones last, each group by name.</summary>
    public async Task<IReadOnlyList<PipelineWorker>> ListAsync(CancellationToken ct) =>
        await db.PipelineWorkers.AsNoTracking()
            .OrderBy(w => w.RevokedAt != null).ThenBy(w => w.Name).ThenByDescending(w => w.CreatedAt)
            .ToListAsync(ct);

    /// <summary>The workers not withdrawn that called within <paramref name="within"/>, on the database's clock.</summary>
    public Task<IReadOnlySet<Guid>> OnlineAsync(TimeSpan within, CancellationToken ct) =>
        WorkerTasksSql.OnlineAsync(db, within, ct);

    /// <summary>How many tasks each worker holds now; a worker that holds none is not in it.</summary>
    public async Task<IReadOnlyDictionary<Guid, int>> HoldingAsync(CancellationToken ct) =>
        await db.PipelineWorkerTasks.AsNoTracking()
            .Where(t => t.State == PipelineWorkerTaskState.Claimed && t.WorkerId != null)
            .GroupBy(t => t.WorkerId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);

    /// <summary>Issues a worker and its first token.</summary>
    public async Task<WorkerAct> IssueAsync(WorkerKeeper by, WorkerIssue issue, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(issue);
        var operatorId = issue.OperatorUserId ?? by.UserId;
        if (WorkerKeeping.Refusal(by.IsFullAdmin, by.UserId, operatorId, issue.ExactLocations) is { } refused)
        {
            return WorkerAct.Refuse(refused);
        }

        var name = issue.Name.Trim();
        var capabilities = Distinct(issue.Capabilities);
        if (await ProblemAsync(name, capabilities, operatorId, except: null, ct) is { } problem)
        {
            return WorkerAct.Refuse(problem);
        }

        var now = clock.GetUtcNow();
        var (token, hash, prefix) = WorkerTokens.Mint();
        var worker = new PipelineWorker
        {
            Name = name,
            TokenHash = hash,
            TokenPrefix = prefix,
            TokenSetBy = by.UserId,
            TokenSetAt = now,
            Capabilities = capabilities,
            OperatorUserId = operatorId,
            OnDemand = issue.OnDemand,
            MaxConcurrent = issue.MaxConcurrent,
            SandboxNote = NoteOf(issue.SandboxNote),
            CreatedBy = by.UserId,
            CreatedAt = now,
        };
        var changes = new Changes
        {
            ["token"] = (null, prefix),
            ["operatorUserId"] = (null, operatorId.ToString()),
        };
        if (issue.ExactLocations)
        {
            Switch(worker, true, by, now, changes);
        }

        if (issue.SandboxAttested)
        {
            Attest(worker, true, by, now, changes);
        }

        db.PipelineWorkers.Add(worker);
        Record(by, worker, changes);
        return await SaveAsync(ct) ? new WorkerAct(worker, token) : WorkerAct.Refuse(WorkerAdminCodes.NameTaken);
    }

    /// <summary>
    /// Changes a worker. The caller must be able to keep it as it is and as it would become, except
    /// for switching it off and nothing else. What it holds now it goes on holding: a right taken
    /// away is felt at its next download and its next claim.
    /// </summary>
    public async Task<WorkerAct> ChangeAsync(WorkerKeeper by, Guid id, WorkerChange change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await HeldAsync(id, ct) is not { } worker)
        {
            return WorkerAct.Refuse(WorkerAdminCodes.NotFound);
        }

        if (!change.OnlySwitchesOff
            && (MayKeep(by, worker) ?? WorkerKeeping.Refusal(
                by.IsFullAdmin, by.UserId, change.OperatorUserId ?? worker.OperatorUserId,
                change.ExactLocations ?? worker.ExactLocations)) is { } refused)
        {
            return WorkerAct.Refuse(refused);
        }

        var name = change.Name?.Trim() is { } asked && asked != worker.Name ? asked : null;
        var capabilities = change.Capabilities is { } wanted && !worker.Capabilities.ToHashSet(StringComparer.Ordinal).SetEquals(wanted)
            ? Distinct(wanted)
            : null;
        var operatorId = change.OperatorUserId != worker.OperatorUserId ? change.OperatorUserId : null;
        if (await ProblemAsync(name, capabilities, operatorId, except: id, ct) is { } problem)
        {
            return WorkerAct.Refuse(problem);
        }

        var now = clock.GetUtcNow();
        var changes = new Changes();
        worker.Name = name ?? worker.Name;
        worker.Capabilities = capabilities ?? worker.Capabilities;
        worker.OnDemand = change.OnDemand ?? worker.OnDemand;
        worker.MaxConcurrent = change.MaxConcurrent ?? worker.MaxConcurrent;
        worker.Enabled = change.Enabled ?? worker.Enabled;
        worker.SandboxNote = change.SandboxNote is { } note ? NoteOf(note) : worker.SandboxNote;
        if (operatorId is { } newOperator)
        {
            changes["operatorUserId"] = (worker.OperatorUserId?.ToString(), newOperator.ToString());
            worker.OperatorUserId = newOperator;
        }

        if (change.ExactLocations is { } exact && exact != worker.ExactLocations)
        {
            Switch(worker, exact, by, now, changes);
        }

        if (change.SandboxAttested is { } attested && attested != worker.SandboxAttested)
        {
            Attest(worker, attested, by, now, changes);
        }

        Record(by, worker, changes);
        if (!await SaveAsync(ct))
        {
            return WorkerAct.Refuse(WorkerAdminCodes.NameTaken);
        }

        await transaction.CommitAsync(ct);
        return new WorkerAct(worker);
    }

    /// <summary>
    /// Gives a worker a new token; the old one opens nothing from then on. A task it holds is not
    /// taken back here: it runs out unless the machine is given the new token in time.
    /// </summary>
    public async Task<WorkerAct> NewTokenAsync(WorkerKeeper by, Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await HeldAsync(id, ct) is not { } worker)
        {
            return WorkerAct.Refuse(WorkerAdminCodes.NotFound);
        }

        // Whoever holds the token is sent what the worker may have, so a new one is given only to
        // somebody who could have issued the worker as it stands.
        if (MayKeep(by, worker) is { } refused)
        {
            return WorkerAct.Refuse(refused);
        }

        var (token, hash, prefix) = WorkerTokens.Mint();
        Record(by, worker, new Changes { ["token"] = (worker.TokenPrefix, prefix) });
        worker.TokenHash = hash;
        worker.TokenPrefix = prefix;
        worker.TokenSetBy = by.UserId;
        worker.TokenSetAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new WorkerAct(worker, token);
    }

    /// <summary>
    /// Withdraws a worker for good, and takes back what it holds; with <paramref name="stopReuse"/>,
    /// what it built stands in for no later build. Asked again of a worker already withdrawn it does
    /// the rest and changes nothing else, so that the second thought about its results needs no other
    /// route. False when there is no such worker.
    /// </summary>
    public async Task<bool> WithdrawAsync(Guid id, bool stopReuse, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await WorkerTasksSql.LockWorkerAsync(db, id, ct);
        var worker = await db.PipelineWorkers.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (worker is null)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        worker.RevokedAt ??= now;
        worker.ReuseStoppedAt ??= stopReuse ? now : null;
        await db.SaveChangesAsync(ct);
        await WorkerTasksSql.CloseHeldAsync(db, id, ct);
        if (stopReuse)
        {
            await WorkerTasksSql.StopReusingAsync(db, id, ct);
        }

        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>Keeps what a worker said of itself, and that it called. The record passed in is brought up to date with it.</summary>
    /// <remarks>
    /// Written round the save, like the two below: what a machine says of itself is bookkeeping, not
    /// the act of a person, and saved as a change it would write a history row at every check-in.
    /// </remarks>
    public async Task CheckedInAsync(PipelineWorker worker, WorkerAnnouncement announcement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(announcement);
        var json = WorkerProtocol.ToJson(announcement);
        await WorkerTasksSql.CheckedInAsync(db, worker.Id, announcement.Software, announcement.Protocol, json, ct);
        worker.Software = announcement.Software;
        worker.Protocol = announcement.Protocol;
        worker.Announcement = json;
    }

    /// <summary>Keeps that a worker called, at most once in <see cref="LastSeenResolution"/>.</summary>
    public async Task SeenAsync(PipelineWorker worker, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        await WorkerTasksSql.SeenAsync(db, worker.Id, LastSeenResolution, ct);
    }

    /// <summary>Keeps why a worker's claim left steps for others; an empty list says it left none.</summary>
    public async Task NotOfferedAsync(PipelineWorker worker, IReadOnlyList<WorkerNotOffered> notOffered, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(notOffered);
        var json = notOffered.Count == 0 ? null : JsonSerializer.Serialize(notOffered, JsonSerializerOptions.Web);
        await db.PipelineWorkers.Where(w => w.Id == worker.Id && w.NotOffered != json)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.NotOffered, json), ct);
        worker.NotOffered = json;
    }

    /// <summary>What <see cref="NotOfferedAsync"/> kept.</summary>
    public static IReadOnlyList<WorkerNotOffered> NotOfferedOf(PipelineWorker worker)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return worker.NotOffered is { } json
            ? JsonSerializer.Deserialize<List<WorkerNotOffered>>(json, JsonSerializerOptions.Web) ?? []
            : [];
    }

    /// <summary>The row of a worker that is not withdrawn, locked and then read; null when there is none.</summary>
    private async Task<PipelineWorker?> HeldAsync(Guid id, CancellationToken ct) =>
        await WorkerTasksSql.LockWorkerAsync(db, id, ct) ? await db.PipelineWorkers.FirstAsync(w => w.Id == id, ct) : null;

    private static string? MayKeep(WorkerKeeper by, PipelineWorker worker) =>
        WorkerKeeping.Refusal(by.IsFullAdmin, by.UserId, worker.OperatorUserId, worker.ExactLocations);

    /// <summary>What is wrong with the values a worker is about to be given; each null is not being given.</summary>
    private async Task<string?> ProblemAsync(
        string? name, IReadOnlyList<string>? capabilities, Guid? operatorId, Guid? except, CancellationToken ct)
    {
        if (capabilities?.Except(WorkerOffer.KnownCapabilities, StringComparer.Ordinal).Any() == true)
        {
            return WorkerAdminCodes.CapabilityUnknown;
        }

        if (operatorId is { } account && !await AccountStanding.IsOpenAsync(db, account, clock.GetUtcNow(), ct))
        {
            return WorkerAdminCodes.OperatorUnknown;
        }

        return name is not null
            && await db.PipelineWorkers.AnyAsync(w => w.Name == name && w.RevokedAt == null && w.Id != except, ct)
                ? WorkerAdminCodes.NameTaken
                : null;
    }

    private static List<string> Distinct(IReadOnlyList<string> capabilities) => [.. capabilities.Distinct(StringComparer.Ordinal)];

    private static string? NoteOf(string? note) => string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    private static void Switch(PipelineWorker worker, bool on, WorkerKeeper by, DateTimeOffset now, Changes changes)
    {
        changes["exactLocations"] = (Text(worker.ExactLocations), Text(on));
        worker.ExactLocations = on;
        worker.ExactLocationsSetBy = by.UserId;
        worker.ExactLocationsSetAt = now;
    }

    private static void Attest(PipelineWorker worker, bool on, WorkerKeeper by, DateTimeOffset now, Changes changes)
    {
        changes["sandboxAttested"] = (Text(worker.SandboxAttested), Text(on));
        worker.SandboxAttested = on;
        worker.SandboxAttestedBy = by.UserId;
        worker.SandboxAttestedAt = now;
    }

    private static string Text(bool value) => value ? "true" : "false";

    /// <summary>What each member of a change of permission was and is.</summary>
    private sealed class Changes : Dictionary<string, (string? Old, string? New)>;

    /// <summary>One entry for a change of whom a worker may be trusted with; none when nothing of it changed.</summary>
    private void Record(WorkerKeeper by, PipelineWorker worker, Changes changes)
    {
        if (changes.Count == 0)
        {
            return;
        }

        // The token the change was made under, when it is not the token that changed.
        changes.TryAdd("token", (worker.TokenPrefix, worker.TokenPrefix));
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = by.UserId,
            Action = AuditActions.PermissionChanged,
            EntityType = AuditEntityType,
            EntityId = worker.Id.ToString(),
            Changes = JsonSerializer.Serialize(changes.ToDictionary(
                c => c.Key,
                c => new Dictionary<string, string?> { ["old"] = c.Value.Old, ["new"] = c.Value.New })),
        });
    }

    /// <summary>Saves; false when another worker took the name between the look and the save.</summary>
    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_pipeline_workers_name_active",
        })
        {
            return false;
        }
    }
}

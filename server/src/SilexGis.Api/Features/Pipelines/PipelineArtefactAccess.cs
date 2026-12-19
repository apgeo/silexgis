// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// Who may list and download the files a build's steps made: the one place the slice decides it,
/// on top of the decision for the build itself.
/// </summary>
/// <remarks>
/// <para>
/// A build's files are the cave's survey in every form it has: its compiled outputs are the cave's
/// passages drawn over a grid, and its snapshot, configuration, log and list of inputs name fixed
/// points, stations and people. None of them can be made less exact, so nothing is degraded: a
/// caller who may not place the cave exactly is told there is no such build, on the list and on
/// the download alike, through the same decision every survey surface takes.
/// </para>
/// <para>
/// A caller who sees the build and may not read its logs is given its outputs alone. Everything
/// else quotes the repository the way a step's log does, and a step's log is kept to those who
/// hold the right to read a linked repository's logs; such a caller asking for one of those files
/// is forbidden, the answer the log gives the same caller.
/// </para>
/// </remarks>
internal static class PipelineArtefactAccess
{
    public const string ArtefactNotFoundCode = "pipeline_artefact.not_found";

    /// <summary>
    /// The kinds a caller who sees the build may be given; every other kind needs the right to read
    /// the link's logs. The outputs alone: the configuration quotes the repository as the log does.
    /// </summary>
    public static bool ForReaders(string kind) => kind is ArtefactKinds.TherionOutput;

    /// <summary>
    /// The artefact of a build the caller may see — and, for a kind that is not for readers, whose
    /// logs the caller may read — with the build's cave; else not found, or forbidden.
    /// </summary>
    public static async Task<Found<PipelineArtefact>> SeeArtefactAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        Guid runId, Guid artefactId, CancellationToken ct)
    {
        var run = await PipelineAccess.RunProjectAsync(db, access, protection, ctx, runId, PipelineRight.See, ct);
        if (run.Problem is { } problem)
        {
            return Found<PipelineArtefact>.Answer(problem);
        }

        var artefact = await db.PipelineArtefacts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == artefactId && a.PipelineRunId == runId, ct);
        if (artefact is null)
        {
            return Found<PipelineArtefact>.Answer(ApiProblems.NotFound(ArtefactNotFoundCode));
        }

        return !ForReaders(artefact.Kind) && !await PipelineAccess.HoldsAsync(access, ctx, run.Value!, PipelineRight.Logs, ct)
            ? Found<PipelineArtefact>.Answer(ApiProblems.Forbidden())
            : new Found<PipelineArtefact>(artefact, run.Cave, null);
    }
}

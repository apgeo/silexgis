// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Shell;

/// <summary>
/// Whether a build may run the commands its definition gives: the operator offers the image, a full
/// administrator allowed the repository, and the person who started the build may start its builds.
/// </summary>
/// <remarks>
/// Anybody who can push to a repository writes its pipeline file, so the file's word is worth
/// nothing here. A build the watched branch started has no known person behind it — whoever pushed is
/// known to the repository's server and not to this one — and is refused like any other starter
/// nobody vouches for. Asked when the build is planned, so that it fails before anything is
/// compiled, and again right before the commands run, because hours can lie between the two and
/// each of the three can be taken back.
/// </remarks>
public sealed class ShellGate(SilexGisDbContext db, IAccessService access, IOptions<PipelineOptions> options, TimeProvider clock)
{
    /// <summary>The stable code of why <paramref name="run"/> may not run commands in <paramref name="images"/>; null when it may.</summary>
    public async Task<string?> RefusalAsync(PipelineRun run, IEnumerable<string> images, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(images);
        if (images.Any(name => options.Value.ShellImage(name) is null))
        {
            return PipelineFailureSentences.ShellImageUnknown;
        }

        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == run.PipelineProjectId, ct);
        if (project is not { CommandsAllowed: true })
        {
            return PipelineFailureSentences.ShellNotAllowed;
        }

        // A locked account starts nothing any more, and keeps the rights its rows give it.
        if (run.RequestedBy is not { } starter || !await AccountStanding.IsOpenAsync(db, starter, clock.GetUtcNow(), ct))
        {
            return PipelineFailureSentences.ShellStarter;
        }

        var account = await AccessContextResolver.ResolveAsync(db, starter, ct);
        var held = await access.EffectiveAsync(account, project, ct);
        var needed = PipelineProjectRules.ActionFor(PipelineRight.See) | PipelineProjectRules.ActionFor(PipelineRight.Build);
        return (held & needed) == needed ? null : PipelineFailureSentences.ShellStarter;
    }
}

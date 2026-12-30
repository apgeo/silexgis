// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>What saving a build's file as a document would make, for the dialog that asks.</summary>
/// <param name="CaveId">The cave it becomes a document of: the one the file's target feeds.</param>
/// <param name="CaveName">That cave's name.</param>
/// <param name="Title">The title proposed for a new document.</param>
/// <param name="Private">Whether it is kept private and off the cave's page, whoever reads the cave.</param>
/// <param name="PrivateReason">
/// Why: <c>protected</c> when the location of a cave the repository covers is protected or that cave is
/// gone for good, <c>readByFewer</c> when another cave it covers is read by fewer people than this one;
/// null when it is not private.
/// </param>
/// <param name="Existing">The document this output was saved to before, when the caller may change it.</param>
public sealed record PipelineOutputDocumentOfferDto(
    Guid CaveId, string CaveName, string Title, bool Private, string? PrivateReason, PipelineSavedDocumentDto? Existing);

/// <summary>The document an output was saved to before.</summary>
/// <param name="DocumentId">The document.</param>
/// <param name="Title">Its title now.</param>
/// <param name="SameFile">Whether it already holds this very file.</param>
/// <param name="SavedAt">When the output was last saved to it.</param>
public sealed record PipelineSavedDocumentDto(Guid DocumentId, string Title, bool SameFile, DateTimeOffset SavedAt);

/// <summary>How a build's file is saved.</summary>
/// <param name="Title">The new document's title; left out, the one proposed. Not used for a revision, whose document keeps its own.</param>
/// <param name="RevisionOf">The document this output was saved to before, to add a revision to it; left out, a new document is made.</param>
public sealed record SavePipelineOutputRequest(string? Title = null, Guid? RevisionOf = null);

public sealed class SavePipelineOutputRequestValidator : AbstractValidator<SavePipelineOutputRequest>
{
    public SavePipelineOutputRequestValidator()
    {
        RuleFor(x => x.Title).MaximumLength(CaveDocumentMaker.MaxTitleLength);
    }
}

/// <summary>The document a build's file is now in.</summary>
/// <param name="Outcome"><c>created</c>, <c>revised</c>, or <c>unchanged</c> when the document held this very file already.</param>
/// <param name="DocumentId">The document.</param>
/// <param name="FileId">The file of its current revision.</param>
/// <param name="Narrowed">The document was open to others and was made private, because it has to be now.</param>
/// <param name="Detached">It was taken off the cave's page for the same reason.</param>
/// <param name="AttachedElsewhere">How many other things it still hangs on — a trip, a report — whose readers reach it there.</param>
public sealed record PipelineOutputSavedDto(
    string Outcome, Guid DocumentId, Guid FileId, bool Narrowed, bool Detached, int AttachedElsewhere);

/// <summary>
/// Saving one of a build's compiled files as a document of the cave, by a person's choice.
/// </summary>
/// <remarks>
/// It asks what adding a document to the cave by hand asks — the right to change the cave and the
/// right to make documents, or for a revision the right to change that document — after everything
/// the build itself asks: whoever may not place every cave the build covers is told there is no such
/// build. Only compiled outputs are saved: the log, the snapshot and the configuration quote the
/// repository, and keeping those is the release's and the survey version's business.
/// </remarks>
internal static class PipelineOutputDocumentEndpoints
{
    public const string NotAnOutputCode = "pipeline_artefact.not_an_output";

    /// <summary>The file's target feeds a cave now that the build did not cover when it was made.</summary>
    public const string CaveNotCoveredCode = "pipeline_artefact.cave_not_covered";

    public static void MapPipelineOutputDocuments(this RouteGroupBuilder runs)
    {
        runs.MapGet("/artefacts/{artefactId:guid}/document", OfferAsync)
            .WithName("getPipelineArtefactDocument")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("What saving a compiled output as a document of its cave would make, and the document it was saved to before.");
        runs.MapPost("/artefacts/{artefactId:guid}/document", SaveAsync)
            .WithName("savePipelineArtefactAsDocument")
            .WithValidation<SavePipelineOutputRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Saves a compiled output as a new document of its cave, or as a revision of the document it was saved to before. Needs the right to change the cave and to add documents.");
    }

    /// <summary>
    /// The caves of <paramref name="targets"/> the caller may add a document of <paramref name="run"/>'s files
    /// to, by target; one they may not, one the build did not cover, or a target without a cave is left out.
    /// </summary>
    public static async Task<IReadOnlySet<string>> SavableTargetsAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, PipelineProject project, PipelineRun run,
        IEnumerable<string?> targets, CancellationToken ct)
    {
        var savable = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in targets.Distinct())
        {
            if (await CaveOfAsync(db, project, target, ct) is { } cave
                && Covered(run, cave.Id)
                && await PipelineAccess.CaveWritableAsync(access, ctx, cave, ct))
            {
                savable.Add(target ?? string.Empty);
            }
        }

        return savable;
    }

    private static async Task<Results<Ok<PipelineOutputDocumentOfferDto>, UnauthorizedHttpResult, ProblemHttpResult>> OfferAsync(
        Guid runId,
        Guid artefactId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        OutputDocuments documents,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        var (output, cave, problem) = await OutputAsync(db, access, protection, ctx, runId, artefactId, ct);
        if (problem is not null)
        {
            return problem;
        }

        var before = await documents.BeforeAsync(output!, ct);
        var privacy = await documents.PrivacyAsync(output!, ct);
        var isPrivate = privacy != OutputPrivacy.AsTheCave;

        // Somebody who may change the document it was saved to may add a revision without the right to
        // make a new one.
        if (before is null && CaveDocumentMaker.AudienceOf(ctx, cave!, isPrivate).Refused)
        {
            return ApiProblems.Forbidden(CreateRules.ForbiddenCode);
        }

        return TypedResults.Ok(new PipelineOutputDocumentOfferDto(
            cave!.Id,
            cave.Name ?? string.Empty,
            OutputDocuments.TitleOf(output!.Project, output.Artefact),
            isPrivate,
            privacy switch
            {
                OutputPrivacy.Protected => "protected",
                OutputPrivacy.ReadByFewer => "readByFewer",
                _ => null,
            },
            before is null ? null : new PipelineSavedDocumentDto(before.DocumentId, before.Title, before.SameFile, before.SavedAt)));
    }

    private static async Task<Results<Ok<PipelineOutputSavedDto>, UnauthorizedHttpResult, ProblemHttpResult>> SaveAsync(
        Guid runId,
        Guid artefactId,
        SavePipelineOutputRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        UploadAllowanceService allowances,
        OutputDocuments documents,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is not { } ctx)
        {
            return TypedResults.Unauthorized();
        }

        var (output, _, problem) = await OutputAsync(db, access, protection, ctx, runId, artefactId, ct);
        if (problem is not null)
        {
            return problem;
        }

        // A saved file is as much stored content as an uploaded one, so it answers to the same limits.
        var allowance = await allowances.ForAsync(ctx.UserId, ct);
        if (UploadLimits.Refuse(allowance, PipelineRunEndpoints.FileNameOf(output!.Artefact.Path), output.Artefact.SizeBytes) is { } limit)
        {
            return LimitProblem(limit);
        }

        try
        {
            var saved = await documents.SaveAsync(output, request.Title, request.RevisionOf, ct);
            return TypedResults.Ok(new PipelineOutputSavedDto(
                saved.Outcome switch
                {
                    OutputSaveOutcome.Created => "created",
                    OutputSaveOutcome.Revised => "revised",
                    _ => "unchanged",
                },
                saved.DocumentId,
                saved.FileId,
                saved.Notes.Narrowed,
                saved.Notes.Detached,
                saved.Notes.AttachedElsewhere));
        }
        catch (OutputSaveRefused refused)
        {
            return refused.Code switch
            {
                CreateRules.ForbiddenCode => ApiProblems.Forbidden(refused.Code),
                OutputDocuments.DocumentNotFoundCode => ApiProblems.NotFound(refused.Code),
                _ => ApiProblems.Conflict(refused.Code, refused.Message),
            };
        }
        catch (DocumentWriteException moved)
        {
            // Somebody added a revision between the look and the write; asked again, it goes on top of theirs.
            return ApiProblems.Conflict(moved.Code, "The document changed meanwhile; save again.");
        }
    }

    /// <summary>
    /// The compiled output named, with its build, its link and the cave a document of it would be of —
    /// for a caller who may see the build and change that cave; else the problem to answer.
    /// </summary>
    private static async Task<(OutputToSave? Output, Feature? Cave, ProblemHttpResult? Problem)> OutputAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        Guid runId, Guid artefactId, CancellationToken ct)
    {
        var found = await PipelineArtefactAccess.SeeArtefactAsync(db, access, protection, ctx, runId, artefactId, ct);
        if (found.Problem is { } problem)
        {
            return (null, null, problem);
        }

        var artefact = found.Value!;
        if (!PipelineArtefactAccess.ForReaders(artefact.Kind) || artefact.OutputId is null)
        {
            return (null, null, ApiProblems.Conflict(NotAnOutputCode, "Only a file the build compiled can be saved as a document."));
        }

        var run = await db.PipelineRuns.AsNoTracking().FirstAsync(r => r.Id == runId, ct);
        var project = await db.PipelineProjects.AsNoTracking().FirstAsync(p => p.Id == run.PipelineProjectId, ct);
        if (await CaveOfAsync(db, project, artefact.TargetId, ct) is not { } cave)
        {
            return (null, null, ApiProblems.Conflict(PublishCodes.TargetUnbound, "The file's target feeds no cave now."));
        }

        // Bound to another cave since the build, the target's old file is still of the cave it was made
        // for: filed under the new one it would be a drawing of a cave it does not show.
        if (!Covered(run, cave.Id))
        {
            return (null, null, ApiProblems.Conflict(
                CaveNotCoveredCode, "The build was made before its target fed this cave; build again to save its file here."));
        }

        // The build's own floor held the caller to every cave the link covers now and the build
        // covered then, this one among them.
        return await PipelineAccess.CaveWritableAsync(access, ctx, cave, ct)
            ? (new OutputToSave(project, run, artefact, cave.Id, ctx), cave, null)
            : (null, null, ApiProblems.Forbidden(PipelineAccess.CaveWriteRequiredCode));
    }

    /// <summary>Whether the build was held to the cave when it was planned; one older than the list is taken at its link's word.</summary>
    private static bool Covered(PipelineRun run, Guid caveId) => run.CoveredCaves is null || run.CoveredCaves.Contains(caveId);

    private static async Task<Feature?> CaveOfAsync(SilexGisDbContext db, PipelineProject project, string? targetId, CancellationToken ct)
    {
        var caveId = targetId is null ? project.CaveFeatureId : await PipelineCaves.CaveOfTargetAsync(db, project, targetId, ct);
        return caveId is null ? null : await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId, ct);
    }

    private static ProblemHttpResult LimitProblem(string reason) => reason switch
    {
        UploadItemReasons.Empty => ApiProblems.BadRequest("file.empty", "The file is empty."),
        UploadItemReasons.TooLarge => ApiProblems.BadRequest("file.too_large", "The file is larger than a document may be here."),
        UploadItemReasons.TypeNotAccepted => ApiProblems.BadRequest(
            "file.type_not_accepted", "This installation does not accept files of this type."),
        _ => ApiProblems.Conflict("file.quota_exceeded", "There is not enough room left to store this file."),
    };
}

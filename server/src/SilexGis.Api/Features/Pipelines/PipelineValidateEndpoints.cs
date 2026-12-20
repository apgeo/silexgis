// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// Checks a pipeline definition without building it: for an editor, for the settings' text, and for
/// anybody who wants to know before they push.
/// </summary>
/// <remarks>
/// <para>
/// Any signed-in account may ask. The route reads no repository, no link and no cave: it answers only
/// about the text it was sent, resolved against the shipped templates and this installation's
/// published ones, which every account may read. Its answer repeats the caller's own input in
/// resolved form and nothing else.
/// </para>
/// <para>
/// A template's author may try a definition against a draft before publishing it, which cannot be
/// undone: the draft then stands in the catalogue under its own reference, for this answer only. It
/// still resolves for nobody else, no build can start from it, and nothing is stored — the route is a
/// POST that changes nothing.
/// </para>
/// </remarks>
public static class PipelineValidateEndpoints
{
    /// <summary>Always in the answer: what a check without the repository cannot know.</summary>
    public const string RepositoryUncheckedCode = "pipeline.validate_repository_unchecked";

    public static RouteGroupBuilder MapPipelineValidateEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/pipelines/validate", ValidateAsync)
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>()
            .WithName("validatePipelineDefinition")
            .WithValidation<ValidatePipelineRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Checks a pipeline definition as a build would, without building it or storing anything; a template's author may try it against a draft.");
        return api;
    }

    private static async Task<Results<Ok<ValidatePipelineResultDto>, UnauthorizedHttpResult, ProblemHttpResult>> ValidateAsync(
        ValidatePipelineRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        PipelineTemplateStore store,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        PipelineTemplate? draft = null;
        if (request.Draft is { } reference)
        {
            if (!AccessEvaluator.Decide(ctx, AccessDomain.PipelineTemplates, AccessAction.Write, null).Allowed)
            {
                return ApiProblems.Forbidden(PipelineTemplateEndpoints.ForbiddenCode);
            }

            PipelineTemplates.TryParseReference(reference, out var name, out var version);
            var row = await db.PipelineTemplates.AsNoTracking()
                .Where(t => t.Name == name && t.Version == version && t.State == PipelineTemplateState.Draft)
                .FirstOrDefaultAsync(ct);
            if (row is null)
            {
                return ApiProblems.NotFound(PipelineTemplateEndpoints.NotFoundCode);
            }

            // Published for this answer's catalogue only, which finds no draft; the row is untouched.
            draft = PipelineTemplateStore.ToTemplate(row) with { State = PipelineTemplateState.Published };
        }

        PipelineCheck check;
        if (request.Text is { } text)
        {
            var read = PipelineYamlReader.Read(Encoding.UTF8.GetBytes(text));
            check = read.Problem is { } refused
                ? PipelineFileCheck.Refused(refused)
                : await CheckAsync(read.Root!, read.Positions, read.PlainScalars, store, draft, ct);
        }
        else
        {
            var root = JsonNode.Parse(request.Document!.Value.GetRawText())!.AsObject();
            check = await CheckAsync(root, null, null, store, draft, ct);
        }

        var state = draft is not null && check.Template == draft.Reference
            ? PipelineFileCheck.StateName(PipelineTemplateState.Draft)
            : PipelineFileCheck.StateName(check.TemplateState);
        return TypedResults.Ok(new ValidatePipelineResultDto(
            check.Valid,
            [.. check.Problems.Select(p => new ValidatedProblemDto(p.Code, p.Message, p.Line, p.Column, p.Pointer))],
            check.Template,
            state,
            [.. check.Targets.Select(t => new ValidatedTargetDto(
                t.Id, t.Thconfig, t.Scale, t.Outputs?.Select(o => new ValidatedOutputDto(o.Id, o.Export, o.FromThconfig)).ToList()))],
            [
                .. check.Warnings.Select(w => new PipelineWarningDto(w.Code, w.Message)),
                new PipelineWarningDto(
                    RepositoryUncheckedCode,
                    "Whether the Therion configuration is in the repository, and whether the project compiles, is known only when it is built."),
            ]));
    }

    private static async Task<PipelineCheck> CheckAsync(
        JsonObject root,
        FilePositions? positions,
        IReadOnlyDictionary<string, string>? plain,
        PipelineTemplateStore store,
        PipelineTemplate? draft,
        CancellationToken ct)
    {
        var catalogue = await store.CatalogueForAsync(root, ct);
        if (draft is not null)
        {
            catalogue = catalogue.With([draft]);
        }

        return PipelineFileCheck.Check(root, positions, plain, catalogue, store.Limits);
    }
}

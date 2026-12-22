// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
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
/// Any signed-in account may ask. The route reads no repository and no cave: it answers only about
/// the text it was sent, resolved against the shipped templates and this installation's published
/// ones, which every account may read. Its answer repeats the caller's own input in resolved form —
/// and, for a caller who names a link they may change, which outside addresses the text names that
/// the link would not be heard by here; for anybody else the link is not looked at.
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

    /// <summary>Advice: the definition names an outside address that is not available to the link here.</summary>
    public const string EndpointUnavailableCode = "pipeline.file_endpoint_unavailable";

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
        IAccessService access,
        FeatureProtection protection,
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

        var endpointAdvice = await EndpointAdviceAsync(db, access, protection, ctx, request.ProjectId, check, ct);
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
                .. endpointAdvice,
                new PipelineWarningDto(
                    RepositoryUncheckedCode,
                    "Whether the Therion configuration is in the repository, and whether the project compiles, is known only when it is built."),
            ]));
    }

    /// <summary>
    /// For a caller who may change the link named: each key the definition names that no address
    /// here admits the link for. A key that names nothing is not an error in the file — the same
    /// file is checked by clubs that have other addresses — so this is advice, and only to whoever
    /// could see the link's addresses anyway; to anybody else the link is not looked at.
    /// </summary>
    private static async Task<IReadOnlyList<PipelineWarningDto>> EndpointAdviceAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, Guid? projectId,
        PipelineCheck check, CancellationToken ct)
    {
        if (projectId is not { } id || check.Definition is not { } definition
            || (definition.AfterBuild.Count == 0 && definition.AfterPublish.Count == 0))
        {
            return [];
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is not null || !await PipelineAccess.HoldsAsync(access, ctx, found.Value!, PipelineRight.Edit, ct))
        {
            return [];
        }

        var project = found.Value!;
        var keys = definition.AfterBuild.Concat(definition.AfterPublish).Distinct(StringComparer.Ordinal).ToList();
        var endpoints = await db.PipelineWebhookEndpoints.AsNoTracking().Where(e => keys.Contains(e.Key)).ToListAsync(ct);
        var advice = new List<PipelineWarningDto>();
        foreach (var (type, list) in new[]
        {
            (PipelineEventTypes.RunFinished, definition.AfterBuild),
            (PipelineEventTypes.ReleasePublished, definition.AfterPublish),
        })
        {
            foreach (var key in list.Where(k => !WebhookEndpointRules.Exists(endpoints.FirstOrDefault(e => e.Key == k), project, type)))
            {
                advice.Add(new PipelineWarningDto(
                    EndpointUnavailableCode, $"No outside address {key} that takes these events is available to this repository here."));
            }
        }

        return advice;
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

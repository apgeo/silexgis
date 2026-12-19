// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The templates a link's settings and a repository's pipeline file can extend: those shipped with
/// SilexGIS, and the installation's own, kept as versions that go from draft to published to
/// retired.
/// </summary>
/// <remarks>
/// <para>
/// Templates are the installation's, under a domain of their own asked at the whole installation:
/// Create makes a template, Write makes and edits versions, publishes and retires them, Delete
/// deletes a draft. Reading needs only a session — a template holds a schema and a skeleton of
/// settings and no survey — except a draft, which only those who may write templates see, and
/// which resolves for nobody until it is published.
/// </para>
/// <para>
/// A published version never changes and is never deleted: a repository's file may name it, and a
/// build run again must resolve it as before. Editing is a new version, copied from the newest.
/// The shipped templates are never written; copying one is how it is changed.
/// </para>
/// </remarks>
public static class PipelineTemplateEndpoints
{
    public const string ForbiddenCode = "access.forbidden";
    public const string NotFoundCode = PipelineTemplateStore.NotFoundCode;
    public const string NameTakenCode = "pipeline_template.name_taken";
    public const string BuiltInCode = "pipeline_template.built_in";
    public const string DraftExistsCode = "pipeline_template.draft_exists";
    public const string LimitCode = "pipeline_template.limit";

    public static RouteGroupBuilder MapPipelineTemplateEndpoints(this RouteGroupBuilder api)
    {
        var templates = api.MapGroup("/pipelines/templates")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        templates.MapGet("/", ListAsync)
            .WithName("listPipelineTemplates")
            .WithSummary("Every version of every template that is not a draft, the shipped ones first; drafts too for those who may write templates.");
        templates.MapGet("/{ns}/{name}/versions/{v:int}", GetAsync)
            .WithName("getPipelineTemplate")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One version of a template, whole. A draft is answered only to those who may write templates.");
        templates.MapPost("/", CreateAsync)
            .WithName("createPipelineTemplate")
            .WithValidation<CreatePipelineTemplateRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Makes an installation's template, version 1 as a draft, from a document or as a copy of a published or shipped version.");
        templates.MapPost("/{ns}/{name}/versions", NewVersionAsync)
            .WithName("createPipelineTemplateVersion")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Makes the next version of a template as a draft, a copy of its newest version. One draft per template.");
        templates.MapPut("/{ns}/{name}/versions/{v:int}", UpdateAsync)
            .WithName("updatePipelineTemplate")
            .WithValidation<UpdatePipelineTemplateRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Rewrites a draft; refused for a published version, which never changes.");
        templates.MapPost("/{ns}/{name}/versions/{v:int}/publish", PublishAsync)
            .WithName("publishPipelineTemplate")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Publishes a draft. From then on it resolves for every link and file that names it, and is never changed or deleted.");
        templates.MapPut("/{ns}/{name}/versions/{v:int}/retired", RetireAsync)
            .WithName("retirePipelineTemplate")
            .WithValidation<RetirePipelineTemplateRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Retires a published version, or brings it back. A retired version is no longer offered and still resolves wherever it is named.");
        templates.MapDelete("/{ns}/{name}/versions/{v:int}", DeleteAsync)
            .WithName("deletePipelineTemplate")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Deletes a draft. A version that was published is kept for good.");
        return api;
    }

    private static async Task<Results<Ok<List<PipelineTemplateSummaryDto>>, UnauthorizedHttpResult>> ListAsync(
        string? kind,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var writer = May(ctx, AccessAction.Write);
        var query = db.PipelineTemplates.AsNoTracking();
        if (!writer)
        {
            query = query.Where(t => t.State != PipelineTemplateState.Draft);
        }

        if (!string.IsNullOrEmpty(kind))
        {
            query = query.Where(t => t.Kind == kind);
        }

        var rows = await query.OrderBy(t => t.Name).ThenBy(t => t.Version).ToListAsync(ct);
        var used = writer ? await UsesAsync(db, access, protection, ctx, null, ct) : null;
        var answer = PipelineTemplates.BuiltIn
            .Where(t => string.IsNullOrEmpty(kind) || t.Kind == kind)
            .Select(t => Summary(t, null, used))
            .Concat(rows.Select(r => Summary(PipelineTemplateStore.ToTemplate(r), r.CopiedFrom, used)))
            .ToList();
        return TypedResults.Ok(answer);
    }

    private static async Task<Results<Ok<PipelineTemplateDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        string ns,
        string name,
        int v,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        PipelineTemplateStore store,
        IAccessService access,
        FeatureProtection protection,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var writer = May(ctx, AccessAction.Write);
        var full = $"{ns}/{name}";
        if (!PipelineTemplates.IsName(full))
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (ns == PipelineTemplates.BuiltInNamespace)
        {
            var builtIn = PipelineTemplates.BuiltIn.FirstOrDefault(t => t.Name == full && t.Version == v);
            return builtIn is null
                ? ApiProblems.NotFound(NotFoundCode)
                : TypedResults.Ok(Dto(builtIn, null, null, null, writer ? await UseAsync(db, access, protection, ctx, builtIn.Reference, ct) : null));
        }

        var row = await db.PipelineTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Name == full && t.Version == v, ct);

        // A draft is its author's work in progress: nobody but those who may write templates is
        // told it exists.
        if (row is null || (row.State == PipelineTemplateState.Draft && !writer))
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        return TypedResults.Ok(await RowDtoAsync(db, access, protection, ctx, row, writer, ct));
    }

    private static async Task<Results<Created<PipelineTemplateDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        CreatePipelineTemplateRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        PipelineTemplateStore store,
        IAccessService access,
        FeatureProtection protection,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Create))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        if (PipelineTemplates.NamespaceOf(request.Name) != PipelineTemplates.LocalNamespace)
        {
            return BuiltIn();
        }

        // What the request asks for is judged before whether its name is free: the source's state
        // and the document's content are the caller's own business, while a taken name may be a
        // draft's, which only those who may write templates are told of. A request refused for
        // what it is never learns which names are taken.
        JsonObject document;
        if (request.CopyFrom is { } from)
        {
            if (await store.ResolvableAsync(from, ct) is not { } source)
            {
                return ApiProblems.NotFound(NotFoundCode);
            }

            document = PipelineTemplates.ToDocument(source);
        }
        else
        {
            document = JsonNode.Parse(request.Document!.Value.GetRawText())!.AsObject();
        }

        var problems = PipelineTemplateStore.Check(request.Name, 1, document);
        if (problems.Count > 0)
        {
            return Invalid(problems);
        }

        if (await db.PipelineTemplates.AnyAsync(t => t.Name == request.Name, ct))
        {
            return ApiProblems.Conflict(NameTakenCode, "The installation already has a template of that name; make a new version of it instead.");
        }

        if (await db.PipelineTemplates.Select(t => t.Name).Distinct().CountAsync(ct) >= PipelineTemplateLimits.MaxNames)
        {
            return ApiProblems.Conflict(LimitCode, $"An installation keeps at most {PipelineTemplateLimits.MaxNames} templates.");
        }

        var (row, invalid) = store.AddDraft(request.Name, 1, document, request.CopyFrom, ctx.UserId);
        if (row is null)
        {
            return Invalid(invalid);
        }

        if (await SaveAsync(db, ct) is { } conflict)
        {
            return conflict == UniqueIndex.Draft ? DraftExists() : ApiProblems.Conflict(NameTakenCode, "The installation already has a template of that name.");
        }

        return TypedResults.Created(Location(row), await RowDtoAsync(db, access, protection, ctx, row, true, ct));
    }

    private static async Task<Results<Created<PipelineTemplateDto>, UnauthorizedHttpResult, ProblemHttpResult>> NewVersionAsync(
        string ns,
        string name,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        PipelineTemplateStore store,
        IAccessService access,
        FeatureProtection protection,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!May(ctx, AccessAction.Write))
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        var full = $"{ns}/{name}";
        if (!PipelineTemplates.IsName(full))
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (ns != PipelineTemplates.LocalNamespace)
        {
            return BuiltIn();
        }

        var versions = await db.PipelineTemplates.AsNoTracking().Where(t => t.Name == full).ToListAsync(ct);
        if (versions.Count == 0)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (versions.Any(t => t.State == PipelineTemplateState.Draft))
        {
            return DraftExists();
        }

        var newest = versions.MaxBy(t => t.Version)!;
        if (newest.Version >= PipelineTemplates.MaxVersion)
        {
            return ApiProblems.Conflict(LimitCode, $"A template reaches version {PipelineTemplates.MaxVersion} at most.");
        }

        var from = PipelineTemplateStore.ToTemplate(newest);
        var (row, problems) = store.AddDraft(full, newest.Version + 1, PipelineTemplates.ToDocument(from), from.Reference, ctx.UserId);
        if (row is null)
        {
            return Invalid(problems);
        }

        if (await SaveAsync(db, ct) is not null)
        {
            return DraftExists();
        }

        return TypedResults.Created(Location(row), await RowDtoAsync(db, access, protection, ctx, row, true, ct));
    }

    private static async Task<Results<Ok<PipelineTemplateDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        string ns,
        string name,
        int v,
        UpdatePipelineTemplateRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        PipelineTemplateStore store,
        IAccessService access,
        FeatureProtection protection,
        CancellationToken ct)
    {
        var (row, refused) = await WritableAsync(ns, name, v, AccessAction.Write, db, accessAccessor, ct);
        if (refused is not null)
        {
            return refused;
        }

        var document = new JsonObject
        {
            ["title"] = request.Title.Trim(),
            ["inputs"] = JsonNode.Parse(request.Inputs.GetRawText()),
            ["body"] = JsonNode.Parse(request.Body.GetRawText()),
            ["example"] = JsonNode.Parse(request.Example.GetRawText()),
        };
        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            document["description"] = request.Description.Trim();
        }

        IReadOnlyList<PipelineProblem> problems;
        try
        {
            problems = store.WriteDraft(row!, document);
        }
        catch (PipelineTemplateStateException e)
        {
            return ApiProblems.Conflict(e.Code, e.Message);
        }

        if (problems.Count > 0)
        {
            return Invalid(problems);
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await RowDtoAsync(db, access, protection, (await accessAccessor.GetAsync(ct))!, row!, true, ct));
    }

    private static async Task<Results<Ok<PipelineTemplateDto>, UnauthorizedHttpResult, ProblemHttpResult>> PublishAsync(
        string ns,
        string name,
        int v,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        PipelineTemplateStore store,
        IAccessService access,
        FeatureProtection protection,
        TimeProvider clock,
        CancellationToken ct)
    {
        var (row, refused) = await WritableAsync(ns, name, v, AccessAction.Write, db, accessAccessor, ct);
        if (refused is not null)
        {
            return refused;
        }

        try
        {
            PipelineTemplateStore.Publish(row!, clock.GetUtcNow());
        }
        catch (PipelineTemplateStateException e)
        {
            return ApiProblems.Conflict(e.Code, e.Message);
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await RowDtoAsync(db, access, protection, (await accessAccessor.GetAsync(ct))!, row!, true, ct));
    }

    private static async Task<Results<Ok<PipelineTemplateDto>, UnauthorizedHttpResult, ProblemHttpResult>> RetireAsync(
        string ns,
        string name,
        int v,
        RetirePipelineTemplateRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        PipelineTemplateStore store,
        IAccessService access,
        FeatureProtection protection,
        TimeProvider clock,
        CancellationToken ct)
    {
        var (row, refused) = await WritableAsync(ns, name, v, AccessAction.Write, db, accessAccessor, ct);
        if (refused is not null)
        {
            return refused;
        }

        try
        {
            PipelineTemplateStore.SetRetired(row!, request.Retired!.Value, clock.GetUtcNow());
        }
        catch (PipelineTemplateStateException e)
        {
            return ApiProblems.Conflict(e.Code, e.Message);
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await RowDtoAsync(db, access, protection, (await accessAccessor.GetAsync(ct))!, row!, true, ct));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        string ns,
        string name,
        int v,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        PipelineTemplateStore store,
        CancellationToken ct)
    {
        var (row, refused) = await WritableAsync(ns, name, v, AccessAction.Delete, db, accessAccessor, ct);
        if (refused is not null)
        {
            return refused;
        }

        try
        {
            store.Delete(row!);
        }
        catch (PipelineTemplateStateException e)
        {
            return ApiProblems.Conflict(e.Code, e.Message);
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The version a writing route acts on, tracked: the caller holds the action, the name is the
    /// installation's and not a shipped one, and the version exists.
    /// </summary>
    private static async Task<(PipelineTemplateVersion? Row, ProblemHttpResult? Refused)> WritableAsync(
        string ns, string name, int v, AccessAction action, SilexGisDbContext db, IAccessContextAccessor accessAccessor, CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            // The group asks for a session before any route runs; this is the context gone missing.
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized));
        }

        if (!May(ctx, action))
        {
            return (null, ApiProblems.Forbidden(ForbiddenCode));
        }

        var full = $"{ns}/{name}";
        if (!PipelineTemplates.IsName(full))
        {
            return (null, ApiProblems.NotFound(NotFoundCode));
        }

        if (ns != PipelineTemplates.LocalNamespace)
        {
            return (null, BuiltIn());
        }

        var row = await db.PipelineTemplates.FirstOrDefaultAsync(t => t.Name == full && t.Version == v, ct);
        return row is null ? (null, ApiProblems.NotFound(NotFoundCode)) : (row, null);
    }

    private static bool May(AccessContext ctx, AccessAction action) =>
        AccessEvaluator.Decide(ctx, AccessDomain.PipelineTemplates, action, null).Allowed;

    /// <summary>
    /// How many links that take their sections from each template — or from <paramref name="reference"/>
    /// alone — the caller could open, and whether others take them too. A count over links out of
    /// the caller's sight would say that a link exists on a cave they may not place; it is left at
    /// "and others", as the list of an account's links does.
    /// </summary>
    private static async Task<Dictionary<string, TemplateUse>> UsesAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, string? reference, CancellationToken ct)
    {
        var links = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.Template != null && (reference == null || p.Template == reference))
            .ToListAsync(ct);
        var uses = new Dictionary<string, TemplateUse>(StringComparer.Ordinal);
        foreach (var link in links)
        {
            var (_, refused) = await PipelineAccess.CheckLinkAsync(
                db, access, protection, ctx, link, PipelineRight.See, PipelineAccess.ProjectNotFoundCode, ct);
            var use = uses.GetValueOrDefault(link.Template!);
            uses[link.Template!] = refused is null ? use with { Seen = use.Seen + 1 } : use with { Others = true };
        }

        return uses;
    }

    private static async Task<TemplateUse> UseAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx, string reference, CancellationToken ct) =>
        (await UsesAsync(db, access, protection, ctx, reference, ct)).GetValueOrDefault(reference);

    private static PipelineTemplateSummaryDto Summary(PipelineTemplate template, string? copiedFrom, Dictionary<string, TemplateUse>? used)
    {
        TemplateUse? use = used is null ? null : used.GetValueOrDefault(template.Reference);
        return new(template.Reference, template.Name, template.Version, template.Kind, template.Title, template.Description, template.State,
            template.BuiltIn, copiedFrom, use?.Seen, use?.Others);
    }

    private static async Task<PipelineTemplateDto> RowDtoAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, AccessContext ctx,
        PipelineTemplateVersion row, bool writer, CancellationToken ct)
    {
        var template = PipelineTemplateStore.ToTemplate(row);
        return Dto(template, row.CopiedFrom, row.PublishedAt, row.RetiredAt,
            writer ? await UseAsync(db, access, protection, ctx, template.Reference, ct) : null);
    }

    private static PipelineTemplateDto Dto(
        PipelineTemplate template, string? copiedFrom, DateTimeOffset? publishedAt, DateTimeOffset? retiredAt, TemplateUse? use)
    {
        using var inputs = JsonDocument.Parse(template.InputsSchemaJson);
        using var body = JsonDocument.Parse(template.BodyJson);
        using var example = template.ExampleJson is null ? null : JsonDocument.Parse(template.ExampleJson);
        return new PipelineTemplateDto(
            template.Reference,
            template.Name,
            template.Version,
            template.Kind,
            template.Title,
            template.Description,
            inputs.RootElement.Clone(),
            body.RootElement.Clone(),
            example?.RootElement.Clone(),
            template.State,
            template.BuiltIn,
            copiedFrom,
            use?.Seen,
            use?.Others,
            publishedAt,
            retiredAt);
    }

    private static string Location(PipelineTemplateVersion row) =>
        $"/api/v1/pipelines/templates/{row.Name}/versions/{row.Version}";

    private static ProblemHttpResult Invalid(IReadOnlyList<PipelineProblem> problems) =>
        PipelineSettings.Problems(PipelineTemplateRules.InvalidCode, "The template is not one that can be saved; the problems say where.", problems);

    private static ProblemHttpResult BuiltIn() =>
        ApiProblems.Conflict(BuiltInCode, "The templates shipped with SilexGIS are never changed here; copy one to make the installation's own.");

    private static ProblemHttpResult DraftExists() =>
        ApiProblems.Conflict(DraftExistsCode, "This template already has a draft; edit it, publish it or delete it first.");

    /// <summary>Links the caller could open that use a template, and whether links they could not open use it too.</summary>
    private readonly record struct TemplateUse(int Seen, bool Others);

    private enum UniqueIndex
    {
        NameVersion,
        Draft,
    }

    /// <summary>Saves; a race on one of the table's two unique indexes is answered as the conflict it is, not as a failure.</summary>
    private static async Task<UniqueIndex?> SaveAsync(SilexGisDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } unique)
        {
            return unique.ConstraintName == "ux_pipeline_templates_one_draft" ? UniqueIndex.Draft : UniqueIndex.NameVersion;
        }
    }
}

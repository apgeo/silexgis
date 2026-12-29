// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Attachments;

/// <summary>One attachment row its target's list would show, with the document it serves.</summary>
internal sealed record VisibleAttachment(Attachment Attachment, DocumentFile Content, Document Document);

/// <summary>
/// <see cref="EntityType"/>/<see cref="EntityId"/> name the attachment's target:
/// "feature" + a feature id, or a non-feature entity name + its id.
/// </summary>
/// <param name="InDeviceDefaultSet">
/// Whether a phone asked for "the usual files" of what this hangs on includes this one.
/// </param>
public sealed record AttachmentDto(
    Guid Id,
    Guid FileId,
    string EntityType,
    Guid EntityId,
    AttachmentRole Role,
    string? Caption,
    int SortOrder,
    Guid? AddedBy,
    bool IsPrimary,
    bool InDeviceDefaultSet,
    FileDto File);

public sealed record AttachmentCreateRequest(
    Guid FileId,
    string EntityType,
    Guid EntityId,
    AttachmentRole Role,
    string? Caption,
    int SortOrder);

public sealed class AttachmentCreateRequestValidator : AbstractValidator<AttachmentCreateRequest>
{
    public AttachmentCreateRequestValidator()
    {
        RuleFor(x => x.FileId).NotEmpty();
        RuleFor(x => x.EntityId).NotEmpty();
        RuleFor(x => x.Caption).MaximumLength(500);
        RuleFor(x => x.EntityType)
            .Must(value => AttachmentTargets.TryParse(value, out _))
            .WithMessage("Unknown entity type.");
        // A file is never an attachment target (it is only a tag target). Allowing it would let a
        // file be attached to a file, and the polymorphic access resolver would then recurse
        // file → attachment → file without bound. Tags travel a separate table, so are unaffected.
        RuleFor(x => x.EntityType)
            .Must(value => !AttachmentTargets.TryParse(value, out var target) || target != AttachedEntityType.StoredFile)
            .WithMessage("Files cannot be attachment targets.");
        RuleFor(x => x.Role).IsInEnum();
    }
}

/// <summary>Editable attachment metadata; the file and its target are fixed at creation.</summary>
public sealed record AttachmentUpdateRequest(AttachmentRole Role, string? Caption, int SortOrder);

public sealed class AttachmentUpdateRequestValidator : AbstractValidator<AttachmentUpdateRequest>
{
    public AttachmentUpdateRequestValidator()
    {
        RuleFor(x => x.Caption).MaximumLength(500);
        RuleFor(x => x.Role).IsInEnum();
    }
}

public static class AttachmentEndpoints
{
    public static RouteGroupBuilder MapAttachmentEndpoints(this RouteGroupBuilder api)
    {
        var attachments = api.MapGroup("/attachments").WithTags("Attachments");

        attachments.MapGet("/", ListAsync)
            .WithMetadata(new ParameterWords("entityType", AttachmentTargets.AttachableNames))
            .WithSummary("Attachments of one target, ordered; requires Read on the target.");
        attachments.MapPost("/", CreateAsync).WithValidation<AttachmentCreateRequest>()
            .WithSummary("Attaches an uploaded file to a target; requires Write on the target.");
        attachments.MapPut("/{id:guid}", UpdateAsync).WithValidation<AttachmentUpdateRequest>()
            .WithSummary("Edits an attachment's role/caption/order; requires Write on the target.");
        attachments.MapDelete("/{id:guid}", DeleteAsync)
            .WithSummary("Detaches a file (the file itself is kept); requires Write on the target.");
        attachments.MapPut("/{id:guid}/primary", SetPrimaryAsync)
            .WithSummary("Makes this the object's headline picture, replacing whichever was; requires Write on the target.");
        attachments.MapPut("/{id:guid}/device-default-set", SetDeviceDefaultSetAsync)
            .WithSummary("Puts this file in, or takes it out of, what a phone fetches as the usual files; requires Write on the target.");

        return api;
    }

    private static async Task<Results<Ok<List<AttachmentDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        string entityType,
        Guid entityId,
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        IAccessService access,
        AssociationDisclosure associations,
        PhotoPositionDisclosure photos,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AttachmentTargets.TryParse(entityType, out var parsedType))
        {
            return ApiProblems.BadRequest("attachment.entity_type_unknown", $"Unknown entity type '{entityType}'.");
        }

        if (!await FileAccessRules.CanReadTargetAsync(db, access, ctx, new AttachmentTarget(parsedType, entityId), ct))
        {
            // The target is invisible to the caller — so are its attachments.
            return ApiProblems.NotFound("attachment.entity_not_found");
        }

        var shown = await VisibleRowsAsync(db, associations, ctx, parsedType, entityId, ct);

        // Asked separately from the withholding above, and it has to be: that answer is per
        // row, and a photo hanging on two features — one open, one guarded — has a row that
        // survives. The bytes do not care which row was followed to reach them, so the right
        // to have them is decided over everything the photo hangs on at once.
        var reach = await photos.ReachAsync(
            ctx, [.. shown.Select(x => x.Attachment.FileId)], ct);

        return TypedResults.Ok(shown
            .Select(x => x.Attachment.ToDto(x.Content, tokens, reach))
            .ToList());
    }

    /// <summary>
    /// The attachments of one target as its attachment list shows them: the documents' own
    /// rules consulted, and the pairing withheld wherever the caller may not place the feature
    /// exactly. The caller has already been found to read the target; nothing here decides that.
    /// </summary>
    internal static async Task<List<VisibleAttachment>> VisibleRowsAsync(
        SilexGisDbContext db,
        AssociationDisclosure associations,
        AccessContext ctx,
        AttachedEntityType? parsedType,
        Guid entityId,
        CancellationToken ct)
    {
        var scoped = parsedType is { } pairType
            ? db.Attachments.AsNoTracking().Where(a => a.EntityType == pairType && a.EntityId == entityId)
            : db.Attachments.AsNoTracking().Where(a => a.FeatureId == entityId);

        var rows = await (from attachment in scoped
                          join file in db.StoredFiles.AsNoTracking() on attachment.FileId equals file.Id
                          join version in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals version.Id
                          join document in db.Documents.AsNoTracking() on version.DocumentId equals document.Id
                          orderby attachment.SortOrder, attachment.CreatedAt
                          select new
                          {
                              Attachment = attachment,
                              Content = new DocumentFile(file, version),
                              Document = document,
                              HasOwnPosition = file.Geom != null,
                          })
            .ToListAsync(ct);

        // Being able to read what a document hangs on is how most documents are reached, but
        // it is not the only thing that decides them: a rule written against the document
        // itself is consulted first and a deny among them is final, so a listing that showed
        // everything attached here would hand out exactly what such a deny was written to
        // stop. Reach is not in doubt for most of these rows, because the target they name is
        // the one this caller was just authorised for — except where the attachment rule itself
        // says a feature's attachment does not carry its file to this caller.
        var cabinetReach = await DocumentAccessRules.CabinetReachAsync(
            db, ctx, AccessAction.Read, [.. rows.Select(x => x.Document.Id)], ct);
        var unreaching = parsedType is null
            ? await FileAccessRules.UnreachingFeatureLinksAsync(
                db, ctx, [.. rows.Select(x => new FileAccessRules.FeatureLink(x.Attachment.FileId, entityId)).Distinct()], ct)
            : [];
        rows = [.. rows.Where(x =>
            DocumentAccessRules.AllowedByOwnRulesOrAttachment(
                ctx,
                x.Document,
                AccessAction.Read,
                cabinetReach,
                reachedByAttachment: !unreaching.Contains(new FileAccessRules.FeatureLink(x.Attachment.FileId, entityId))))];

        // The documents themselves are none of this rule's business — what a caller may read is
        // decided by the rules written about each one. Withheld here is only the pairing: a
        // caller who may not place this feature exactly is not told which documents point at it.
        var withheld = await associations.WithheldIdsAsync(
            ctx,
            [.. rows.Select(x => new AssociationCandidate(
                x.Attachment.Id,
                new FeatureAssociation(x.Attachment.FeatureId, x.HasOwnPosition)))],
            ct);

        return [.. rows
            .Where(x => !withheld.Contains(x.Attachment.Id))
            .Select(x => new VisibleAttachment(x.Attachment, x.Content, x.Document))];
    }

    private static async Task<Results<Created<AttachmentDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        AttachmentCreateRequest request,
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        IAccessService access,
        PhotoPositionDisclosure photos,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AttachmentTargets.TryParse(request.EntityType, out var parsedType))
        {
            return ApiProblems.BadRequest("attachment.entity_type_unknown", $"Unknown entity type '{request.EntityType}'.");
        }

        var target = new AttachmentTarget(parsedType, request.EntityId);
        if (!await FileAccessRules.CanWriteTargetAsync(db, access, ctx, target, ct))
        {
            return await FileAccessRules.CanReadTargetAsync(db, access, ctx, target, ct)
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("attachment.entity_not_found");
        }

        // Attaching hands the document to everyone who can read the target, so the caller
        // has to be able to read it themselves — asked through the document's own walk, or a
        // rule written against the document would not reach the one act that republishes it.
        var subject = await DocumentQueries.FileSubjectAsync(db, request.FileId, ct);
        if (subject is null || !await DocumentAccessRules.CanReadFileAsync(db, access, ctx, subject, ct))
        {
            return ApiProblems.BadRequest("attachment.file_not_found", "The file does not exist.");
        }

        var content = new DocumentFile(subject.File, subject.Version);

        var attachment = new Attachment
        {
            FileId = request.FileId,
            FeatureId = parsedType is null ? request.EntityId : null,
            EntityType = parsedType,
            EntityId = parsedType is null ? null : request.EntityId,
            Role = request.Role,
            Caption = request.Caption,
            SortOrder = request.SortOrder,
            AddedBy = ctx.UserId,
        };
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(ct);

        // Attaching a photo to a cave is what can make its capture point sensitive, so the
        // answer is resolved after the row exists rather than before.
        var reach = await photos.ReachAsync(ctx, [attachment.FileId], ct);
        return TypedResults.Created(
            $"/api/v1/attachments/{attachment.Id}", attachment.ToDto(content, tokens, reach));
    }

    private static async Task<Results<Ok<AttachmentDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        AttachmentUpdateRequest request,
        SilexGisDbContext db,
        IFileAccessTokenService tokens,
        IAccessService access,
        PhotoPositionDisclosure photos,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var attachment = await db.Attachments.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (attachment is null)
        {
            return ApiProblems.NotFound("attachment.not_found");
        }

        if (!await FileAccessRules.CanWriteTargetAsync(db, access, ctx, TargetOf(attachment), ct))
        {
            return await FileAccessRules.CanReadTargetAsync(db, access, ctx, TargetOf(attachment), ct)
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("attachment.not_found");
        }

        // This response carries a delivery URL for the attached document, so the document's
        // own rules decide it as they decide the listing this row would appear in — a row the
        // listing withholds is answered here the way the listing answers it, as absent.
        var subject = await DocumentQueries.FileSubjectAsync(db, attachment.FileId, ct);
        if (subject is null || !await DocumentAccessRules.CanReadFileAsync(db, access, ctx, subject, ct))
        {
            return ApiProblems.NotFound("attachment.not_found");
        }

        attachment.Role = request.Role;
        attachment.Caption = request.Caption;
        attachment.SortOrder = request.SortOrder;
        await db.SaveChangesAsync(ct);

        var reach = await photos.ReachAsync(ctx, [attachment.FileId], ct);
        return TypedResults.Ok(
            attachment.ToDto(new DocumentFile(subject.File, subject.Version), tokens, reach));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var attachment = await db.Attachments.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (attachment is null)
        {
            return ApiProblems.NotFound("attachment.not_found");
        }

        if (!await FileAccessRules.CanWriteTargetAsync(db, access, ctx, TargetOf(attachment), ct))
        {
            return await FileAccessRules.CanReadTargetAsync(db, access, ctx, TargetOf(attachment), ct)
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("attachment.not_found");
        }

        if (await IsWithheldAsync(db, access, ctx, attachment, ct))
        {
            return ApiProblems.NotFound("attachment.not_found");
        }

        db.Attachments.Remove(attachment);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Whether the attached document is kept from the caller although they may change the object it
    /// hangs on. The listing leaves such a row out, and so do the routes that act on it: taking a
    /// row away, or choosing it, is not for somebody who is not shown it — and the row may be the
    /// very thing the document is kept from them by.
    /// </summary>
    private static async Task<bool> IsWithheldAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Attachment attachment, CancellationToken ct) =>
        await DocumentQueries.FileSubjectAsync(db, attachment.FileId, ct) is { } subject
        && !await DocumentAccessRules.CanReadFileAsync(db, access, ctx, subject, ct);

    /// <summary>
    /// Makes one attachment the object's headline picture.
    /// </summary>
    /// <remarks>
    /// The point of choosing one is that the alternative is "whichever sorted first", which
    /// changes when somebody uploads an unrelated picture. At most one per object, so setting a
    /// new one clears the old in the same unit of work — the database enforces the same thing
    /// with a partial unique index, and doing it in two saves would trip it.
    /// </remarks>
    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> SetPrimaryAsync(
        Guid id,
        bool? primary,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var attachment = await db.Attachments.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (attachment is null)
        {
            return ApiProblems.NotFound("attachment.not_found");
        }

        if (!await FileAccessRules.CanWriteTargetAsync(db, access, ctx, TargetOf(attachment), ct))
        {
            return await FileAccessRules.CanReadTargetAsync(db, access, ctx, TargetOf(attachment), ct)
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("attachment.not_found");
        }

        if (await IsWithheldAsync(db, access, ctx, attachment, ct))
        {
            return ApiProblems.NotFound("attachment.not_found");
        }

        if (primary ?? true)
        {
            // Everything else on the same object stops being headline first, in the same save:
            // the uniqueness is a partial index, checked per statement.
            var siblings = await db.Attachments
                .Where(a => a.Id != id
                    && a.IsPrimary
                    && (attachment.FeatureId != null
                        ? a.FeatureId == attachment.FeatureId
                        : a.EntityType == attachment.EntityType && a.EntityId == attachment.EntityId))
                .ToListAsync(ct);
            foreach (var sibling in siblings)
            {
                sibling.IsPrimary = false;
            }
        }

        attachment.IsPrimary = primary ?? true;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Says whether a phone asked for "the usual files" of this object fetches this one.
    /// </summary>
    /// <remarks>
    /// Decided by the right to hang a file on the object in the first place, because choosing
    /// what travels with the object into a cave is curating the object: whoever may attach or
    /// detach a picture there may say which of them a caver carries by default. Nothing about the
    /// file's own rules changes — a phone given this flag still fetches only what its account may
    /// read, at the reach its account is allowed.
    /// </remarks>
    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> SetDeviceDefaultSetAsync(
        Guid id,
        bool? included,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var attachment = await db.Attachments.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (attachment is null)
        {
            return ApiProblems.NotFound("attachment.not_found");
        }

        if (!await FileAccessRules.CanWriteTargetAsync(db, access, ctx, TargetOf(attachment), ct))
        {
            return await FileAccessRules.CanReadTargetAsync(db, access, ctx, TargetOf(attachment), ct)
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound("attachment.not_found");
        }

        if (await IsWithheldAsync(db, access, ctx, attachment, ct))
        {
            return ApiProblems.NotFound("attachment.not_found");
        }

        attachment.InDeviceDefaultSet = included ?? true;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    // The row's XOR maps directly: a feature row has a null EntityType, which is exactly
    // the parsed shape of a feature target.
    private static AttachmentTarget TargetOf(Attachment a) => new(a.EntityType, a.FeatureId ?? a.EntityId!.Value);

    private static AttachmentDto ToDto(
        this Attachment a, DocumentFile content, IFileAccessTokenService tokens, PhotoReach reach) => new(
        a.Id,
        a.FileId,
        AttachmentTargets.NameOf(a.FeatureId, a.EntityType),
        a.FeatureId ?? a.EntityId!.Value,
        a.Role,
        a.Caption,
        a.SortOrder,
        a.AddedBy,
        a.IsPrimary,
        a.InDeviceDefaultSet,
        content.File.ToDto(content.Version, tokens, reach));
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using SilexGis.Api.Auth;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Profiles;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Rendering;

namespace SilexGis.Api.Features.Users;

/// <summary>One account, as whoever administers the installation needs to see it.</summary>
/// <remarks>
/// The address is always present here, unlike on the member directory beside it. The directory
/// honours each person's own choice about what to show; this surface is the operator's register
/// of who can sign in, and an account whose address is hidden from it cannot be administered —
/// it is the only handle an operator has on an account whose owner has left.
/// </remarks>
public sealed record AdminUserDto(
    Guid Id,
    string Label,
    string? Email,
    bool EmailConfirmed,
    bool IsLockedOut,
    DateTimeOffset? LockoutEnd,
    bool IsFullAdministrator,
    bool HasPassword,
    bool TwoFactorEnabled,
    Guid? CaverId,
    DateTimeOffset CreatedAt,
    bool UploadsNeedReview);

/// <summary>A caving group through which an account reaches a permission group.</summary>
public sealed record AdminUserCavingGroupRefDto(Guid Id, string Name);

/// <summary>A permission group an account belongs to, and how it gets there.</summary>
/// <param name="Direct">The account is named as a member itself.</param>
/// <param name="Through">
/// The caving groups of the account's roster entry that are members — each one a path by which
/// the account holds the group, independent of the direct membership and of each other.
/// </param>
public sealed record AdminUserPermissionGroupDto(
    Guid Id, string Name, bool Direct, IReadOnlyList<AdminUserCavingGroupRefDto> Through);

/// <summary>
/// One account as the register shows it, with the permission groups it belongs to beside it.
/// </summary>
/// <remarks>
/// The groups come only with the single read: the list would have to resolve them for every row
/// of every page, and the page asks for them only when somebody opens an account. They are a
/// reading of the membership the permission-groups page edits, not a second place to edit it.
/// The implicit group every account belongs to is not listed, because no row puts anybody in it.
/// </remarks>
public sealed record AdminUserDetailDto(
    Guid Id,
    string Label,
    string? Email,
    bool EmailConfirmed,
    bool IsLockedOut,
    DateTimeOffset? LockoutEnd,
    bool IsFullAdministrator,
    bool HasPassword,
    bool TwoFactorEnabled,
    Guid? CaverId,
    DateTimeOffset CreatedAt,
    bool UploadsNeedReview,
    IReadOnlyList<AdminUserPermissionGroupDto> PermissionGroups);

/// <summary>What an administrator may change about an account.</summary>
/// <remarks>
/// Deliberately not a whole-account write. Names, addresses and the rest belong to the person and
/// are edited through their own profile; what an operator needs is the ability to shut an account
/// out and to let it back in. Widening this later is a decision about whose data a profile is, so
/// it is left to be taken deliberately rather than arrived at by adding fields.
/// A body without <c>locked</c> is refused rather than read as "unlocked": an account shut out is
/// let back in only by a request that says so.
/// </remarks>
[EveryValueRequired]
public sealed record AdminUserUpdateRequest(bool Locked);

/// <summary>The one decision the lock carries is required by the body's contract; nothing else to check.</summary>
public sealed class AdminUserUpdateRequestValidator : AbstractValidator<AdminUserUpdateRequest>
{
    public AdminUserUpdateRequestValidator() => RuleFor(x => x).NotNull();
}

/// <summary>Whether what an account uploads waits for a reviewer.</summary>
/// <remarks>
/// Its own write rather than a field of the lock above, which is deliberately the one thing an
/// operator changes about an account: this is a second, separate decision about how the
/// installation treats what the account sends, and neither should be changed by sending the other.
/// </remarks>
[EveryValueRequired]
public sealed record AdminUserUploadReviewRequest(bool UploadsNeedReview);

/// <summary>The decision is required by the body's contract; nothing else to check.</summary>
public sealed class AdminUserUploadReviewRequestValidator : AbstractValidator<AdminUserUploadReviewRequest>
{
    public AdminUserUploadReviewRequestValidator() => RuleFor(x => x).NotNull();
}

/// <summary>An account an administrator opens for somebody: who it is for, and their address.</summary>
/// <remarks>
/// No password, deliberately. The person chooses their own through the same link a forgotten
/// password produces, so the administrator never knows it and nothing has to be sent to them
/// that would work as a credential for longer than that link does.
/// </remarks>
public sealed record AdminUserCreateRequest(string Email, string DisplayName);

public sealed class AdminUserCreateRequestValidator : AbstractValidator<AdminUserCreateRequest>
{
    public AdminUserCreateRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(256).EmailAddress();
        RuleFor(x => x.DisplayName)
            .Must(name => !string.IsNullOrWhiteSpace(name))
            .WithMessage("A name is required.")
            .MaximumLength(100);
    }
}

/// <summary>
/// The account just opened, and how its owner is going to choose a password.
/// </summary>
/// <param name="User">The account, as the register shows it.</param>
/// <param name="InvitationSent">Whether the invitation went out by mail.</param>
/// <param name="SetPasswordUrl">
/// The link to hand over in person, present only when the invitation could not be mailed. It is
/// the same single-use, time-limited link the message would have carried, and this answer is the
/// only place it ever appears: the token inside it is not stored anywhere it could be read back.
/// </param>
/// <param name="ExpiresHours">How long the link stays good.</param>
public sealed record AdminUserCreatedDto(
    AdminUserDto User, bool InvitationSent, string? SetPasswordUrl, int ExpiresHours);

/// <summary>
/// Account administration: who can sign in to this installation, and the two things an operator
/// must be able to do about it — shut an account out, and remove one.
/// </summary>
/// <remarks>
/// <para>
/// Separate from the directory beside it because the audience and the rule are both different: the
/// directory answers "who is in this club, as they chose to be seen", and this answers "which
/// accounts exist and can act". It is gated by the <c>Users</c> domain, which was seeded and until
/// now enforced nowhere at all.
/// </para>
/// <para>
/// Both destructive verbs run inside the lockout guard's protocol — stage the change, ask whether
/// any full administrator can still sign in, roll back if not. Locking is guarded exactly as
/// deleting is, because an installation locked out of its own administration is in the same state
/// whether the account was removed or merely shut out, and the guard already counts a locked
/// account as not live.
/// </para>
/// </remarks>
public static class UserAdminEndpoints
{
    public static RouteGroupBuilder MapUserAdminEndpoints(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/users").WithTags("Users");

        users.MapGet("/", ListAsync)
            .WithSummary("Accounts of this installation, searched and paged (Read on the Users domain).");
        users.MapPost("/", CreateAsync)
            .WithValidation<AdminUserCreateRequest>()
            .WithSummary("Opens an account and invites its owner to choose a password (Create on the Users domain).");
        users.MapGet("/{id:guid}", GetAsync)
            .WithSummary("One account (Read on the Users domain).");
        users.MapPost("/{id:guid}/invitation", ReinviteAsync)
            .WithSummary("Sends a fresh invitation to an account whose owner has not chosen a password yet (Write on the Users domain).");
        users.MapPut("/{id:guid}", UpdateAsync)
            .WithValidation<AdminUserUpdateRequest>()
            .WithSummary("Locks or unlocks an account (Write on the Users domain).");
        users.MapPut("/{id:guid}/upload-review", SetUploadReviewAsync)
            .WithValidation<AdminUserUploadReviewRequest>()
            .WithSummary("Marks an account so that its phone uploads and its file imports wait for a reviewer before anything is written, or clears the mark (Write on the Users domain).");
        users.MapDelete("/{id:guid}", DeleteAsync)
            .WithSummary("Deletes an account (Delete on the Users domain).");
        users.MapPost("/{id:guid}/two-factor/reset", ResetTwoFactorAsync)
            .WithSummary("Switches every second factor of an account off and ends its sessions (Write on the Users domain).");

        return api;
    }

    /// <summary>The register, narrowed by what was typed and read a page at a time.</summary>
    /// <remarks>
    /// The search reads every name an account can be known by — the display name, the given and
    /// family names, the sign-in name and the address — accent-blind, because an operator looking
    /// for somebody types what they remember and the register is the one place where the address
    /// is a legitimate thing to search by.
    /// </remarks>
    private static async Task<Results<Ok<PagedResult<AdminUserDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        string? q,
        int? page,
        int? pageSize,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Users, AccessAction.Read, null).Allowed)
        {
            return ApiProblems.Forbidden();
        }

        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = LikePatterns.Containing(q.Trim());
            query = query.Where(u =>
                (u.Email != null && EF.Functions.ILike(u.Email, pattern, LikePatterns.Escape))
                || (u.UserName != null && EF.Functions.ILike(u.UserName, pattern, LikePatterns.Escape))
                || (u.DisplayName != null
                    && EF.Functions.ILike(EF.Functions.Unaccent(u.DisplayName), EF.Functions.Unaccent(pattern), LikePatterns.Escape))
                || (u.FirstName != null
                    && EF.Functions.ILike(EF.Functions.Unaccent(u.FirstName), EF.Functions.Unaccent(pattern), LikePatterns.Escape))
                || (u.LastName != null
                    && EF.Functions.ILike(EF.Functions.Unaccent(u.LastName), EF.Functions.Unaccent(pattern), LikePatterns.Escape)));
        }

        var (pageNumber, size) = Paging.Normalize(page, pageSize);
        var accounts = await query
            .OrderBy(u => u.Email).ThenBy(u => u.Id)
            .ToPagedAsync(pageNumber, size, u => u, ct);

        // The two facts every row carries are read for this page's accounts only, so a page costs
        // the same in a club of fifty as in one of five thousand.
        Guid[] onPage = [.. accounts.Items.Select(u => u.Id)];
        var administrators = await FullAdministratorIdsAsync(db, onPage, ct);
        var caverIds = await CaverIdsByUserAsync(db, onPage, ct);
        return TypedResults.Ok(new PagedResult<AdminUserDto>(
            [.. accounts.Items.Select(u => ToDto(u, administrators, caverIds))],
            accounts.Page, accounts.PageSize, accounts.TotalItems));
    }

    /// <summary>
    /// Opens an account for somebody and sends them the link that lets them choose a password.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Works whether or not the installation lets people register themselves: closed registration
    /// is exactly the installation where this is the only way in. The account is made as
    /// registration makes one — the same uniqueness of address, the same directory entry, the
    /// same default permission groups — so an invited member and a registered one cannot drift
    /// apart in what they start with.
    /// </para>
    /// <para>
    /// The link is the password-reset link, because that is already the mechanism by which an
    /// address proves it can set an account's password: single use, a day long, ended by any
    /// change to the account's credentials. When no mail server is configured the link comes back
    /// in this answer for the administrator to hand over, since an installation without mail
    /// would otherwise have accounts nobody can ever enter.
    /// </para>
    /// </remarks>
    private static async Task<Results<Created<AdminUserCreatedDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        AdminUserCreateRequest request,
        SilexGisDbContext db,
        UserManager<SilexGisUser> userManager,
        IAppSettingsService settings,
        IMessageDispatcher dispatcher,
        IConfiguration configuration,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!CreateRules.MayCreate(ctx, AccessDomain.Users))
        {
            return ApiProblems.Forbidden(CreateRules.ForbiddenCode);
        }

        var email = request.Email.Trim();
        var user = new SilexGisUser
        {
            UserName = email,
            Email = email,
            DisplayName = request.DisplayName.Trim(),
        };

        // One transaction for the account, its roster entry and its default groups: the user manager
        // saves the account on its own, and a request that ended between that save and the next one
        // left an account nobody could find on the roster and outside every default group, for good.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var created = await userManager.CreateAsync(user);
        if (!created.Succeeded)
        {
            await transaction.RollbackAsync(ct);
            // The sign-in name starts out as the address, so an address somebody already uses as
            // their sign-in name is taken just as surely as one held as an address. Said plainly
            // here, unlike on the anonymous registration form: the register already lists every
            // address, so an administrator learns nothing from being told.
            return created.Has("DuplicateEmail") || created.Has("DuplicateUserName")
                ? ApiProblems.Conflict("user.email_taken", "An account with this address already exists.")
                : IdentityProblems.From(created, "user.invalid");
        }

        await PermissionGroupSeeder.EnsureMembershipsAsync(
            db, user.Id, (await settings.GetNewAccountsAsync(ct)).GroupSlugs(), ct);
        CaverDirectory.CreateForNewAccount(db, user.Id, user.DisplayName, user.UserName, user.Email);
        AccountHistory.Stage(db, ctx.UserId, user.Id, AuditActions.AccountCreated, ("Email", null, user.Email));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return TypedResults.Created(
            $"/api/v1/users/{user.Id}",
            await InviteAsync(user, db, userManager, dispatcher, configuration, ct));
    }

    /// <summary>
    /// Sends a new invitation to an account nobody has entered yet — the way out when the first
    /// link ran out, went to a spam folder or was never handed over.
    /// </summary>
    /// <remarks>
    /// Refused for any account that can already be signed in to, by a password or through an
    /// external provider. For those, a link that sets the password is not an invitation but a way
    /// into somebody else's account, and on an installation without mail it would be handed
    /// straight to the administrator. Resetting a password an owner has chosen stays with the
    /// owner, through their own mailbox.
    /// </remarks>
    private static async Task<Results<Ok<AdminUserCreatedDto>, UnauthorizedHttpResult, ProblemHttpResult>> ReinviteAsync(
        Guid id,
        SilexGisDbContext db,
        UserManager<SilexGisUser> userManager,
        IMessageDispatcher dispatcher,
        IConfiguration configuration,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Users, AccessAction.Write, null).Allowed)
        {
            return ApiProblems.Forbidden();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return ApiProblems.NotFound("user.not_found");
        }

        if (user.PasswordHash is not null
            || await db.UserLogins.AnyAsync(l => l.UserId == id, ct)
            || string.IsNullOrEmpty(user.Email))
        {
            return ApiProblems.Conflict(
                "user.already_enterable",
                "This account can already be signed in to; its owner resets their own password.");
        }

        AccountHistory.Stage(db, ctx.UserId, user.Id, AuditActions.AccountInvited);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await InviteAsync(user, db, userManager, dispatcher, configuration, ct));
    }

    /// <summary>Mints the set-password link, mails it, and hands it back only if the mail did not go.</summary>
    private static async Task<AdminUserCreatedDto> InviteAsync(
        SilexGisUser user,
        SilexGisDbContext db,
        UserManager<SilexGisUser> userManager,
        IMessageDispatcher dispatcher,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var sent = await AccountMessages.SendAccountInvitationAsync(dispatcher, configuration, user, token, ct);

        // "Sent" alone is not delivery: with no mail server configured the dispatcher writes the
        // message to the log and reports success, and the person would wait for nothing.
        var invitationSent = sent.Sent && sent.ChannelConfigured;

        var administrators = await FullAdministratorIdsAsync(db, [user.Id], ct);
        var caverIds = await CaverIdsByUserAsync(db, [user.Id], ct);
        return new AdminUserCreatedDto(
            ToDto(user, administrators, caverIds),
            invitationSent,
            invitationSent ? null : AccountMessages.InvitationUrl(configuration, user.Email!, token),
            AuthenticationSetup.EmailLinkLifetimeHours);
    }

    private static async Task<Results<Ok<AdminUserDetailDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Users, AccessAction.Read, null).Allowed)
        {
            return ApiProblems.Forbidden();
        }

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return ApiProblems.NotFound("user.not_found");
        }

        var administrators = await FullAdministratorIdsAsync(db, [user.Id], ct);
        var caverIds = await CaverIdsByUserAsync(db, [user.Id], ct);
        var dto = ToDto(user, administrators, caverIds);
        return TypedResults.Ok(new AdminUserDetailDto(
            dto.Id,
            dto.Label,
            dto.Email,
            dto.EmailConfirmed,
            dto.IsLockedOut,
            dto.LockoutEnd,
            dto.IsFullAdministrator,
            dto.HasPassword,
            dto.TwoFactorEnabled,
            dto.CaverId,
            dto.CreatedAt,
            dto.UploadsNeedReview,
            await PermissionGroupsOfAsync(db, id, ct)));
    }

    /// <summary>
    /// The permission groups an account sits in, each with the paths that put it there.
    /// </summary>
    /// <remarks>
    /// The caving groups and the membership rows are read through the resolver that computes the
    /// account's rights, so the list cannot name a group the account does not actually hold, or
    /// miss one it does.
    /// </remarks>
    private static async Task<IReadOnlyList<AdminUserPermissionGroupDto>> PermissionGroupsOfAsync(
        SilexGisDbContext db, Guid id, CancellationToken ct)
    {
        var cavingGroupIds = (await AccessContextResolver.ResolveAsync(db, id, ct)).CavingGroupIds.ToArray();

        var rows = await (
            from member in AccessContextResolver.MembershipRowsOf(db, id, cavingGroupIds)
            join permissionGroup in db.PermissionGroups.AsNoTracking()
                on member.PermissionGroupId equals permissionGroup.Id
            select new { permissionGroup.Id, permissionGroup.Name, member.MemberKind, member.MemberId })
            .ToListAsync(ct);

        var cavingGroupNames = await db.CavingGroups.AsNoTracking()
            .Where(g => cavingGroupIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => g.Name, ct);

        return [.. rows
            .GroupBy(r => (r.Id, r.Name))
            .OrderBy(g => g.Key.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new AdminUserPermissionGroupDto(
                g.Key.Id,
                g.Key.Name,
                g.Any(r => r.MemberKind == AccessSubjectKind.User),
                [.. g.Where(r => r.MemberKind == AccessSubjectKind.CavingGroup)
                    .Select(r => new AdminUserCavingGroupRefDto(
                        r.MemberId, cavingGroupNames.GetValueOrDefault(r.MemberId, string.Empty)))
                    .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)]))];
    }

    /// <summary>
    /// Shuts an account out, or lets it back in.
    /// </summary>
    /// <remarks>
    /// Locking is written as a lockout far in the future rather than as a flag of its own, because
    /// that is the state every other part of the application already reads: the sign-in path, the
    /// token exchange and the live-administrator query all ask about <c>LockoutEnd</c>, and a
    /// second way of saying the same thing is a second way for them to disagree. What none of them
    /// is asked about is an access token already handed out, so locking stops those by revoking
    /// them, in the same transaction.
    /// </remarks>
    private static async Task<Results<Ok<AdminUserDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        AdminUserUpdateRequest request,
        SilexGisDbContext db,
        UserManager<SilexGisUser> userManager,
        FullAdminGuard fullAdminGuard,
        IOpenIddictTokenManager issuedTokens,
        IAccessContextAccessor accessAccessor,
        GitServerSyncQueue gitServerSync,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Users, AccessAction.Write, null).Allowed)
        {
            return ApiProblems.Forbidden();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return ApiProblems.NotFound("user.not_found");
        }

        // Refused before anything is staged rather than through the guard below, because the guard
        // answers "would the installation still have an administrator" and this is a different
        // question with a different answer: an operator locking themselves out while a colleague
        // remains would pass that check and still be a mistake nobody asked to make.
        if (request.Locked && user.Id == ctx.UserId)
        {
            return ApiProblems.BadRequest(
                "user.cannot_lock_self",
                "You cannot lock your own account.");
        }

        // Both directions: locking takes a full administrator out of the seat, and lifting the lock
        // puts back somebody a full administrator may have shut out on purpose.
        if (await IsAboveTheCallerAsync(db, ctx, user.Id, ct))
        {
            return ApiProblems.Forbidden(AccessEntryRules.ExceedsOwnRightsCode);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var wasLocked = user.LockoutEnd > DateTimeOffset.UtcNow;
        if (wasLocked != request.Locked)
        {
            AccountHistory.Stage(
                db, ctx.UserId, user.Id, request.Locked ? AuditActions.AccountLocked : AuditActions.AccountUnlocked);
        }

        user.LockoutEnabled = true;
        user.LockoutEnd = request.Locked ? DateTimeOffset.UtcNow.AddYears(100) : null;
        if (!request.Locked)
        {
            // Letting somebody back in clears what shut them out in the first place; leaving the
            // count behind means the next mistyped password locks them straight out again.
            user.AccessFailedCount = 0;
        }

        if (!await SaveAccountRowAsync(db, user, ct))
        {
            await transaction.RollbackAsync(ct);
            return ChangedMeanwhile();
        }

        if (request.Locked && !await fullAdminGuard.AnyLiveFullAdminAsync(ct))
        {
            await transaction.RollbackAsync(ct);
            return ApiProblems.Conflict(
                FullAdminGuard.LastFullAdminCode,
                "Locking this account would leave no signed-in-capable Full Administrator.");
        }

        if (request.Locked)
        {
            await SessionRevocation.SuspendSessionsAsync(issuedTokens, user.Id, ct);
        }

        await transaction.CommitAsync(ct);

        // Re-read through the manager so the security stamp the sign-in path checks is the one
        // this change produced.
        // A stamp that did not move leaves the account's open sessions signed in past the lock, so a
        // failure here is said rather than swallowed; the lock itself is already in place.
        // A lock closes the account's access on the installation's git server, and lifting it opens
        // it again: told now rather than at the next interval.
        if (wasLocked != request.Locked)
        {
            await gitServerSync.NowAsync(ct);
        }

        if (!(await userManager.UpdateSecurityStampAsync(user)).Succeeded)
        {
            return ChangedMeanwhile();
        }

        var administrators = await FullAdministratorIdsAsync(db, [user.Id], ct);
        var caverIds = await CaverIdsByUserAsync(db, [user.Id], ct);
        return TypedResults.Ok(ToDto(user, administrators, caverIds));
    }

    /// <summary>
    /// Puts an account's uploads under review, or takes them out of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The mark decides what happens to the batches the account commits from now on: each phone
    /// upload is kept as a proposal until a reviewer decides it, and so is each file import it
    /// confirms, which the import's own commit writes when a reviewer accepts it. Clearing the mark
    /// does not decide what is already waiting — those batches stay in the queue until somebody
    /// accepts or rejects them, because landing them unread is exactly what the mark was for.
    /// </para>
    /// <para>
    /// An account row is not recorded field by field, so the change is written to the audit trail
    /// by hand, naming the switch and nothing else. A full administrator's account is refused to a
    /// caller who is not one, as every other change an account administrator makes is.
    /// </para>
    /// </remarks>
    private static async Task<Results<Ok<AdminUserDto>, UnauthorizedHttpResult, ProblemHttpResult>> SetUploadReviewAsync(
        Guid id,
        AdminUserUploadReviewRequest request,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Users, AccessAction.Write, null).Allowed)
        {
            return ApiProblems.Forbidden();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return ApiProblems.NotFound("user.not_found");
        }

        // The mark says another person reviews what this account uploads; an account that could
        // lift its own mark would decide its own uploads, which is what the mark exists to stop.
        if (user.Id == ctx.UserId)
        {
            return ApiProblems.BadRequest(
                "user.cannot_change_own_review_mark",
                "Another administrator decides whether your uploads need review.");
        }

        if (await IsAboveTheCallerAsync(db, ctx, user.Id, ct))
        {
            return ApiProblems.Forbidden(AccessEntryRules.ExceedsOwnRightsCode);
        }

        if (user.UploadsNeedReview != request.UploadsNeedReview)
        {
            db.AuditEntries.Add(new AuditEntry
            {
                UserId = ctx.UserId,
                Action = AuditActions.UploadReviewMarked,
                EntityType = nameof(SilexGisUser),
                EntityId = user.Id.ToString(),
                Changes = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, object?>>
                {
                    [nameof(SilexGisUser.UploadsNeedReview)] = new()
                    {
                        ["old"] = user.UploadsNeedReview,
                        ["new"] = request.UploadsNeedReview,
                    },
                }),
            });
            user.UploadsNeedReview = request.UploadsNeedReview;
            if (!await SaveAccountRowAsync(db, user, ct))
            {
                return ChangedMeanwhile();
            }
        }

        var administrators = await FullAdministratorIdsAsync(db, [user.Id], ct);
        var caverIds = await CaverIdsByUserAsync(db, [user.Id], ct);
        return TypedResults.Ok(ToDto(user, administrators, caverIds));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id,
        SilexGisDbContext db,
        FullAdminGuard fullAdminGuard,
        IOpenIddictTokenManager issuedTokens,
        IOpenIddictAuthorizationManager grants,
        IAccessContextAccessor accessAccessor,
        FlybyRenders renders,
        GitServerSyncQueue gitServerSync,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Users, AccessAction.Delete, null).Allowed)
        {
            return ApiProblems.Forbidden();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return ApiProblems.NotFound("user.not_found");
        }

        if (user.Id == ctx.UserId)
        {
            return ApiProblems.BadRequest(
                "user.cannot_delete_self",
                "You cannot delete your own account.");
        }

        if (await IsAboveTheCallerAsync(db, ctx, user.Id, ct))
        {
            return ApiProblems.Forbidden(AccessEntryRules.ExceedsOwnRightsCode);
        }

        // Rows the account owns have no new owner chosen for them, so deletion is refused with
        // what is in the way rather than left to the database's own refusal. Handing the rows
        // over (or deleting them) is a separate act for somebody who can see what they are.
        var blockers = await UserDeleteBlockers.FindAsync(db, user.Id, ct);
        if (blockers.Count > 0)
        {
            return ApiProblems.Conflict(
                UserDeleteBlockers.Code,
                "This account still owns records and cannot be deleted until they are handed over or removed.",
                "blocking",
                blockers);
        }

        // The person and the account are separate rows on purpose: a club's roster outlives the
        // logins attached to it, and somebody who leaves takes their account with them while the
        // trips they were on keep naming them. So the caver is unlinked rather than removed, and
        // the directory entry stays.
        var caver = await db.Cavers.FirstOrDefaultAsync(c => c.UserId == id, ct);

        // The account's renders on the server go with it, and their rows with them; their stored
        // bundles and films are files the rows alone name, so they are found now and deleted once
        // the account is gone — or nothing would ever find them again.
        var renderFiles = await renders.StoredPathsOfAsync(user.Id, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        if (caver is not null)
        {
            caver.UserId = null;
        }

        db.Users.Remove(user);
        // The address and the name only: a deleted account's row is gone, and "who was that" is the
        // one question the history can still answer about it.
        AccountHistory.Stage(
            db, ctx.UserId, user.Id, AuditActions.AccountDeleted,
            ("Email", user.Email, null), (nameof(SilexGisUser.DisplayName), user.DisplayName, null));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Either somebody deleted the account in the meantime, which is what was asked for, or
            // the account row was written since it was read; only the second needs saying.
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            if (await db.Users.AnyAsync(u => u.Id == id, ct))
            {
                return ChangedMeanwhile();
            }

            return TypedResults.NoContent();
        }

        if (!await fullAdminGuard.AnyLiveFullAdminAsync(ct))
        {
            await transaction.RollbackAsync(ct);
            return ApiProblems.Conflict(
                FullAdminGuard.LastFullAdminCode,
                "Deleting this account would leave no signed-in-capable Full Administrator.");
        }

        // The sign-in server's rows name the account by text, not by a key, so they do not go with
        // it. Its access keys do.
        await SessionRevocation.EndAllSessionsAsync(
            issuedTokens, grants, db, DateTimeOffset.UtcNow, user.Id, revokeAccessKeys: false, ct);

        await transaction.CommitAsync(ct);
        await renders.DeleteStoredPathsAsync(renderFiles);

        // The account's git account went with it; its account on the git server, and every token
        // there, go at the reconciliation this queues.
        await gitServerSync.NowAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>The refusal when the account row changed between this request's read and its write.</summary>
    public const string ChangedMeanwhileCode = "user.changed_meanwhile";

    private static ProblemHttpResult ChangedMeanwhile() =>
        ApiProblems.Conflict(
            ChangedMeanwhileCode,
            "The account changed while this was being saved. Reload it and try again.");

    /// <summary>
    /// Saves a change made to the tracked account row directly rather than through the user manager,
    /// moving the row's concurrency stamp the way the manager's own writes do.
    /// </summary>
    /// <remarks>
    /// The account row is also written whole by the sign-in machinery (a failed password, a reset of
    /// the failure count, a stored token), each guarded by the stamp it read. A direct write that
    /// left the stamp where it was would let such a write, begun before it, succeed afterwards and
    /// put back the lock or the review mark this one had just changed. Moving the stamp makes that
    /// stale write fail instead. The other way round — the row written by somebody else after this
    /// request read it — this write matches no row and is answered as a conflict, not a fault.
    /// </remarks>
    private static async Task<bool> SaveAccountRowAsync(SilexGisDbContext db, SilexGisUser user, CancellationToken ct)
    {
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the account is a full administrator's while the caller is not one. A right over
    /// accounts handed out below full administration stops at the highest seat: locking, unlocking,
    /// deleting or taking the second factor off a full administrator would be a way of taking that
    /// seat down, or of putting back somebody a full administrator shut out.
    /// </summary>
    /// <remarks>
    /// Asked of the account's resolved rights rather than of the register's administrator column,
    /// which leaves locked administrators out: a locked full administrator is still one the moment
    /// the lock is lifted.
    /// </remarks>
    private static async Task<bool> IsAboveTheCallerAsync(
        SilexGisDbContext db, AccessContext caller, Guid accountId, CancellationToken ct) =>
        !caller.IsFullAdmin && (await AccessContextResolver.ResolveAsync(db, accountId, ct)).IsFullAdmin;

    /// <summary>
    /// Switches off every second factor an account has, for a member who has lost both their
    /// authenticator and their recovery codes and would otherwise be shut out for good.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What each method held goes with it — the authenticator key is replaced and the recovery
    /// codes are removed — through the same switch the account holder's own "turn it all off"
    /// uses, so the two cannot disagree about what "off" leaves behind. Every session the account
    /// holds is ended, as a password change ends them, because whoever was asked to do this could
    /// have been asked by somebody who is not the owner; and the owner is told by the same security
    /// alert that switching the last method off always sends. The account row is not recorded
    /// field by field, so the act is written to the audit trail by hand. All of it commits
    /// together or not at all.
    /// </para>
    /// <para>
    /// Three refusals. The caller's own account, which they manage from their security settings
    /// where switching a factor off is one deliberate act rather than an administrative one. An
    /// account with nothing on, which has nothing to reset. And a full administrator's account
    /// when the caller is not one: a second factor is what stands between a password and the
    /// highest seat in the installation, and a delegated right over accounts must not be a way of
    /// taking it down.
    /// </para>
    /// </remarks>
    private static async Task<Results<Ok<AdminUserDto>, UnauthorizedHttpResult, ProblemHttpResult>> ResetTwoFactorAsync(
        Guid id,
        SilexGisDbContext db,
        UserManager<SilexGisUser> userManager,
        IOpenIddictTokenManager issuedTokens,
        IOpenIddictAuthorizationManager grants,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!AccessEvaluator.Decide(ctx, AccessDomain.Users, AccessAction.Write, null).Allowed)
        {
            return ApiProblems.Forbidden();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return ApiProblems.NotFound("user.not_found");
        }

        if (user.Id == ctx.UserId)
        {
            return ApiProblems.BadRequest(
                "user.cannot_reset_own_two_factor",
                "You manage your own second factor from your security settings.");
        }

        if (await IsAboveTheCallerAsync(db, ctx, user.Id, ct))
        {
            return ApiProblems.Forbidden(AccessEntryRules.ExceedsOwnRightsCode);
        }

        var before = user.ToTwoFactorState();
        if (!TwoFactorPolicy.AnyEnabled(before))
        {
            return ApiProblems.Conflict(
                "user.two_factor_not_enabled",
                "This account has no second factor switched on, so there is nothing to reset.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Staged first so that the switch's own save writes it, in the same transaction. Only the
        // three switches are named, never anything they held.
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = ctx.UserId,
            Action = AuditActions.TwoFactorReset,
            EntityType = nameof(SilexGisUser),
            EntityId = user.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, object?>>
            {
                [nameof(SilexGisUser.TwoFactorAuthenticatorEnabled)] = Switched(before.AuthenticatorEnabled),
                [nameof(SilexGisUser.TwoFactorEmailEnabled)] = Switched(before.EmailEnabled),
                [nameof(SilexGisUser.TwoFactorSmsEnabled)] = Switched(before.SmsEnabled),
            }),
        });

        await TwoFactorSwitch.SwitchAllOffAsync(user, userManager, db, ct);
        await SessionRevocation.EndAllSessionsAsync(issuedTokens, grants, db, DateTimeOffset.UtcNow, user.Id, revokeAccessKeys: true, ct);
        await transaction.CommitAsync(ct);

        var administrators = await FullAdministratorIdsAsync(db, [user.Id], ct);
        var caverIds = await CaverIdsByUserAsync(db, [user.Id], ct);
        return TypedResults.Ok(ToDto(user, administrators, caverIds));

        static Dictionary<string, object?> Switched(bool was) => new() { ["old"] = was, ["new"] = false };
    }

    /// <summary>The accounts that hold full administration and can sign in.</summary>
    /// <remarks>
    /// Read from the one query that defines that membership rather than from a second copy, so
    /// this surface cannot say somebody is an administrator while the guard beside it disagrees.
    /// A locked administrator is therefore reported as not being one, which is the truth this
    /// screen exists to show: what matters is who could actually act.
    /// </remarks>
    private static async Task<HashSet<Guid>> FullAdministratorIdsAsync(
        SilexGisDbContext db, Guid[] userIds, CancellationToken ct)
    {
        if (userIds.Length == 0 || await FullAdministrators.GroupIdAsync(db, ct) is not { } groupId)
        {
            return [];
        }

        return [.. await FullAdministrators.LiveMemberIds(db, groupId)
            .Where(id => userIds.Contains(id))
            .Distinct()
            .ToListAsync(ct)];
    }

    private static async Task<Dictionary<Guid, Guid>> CaverIdsByUserAsync(
        SilexGisDbContext db, Guid[] userIds, CancellationToken ct) =>
        await db.Cavers.AsNoTracking()
            .Where(c => c.UserId != null && userIds.Contains(c.UserId.Value))
            .ToDictionaryAsync(c => c.UserId!.Value, c => c.Id, ct);

    private static AdminUserDto ToDto(
        SilexGisUser user, HashSet<Guid> administrators, Dictionary<Guid, Guid> caverIds) =>
        new(
            user.Id,
            ProfileProtection.Label(user),
            user.Email,
            user.EmailConfirmed,
            user.LockoutEnd is { } end && end > DateTimeOffset.UtcNow,
            user.LockoutEnd,
            administrators.Contains(user.Id),
            user.PasswordHash is not null,
            TwoFactorPolicy.AnyEnabled(user.ToTwoFactorState()),
            caverIds.TryGetValue(user.Id, out var caverId) ? caverId : null,
            user.CreatedAt,
            user.UploadsNeedReview);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data;
using Dapper;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Domain;
using SilexGis.Domain.Access;

namespace SilexGis.Infrastructure.Permissions;

/// <summary>
/// SQL twin of <see cref="AccessEvaluator"/> and of the EF filter
/// (<c>AccessQueryExtensions.VisibleTo</c>) for Dapper queries — the level walk as a
/// flat CASE chain whose bands short-circuit exactly like the walk. Parity tests pin
/// the three forms against a live database; change them together or not at all.
/// Flat throughout: subtree matching is an array overlap on ancestor_ids, feature-set
/// matching one membership EXISTS, the visibility cascade one EXISTS over the ancestor
/// rows — nothing recurses. Every id set rides a native uuid[]/smallint[]/bigint[]
/// parameter (Dapper's list expansion was measured 50x slower at 50k rows).
/// </summary>
public static class AccessSql
{
    /// <summary>Shared caller parameters every fragment consumes.</summary>
    private const string UserIdParam = "acc_user_id";
    private const string IsFullAdminParam = "acc_is_full_admin";
    private const string CavingGroupIdsParam = "acc_caving_group_ids";

    /// <summary>
    /// Read-visibility fragment over the features table. The caller must additionally
    /// filter soft delete (<c>{alias}.deleted_at IS NULL</c>); the EF side gets that
    /// from the global query filter.
    /// </summary>
    public static (string Sql, DynamicParameters Parameters) FeatureVisibleToFragment(
        AccessContext ctx, string alias)
    {
        RequireAlias(alias);
        var parameters = BaseParameters(ctx);
        var sql = FeatureWalk(
            ctx.For(AccessDomain.Features, AccessAction.Read),
            alias,
            "acc_r",
            parameters,
            withVisibilityArm: true);
        return (sql, parameters);
    }

    /// <summary>
    /// The feature walk for any one action — what <see cref="FeatureVisibleToFragment"/> is for
    /// Read. Only Read has the audience arm: being allowed to see something has never been a
    /// reason to be allowed to change it.
    /// </summary>
    public static (string Sql, DynamicParameters Parameters) FeaturePermittedFragment(
        AccessContext ctx, AccessAction action, string alias)
    {
        RequireAlias(alias);
        var parameters = BaseParameters(ctx);
        var sql = FeatureWalk(
            ctx.For(AccessDomain.Features, action),
            alias,
            "acc_p",
            parameters,
            withVisibilityArm: action == AccessAction.Read);
        return (sql, parameters);
    }

    /// <summary>
    /// The non-feature walk for any one action — what <see cref="VisibleToFragment"/> is for
    /// Read, on the same tables and under the same conditions.
    /// </summary>
    public static (string Sql, DynamicParameters Parameters) PermittedFragment(
        AccessContext ctx,
        AccessDomain domain,
        AccessAction action,
        string alias,
        IReadOnlyCollection<Guid>? reachedByAttachment = null)
    {
        RequireAlias(alias);
        var parameters = BaseParameters(ctx);
        var sql = NonFeatureWalk(
            ctx.For(domain, action),
            alias,
            "acc_p",
            parameters,
            reachedByAttachment,
            withVisibilityArm: action == AccessAction.Read);
        return (sql, parameters);
    }

    /// <summary>
    /// Exact-location fragment over a feature row, bit-identical to
    /// <c>LocationProtection.CanViewExactLocation(ctx, row, roots)</c>: full admins and
    /// the row's own owner always qualify; everyone else must hold ViewExactLocation —
    /// per the access walk, evaluated against each root — on EVERY protected root above
    /// the row. Flat form; soft-deleted roots still veto (no deleted_at filter on the
    /// root lookup), matching the batch evaluator.
    /// </summary>
    public static (string Sql, DynamicParameters Parameters) ExactViewFragment(
        AccessContext ctx, string alias)
    {
        RequireAlias(alias);
        var parameters = BaseParameters(ctx);
        return (ExactViewSql(ctx, alias, parameters), parameters);
    }

    /// <summary>
    /// Both feature fragments over one parameter set, for the map paths that filter by
    /// visibility and decide exact-vs-snapped in the same statement.
    /// </summary>
    /// <remarks>
    /// They must be built together rather than merged afterwards: each fragment carries
    /// the same caller parameters (id, full-admin flag, caving groups), and Dapper's
    /// <c>AddDynamicParams</c> merges by dictionary insert — so combining two
    /// independently-built sets throws on the first shared name. Sharing one set also
    /// means the two fragments cannot drift onto different values for the same caller.
    /// </remarks>
    public static (string VisibleSql, string ExactSql, DynamicParameters Parameters) FeatureLayerFragments(
        AccessContext ctx, string alias)
    {
        RequireAlias(alias);
        var parameters = BaseParameters(ctx);
        var visibleSql = FeatureWalk(
            ctx.For(AccessDomain.Features, AccessAction.Read),
            alias,
            "acc_r",
            parameters,
            withVisibilityArm: true);
        return (visibleSql, ExactViewSql(ctx, alias, parameters), parameters);
    }

    private static string ExactViewSql(AccessContext ctx, string alias, DynamicParameters parameters)
    {
        var velWalk = FeatureWalk(
            ctx.For(AccessDomain.Features, AccessAction.ViewExactLocation),
            "root",
            "acc_vel",
            parameters,
            withVisibilityArm: false);
        // A row whose stored protection flag is clear has no protected root above it — the flag is
        // exactly that question, kept by the write path — so it is exact for everybody, and the
        // walk is asked only of rows that could fail it, as the in-memory twin does. Over a wide
        // window that is one index probe per row against none: measured over a hundred thousand
        // unprotected entrances, 400 ms of a reader's country-wide cluster request.
        return $"""
            (@{IsFullAdminParam}
             OR {alias}.owner_user_id = @{UserIdParam}
             OR NOT {alias}.is_protected_effective
             OR NOT EXISTS (SELECT 1 FROM features root
                            WHERE root.id = ANY({alias}.ancestor_ids)
                              AND root.location_protected
                              AND NOT {velWalk}))
            """;
    }

    /// <summary>
    /// Read-visibility fragment for NON-feature protected tables (trips, geofiles,
    /// rasters, views, documents): the walk without the arms that only exist in the
    /// feature world (subtree, set, kind/type), visibility consulting the row alone.
    /// The one collection band that does apply is the cabinet a document is filed in — an
    /// entry band inside the CASE, so a cabinet deny stops a domain-wide allow.
    /// The aliased table must expose <c>id</c>, <c>owner_user_id</c>,
    /// <c>caving_group_id</c> and <c>visibility</c>; no soft-delete arm is emitted, so a
    /// table that soft-deletes must add its own guard the way the feature callers do.
    /// </summary>
    /// <param name="reachedByAttachment">
    /// Ids the caller reaches through an object the row's content is attached to, resolved
    /// for Read by the caller — the flat form of the attachment built-in. It joins the
    /// same ELSE arm as ownership and visibility so it widens only what no entry decided;
    /// hoisted out of the CASE it would override a deny. Empty for domains without
    /// attachments.
    /// </param>
    public static (string Sql, DynamicParameters Parameters) VisibleToFragment(
        AccessContext ctx, AccessDomain domain, string alias, IReadOnlyCollection<Guid>? reachedByAttachment = null)
    {
        RequireAlias(alias);
        var parameters = BaseParameters(ctx);
        var sql = NonFeatureWalk(
            ctx.For(domain, AccessAction.Read),
            alias,
            "acc_r",
            parameters,
            reachedByAttachment,
            withVisibilityArm: true);
        return (sql, parameters);
    }

    /// <summary>
    /// The read fragment and the write fragment over one non-feature table, built over a single
    /// parameter set — for the statements that must answer both questions about the same row
    /// without asking the database twice. Content search is one: a superseded revision is
    /// readable only by someone who could also replace it, and deciding that after the rows come
    /// back would show through the count, the ranking and the page boundaries even once the rows
    /// themselves were dropped.
    /// </summary>
    /// <remarks>
    /// Built together for the same reason the feature pair is: both fragments carry the caller
    /// parameters, and Dapper merges parameter sets by dictionary insert, so two independently
    /// built sets throw on the first shared name. The write walk drops the visibility arm — being
    /// allowed to see something has never been a reason to be allowed to change it, and the pure
    /// evaluator admits visibility for reads alone — while keeping ownership, which does apply to
    /// every action.
    /// </remarks>
    /// <param name="reachedByRead">Ids reached for Read through an attached object, as above.</param>
    /// <param name="reachedByWrite">
    /// Ids reached for Write through an attached object. Resolving this costs a walk over every
    /// world a document's files hang in, so a caller that has not paid for it passes nothing and
    /// gets the narrower answer: reach can only ever admit, so leaving it out withholds, and
    /// withholding an old revision from someone who might have been allowed it is the safe side
    /// of that rule.
    /// </param>
    public static (string ReadSql, string WriteSql, DynamicParameters Parameters) ReadAndWriteFragments(
        AccessContext ctx,
        AccessDomain domain,
        string alias,
        IReadOnlyCollection<Guid>? reachedByRead = null,
        IReadOnlyCollection<Guid>? reachedByWrite = null)
    {
        RequireAlias(alias);
        var parameters = BaseParameters(ctx);
        var readSql = NonFeatureWalk(
            ctx.For(domain, AccessAction.Read), alias, "acc_r", parameters, reachedByRead, withVisibilityArm: true);
        var writeSql = NonFeatureWalk(
            ctx.For(domain, AccessAction.Write), alias, "acc_w", parameters, reachedByWrite, withVisibilityArm: false);
        return (readSql, writeSql, parameters);
    }

    /// <summary>
    /// The non-feature walk for one (domain, action) slice as a CASE chain over
    /// <paramref name="alias"/>, adding this slice's parameters under <paramref name="prefix"/>.
    /// </summary>
    private static string NonFeatureWalk(
        AccessFilterSet set,
        string alias,
        string prefix,
        DynamicParameters parameters,
        IReadOnlyCollection<Guid>? reachedByAttachment,
        bool withVisibilityArm)
    {
        Guid[] reached = reachedByAttachment is null ? [] : [.. reachedByAttachment];
        parameters.Add($"{prefix}_attachment_reach", UuidArray(reached));
        var reachArm = $"OR {alias}.id = ANY(@{prefix}_attachment_reach)";
        var visibilityArm = withVisibilityArm
            ? $"""
                OR {alias}.visibility >= {(short)Visibility.Authenticated}
                       OR ({alias}.visibility = {(short)Visibility.CavingGroup}
                           AND {alias}.caving_group_id IS NOT NULL
                           AND {alias}.caving_group_id = ANY(@{CavingGroupIdsParam}))
                       {reachArm}
                """
            : reachArm;
        var withheldByRead = NonFeatureRefusal(set.WithheldByRead, alias, $"{prefix}_read", parameters);

        if (set.IsEmpty)
        {
            return Unless(withheldByRead, $"""
                (@{IsFullAdminParam}
                 OR {alias}.owner_user_id = @{UserIdParam}
                 {visibilityArm})
                """);
        }

        var bands = NonFeatureEntryBands(set, alias, prefix, parameters, refused: "false", admitted: "true");
        return Unless(withheldByRead, $"""
            (@{IsFullAdminParam} OR
             CASE
               {bands}
               ELSE @{prefix}_allow_all
                    OR (@{prefix}_allow_own AND {alias}.owner_user_id = @{UserIdParam})
                    OR ({alias}.caving_group_id IS NOT NULL
                        AND {alias}.caving_group_id = ANY(@{prefix}_allow_cg_ids))
                    OR {alias}.owner_user_id = @{UserIdParam}
                    {visibilityArm}
             END)
            """);
    }

    /// <summary>
    /// A walk behind the rule that what Read is denied on is denied whole: nothing extra when no
    /// deny of Read reaches the caller, else the walk only where the Read slice's own bands do not
    /// refuse the row. A full administrator is above every deny, here as in the walk itself.
    /// </summary>
    private static string Unless(string? withheldByRead, string walk) =>
        withheldByRead is null ? walk : $"((@{IsFullAdminParam} OR NOT {withheldByRead}) AND {walk})";

    /// <summary>
    /// Whether an explicit deny is what decides this slice on the row: its bands down to the
    /// domain-wide denies, answering true where the walk refuses. Null when there is no slice.
    /// </summary>
    private static string? NonFeatureRefusal(
        AccessFilterSet? set, string alias, string prefix, DynamicParameters parameters) =>
        set is null
            ? null
            : $"""
               (CASE
                  {NonFeatureEntryBands(set, alias, prefix, parameters, refused: "true", admitted: "false")}
                  ELSE false
                END)
               """;

    /// <summary>
    /// The bands of the non-feature walk an entry can decide on, object level to the domain-wide
    /// denies, adding this slice's parameters. Written once, because the walk and the question
    /// "does a deny decide here" must never come to order them differently.
    /// </summary>
    private static string NonFeatureEntryBands(
        AccessFilterSet set, string alias, string prefix, DynamicParameters parameters, string refused, string admitted)
    {
        parameters.Add($"{prefix}_deny_obj", UuidArray(set.DenyObjectIds));
        parameters.Add($"{prefix}_allow_obj", UuidArray(set.AllowObjectIds));
        parameters.Add($"{prefix}_withheld", UuidArray(set.WithheldObjectIds));
        parameters.Add($"{prefix}_deny_all", set.DenyAll);
        parameters.Add($"{prefix}_allow_all", set.AllowAll);
        parameters.Add($"{prefix}_deny_own", set.DenyOwn);
        parameters.Add($"{prefix}_allow_own", set.AllowOwn);
        parameters.Add($"{prefix}_deny_cg_ids", UuidArray(set.DenyCavingGroupIds));
        parameters.Add($"{prefix}_allow_cg_ids", UuidArray(set.AllowCavingGroupIds));
        parameters.Add($"{prefix}_deny_cabinet_ids", UuidArray(set.DenyCabinetIds));
        parameters.Add($"{prefix}_allow_cabinet_ids", UuidArray(set.AllowCabinetIds));

        // Level 2 for documents, first the documents a cave deny withholds — a deny band, so it
        // stands before the cabinet allow it outranks within the level; empty for every caller no
        // cave deny reaches, where the arm matches nothing. Then: a cabinet entry covers the cabinet and everything filed
        // below it, matched by overlapping the filed cabinet's ancestor array — flat, one
        // EXISTS, no recursion. Emitted only when such an entry reaches the caller, so
        // every other domain's plan is untouched; the arrays can only be non-empty in the
        // document domain, which is the only one where a cabinet scope is a valid entry.
        var cabinetBand = set.DenyCabinetIds.Length == 0 && set.AllowCabinetIds.Length == 0
            ? string.Empty
            : $"""

               WHEN EXISTS (SELECT 1 FROM cabinet_documents cd
                            JOIN cabinets cab ON cab.id = cd.cabinet_id
                            WHERE cd.document_id = {alias}.id
                              AND cab.ancestor_ids && @{prefix}_deny_cabinet_ids) THEN {refused}
               WHEN EXISTS (SELECT 1 FROM cabinet_documents cd
                            JOIN cabinets cab ON cab.id = cd.cabinet_id
                            WHERE cd.document_id = {alias}.id
                              AND cab.ancestor_ids && @{prefix}_allow_cabinet_ids) THEN {admitted}
              """;

        return $"""
            WHEN {alias}.id = ANY(@{prefix}_deny_obj)  THEN {refused}
            WHEN {alias}.id = ANY(@{prefix}_allow_obj) THEN {admitted}
            WHEN {alias}.id = ANY(@{prefix}_withheld)  THEN {refused}{cabinetBand}
            WHEN @{prefix}_deny_all
                 OR (@{prefix}_deny_own AND {alias}.owner_user_id = @{UserIdParam})
                 OR ({alias}.caving_group_id IS NOT NULL
                     AND {alias}.caving_group_id = ANY(@{prefix}_deny_cg_ids)) THEN {refused}
            """;
    }

    /// <summary>
    /// The feature-domain walk for one (action) slice as a CASE chain over
    /// <paramref name="alias"/>. Adds this slice's parameters under
    /// <paramref name="prefix"/>; the shared caller parameters are added by the public
    /// entry points. With an empty slice the walk collapses to the built-ins — the lean
    /// plan the EXPLAIN pins guard for entry-less callers.
    /// </summary>
    private static string FeatureWalk(
        AccessFilterSet set, string alias, string prefix, DynamicParameters parameters, bool withVisibilityArm)
    {
        // The read-time cascade: a row is visibility-readable when its own row or any
        // ancestor admits the caller. ancestor_ids includes self; subtree-stamped soft
        // delete makes the deleted_at guard equivalent on both twins. An admitting ancestor
        // is passed over when a row marked "caving group" that names no group lies inside it
        // on this row's ancestry (this row included): that unfinished record and everything
        // inside it stays with those who may edit it until its group is named. The guard is
        // asked only of an ancestor that already admits, and it reads the partial index over
        // unnamed caving-group rows — empty or nearly so — so a reader pays next to nothing
        // for it. It is passed over too when a row on the way up to it, or the ancestor itself, is
        // denied to the caller by an explicit rule: what somebody may not read is not the reason
        // they read what is inside it. Emitted only for a caller holding a deny that can refuse a
        // row and not what lies beneath, so nobody else's statement changes.
        var deniedOnTheWay = withVisibilityArm && set.CanDenyARowAndNotWhatIsUnderIt
            ? $"""

                                      AND NOT EXISTS (SELECT 1 FROM features kept
                                                      WHERE kept.id = ANY({alias}.ancestor_ids)
                                                        AND anc.id = ANY(kept.ancestor_ids)
                                                        AND kept.deleted_at IS NULL
                                                        AND {FeatureRefusal(set, "kept", prefix, parameters)})
               """
            : string.Empty;
        var visibilityArm = withVisibilityArm
            ? $"""

                    OR (NOT ({alias}.visibility = {(short)Visibility.CavingGroup}
                             AND {alias}.caving_group_id IS NULL)
                        AND EXISTS (SELECT 1 FROM features anc
                                    WHERE anc.id = ANY({alias}.ancestor_ids)
                                      AND anc.deleted_at IS NULL
                                      AND (anc.visibility >= {(short)Visibility.Authenticated}
                                           OR (anc.visibility = {(short)Visibility.CavingGroup}
                                               AND anc.caving_group_id IS NOT NULL
                                               AND anc.caving_group_id = ANY(@{CavingGroupIdsParam})))
                                      AND NOT EXISTS (SELECT 1 FROM features unnamed
                                                      WHERE unnamed.visibility = {(short)Visibility.CavingGroup}
                                                        AND unnamed.caving_group_id IS NULL
                                                        AND unnamed.deleted_at IS NULL
                                                        AND unnamed.id = ANY({alias}.ancestor_ids)
                                                        AND anc.id = ANY(unnamed.ancestor_ids)){deniedOnTheWay}))
               """
            : string.Empty;

        var withheldByRead = FeatureRefusal(set.WithheldByRead, alias, $"{prefix}_read", parameters);

        if (set.IsEmpty)
        {
            return Unless(withheldByRead, $"""
                (@{IsFullAdminParam}
                 OR {alias}.owner_user_id = @{UserIdParam}{visibilityArm})
                """);
        }

        var bands = FeatureEntryBands(set, alias, prefix, parameters, refused: "false", admitted: "true");
        return Unless(withheldByRead, $"""
            (@{IsFullAdminParam} OR
             CASE
               {bands}
               ELSE @{prefix}_allow_all
                    OR (@{prefix}_allow_own AND {alias}.owner_user_id = @{UserIdParam})
                    OR ({alias}.caving_group_id IS NOT NULL
                        AND {alias}.caving_group_id = ANY(@{prefix}_allow_cg_ids))
                    OR {alias}.kind = ANY(@{prefix}_allow_all_kinds)
                    OR ({alias}.feature_type_id IS NOT NULL
                        AND {alias}.feature_type_id = ANY(@{prefix}_allow_all_type_ids))
                    OR ({alias}.owner_user_id = @{UserIdParam}
                        AND ({alias}.kind = ANY(@{prefix}_allow_own_kinds)
                             OR ({alias}.feature_type_id IS NOT NULL
                                 AND {alias}.feature_type_id = ANY(@{prefix}_allow_own_type_ids))))
                    OR {alias}.owner_user_id = @{UserIdParam}{visibilityArm}
             END)
            """);
    }

    /// <summary>The feature form of <see cref="NonFeatureRefusal"/>.</summary>
    private static string? FeatureRefusal(
        AccessFilterSet? set, string alias, string prefix, DynamicParameters parameters) =>
        set is null
            ? null
            : $"""
               (CASE
                  {FeatureEntryBands(set, alias, prefix, parameters, refused: "true", admitted: "false")}
                  ELSE false
                END)
               """;

    /// <summary>
    /// The bands of the feature walk an entry can decide on, object level to the domain-wide
    /// denies, adding this slice's parameters — written once for the walk and for the question
    /// "does a deny decide here", as in the non-feature form.
    /// </summary>
    private static string FeatureEntryBands(
        AccessFilterSet set, string alias, string prefix, DynamicParameters parameters, string refused, string admitted)
    {
        parameters.Add($"{prefix}_deny_obj", UuidArray(set.DenyObjectIds));
        parameters.Add($"{prefix}_allow_obj", UuidArray(set.AllowObjectIds));
        parameters.Add($"{prefix}_deny_subtree_roots", UuidArray(set.DenySubtreeRoots));
        parameters.Add($"{prefix}_allow_subtree_roots", UuidArray(set.AllowSubtreeRoots));
        parameters.Add($"{prefix}_deny_set_ids", UuidArray(set.DenySetIds));
        parameters.Add($"{prefix}_allow_set_ids", UuidArray(set.AllowSetIds));
        parameters.Add($"{prefix}_deny_all", set.DenyAll);
        parameters.Add($"{prefix}_allow_all", set.AllowAll);
        parameters.Add($"{prefix}_deny_own", set.DenyOwn);
        parameters.Add($"{prefix}_allow_own", set.AllowOwn);
        parameters.Add($"{prefix}_deny_cg_ids", UuidArray(set.DenyCavingGroupIds));
        parameters.Add($"{prefix}_allow_cg_ids", UuidArray(set.AllowCavingGroupIds));
        parameters.Add($"{prefix}_deny_all_kinds", SmallintArray(set.DenyAllKinds));
        parameters.Add($"{prefix}_allow_all_kinds", SmallintArray(set.AllowAllKinds));
        parameters.Add($"{prefix}_deny_own_kinds", SmallintArray(set.DenyOwnKinds));
        parameters.Add($"{prefix}_allow_own_kinds", SmallintArray(set.AllowOwnKinds));
        parameters.Add($"{prefix}_deny_all_type_ids", BigintArray(set.DenyAllTypeIds));
        parameters.Add($"{prefix}_allow_all_type_ids", BigintArray(set.AllowAllTypeIds));
        parameters.Add($"{prefix}_deny_own_type_ids", BigintArray(set.DenyOwnTypeIds));
        parameters.Add($"{prefix}_allow_own_type_ids", BigintArray(set.AllowOwnTypeIds));

        // The set-scope half of each subtree arm is asked of the membership table about the row,
        // so it is a correlated subquery run once per candidate row — and for a caller holding
        // no entry at that scope, every one of those runs proves that an empty id set matches
        // nothing. Measured over a hundred thousand entrances in one window, the two of them
        // together cost 60 ms of a 244 ms clustered read (0.3 µs a row each) and answered false
        // every time. So each is emitted only where the caller holds entries at that scope, the
        // way the cabinet band above is. The other half of the arm stays in both cases: a
        // subtree root is matched by overlapping the row's own ancestor array, which is a test
        // on the row and costs nothing.
        var denySets = SetScopeArm(set.DenySetIds, $"{prefix}_deny_set_ids", alias);
        var allowSets = SetScopeArm(set.AllowSetIds, $"{prefix}_allow_set_ids", alias);

        return $"""
            WHEN {alias}.id = ANY(@{prefix}_deny_obj)  THEN {refused}
            WHEN {alias}.id = ANY(@{prefix}_allow_obj) THEN {admitted}
            WHEN {alias}.ancestor_ids && @{prefix}_deny_subtree_roots{denySets} THEN {refused}
            WHEN {alias}.ancestor_ids && @{prefix}_allow_subtree_roots{allowSets} THEN {admitted}
            WHEN @{prefix}_deny_all
                 OR (@{prefix}_deny_own AND {alias}.owner_user_id = @{UserIdParam})
                 OR ({alias}.caving_group_id IS NOT NULL
                     AND {alias}.caving_group_id = ANY(@{prefix}_deny_cg_ids))
                 OR {alias}.kind = ANY(@{prefix}_deny_all_kinds)
                 OR ({alias}.feature_type_id IS NOT NULL
                     AND {alias}.feature_type_id = ANY(@{prefix}_deny_all_type_ids))
                 OR ({alias}.owner_user_id = @{UserIdParam}
                     AND ({alias}.kind = ANY(@{prefix}_deny_own_kinds)
                          OR ({alias}.feature_type_id IS NOT NULL
                              AND {alias}.feature_type_id = ANY(@{prefix}_deny_own_type_ids)))) THEN {refused}
            """;
    }

    /// <summary>
    /// The feature-set half of a subtree arm: the membership test for the sets the caller holds
    /// entries on, and nothing at all when they hold none.
    /// </summary>
    /// <remarks>
    /// Leaving it out is not a shortcut around the rule: with an empty id set the membership test
    /// can match no row, so the arm it would have joined is false for exactly the same rows
    /// either way. What changes is only that the statement no longer asks per row.
    /// </remarks>
    private static string SetScopeArm(Guid[] setIds, string parameterName, string alias) =>
        setIds.Length == 0
            ? string.Empty
            : $"""

                    OR EXISTS (SELECT 1 FROM feature_set_members fsm
                               WHERE fsm.feature_id = {alias}.id
                                 AND fsm.feature_set_id = ANY(@{parameterName}))
               """;

    private static void RequireAlias(string alias)
    {
        if (string.IsNullOrEmpty(alias))
        {
            // Correlated subqueries reference the outer id column; without an alias the
            // bare "id" would resolve to the subquery's own table inside EXISTS arms.
            throw new ArgumentException("The access fragments require a table alias.", nameof(alias));
        }
    }

    private static DynamicParameters BaseParameters(AccessContext ctx)
    {
        var parameters = new DynamicParameters();
        parameters.Add(UserIdParam, ctx.UserId);
        parameters.Add(IsFullAdminParam, ctx.IsFullAdmin);
        parameters.Add(CavingGroupIdsParam, UuidArray([.. ctx.CavingGroupIds]));
        return parameters;
    }

    /// <summary>
    /// A native <c>uuid[]</c> parameter for <c>= ANY(...)</c> tests. Dapper's own list
    /// handling expands an array into one placeholder per element, which was measured
    /// 50x slower on large result sets — pass id sets through this instead.
    /// </summary>
    public static SqlMapper.ICustomQueryParameter UuidArray(Guid[] values) =>
        new ArrayParameter<Guid>(values, NpgsqlDbType.Uuid);

    public static SqlMapper.ICustomQueryParameter SmallintArray(short[] values) =>
        new ArrayParameter<short>(values, NpgsqlDbType.Smallint);

    public static SqlMapper.ICustomQueryParameter BigintArray(long[] values) =>
        new ArrayParameter<long>(values, NpgsqlDbType.Bigint);

    private sealed class ArrayParameter<T>(T[] values, NpgsqlDbType elementType)
        : SqlMapper.ICustomQueryParameter
    {
        public void AddParameter(IDbCommand command, string name)
        {
            command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Array | elementType)
            {
                Value = values,
            });
        }
    }
}

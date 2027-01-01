// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Tests;

/// <summary>
/// A deny written on a cave reaches the documents that belong to the cave alone: what each tie of
/// a document denies, how the ties combine, and where the evaluator and the flattened filter set
/// put the answer — below a rule written on the document, above every domain-wide allow and every
/// built-in, and never over a full administrator.
/// </summary>
public class CaveDenyDocumentReachTests
{
    private static readonly Guid CallerId = Guid.CreateVersion7();
    private static readonly Guid CaveId = Guid.CreateVersion7();
    private static readonly Guid OtherCaveId = Guid.CreateVersion7();
    private static readonly Guid EntranceId = Guid.CreateVersion7();
    private static readonly Guid DocumentId = Guid.CreateVersion7();

    private static long nextEntryId = 1;

    private static AccessEntrySnapshot OnFeature(
        AccessEffect effect, Guid featureId, bool anchorIsCave, AccessAction actions = AccessAction.Read) => new(
        nextEntryId++, PermissionGroupId: null, AccessSubjectKind.User, CallerId,
        effect, AccessDomain.Features, actions, AccessScopeKind.Object, featureId, null, null, null,
        ScopeFeatureIsCave: anchorIsCave);

    private static AccessEntrySnapshot OnDocument(AccessEffect effect, AccessAction actions = AccessAction.Read) => new(
        nextEntryId++, PermissionGroupId: null, AccessSubjectKind.User, CallerId,
        effect, AccessDomain.Documents, actions, AccessScopeKind.Object, null, DocumentId, null, null);

    private static AccessEntrySnapshot AllDocuments(AccessEffect effect) => new(
        nextEntryId++, PermissionGroupId: Guid.CreateVersion7(), null, null,
        effect, AccessDomain.Documents, AccessAction.Read | AccessAction.Write, AccessScopeKind.All, null, null, null, null);

    /// <summary>A document every signed-in account may read by its audience, owned by the caller.</summary>
    private static AccessTargetFacts Document => new()
    {
        ObjectId = DocumentId,
        OwnerUserId = CallerId,
        VisibilityChain = [new VisibilityFact(Visibility.Authenticated, null)],
    };

    private static AccessContext Withholding(AccessAction actions, bool fullAdmin, params AccessEntrySnapshot[] entries) =>
        new(CallerId, fullAdmin, [], entries, () => new Dictionary<Guid, AccessAction> { [DocumentId] = actions });

    [Fact]
    public void A_cave_deny_denies_the_cave_and_whatever_is_inside_it_for_the_actions_it_carries()
    {
        IReadOnlyList<AccessEntrySnapshot> entries =
            [OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true, AccessAction.Read | AccessAction.Write)];

        CaveDenyReach.DeniedOnFeature(CaveId, [CaveId], entries).ShouldBe(AccessAction.Read | AccessAction.Write);
        CaveDenyReach.DeniedOnFeature(EntranceId, [EntranceId, CaveId], entries)
            .ShouldBe(AccessAction.Read | AccessAction.Write);
        CaveDenyReach.DeniedOnFeature(OtherCaveId, [OtherCaveId], entries).ShouldBe(AccessAction.None);
    }

    [Fact]
    public void A_rule_on_the_part_itself_decides_the_part()
    {
        IReadOnlyList<AccessEntrySnapshot> entries =
        [
            OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true, AccessAction.Read | AccessAction.Write),
            OnFeature(AccessEffect.Allow, EntranceId, anchorIsCave: false),
        ];

        // Read is the entrance's own allow; Write is still the cave's deny.
        CaveDenyReach.DeniedOnFeature(EntranceId, [EntranceId, CaveId], entries).ShouldBe(AccessAction.Write);
    }

    [Fact]
    public void A_deny_on_a_feature_that_is_not_a_cave_reaches_nothing_beyond_it()
    {
        IReadOnlyList<AccessEntrySnapshot> entries = [OnFeature(AccessEffect.Deny, EntranceId, anchorIsCave: false)];

        CaveDenyReach.DeniedOnFeature(EntranceId, [EntranceId, CaveId], entries).ShouldBe(AccessAction.None);
    }

    [Fact]
    public void A_document_is_withheld_only_for_what_every_one_of_its_ties_denies()
    {
        CaveDenyReach.WithheldOverTies([]).ShouldBe(AccessAction.None);
        CaveDenyReach.WithheldOverTies([AccessAction.Read]).ShouldBe(AccessAction.Read);
        CaveDenyReach.WithheldOverTies([AccessAction.Read | AccessAction.Write, AccessAction.Read])
            .ShouldBe(AccessAction.Read);

        // One tie anywhere the caller is not denied — a trip, a readable cave — keeps it.
        CaveDenyReach.WithheldOverTies([AccessAction.Read, AccessAction.None]).ShouldBe(AccessAction.None);
    }

    [Fact]
    public void A_report_is_withheld_for_what_any_cave_it_names_denies()
    {
        CaveDenyReach.WithheldOverNamed([]).ShouldBe(AccessAction.None);
        CaveDenyReach.WithheldOverNamed([AccessAction.None, AccessAction.None]).ShouldBe(AccessAction.None);

        // A cave the caller may read beside a denied one does not keep it: it names the denied one.
        CaveDenyReach.WithheldOverNamed([AccessAction.None, AccessAction.Read]).ShouldBe(AccessAction.Read);
        CaveDenyReach.WithheldOverNamed([AccessAction.Read, AccessAction.Write])
            .ShouldBe(AccessAction.Read | AccessAction.Write);
    }

    [Fact]
    public void A_withheld_document_is_refused_over_a_domain_wide_allow_ownership_and_its_audience()
    {
        var caveDeny = OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true);
        var ctx = Withholding(AccessAction.Read, false, caveDeny, AllDocuments(AccessEffect.Allow));

        var decision = AccessEvaluator.Decide(ctx, AccessDomain.Documents, AccessAction.Read, Document);

        decision.Allowed.ShouldBeFalse();
        decision.Source.ShouldBe(AccessDecisionSource.Entries);
        decision.Level.ShouldBe(AccessLevel.Collection);
        decision.DecidingEntries.ShouldBe([caveDeny]);

        // What may not be read may not be changed either, by the same deny.
        var write = AccessEvaluator.Decide(ctx, AccessDomain.Documents, AccessAction.Write, Document);
        write.Allowed.ShouldBeFalse();
        write.DecidingEntries.ShouldBe([caveDeny]);
    }

    [Fact]
    public void A_document_withheld_for_one_action_other_than_read_is_still_read()
    {
        var ctx = Withholding(
            AccessAction.Write,
            false,
            OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true, AccessAction.Write),
            AllDocuments(AccessEffect.Allow));

        AccessEvaluator.Decide(ctx, AccessDomain.Documents, AccessAction.Write, Document).Allowed.ShouldBeFalse();
        AccessEvaluator.Decide(ctx, AccessDomain.Documents, AccessAction.Read, Document).Allowed.ShouldBeTrue();
    }

    [Fact]
    public void Which_documents_are_withheld_is_asked_by_the_first_question_about_one_and_once()
    {
        var asked = 0;
        var ctx = new AccessContext(
            CallerId,
            false,
            [],
            [OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true), AllDocuments(AccessEffect.Allow)],
            () =>
            {
                asked++;
                return new Dictionary<Guid, AccessAction> { [DocumentId] = AccessAction.Read };
            });

        // Every other domain, and every slice of one, is answered without it.
        AccessEvaluator.Decide(ctx, AccessDomain.Features, AccessAction.Write, Document);
        AccessEvaluator.Decide(ctx, AccessDomain.TripLogs, AccessAction.Read, Document);
        ctx.For(AccessDomain.Features, AccessAction.Read);
        ctx.For(AccessDomain.Features, AccessAction.ViewExactLocation);
        ctx.For(AccessDomain.TripLogs, AccessAction.Read);
        asked.ShouldBe(0);

        AccessEvaluator.Decide(ctx, AccessDomain.Documents, AccessAction.Read, Document).Allowed.ShouldBeFalse();
        AccessEvaluator.Decide(ctx, AccessDomain.Documents, AccessAction.Share, Document).Allowed.ShouldBeFalse();
        ctx.For(AccessDomain.Documents, AccessAction.Write).WithheldByRead!.WithheldObjectIds.ShouldBe([DocumentId]);
        asked.ShouldBe(1);
    }

    [Fact]
    public void A_rule_written_on_the_document_still_decides_the_document()
    {
        var ctx = Withholding(
            AccessAction.Read, false, OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true), OnDocument(AccessEffect.Allow));

        var decision = AccessEvaluator.Decide(ctx, AccessDomain.Documents, AccessAction.Read, Document);

        decision.Allowed.ShouldBeTrue();
        decision.Level.ShouldBe(AccessLevel.Object);
    }

    [Fact]
    public void A_full_administrator_is_above_it()
    {
        var ctx = Withholding(AccessAction.Read, true, OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true));

        AccessEvaluator.Decide(ctx, AccessDomain.Documents, AccessAction.Read, Document).Allowed.ShouldBeTrue();
    }

    [Fact]
    public void It_speaks_about_documents_only()
    {
        var ctx = Withholding(AccessAction.Read, false, OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true));

        // The same id asked of another domain is another row.
        AccessEvaluator.Decide(ctx, AccessDomain.TripLogs, AccessAction.Read, Document).Allowed.ShouldBeTrue();
        ctx.For(AccessDomain.TripLogs, AccessAction.Read).WithheldObjectIds.ShouldBeEmpty();
    }

    [Fact]
    public void The_filter_set_carries_the_withheld_documents_for_the_actions_they_are_withheld_for()
    {
        var ctx = Withholding(AccessAction.Read, false, OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true));

        var read = ctx.For(AccessDomain.Documents, AccessAction.Read);
        read.WithheldObjectIds.ShouldBe([DocumentId]);
        read.IsEmpty.ShouldBeFalse();

        // The write slice carries the read slice beside its own bands, because what a deny of
        // Read withholds is withheld whole; the read slice has nothing to carry.
        var write = ctx.For(AccessDomain.Documents, AccessAction.Write);
        write.WithheldObjectIds.ShouldBeEmpty();
        write.WithheldByRead.ShouldBe(read);
        read.WithheldByRead.ShouldBeNull();
    }

    /// <summary>
    /// The file of an uploaded layer is refused below a rule written on the document; the file of a layer a
    /// repository writes is refused whatever is written on it and whoever owns it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_file_of_a_layer_not_shown_is_refused_and_a_repository_s_past_every_rule(bool published)
    {
        AccessContext With(bool fullAdmin, params AccessEntrySnapshot[] entries) => new(
            CallerId, fullAdmin, [], entries,
            documentsWithheldAsDrawings: () => published
                ? new DrawingDocuments(new HashSet<Guid>(), new HashSet<Guid> { DocumentId })
                : new DrawingDocuments(new HashSet<Guid> { DocumentId }, new HashSet<Guid>()));
        AccessTargetFacts theirs = Document with { OwnerUserId = CallerId };

        foreach (var action in new[] { AccessAction.Read, AccessAction.Write, AccessAction.Delete })
        {
            var refused = AccessEvaluator.Decide(With(false, AllDocuments(AccessEffect.Allow)), AccessDomain.Documents, action, theirs);
            refused.Allowed.ShouldBeFalse(action.ToString());
            refused.DecidingEntries.ShouldBeEmpty();
        }

        var written = With(false, OnDocument(AccessEffect.Allow));
        AccessEvaluator.Decide(written, AccessDomain.Documents, AccessAction.Read, theirs).Allowed.ShouldBe(!published);
        AccessEvaluator.DecideByEntries(written, AccessDomain.Documents, AccessAction.Read, theirs).Allowed.ShouldBe(!published);
        AccessEvaluator.Decide(With(true), AccessDomain.Documents, AccessAction.Read, theirs).Allowed.ShouldBeTrue();

        // The filters are given the same answer: no rule on the document is left to admit it.
        var set = written.For(AccessDomain.Documents, AccessAction.Read);
        set.WithheldObjectIds.ShouldBe([DocumentId]);
        set.AllowObjectIds.ShouldBe(published ? [] : [DocumentId]);
        written.For(AccessDomain.TripLogs, AccessAction.Read).WithheldObjectIds.ShouldBeEmpty();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// What a publication would do, decided from the facts alone: each situation of the planner's
/// table, one test each, with every release, cave and file invented.
/// </summary>
public class PublishPlannerTests
{
    private static readonly Guid Cave = Guid.Parse("00000000-0000-7000-8000-00000000c001");
    private static readonly Guid OtherCave = Guid.Parse("00000000-0000-7000-8000-00000000c002");
    private static readonly Guid SlotId = Guid.Parse("00000000-0000-7000-8000-00000000510a");
    private static readonly Guid Entity = Guid.Parse("00000000-0000-7000-8000-00000000e001");

    private const string PlanHash = "aaaa000000000000000000000000000000000000000000000000000000000001";
    private const string OldHash = "bbbb000000000000000000000000000000000000000000000000000000000002";
    private const string HandHash = "cccc000000000000000000000000000000000000000000000000000000000003";
    private const string ModelHash = "dddd000000000000000000000000000000000000000000000000000000000004";

    private static readonly IReadOnlySet<string> NoneAgreed = new HashSet<string>();

    private static ManifestOutput Output(string target, string id, string to, string hash = PlanHash, string? path = null,
        bool current = false, string? placement = null) =>
        new(target, id, id, path ?? id + ".pdf", hash, 100, new OutputPublish(to, null, current, placement));

    private static ReleaseManifest Release(int number, params ManifestOutput[] outputs) => Release(number, outputs, []);

    private static ReleaseManifest Release(int number, ManifestOutput[] outputs, MissingOutput[] missing, double? length = 512.4, double? depth = 104.2) =>
        new(number,
            [.. outputs.Select(o => o.TargetId).Concat(missing.Select(m => m.TargetId)).Distinct()],
            outputs,
            missing,
            outputs.Select(o => o.TargetId).Distinct().ToDictionary(t => t, _ => new TargetFigures(length, depth, true)),
            ArchiveOnly: false);

    private static TargetFacts Target(string id = "main", Guid? cave = null, bool unbound = false, bool isProtected = false,
        bool writes = true, bool georeferenced = true, int? live = null, double? length = null, HeldBy? lengthBy = null,
        HeldBy? mark = null) =>
        new(id, unbound ? null : cave ?? Cave, isProtected, writes, georeferenced, live, length, lengthBy ?? HeldBy.Nobody,
            null, HeldBy.Nobody, new Dictionary<SurveyModelKind, HeldBy> { [SurveyModelKind.LinePlot] = mark ?? HeldBy.Nobody });

    private static SlotFacts Slot(string output, PipelineSlotRole role, string? current, string? last = null, bool busy = false,
        bool? georeferenced = null, string target = "main") =>
        new(SlotId, target, output, role, current is null ? null : Entity, current, last, busy, georeferenced);

    private static PublishFacts Facts(IEnumerable<TargetFacts> targets, IEnumerable<SlotFacts>? slots = null,
        PublisherPowers? powers = null, PublishSettings? settings = null, IReadOnlyCollection<Guid>? protectedCovered = null) =>
        new([.. targets], powers ?? new PublisherPowers(true, true, true), [.. slots ?? []], settings ?? new PublishSettings(false, false, false),
            ProtectedCoveredCaves: protectedCovered);

    private static PublishAsk Ask(IReadOnlyList<string>? targets = null, bool rollback = false, IReadOnlySet<string>? agreed = null,
        Dictionary<string, CaveRecordAsk>? record = null, IReadOnlySet<StagedFor>? staged = null) =>
        new(targets, rollback, agreed ?? NoneAgreed, record, staged);

    private static PublishAction Single(PublishPlan plan)
    {
        plan.Refusal.ShouldBeNull();
        return plan.Actions.ShouldHaveSingleItem();
    }

    // ---- refusals ----

    [Fact]
    public void A_target_the_release_does_not_have_refuses_the_whole_publication()
    {
        var plan = PublishPlanner.Plan(Release(3, Output("main", "plan", "document")), Facts([Target()]), Ask(targets: ["upper"]));

        plan.Refusal.ShouldBe(PublishCodes.TargetUnknown);
        plan.Actions.ShouldBeEmpty();
    }

    [Fact]
    public void An_older_release_than_a_named_targets_live_needs_rollback_judged_per_target()
    {
        var release = Release(9, Output("a", "plan", "document"), Output("b", "plan", "document"));
        var facts = Facts([Target("a", live: 12), Target("b", live: 9)]);

        // B is on release 9: publishing 9 to B alone is a publication, not a rollback.
        PublishPlanner.Plan(release, facts, Ask(targets: ["b"])).Refusal.ShouldBeNull();
        // A is on 12: publishing 9 to it is a rollback, and is refused unless said so.
        PublishPlanner.Plan(release, facts, Ask(targets: ["a"])).Refusal.ShouldBe(PublishCodes.OlderThanLive);
        PublishPlanner.Plan(release, facts, Ask()).Refusal.ShouldBe(PublishCodes.OlderThanLive);
        PublishPlanner.Plan(release, facts, Ask(rollback: true)).Refusal.ShouldBeNull();
    }

    [Fact]
    public void A_cave_the_publisher_may_not_write_refuses_the_publication()
    {
        PublishPlanner.Plan(Release(1, Output("main", "plan", "document")), Facts([Target(writes: false)]), Ask())
            .Refusal.ShouldBe(PublishCodes.CaveWriteRequired);
    }

    [Fact]
    public void A_release_of_sources_alone_is_refused_unless_the_publisher_may_write_the_links_own_cave()
    {
        var sources = new ReleaseManifest(4, [], [], [], new Dictionary<string, TargetFigures>(), ArchiveOnly: true);

        PublishPlanner.Plan(sources, Facts([]), Ask()).Refusal.ShouldBe(PublishCodes.CaveWriteRequired);
        PublishPlanner.Plan(sources, Facts([]), Ask(targets: [])).Refusal.ShouldBe(PublishCodes.CaveWriteRequired);
        var writable = Facts([]) with { ArchiveCaveWritable = true };
        var plan = PublishPlanner.Plan(sources, writable, Ask());
        plan.Refusal.ShouldBeNull();
        plan.Actions.ShouldBeEmpty();
    }

    [Fact]
    public void Two_targets_of_one_cave_asking_the_current_mark_of_one_kind_are_refused()
    {
        var release = Release(1,
            Output("a", "lox", "model", ModelHash, "a.lox", current: true),
            Output("b", "lox", "model", ModelHash, "b.lox", current: true));

        PublishPlanner.Plan(release, Facts([Target("a"), Target("b")]), Ask()).Refusal.ShouldBe(PublishCodes.CurrentTwice);
        // Of two caves, each takes its own mark.
        PublishPlanner.Plan(release, Facts([Target("a"), Target("b", cave: OtherCave)]), Ask()).Refusal.ShouldBeNull();
    }

    [Fact]
    public void Two_targets_of_one_cave_asking_the_same_field_of_its_record_are_refused()
    {
        var release = Release(1, Output("a", "plan", "document"), Output("b", "plan", "document"));
        var asks = new Dictionary<string, CaveRecordAsk> { ["a"] = new(true, false), ["b"] = new(true, false) };

        PublishPlanner.Plan(release, Facts([Target("a"), Target("b")]), Ask(record: asks)).Refusal.ShouldBe(PublishCodes.CaveRecordTwice);
        var apart = new Dictionary<string, CaveRecordAsk> { ["a"] = new(true, false), ["b"] = new(false, true) };
        PublishPlanner.Plan(release, Facts([Target("a"), Target("b")]), Ask(record: apart)).Refusal.ShouldBeNull();
    }

    // ---- each output ----

    [Fact]
    public void A_target_whose_bound_cave_is_gone_has_every_action_withheld()
    {
        var release = Release(1, Output("main", "plan", "document"), Output("main", "lox", "model", ModelHash, "main.lox"));

        var plan = PublishPlanner.Plan(release, Facts([Target(unbound: true)]), Ask());

        plan.Refusal.ShouldBeNull();
        plan.Actions.Count.ShouldBe(2);
        plan.Actions.ShouldAllBe(a => a.Kind == PublishActionKind.Withheld && a.Code == PublishCodes.TargetUnbound);
    }

    [Fact]
    public void A_slot_of_another_cave_than_its_targets_is_withheld()
    {
        var release = Release(1, Output("main", "plan", "document"));
        var elsewhere = Slot("plan", PipelineSlotRole.Document, OldHash, OldHash) with { CaveId = OtherCave };

        var withheld = Single(PublishPlanner.Plan(release, Facts([Target()], [elsewhere]), Ask()));

        withheld.Kind.ShouldBe(PublishActionKind.Withheld);
        withheld.Code.ShouldBe(PublishCodes.SlotOfAnotherCave);
        // The slot of the target's own cave is written as ever.
        Single(PublishPlanner.Plan(release, Facts([Target()], [elsewhere with { CaveId = Cave }]), Ask()))
            .Kind.ShouldBe(PublishActionKind.Update);
    }

    [Fact]
    public void An_output_published_as_a_download_only_is_no_action()
    {
        PublishPlanner.Plan(Release(1, Output("main", "csv", "none")), Facts([Target()]), Ask()).Actions.ShouldBeEmpty();
    }

    [Fact]
    public void An_output_the_build_did_not_make_is_withheld_and_its_slot_keeps_what_it_holds()
    {
        var release = Release(2, [Output("main", "lox", "model", ModelHash, "main.lox")], [new MissingOutput("main", "plan")]);
        var facts = Facts([Target()], [Slot("plan", PipelineSlotRole.Document, OldHash, OldHash)]);

        var missing = PublishPlanner.Plan(release, facts, Ask()).Actions.Single(a => a.OutputId == "plan");

        missing.Kind.ShouldBe(PublishActionKind.Withheld);
        missing.Code.ShouldBe(PublishCodes.OutputMissing);
        missing.SlotId.ShouldBe(SlotId);
    }

    [Fact]
    public void Unchanged_needs_the_entitys_own_hash()
    {
        var release = Release(2, Output("main", "plan", "document"));

        // What the pipeline last wrote is the release's file, but somebody put another revision
        // on top since: the thing holds something else, and the publication replaces it.
        var replaced = Single(PublishPlanner.Plan(release, Facts([Target()], [Slot("plan", PipelineSlotRole.Document, HandHash, PlanHash)]), Ask()));
        replaced.Kind.ShouldBe(PublishActionKind.Update);
        replaced.ChangedByHand.ShouldBeTrue();

        // The thing holds the release's file: nothing is copied, whatever the pipeline last wrote.
        Single(PublishPlanner.Plan(release, Facts([Target()], [Slot("plan", PipelineSlotRole.Document, PlanHash, OldHash)]), Ask()))
            .Kind.ShouldBe(PublishActionKind.Unchanged);
    }

    [Fact]
    public void A_thing_holding_another_file_is_updated_and_changed_by_hand_only_when_it_is_not_what_the_pipeline_wrote()
    {
        var release = Release(2, Output("main", "plan", "document"));

        var forward = Single(PublishPlanner.Plan(release, Facts([Target()], [Slot("plan", PipelineSlotRole.Document, OldHash, OldHash)]), Ask()));
        forward.Kind.ShouldBe(PublishActionKind.Update);
        forward.ChangedByHand.ShouldBeFalse();
        forward.SlotId.ShouldBe(SlotId);
        forward.Sha256.ShouldBe(PlanHash);
    }

    [Fact]
    public void No_slot_or_a_thing_gone_or_in_the_bin_is_created_unless_the_publisher_may_not_create_there()
    {
        var release = Release(1, Output("main", "plan", "document"));

        Single(PublishPlanner.Plan(release, Facts([Target()]), Ask())).Kind.ShouldBe(PublishActionKind.Create);
        var gone = Single(PublishPlanner.Plan(release, Facts([Target()], [Slot("plan", PipelineSlotRole.Document, null, PlanHash)]), Ask()));
        gone.Kind.ShouldBe(PublishActionKind.Create);
        gone.SlotId.ShouldBe(SlotId);

        var refused = Single(PublishPlanner.Plan(release, Facts([Target()], powers: new PublisherPowers(false, true, true)), Ask()));
        refused.Kind.ShouldBe(PublishActionKind.Withheld);
        refused.Code.ShouldBe(PublishCodes.CreateForbidden);
    }

    [Fact]
    public void What_may_be_created_is_read_per_target_from_its_own_caves_powers_whatever_the_order()
    {
        var release = Release(4, Output("a", "plan", "document"), Output("b", "plan", "document"));
        TargetFacts Fed(string id, Guid cave, bool mayCreate) => Target(id, cave) with
        {
            Powers = new PublisherPowers(mayCreate, mayCreate, mayCreate),
        };

        foreach (var targets in new[] { new[] { Fed("a", Cave, true), Fed("b", OtherCave, false) }, new[] { Fed("b", OtherCave, false), Fed("a", Cave, true) } })
        {
            var plan = PublishPlanner.Plan(release, Facts(targets, powers: new PublisherPowers(false, false, false)), Ask());
            plan.Refusal.ShouldBeNull();
            plan.Actions.Single(x => x.TargetId == "a").Kind.ShouldBe(PublishActionKind.Create);
            var b = plan.Actions.Single(x => x.TargetId == "b");
            b.Kind.ShouldBe(PublishActionKind.Withheld);
            b.Code.ShouldBe(PublishCodes.CreateForbidden);
        }
    }

    [Fact]
    public void A_thing_being_processed_is_withheld_as_busy()
    {
        var release = Release(2, Output("main", "plan", "document", placement: "manual"));
        var facts = Facts([Target()], [Slot("plan", PipelineSlotRole.MapSheet, OldHash, OldHash, busy: true)]);

        var sheet = PublishPlanner.Plan(release, facts, Ask()).Actions.Single(a => a.Role == PipelineSlotRole.MapSheet);

        sheet.Kind.ShouldBe(PublishActionKind.Withheld);
        sheet.Code.ShouldBe(PublishCodes.EntityBusy);
    }

    [Fact]
    public void A_placed_model_is_not_replaced_by_a_release_whose_target_has_no_coordinate_system()
    {
        var release = Release(2, Output("main", "lox", "model", ModelHash, "main.lox"));
        var placed = Slot("lox", PipelineSlotRole.Model, OldHash, OldHash, georeferenced: true);

        var withheld = Single(PublishPlanner.Plan(release, Facts([Target(georeferenced: false)], [placed]), Ask()));
        withheld.Kind.ShouldBe(PublishActionKind.Withheld);
        withheld.Code.ShouldBe(PublishCodes.NotGeoreferenced);

        // A model that was never placed is replaced as any other.
        Single(PublishPlanner.Plan(release, Facts([Target(georeferenced: false)], [placed with { HasCoordinateSystem = false }]), Ask()))
            .Kind.ShouldBe(PublishActionKind.Update);
    }

    [Fact]
    public void No_vector_layer_is_made_of_a_protected_cave()
    {
        var withheld = Single(PublishPlanner.Plan(
            Release(1, Output("main", "outline", "vector-layer", path: "outline.kml")), Facts([Target(isProtected: true)]), Ask()));

        withheld.Kind.ShouldBe(PublishActionKind.Withheld);
        withheld.Code.ShouldBe(PublishCodes.CaveProtected);
    }

    /// <summary>
    /// A target's configuration may draw every cave the repository covers into its own file, so a
    /// layer is not made of an open cave while the release or the publication also covers a protected
    /// one — said by the plan, so the preview names it, and not only by the layer writer at the end.
    /// </summary>
    [Fact]
    public void No_vector_layer_is_made_while_the_repository_also_covers_a_protected_cave()
    {
        var release = Release(1, Output("main", "outline", "vector-layer", path: "outline.kml"), Output("main", "notes", "document"));

        var plan = PublishPlanner.Plan(release, Facts([Target()], protectedCovered: [OtherCave]), Ask());

        var layer = plan.Actions.Single(a => a.Role == PipelineSlotRole.VectorLayer);
        layer.Kind.ShouldBe(PublishActionKind.Withheld);
        layer.Code.ShouldBe(PublishCodes.CoveredCaveProtected);
        // Only the layer: the target's document is made as ever.
        plan.Actions.Single(a => a.Role == PipelineSlotRole.Document).Kind.ShouldBe(PublishActionKind.Create);
        // The fixture: with no protected cave covered, the same layer is made.
        Single(PublishPlanner.Plan(Release(1, Output("main", "outline", "vector-layer", path: "outline.kml")), Facts([Target()]), Ask()))
            .Kind.ShouldBe(PublishActionKind.Create);
    }

    /// <summary>
    /// The target's own cave among the protected caves covered is the target's cave protected, as the
    /// layer writer reads it: by the cave's own mark and its ancestry, whatever the derived flag says.
    /// </summary>
    [Fact]
    public void A_target_whose_own_cave_is_among_the_protected_caves_covered_makes_no_vector_layer_of_it()
    {
        var withheld = Single(PublishPlanner.Plan(
            Release(1, Output("main", "outline", "vector-layer", path: "outline.kml")), Facts([Target()], protectedCovered: [Cave]), Ask()));

        withheld.Kind.ShouldBe(PublishActionKind.Withheld);
        withheld.Code.ShouldBe(PublishCodes.CaveProtected);
    }

    [Fact]
    public void A_vector_layer_or_a_sheet_placed_by_its_box_of_a_survey_with_no_coordinate_system_is_withheld()
    {
        var layer = Single(PublishPlanner.Plan(
            Release(1, Output("main", "outline", "vector-layer", path: "outline.kml")), Facts([Target(georeferenced: false)]), Ask()));
        layer.Code.ShouldBe(PublishCodes.NotGeoreferenced);

        var boxed = PublishPlanner.Plan(Release(1, Output("main", "plan", "document", placement: "bbox")), Facts([Target(georeferenced: false)]), Ask());
        boxed.Actions.Single(a => a.Role == PipelineSlotRole.MapSheet).Code.ShouldBe(PublishCodes.NotGeoreferenced);
        // The document itself is written all the same.
        boxed.Actions.Single(a => a.Role == PipelineSlotRole.Document).Kind.ShouldBe(PublishActionKind.Create);

        // Placed by hand, a sheet waits to be placed once whatever the survey says.
        PublishPlanner.Plan(Release(1, Output("main", "plan", "document", placement: "manual")), Facts([Target(georeferenced: false)]), Ask())
            .Actions.Single(a => a.Role == PipelineSlotRole.MapSheet).Kind.ShouldBe(PublishActionKind.Create);
    }

    /// <summary>
    /// What is wrong with a layer's file is known before it is written, so the preview says it; the
    /// layer that is live stays, and the release's other outputs are published.
    /// </summary>
    [Theory]
    [InlineData(PublishCodes.ShapefileIncomplete)]
    [InlineData(PublishCodes.ShapefileNoCoordinateSystem)]
    [InlineData(PublishCodes.ShapefileNotAccepted)]
    public void A_shapefile_that_cannot_be_put_on_the_map_is_withheld_with_its_reason(string problem)
    {
        var release = Release(2, Output("main", "plan", "vector-layer", path: "files/plan/plan.shp.zip"), Output("main", "notes", "document", OldHash));
        var facts = Facts([Target()], [Slot("plan", PipelineSlotRole.VectorLayer, OldHash, OldHash) with { LayerFormat = GeofileFormat.Shapefile }])
            with { LayerFileProblems = new Dictionary<string, string> { [PlanHash] = problem } };

        var plan = PublishPlanner.Plan(release, facts, Ask());

        var layer = plan.Actions.Single(a => a.Role == PipelineSlotRole.VectorLayer);
        (layer.Kind, layer.Code).ShouldBe((PublishActionKind.Withheld, problem));
        plan.Actions.Single(a => a.Role == PipelineSlotRole.Document).Kind.ShouldBe(PublishActionKind.Create);
    }

    [Fact]
    public void A_layer_is_replaced_by_a_file_of_its_own_format_only()
    {
        var kml = Slot("plan", PipelineSlotRole.VectorLayer, OldHash, OldHash) with { LayerFormat = GeofileFormat.Kml };
        var shapes = Release(2, Output("main", "plan", "vector-layer", path: "files/plan/plan.shp.zip"));

        var withheld = Single(PublishPlanner.Plan(shapes, Facts([Target()], [kml]), Ask()));
        (withheld.Kind, withheld.Code).ShouldBe((PublishActionKind.Withheld, PublishCodes.LayerFormatChanged));

        Single(PublishPlanner.Plan(shapes, Facts([Target()], [kml with { LayerFormat = GeofileFormat.Shapefile }]), Ask()))
            .Kind.ShouldBe(PublishActionKind.Update);
        // A layer that is gone is made again, of whatever the output is now.
        Single(PublishPlanner.Plan(shapes, Facts([Target()], [kml with { EntityId = null, CurrentSha256 = null }]), Ask()))
            .Kind.ShouldNotBe(PublishActionKind.Withheld);
    }

    [Theory]
    [InlineData("files/outline/outline.KML", GeofileFormat.Kml)]
    [InlineData("files/plan/plan.shp.zip", GeofileFormat.Shapefile)]
    [InlineData("files/plan.pdf", null)]
    public void A_layers_format_is_read_from_its_files_ending(string path, GeofileFormat? format) =>
        PublishPlanner.LayerFormatOf(path).ShouldBe(format);

    // ---- the cave record ----

    [Fact]
    public void A_record_update_with_no_figure_is_withheld_and_a_figure_equal_to_the_record_changes_nothing()
    {
        var asks = new Dictionary<string, CaveRecordAsk> { ["main"] = new(true, true) };
        var noFigures = Release(1, [Output("main", "plan", "document")], [], length: null, depth: null);
        var plan = PublishPlanner.Plan(noFigures, Facts([Target()]), Ask(record: asks));
        plan.CaveRecord.Count.ShouldBe(2);
        plan.CaveRecord.ShouldAllBe(c => c.WithheldCode == PublishCodes.FigureMissing);
        plan.PowersAsked.ShouldNotContain(p => p.Name == PublishPowers.CaveRecord);

        var equal = Release(1, [Output("main", "plan", "document")], [], length: 512.401, depth: null);
        var same = PublishPlanner.Plan(equal, Facts([Target(length: 512.40)]), Ask(record: new() { ["main"] = new(true, false) }));
        same.CaveRecord.ShouldBeEmpty();
    }

    [Fact]
    public void A_record_change_carries_old_new_agreement_and_who_wrote_the_value_replaced()
    {
        var plan = PublishPlanner.Plan(
            Release(1, Output("main", "plan", "document")),
            Facts([Target(length: 2340, lengthBy: new HeldBy(Holder.Person))]),
            Ask(record: new() { ["main"] = new(true, false) }));

        var change = plan.CaveRecord.ShouldHaveSingleItem();
        change.Field.ShouldBe(CaveRecordField.Length);
        change.Old.ShouldBe(2340);
        change.New.ShouldBe(512.4);
        change.Agreement.ShouldNotBeNull();
        change.WithheldCode.ShouldBeNull();
        var power = plan.PowersAsked.ShouldHaveSingleItem();
        power.Name.ShouldBe(PublishPowers.CaveRecord);
        power.From.Kind.ShouldBe(Holder.Person);
        power.StandingMayGive.ShouldBeFalse();
    }

    // ---- powers ----

    [Fact]
    public void The_current_mark_is_asked_each_time_with_whom_it_is_taken_from()
    {
        var release = Release(2, Output("main", "lox", "model", ModelHash, "main.lox", current: true));

        var fromNobody = PublishPlanner.Plan(release, Facts([Target()]), Ask()).PowersAsked.ShouldHaveSingleItem();
        fromNobody.Name.ShouldBe(PublishPowers.CurrentModel);
        fromNobody.From.Kind.ShouldBe(Holder.Nobody);
        fromNobody.StandingMayGive.ShouldBeTrue();

        var fromPerson = PublishPlanner.Plan(release, Facts([Target(mark: new HeldBy(Holder.Person))]), Ask()).PowersAsked.ShouldHaveSingleItem();
        fromPerson.From.Kind.ShouldBe(Holder.Person);
        fromPerson.StandingMayGive.ShouldBeFalse();

        var fromRepository = PublishPlanner.Plan(release, Facts([Target(mark: new HeldBy(Holder.OtherRepository, "Other club survey"))]), Ask())
            .PowersAsked.ShouldHaveSingleItem();
        fromRepository.From.ShouldBe(new HeldBy(Holder.OtherRepository, "Other club survey"));
        fromRepository.StandingMayGive.ShouldBeFalse();

        // The slot's own model holds it already: nothing moves, nothing is asked.
        PublishPlanner.Plan(release, Facts([Target(mark: new HeldBy(Holder.ThisLink, SlotId: SlotId))], [Slot("lox", PipelineSlotRole.Model, OldHash, OldHash)]), Ask())
            .PowersAsked.ShouldBeEmpty();

        // Another model of this link holds it: the mark moves, so it is asked — and may be given standing.
        var fromOwnOther = PublishPlanner.Plan(
                release,
                Facts([Target(mark: new HeldBy(Holder.ThisLink, SlotId: Guid.Parse("00000000-0000-7000-8000-00000000510b")))],
                    [Slot("lox", PipelineSlotRole.Model, OldHash, OldHash)]),
                Ask())
            .PowersAsked.ShouldHaveSingleItem();
        fromOwnOther.Name.ShouldBe(PublishPowers.CurrentModel);
        fromOwnOther.StandingMayGive.ShouldBeTrue();
    }

    [Fact]
    public void A_new_sheet_and_a_new_layer_are_each_a_power()
    {
        var release = Release(1,
            Output("main", "plan", "document", placement: "manual"),
            Output("main", "outline", "vector-layer", path: "outline.kml"));

        var plan = PublishPlanner.Plan(release, Facts([Target()]), Ask());

        plan.PowersAsked.Select(p => p.Name).ShouldBe([PublishPowers.NewMapSheet, PublishPowers.NewVectorLayer], ignoreOrder: true);
        PublishPlanner.NotAcknowledged(plan, new HashSet<string> { PublishPowers.NewMapSheet })
            .ShouldBe([PublishPowers.NewVectorLayer]);
    }

    [Fact]
    public void After_the_first_automatic_publication_a_standing_acknowledgement_gives_nothing_new()
    {
        var release = Release(1,
            Output("main", "plan", "document", placement: "manual"),
            Output("main", "lox", "model", ModelHash, "main.lox", current: true));

        var first = PublishPlanner.Plan(release, Facts([Target()], settings: new PublishSettings(false, true, false)), Ask());
        first.PowersAsked.ShouldAllBe(p => p.StandingMayGive);

        var later = PublishPlanner.Plan(release, Facts([Target()], settings: new PublishSettings(false, true, true)), Ask());
        later.PowersAsked.ShouldNotBeEmpty();
        later.PowersAsked.ShouldAllBe(p => !p.StandingMayGive);
    }

    // ---- under the lock ----

    [Fact]
    public void Under_the_lock_an_action_whose_file_was_not_taken_for_it_is_withheld_as_changed_meanwhile()
    {
        var release = Release(2, Output("main", "plan", "document"));
        // At the first look the thing held the release's file, so nothing was taken; by the lock
        // somebody had replaced it.
        var facts = Facts([Target()], [Slot("plan", PipelineSlotRole.Document, HandHash, PlanHash)]);

        var withheld = Single(PublishPlanner.Plan(release, facts, Ask(staged: new HashSet<StagedFor>())));
        withheld.Kind.ShouldBe(PublishActionKind.Withheld);
        withheld.Code.ShouldBe(PublishCodes.ChangedMeanwhile);

        var taken = new HashSet<StagedFor> { new("main", "plan", PipelineSlotRole.Document, PublishActionKind.Update, PlanHash) };
        Single(PublishPlanner.Plan(release, facts, Ask(staged: taken))).Kind.ShouldBe(PublishActionKind.Update);

        // The thing is gone since: a file taken to update it is not one to create from.
        var gone = Facts([Target()], [Slot("plan", PipelineSlotRole.Document, null, PlanHash)]);
        Single(PublishPlanner.Plan(release, gone, Ask(staged: taken))).Code.ShouldBe(PublishCodes.ChangedMeanwhile);
    }

    [Fact]
    public void Under_the_lock_a_power_nobody_agreed_to_withholds_the_part_that_needs_it()
    {
        var release = Release(1, Output("main", "lox", "model", ModelHash, "main.lox", current: true), Output("main", "plan", "document"));
        var staged = new HashSet<StagedFor>
        {
            new("main", "lox", PipelineSlotRole.Model, PublishActionKind.Create, ModelHash),
            new("main", "plan", PipelineSlotRole.Document, PublishActionKind.Create, PlanHash),
        };

        var plan = PublishPlanner.Plan(release, Facts([Target()]), Ask(staged: staged, record: new() { ["main"] = new(true, false) }));

        plan.Actions.Single(a => a.OutputId == "lox").Code.ShouldBe(PublishCodes.ChangedMeanwhile);
        plan.Actions.Single(a => a.OutputId == "plan").Kind.ShouldBe(PublishActionKind.Create);
        plan.CaveRecord.ShouldHaveSingleItem().WithheldCode.ShouldBe(PublishCodes.ChangedMeanwhile);
        plan.PowersAsked.ShouldBeEmpty();
    }

    // ---- shape ----

    [Fact]
    public void A_plan_is_the_same_for_the_same_facts_in_any_order()
    {
        var release = Release(3,
            Output("a", "plan", "document"),
            Output("a", "lox", "model", ModelHash, "a.lox", current: true),
            Output("b", "plan", "document", OldHash));
        var targets = new[] { Target("a"), Target("b", cave: OtherCave) };
        var slots = new[]
        {
            Slot("plan", PipelineSlotRole.Document, OldHash, OldHash, target: "a"),
            Slot("plan", PipelineSlotRole.Document, OldHash, OldHash, target: "b"),
        };

        var one = PublishPlanner.Plan(release, Facts(targets, slots), Ask());
        var other = PublishPlanner.Plan(release, Facts(targets.Reverse(), slots.Reverse()), Ask(targets: ["b", "a"]));

        other.Actions.ShouldBe(one.Actions);
        other.PowersAsked.ShouldBe(one.PowersAsked);
    }

    [Fact]
    public void A_withheld_action_never_disappears_from_the_actions()
    {
        var release = Release(2,
            [
                Output("main", "plan", "document", placement: "bbox"),
                Output("main", "outline", "vector-layer", path: "outline.kml"),
                Output("main", "lox", "model", ModelHash, "main.lox"),
            ],
            [new MissingOutput("main", "extended")]);
        var facts = Facts(
            [Target(isProtected: true, georeferenced: false)],
            [
                Slot("extended", PipelineSlotRole.Document, OldHash, OldHash),
                Slot("lox", PipelineSlotRole.Model, OldHash, OldHash, georeferenced: true),
            ],
            powers: new PublisherPowers(false, false, false));

        var plan = PublishPlanner.Plan(release, facts, Ask());

        plan.Actions.Select(a => (a.OutputId, a.Role, a.Code)).ShouldBe(
            [
                ("plan", PipelineSlotRole.Document, PublishCodes.CreateForbidden),
                ("plan", PipelineSlotRole.MapSheet, PublishCodes.NotGeoreferenced),
                ("outline", PipelineSlotRole.VectorLayer, PublishCodes.CaveProtected),
                ("lox", PipelineSlotRole.Model, PublishCodes.NotGeoreferenced),
                ("extended", PipelineSlotRole.Document, PublishCodes.OutputMissing),
            ]);
        plan.Actions.ShouldAllBe(a => a.Kind == PublishActionKind.Withheld);
    }

    [Fact]
    public void Every_action_withheld_or_unchanged_is_still_a_plan()
    {
        var plan = PublishPlanner.Plan(
            Release(2, Output("main", "plan", "document")),
            Facts([Target()], [Slot("plan", PipelineSlotRole.Document, PlanHash, PlanHash)]),
            Ask());

        plan.Refusal.ShouldBeNull();
        Single(plan).Kind.ShouldBe(PublishActionKind.Unchanged);
        plan.PowersAsked.ShouldBeEmpty();
    }
}

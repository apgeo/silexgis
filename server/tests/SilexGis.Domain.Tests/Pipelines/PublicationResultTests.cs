// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// What a publication keeps of what it did: the result its page shows and the output rows "latest"
/// and Live per target are read from, written by one function and saying the same thing.
/// </summary>
public class PublicationResultTests
{
    private static readonly Guid Publication = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid Cave = Guid.Parse("00000000-0000-7000-8000-00000000c001");
    private static readonly Guid Slot = Guid.Parse("00000000-0000-7000-8000-00000000510a");
    private static readonly Guid Entity = Guid.Parse("00000000-0000-7000-8000-00000000e001");
    private static readonly Guid File = Guid.Parse("00000000-0000-7000-8000-00000000f001");

    private const string Hash = "aaaa000000000000000000000000000000000000000000000000000000000001";

    private static ManifestOutput Output(string id, string to, string? placement = null) =>
        new("main", id, id, $"files/{id}/{id}.bin", Hash, 10, new OutputPublish(to, "Invented title", false, placement));

    private static ReleaseManifest Release() => new(
        4,
        ["main"],
        [Output("plan", "document"), Output("lox", "model"), Output("csv", "none"), Output("sheet", "document", "manual"), Output("outline", "vector-layer")],
        [new MissingOutput("main", "extended")],
        new Dictionary<string, TargetFigures> { ["main"] = new(512.4, 104.2, true) },
        false);

    /// <summary>One applied action of every outcome, beside a change of the record of each kind.</summary>
    private static (PublicationResult Result, IReadOnlyList<PipelinePublicationOutput> Rows) Every()
    {
        AppliedAction Done(string output, PipelineSlotRole role, PublishActionKind kind, string? code = null, bool written = false) =>
            new(new PublishAction("main", Cave, output, role, kind, code, kind == PublishActionKind.Update, Slot, code == PublishCodes.OutputMissing ? null : Hash),
                written || kind == PublishActionKind.Unchanged ? Entity : null,
                written ? File : null,
                written ? new SlotNotes(Narrowed: true, Detached: true, AttachedElsewhere: 2) : null);

        return PublicationResult.Build(
            Publication,
            Release(),
            ["main"],
            [
                Done("plan", PipelineSlotRole.Document, PublishActionKind.Update, written: true),
                Done("lox", PipelineSlotRole.Model, PublishActionKind.Create, written: true),
                Done("sheet", PipelineSlotRole.Document, PublishActionKind.Unchanged),
                Done("sheet", PipelineSlotRole.MapSheet, PublishActionKind.Withheld, PublishCodes.EntityBusy),
                Done("outline", PipelineSlotRole.VectorLayer, PublishActionKind.Withheld, PublishCodes.NotGeoreferenced),
                Done("extended", PipelineSlotRole.Document, PublishActionKind.Withheld, PublishCodes.OutputMissing),
            ],
            [
                new CaveRecordChange("main", Cave, CaveRecordField.Length, 2340, 2512.4, MorphometryAgreement.Agrees, new HeldBy(Holder.OtherRepository, "Another club's survey")),
                new CaveRecordChange("main", Cave, CaveRecordField.Depth, null, null, null, HeldBy.Nobody, PublishCodes.FigureMissing),
            ]);
    }

    [Fact]
    public void The_stored_result_reads_back_as_it_was_written()
    {
        var (result, _) = Every();

        var read = PublicationResult.Parse(result.ToJson());

        read.Actions.ShouldBe(result.Actions);
        read.CaveRecord.ShouldBe(result.CaveRecord);
        PublicationResult.Parse("{}").ShouldBe(PublicationResult.Empty, PublicationResultComparer.Instance);
    }

    [Fact]
    public void The_output_rows_and_the_result_say_the_same_for_every_outcome()
    {
        var (result, rows) = Every();

        rows.Count.ShouldBe(result.Actions.Count);
        foreach (var row in rows)
        {
            row.PipelinePublicationId.ShouldBe(Publication);
            var action = result.Actions.Single(a =>
                a.Target == row.TargetId && a.Output == row.OutputId && a.Role == PublicationResult.RoleName(row.Role));
            action.Outcome.ShouldBe(PublicationResult.OutcomeName(row.Outcome));
            action.Code.ShouldBe(row.Code);
        }

        rows.Select(r => r.Outcome).Distinct().Order().ShouldBe(
        [
            PipelinePublishOutcome.Created, PipelinePublishOutcome.Updated, PipelinePublishOutcome.Unchanged,
            PipelinePublishOutcome.Withheld, PipelinePublishOutcome.Download,
        ]);
        // A download only is recorded, with the release's file, and names no slot.
        var download = rows.Single(r => r.Outcome == PipelinePublishOutcome.Download);
        download.OutputId.ShouldBe("csv");
        download.Role.ShouldBe(PipelineSlotRole.Download);
        download.Sha256.ShouldBe(Hash);
        download.PipelineSlotId.ShouldBeNull();
        // The output the build did not make has no file of the release.
        rows.Single(r => r.OutputId == "extended").Sha256.ShouldBeNull();
    }

    [Fact]
    public void A_withheld_action_is_kept_in_the_result_and_in_the_rows()
    {
        var (result, rows) = Every();

        result.Actions.Count(a => a.Outcome == "withheld").ShouldBe(3);
        rows.Count(r => r.Outcome == PipelinePublishOutcome.Withheld).ShouldBe(3);
        result.Actions.Single(a => a.Output == "outline").Code.ShouldBe(PublishCodes.NotGeoreferenced);
    }

    [Fact]
    public void It_carries_no_title_no_coordinate_and_no_storage_path()
    {
        var (result, _) = Every();
        var keys = new HashSet<string>();
        var texts = new List<string>();
        void Walk(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        keys.Add(property.Name);
                        Walk(property.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        Walk(item);
                    }

                    break;
                case JsonValueKind.String:
                    texts.Add(element.GetString()!);
                    break;
            }
        }

        using (var document = JsonDocument.Parse(result.ToJson()))
        {
            Walk(document.RootElement);
        }

        string[] forbidden = ["title", "name", "path", "storagePath", "lat", "lon", "latitude", "longitude", "corners", "bbox", "geometry", "repositoryName"];
        keys.Intersect(forbidden, StringComparer.OrdinalIgnoreCase).ShouldBeEmpty();
        texts.ShouldNotContain("Invented title");
        texts.ShouldNotContain("Another club's survey");
        texts.ShouldAllBe(t => !t.Contains('/'));
        // Another repository is named by kind only.
        result.CaveRecord.Single(c => c.Field == "length").LastWrittenBy.ShouldBe("repository");
    }

    [Fact]
    public void A_publication_that_only_left_things_as_they_were_wrote_nothing()
    {
        var (result, _) = PublicationResult.Build(
            Publication,
            Release(),
            ["main"],
            [new AppliedAction(new PublishAction("main", Cave, "plan", PipelineSlotRole.Document, PublishActionKind.Unchanged, SlotId: Slot, Sha256: Hash), Entity)],
            [new CaveRecordChange("main", Cave, CaveRecordField.Depth, null, null, null, HeldBy.Nobody, PublishCodes.FigureMissing)]);

        result.Wrote.ShouldBeFalse();
        Every().Result.Wrote.ShouldBeTrue();
    }

    private sealed class PublicationResultComparer : IEqualityComparer<PublicationResult>
    {
        public static readonly PublicationResultComparer Instance = new();

        public bool Equals(PublicationResult? x, PublicationResult? y) =>
            x is not null && y is not null && x.Actions.SequenceEqual(y.Actions) && x.CaveRecord.SequenceEqual(y.CaveRecord);

        public int GetHashCode(PublicationResult obj) => obj.Actions.Count;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Pipelines.Events;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// What a message to an outside address may say. The input's records are walked by reflection — here,
/// not in the product — and every member must be one of a closed list of names, ids, codes, hashes,
/// file names, sizes, numbers and times: no geometry, no free text, nothing for a cave or a person.
/// Each type renders to a pinned text. Every repository and file is invented.
/// </summary>
public sealed class WebhookMessagesTests
{
    private static readonly Guid EventId = Guid.Parse("0195f0aa-0000-7000-8000-000000000001");
    private static readonly Guid ProjectId = Guid.Parse("0193aaaa-0000-7000-8000-000000000002");
    private static readonly Guid RunId = Guid.Parse("0194bbbb-0000-7000-8000-000000000003");
    private static readonly Guid PublicationId = Guid.Parse("0194cccc-0000-7000-8000-000000000004");
    private static readonly DateTimeOffset At = new(2026, 12, 20, 10, 15, 0, TimeSpan.Zero);

    /// <summary>Every member a message's input may have, by record, with what it is.</summary>
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["WebhookMessageInput.EventId"] = "id",
        ["WebhookMessageInput.Type"] = "code",
        ["WebhookMessageInput.CreatedAt"] = "time",
        ["WebhookMessageInput.Installation"] = "the installation's public address",
        ["WebhookMessageInput.Project"] = "record",
        ["WebhookMessageInput.Run"] = "record",
        ["WebhookMessageInput.Publication"] = "record",
        ["WebhookMessageInput.Outputs"] = "records",
        ["WebhookProject.Id"] = "id",
        ["WebhookProject.Name"] = "the link's name",
        ["WebhookOutput.Target"] = "id",
        ["WebhookOutput.Id"] = "id",
        ["WebhookOutput.FileName"] = "file name",
        ["WebhookOutput.SizeBytes"] = "size",
        ["WebhookOutput.Sha256"] = "hash",
        ["WebhookOutput.Changed"] = "flag",
        ["RunFinishedFacts.RunId"] = "id",
        ["RunFinishedFacts.Status"] = "code",
        ["RunFinishedFacts.Trigger"] = "code",
        ["RunFinishedFacts.SourceRef"] = "ref",
        ["RunFinishedFacts.CommitSha"] = "hash",
        ["RunFinishedFacts.StartedAt"] = "time",
        ["RunFinishedFacts.FinishedAt"] = "time",
        ["RunFinishedFacts.ErrorCode"] = "code",
        ["RunFinishedFacts.ReleaseNumber"] = "number",
        ["RunFinishedFacts.ReleaseUnchanged"] = "flag",
        ["ReleasePublishedFacts.PublicationId"] = "id",
        ["ReleasePublishedFacts.PublicationNumber"] = "number",
        ["ReleasePublishedFacts.Kind"] = "code",
        ["ReleasePublishedFacts.Mode"] = "code",
        ["ReleasePublishedFacts.ReleaseNumber"] = "number",
        ["ReleasePublishedFacts.PreviousReleaseNumber"] = "number",
        ["ReleasePublishedFacts.SourceRef"] = "ref",
        ["ReleasePublishedFacts.CommitSha"] = "hash",
        ["ReleasePublishedFacts.Targets"] = "ids",
        ["ReleasePublishedFacts.PublishedAt"] = "time",
    };

    private static readonly Type[] Plain =
    [
        typeof(Guid), typeof(string), typeof(DateTimeOffset), typeof(DateTimeOffset?), typeof(int), typeof(int?),
        typeof(long), typeof(bool), typeof(IReadOnlyList<string>),
    ];

    private static readonly Type[] Records =
    [
        typeof(WebhookProject), typeof(RunFinishedFacts), typeof(ReleasePublishedFacts), typeof(IReadOnlyList<WebhookOutput>),
    ];

    [Fact]
    public void The_input_has_no_member_but_the_listed_names_ids_codes_hashes_sizes_numbers_and_times()
    {
        var seen = new List<string>();
        Walk(typeof(WebhookMessageInput), seen);
        seen.ShouldBe(Allowed.Keys, ignoreOrder: true);
        foreach (var member in seen.Select(m => m.Split('.')[1]))
        {
            foreach (var word in new[] { "Cave", "Person", "Length", "Depth", "Message", "Geometry", "Position" })
            {
                member.ShouldNotContain(word, Case.Insensitive);
            }
        }
    }

    private static void Walk(Type type, List<string> seen)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.Name != "EqualityContract"))
        {
            var name = $"{type.Name}.{property.Name}";
            seen.Add(name);
            Allowed.ShouldContainKey(name, $"{name} is not a member a message may carry");
            var t = property.PropertyType;
            if (Records.Contains(t))
            {
                Walk(t == typeof(IReadOnlyList<WebhookOutput>) ? typeof(WebhookOutput) : t, seen);
                continue;
            }

            Plain.ShouldContain(t, $"{name} is of a kind a message may not carry: {t}");
        }
    }

    [Fact]
    public void A_check_renders_to_its_pinned_text()
    {
        WebhookMessages.Render(new WebhookMessageInput(EventId, PipelineEventTypes.Ping, At, "https://silexgis.example.org", null, null, null, []))
            .ShouldBe("""{"id":"0195f0aa-0000-7000-8000-000000000001","type":"ping","version":1,"createdAt":"2026-12-20T10:15:00Z","installation":"https://silexgis.example.org"}""");
    }

    [Fact]
    public void A_finished_build_renders_to_its_pinned_text()
    {
        var run = new RunFinishedFacts(RunId, "failed", "poll", "refs/heads/main", "4f0c11", At.AddMinutes(-3), At,
            "therion.compile_failed", null, false);
        WebhookMessages.Render(new WebhookMessageInput(EventId, PipelineEventTypes.RunFinished, At, "https://silexgis.example.org",
                new WebhookProject(ProjectId, "Invented survey"), run, null, []))
            .ShouldBe("""{"id":"0195f0aa-0000-7000-8000-000000000001","type":"run.finished","version":1,"createdAt":"2026-12-20T10:15:00Z","installation":"https://silexgis.example.org","project":{"id":"0193aaaa-0000-7000-8000-000000000002","name":"Invented survey"},"run":{"id":"0194bbbb-0000-7000-8000-000000000003","status":"failed","trigger":"poll","sourceRef":"refs/heads/main","commit":"4f0c11","startedAt":"2026-12-20T10:12:00Z","finishedAt":"2026-12-20T10:15:00Z","errorCode":"therion.compile_failed","releaseNumber":null,"releaseUnchanged":false}}""");
    }

    [Fact]
    public void A_publication_renders_to_its_pinned_text_and_lists_only_the_outputs_it_is_given()
    {
        var publication = new ReleasePublishedFacts(PublicationId, 7, "publish", "manual", 12, 11, "refs/heads/main", "4f0c11",
            ["main"], At);
        var text = WebhookMessages.Render(new WebhookMessageInput(EventId, PipelineEventTypes.ReleasePublished, At,
            "https://silexgis.example.org", new WebhookProject(ProjectId, "Invented survey"), null, publication,
            [new WebhookOutput("main", "plan-pdf", "plan.pdf", 812345, "ab12", true)]));
        text.ShouldBe("""{"id":"0195f0aa-0000-7000-8000-000000000001","type":"release.published","version":1,"createdAt":"2026-12-20T10:15:00Z","installation":"https://silexgis.example.org","project":{"id":"0193aaaa-0000-7000-8000-000000000002","name":"Invented survey"},"publication":{"number":7,"kind":"publish","mode":"manual","targets":["main"],"publishedAt":"2026-12-20T10:15:00Z"},"release":{"number":12,"previousNumber":11,"sourceRef":"refs/heads/main","commit":"4f0c11"},"outputs":[{"target":"main","id":"plan-pdf","fileName":"plan.pdf","sizeBytes":812345,"sha256":"ab12","changed":true}]}""");

        // A message is JSON a receiver parses, and it carries no member for a cave, a person, a
        // figure, an address or a message's text.
        using var parsed = JsonDocument.Parse(text);
        foreach (var word in new[] { "cave", "person", "people", "length", "depth", "message", "geometry", "position" })
        {
            text.ShouldNotContain(word, Case.Insensitive);
        }
    }
}

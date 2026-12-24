// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers;
using System.Text;
using System.Text.Json;

namespace SilexGis.Domain.Pipelines.Events;

/// <summary>The repository a message is about: its id, which a receiver filters on, and its name.</summary>
public sealed record WebhookProject(Guid Id, string Name);

/// <summary>
/// One published file a message lists: the target and output ids, the file's name, size and hash,
/// and whether it differs from what that target's output held before.
/// </summary>
public sealed record WebhookOutput(string Target, string Id, string FileName, long SizeBytes, string Sha256, bool Changed);

/// <summary>
/// Everything a message may say. It has no member of a geometry or free-text kind and none for a
/// cave or a person: what is not here cannot be rendered, whatever a later caller has to hand.
/// </summary>
public sealed record WebhookMessageInput(
    Guid EventId,
    string Type,
    DateTimeOffset CreatedAt,
    string Installation,
    WebhookProject? Project,
    RunFinishedFacts? Run,
    ReleasePublishedFacts? Publication,
    IReadOnlyList<WebhookOutput> Outputs);

/// <summary>
/// The message sent to an outside address: JSON, camel case, UTF-8, no indentation, members in a
/// fixed order.
/// </summary>
/// <remarks>
/// <para>
/// <c>version</c> is 1 and members are only ever added: a reader ignores what it does not know. There
/// is no <c>caves</c> member — a repository's id and name are enough for a site to know what to
/// refresh, and a cave's name is location-adjacent.
/// </para>
/// <para>
/// A message is rendered once, at its first attempt, and sent byte for byte at every later one, so
/// the signature a receiver checks is over the same text however late the attempt.
/// </para>
/// </remarks>
public static class WebhookMessages
{
    /// <summary>The message format's version.</summary>
    public const int Version = 1;

    public static string Render(WebhookMessageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            w.WriteStartObject();
            w.WriteString("id", input.EventId);
            w.WriteString("type", input.Type);
            w.WriteNumber("version", Version);
            w.WriteString("createdAt", Time(input.CreatedAt));
            w.WriteString("installation", input.Installation);
            if (input.Type != PipelineEventTypes.Ping && input.Project is { } project)
            {
                w.WriteStartObject("project");
                w.WriteString("id", project.Id);
                w.WriteString("name", project.Name);
                w.WriteEndObject();
            }

            if (input.Type == PipelineEventTypes.RunFinished && input.Run is { } run)
            {
                WriteRun(w, run);
            }

            if (input.Type == PipelineEventTypes.ReleasePublished && input.Publication is { } publication)
            {
                WritePublication(w, publication, input.Outputs);
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteRun(Utf8JsonWriter w, RunFinishedFacts run)
    {
        w.WriteStartObject("run");
        w.WriteString("id", run.RunId);
        w.WriteString("status", run.Status);
        w.WriteString("trigger", run.Trigger);
        w.WriteString("sourceRef", run.SourceRef);
        StringOrNull(w, "commit", run.CommitSha);
        StringOrNull(w, "startedAt", run.StartedAt is { } started ? Time(started) : null);
        w.WriteString("finishedAt", Time(run.FinishedAt));
        StringOrNull(w, "errorCode", run.ErrorCode);
        if (run.ReleaseNumber is { } number)
        {
            w.WriteNumber("releaseNumber", number);
        }
        else
        {
            w.WriteNull("releaseNumber");
        }

        w.WriteBoolean("releaseUnchanged", run.ReleaseUnchanged);
        w.WriteEndObject();
    }

    private static void WritePublication(Utf8JsonWriter w, ReleasePublishedFacts p, IReadOnlyList<WebhookOutput> outputs)
    {
        w.WriteStartObject("publication");
        w.WriteNumber("number", p.PublicationNumber);
        w.WriteString("kind", p.Kind);
        w.WriteString("mode", p.Mode);
        w.WriteStartArray("targets");
        foreach (var target in p.Targets)
        {
            w.WriteStringValue(target);
        }

        w.WriteEndArray();
        w.WriteString("publishedAt", Time(p.PublishedAt));
        w.WriteEndObject();

        w.WriteStartObject("release");
        w.WriteNumber("number", p.ReleaseNumber);
        if (p.PreviousReleaseNumber is { } previous)
        {
            w.WriteNumber("previousNumber", previous);
        }
        else
        {
            w.WriteNull("previousNumber");
        }

        w.WriteString("sourceRef", p.SourceRef);
        w.WriteString("commit", p.CommitSha);
        w.WriteEndObject();

        w.WriteStartArray("outputs");
        foreach (var o in outputs)
        {
            w.WriteStartObject();
            w.WriteString("target", o.Target);
            w.WriteString("id", o.Id);
            w.WriteString("fileName", o.FileName);
            w.WriteNumber("sizeBytes", o.SizeBytes);
            w.WriteString("sha256", o.Sha256);
            w.WriteBoolean("changed", o.Changed);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void StringOrNull(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null)
        {
            w.WriteNull(name);
        }
        else
        {
            w.WriteString(name, value);
        }
    }

    /// <summary>UTC, to the second, with a <c>Z</c>: the form a receiver parses in any language.</summary>
    private static string Time(DateTimeOffset t) =>
        t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
}

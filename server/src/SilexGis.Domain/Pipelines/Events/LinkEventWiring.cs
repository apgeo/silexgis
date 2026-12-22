// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines.Events;

/// <summary>
/// A link's wiring to outside addresses: the keys its newest definition names after a build and
/// after a publication, and the keys somebody who may change the link allowed it to send to.
/// </summary>
/// <remarks>
/// <para>
/// Two keys are needed for a message to leave, and here are both that the link holds: a definition
/// <em>asks</em> by naming a key, and a person <em>allows</em> it, once per key, whichever list
/// names it. A key stays allowed when the definition stops naming it and names it again. Whether
/// the address itself admits the link is the address's to say, at delivery.
/// </para>
/// <para>
/// Read tolerantly: a column that is null, empty or not this shape tells nobody.
/// </para>
/// </remarks>
/// <param name="Build">The keys told after every build of the link's own branch, in the definition's order.</param>
/// <param name="Publish">The keys told after every applied publication, in the definition's order.</param>
/// <param name="Allowed">The keys the link was allowed to send to, in the order they were allowed.</param>
public sealed record LinkEventWiring(
    [property: JsonPropertyName("build")] IReadOnlyList<string> Build,
    [property: JsonPropertyName("publish")] IReadOnlyList<string> Publish,
    [property: JsonPropertyName("allowed")] IReadOnlyList<string> Allowed)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A link that tells nobody.</summary>
    public static readonly LinkEventWiring None = new([], [], []);

    /// <summary>The wiring a column holds; <see cref="None"/> for null, empty or anything not of this shape.</summary>
    public static LinkEventWiring Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return None;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return None;
            }

            return new LinkEventWiring(
                Keys(document.RootElement, "build"), Keys(document.RootElement, "publish"), Keys(document.RootElement, "allowed"));
        }
        catch (JsonException)
        {
            return None;
        }
    }

    /// <summary>The wiring as the column stores it.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The keys the definition names for events of <paramref name="eventType"/>; none for a type no definition names.</summary>
    public IReadOnlyList<string> Named(string eventType) =>
        eventType switch
        {
            PipelineEventTypes.RunFinished => Build,
            PipelineEventTypes.ReleasePublished => Publish,
            _ => [],
        };

    /// <summary>The keys named for <paramref name="eventType"/> that were also allowed: the only ones it may be told to.</summary>
    public IReadOnlyList<string> AllowedFor(string eventType) =>
        [.. Named(eventType).Where(key => Allowed.Contains(key, StringComparer.Ordinal))];

    /// <summary>Whether an event of <paramref name="eventType"/> has anybody to be told to: a named key that was allowed.</summary>
    public bool Tells(string eventType) => AllowedFor(eventType).Count > 0;

    /// <summary>Whether <paramref name="key"/> was allowed.</summary>
    public bool IsAllowed(string key) => Allowed.Contains(key, StringComparer.Ordinal);

    /// <summary>
    /// The wiring after a definition was planned: the two lists as it names them, and what was
    /// allowed left exactly as it was. A definition read from a repository asks; it allows nothing.
    /// </summary>
    public LinkEventWiring Planned(IReadOnlyList<string> build, IReadOnlyList<string> publish) =>
        this with { Build = [.. build], Publish = [.. publish] };

    /// <summary>The wiring with <paramref name="key"/> allowed, once.</summary>
    public LinkEventWiring Allow(string key) =>
        IsAllowed(key) ? this : this with { Allowed = [.. Allowed, key] };

    /// <summary>The wiring with <paramref name="key"/> no longer allowed; the lists are left as they are.</summary>
    public LinkEventWiring Disallow(string key) =>
        this with { Allowed = [.. Allowed.Where(k => !string.Equals(k, key, StringComparison.Ordinal))] };

    /// <summary>Every key the definition names, after a build or a publication, once each, in the order first named.</summary>
    public IReadOnlyList<string> AllNamed() => [.. Build.Concat(Publish).Distinct(StringComparer.Ordinal)];

    private static List<string> Keys(JsonElement root, string name) =>
        root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Distinct(StringComparer.Ordinal)]
            : [];
}

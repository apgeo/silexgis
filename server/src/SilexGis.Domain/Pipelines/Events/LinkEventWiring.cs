// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines.Events;

/// <summary>
/// A link's wiring to outside addresses: the keys its newest definition names after a build and
/// after a publication, and the keys somebody who may change the link allowed it to send to, for
/// each of the two apart.
/// </summary>
/// <remarks>
/// <para>
/// Two keys are needed for a message to leave, and here are both that the link holds: a definition
/// <em>asks</em> by naming a key under an event, and a person <em>allows</em> that key for that
/// event, once. An allowing covers one event only: what a publication tells — its files, their
/// sizes and hashes — is not what a build tells, so a commit that names an address allowed after
/// builds under publications too asks again. A key stays allowed when the definition stops naming
/// it and names it again. Whether the address itself admits the link is the address's to say, at
/// delivery.
/// </para>
/// <para>
/// Read tolerantly: a column that is null, empty or not this shape tells nobody.
/// </para>
/// </remarks>
/// <param name="Build">The keys told after every build of the link's own branch, in the definition's order.</param>
/// <param name="Publish">The keys told after every applied publication, in the definition's order.</param>
/// <param name="AllowedBuild">The keys the link was allowed to tell after a build, in the order they were allowed.</param>
/// <param name="AllowedPublish">The keys the link was allowed to tell after a publication, in the order they were allowed.</param>
public sealed record LinkEventWiring(
    [property: JsonPropertyName("build")] IReadOnlyList<string> Build,
    [property: JsonPropertyName("publish")] IReadOnlyList<string> Publish,
    [property: JsonPropertyName("allowedBuild")] IReadOnlyList<string> AllowedBuild,
    [property: JsonPropertyName("allowedPublish")] IReadOnlyList<string> AllowedPublish)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A link that tells nobody.</summary>
    public static readonly LinkEventWiring None = new([], [], [], []);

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

            var root = document.RootElement;
            return new LinkEventWiring(Keys(root, "build"), Keys(root, "publish"), Keys(root, "allowedBuild"), Keys(root, "allowedPublish"));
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

    /// <summary>The keys allowed for events of <paramref name="eventType"/>; none for a type no definition names.</summary>
    public IReadOnlyList<string> Allowed(string eventType) =>
        eventType switch
        {
            PipelineEventTypes.RunFinished => AllowedBuild,
            PipelineEventTypes.ReleasePublished => AllowedPublish,
            _ => [],
        };

    /// <summary>The keys named for <paramref name="eventType"/> that were also allowed for it: the only ones it may be told to.</summary>
    public IReadOnlyList<string> AllowedFor(string eventType) =>
        [.. Named(eventType).Where(key => IsAllowed(key, eventType))];

    /// <summary>Whether an event of <paramref name="eventType"/> has anybody to be told to: a named key that was allowed for it.</summary>
    public bool Tells(string eventType) => AllowedFor(eventType).Count > 0;

    /// <summary>Whether <paramref name="key"/> was allowed for events of <paramref name="eventType"/>.</summary>
    public bool IsAllowed(string key, string eventType) => Allowed(eventType).Contains(key, StringComparer.Ordinal);

    /// <summary>
    /// The wiring after a definition was planned: the two lists as it names them, and what was
    /// allowed left exactly as it was. A definition read from a repository asks; it allows nothing.
    /// </summary>
    public LinkEventWiring Planned(IReadOnlyList<string> build, IReadOnlyList<string> publish) =>
        this with { Build = [.. build], Publish = [.. publish] };

    /// <summary>The wiring with <paramref name="key"/> allowed for events of <paramref name="eventType"/>, once.</summary>
    public LinkEventWiring Allow(string key, string eventType) =>
        IsAllowed(key, eventType)
            ? this
            : eventType switch
            {
                PipelineEventTypes.RunFinished => this with { AllowedBuild = [.. AllowedBuild, key] },
                PipelineEventTypes.ReleasePublished => this with { AllowedPublish = [.. AllowedPublish, key] },
                _ => this,
            };

    /// <summary>The wiring with <paramref name="key"/> no longer allowed for events of <paramref name="eventType"/>; the lists are left as they are.</summary>
    public LinkEventWiring Disallow(string key, string eventType) =>
        eventType switch
        {
            PipelineEventTypes.RunFinished => this with { AllowedBuild = Without(AllowedBuild, key) },
            PipelineEventTypes.ReleasePublished => this with { AllowedPublish = Without(AllowedPublish, key) },
            _ => this,
        };

    /// <summary>Every key the definition names, after a build or a publication, once each, in the order first named.</summary>
    public IReadOnlyList<string> AllNamed() => [.. Build.Concat(Publish).Distinct(StringComparer.Ordinal)];

    private static List<string> Without(IReadOnlyList<string> keys, string key) =>
        [.. keys.Where(k => !string.Equals(k, key, StringComparison.Ordinal))];

    private static List<string> Keys(JsonElement root, string name) =>
        root.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Distinct(StringComparer.Ordinal)]
            : [];
}

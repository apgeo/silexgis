// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using SilexGis.Domain.Settings;

namespace SilexGis.Infrastructure.Settings;

/// <summary>
/// The stored form of a settings section's secrets: the section's JSON document with each value of
/// a secret member replaced by <c>{ "protected": "…" }</c>.
/// </summary>
/// <remarks>
/// <para>
/// An object where the section has a plain value, rather than a marked string, because no typed
/// secret can look like one: a value saved before anything was encrypted is a JSON string whatever
/// it says, so the two are told apart without guessing and an old row is read as it is.
/// </para>
/// <para>
/// The extra headers are a table of name and value. Each value is wrapped on its own, so that a
/// header of any name, <c>protected</c> included, is still told apart from the wrapping.
/// </para>
/// </remarks>
public sealed class SettingsSecrets(ISettingsSecretProtector protector)
{
    private const string Wrapper = "protected";

    /// <summary>The members that are tables of values rather than one value.</summary>
    private static readonly HashSet<(string Section, string Member)> Tables =
        [(AppSettingSections.Sms, "headers")];

    /// <summary>A stored section, opened.</summary>
    /// <param name="Json">The section with its secrets in the clear, those that cannot be read left out.</param>
    /// <param name="Unreadable">The members holding a value that could not be opened.</param>
    /// <param name="HoldsPlain">The row still holds a secret that was stored before secrets were encrypted.</param>
    public sealed record Opened(string Json, IReadOnlyList<string> Unreadable, bool HoldsPlain);

    /// <summary>The section as it is to be stored. A value already wrapped is left as it is.</summary>
    public string Protect(string section, string json)
    {
        if (Secrets(section, json) is not { } document)
        {
            return json;
        }

        foreach (var (owner, name, _) in Values(section, document))
        {
            if (owner[name] is JsonValue value && value.TryGetValue<string>(out var secret) && secret.Length > 0)
            {
                owner[name] = new JsonObject { [Wrapper] = protector.Protect(secret) };
            }
        }

        return document.ToJsonString();
    }

    /// <summary>Reads a stored section, whatever mixture of clear and encrypted values it holds.</summary>
    /// <exception cref="JsonException">The row is not JSON at all.</exception>
    public Opened Open(string section, string stored)
    {
        if (Secrets(section, stored) is not { } document)
        {
            return new Opened(stored, [], HoldsPlain: false);
        }

        var unreadable = new List<string>();
        var holdsPlain = false;
        foreach (var (owner, name, member) in Values(section, document))
        {
            if (owner[name] is JsonObject wrapped && Sealed(wrapped) is { } secret)
            {
                if (protector.Unprotect(secret) is { } plain)
                {
                    owner[name] = plain;
                    continue;
                }

                // Left out rather than null: a member the section always has then takes its default.
                owner.Remove(name);
                if (!unreadable.Contains(member))
                {
                    unreadable.Add(member);
                }
            }
            else if (owner[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0)
            {
                holdsPlain = true;
            }
        }

        return new Opened(document.ToJsonString(), unreadable, holdsPlain);
    }

    /// <summary>
    /// The new section with the stored values of <paramref name="keep"/> put back where they cannot
    /// be read and the new section says nothing in their place.
    /// </summary>
    public string KeepUnreadable(string section, string? stored, string json, IReadOnlyCollection<string> keep)
    {
        if (stored is null || Secrets(section, stored) is not { } before || Secrets(section, json) is not { } after)
        {
            return json;
        }

        foreach (var (owner, name, member) in Values(section, before))
        {
            if (!keep.Contains(member)
                || owner[name] is not JsonObject wrapped
                || Sealed(wrapped) is not { } secret
                || protector.Unprotect(secret) is not null)
            {
                continue;
            }

            var into = ReferenceEquals(owner, before) ? after : after[member] as JsonObject;
            if (into is null)
            {
                into = [];
                after[member] = into;
            }

            into[name] ??= wrapped.DeepClone();
        }

        return after.ToJsonString();
    }

    private static string? Sealed(JsonObject value) =>
        value.Count == 1 && value[Wrapper] is JsonValue inner && inner.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The section's document, or null when the section has no secrets or is not an object.</summary>
    private static JsonObject? Secrets(string section, string json) =>
        AppSettingSections.SecretMembers.ContainsKey(section) ? JsonNode.Parse(json) as JsonObject : null;

    /// <summary>Every place a secret of the section sits: the object it is in, its name there, and the member it belongs to.</summary>
    private static List<(JsonObject Owner, string Name, string Member)> Values(string section, JsonObject document)
    {
        var places = new List<(JsonObject, string, string)>();
        foreach (var member in AppSettingSections.SecretMembers[section])
        {
            if (!Tables.Contains((section, member)))
            {
                places.Add((document, member, member));
            }
            else if (document[member] is JsonObject table)
            {
                places.AddRange(table.Select(entry => (table, entry.Key, member)));
            }
        }

        return places;
    }
}

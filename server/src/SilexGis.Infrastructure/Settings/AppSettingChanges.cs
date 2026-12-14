// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Settings;

namespace SilexGis.Infrastructure.Settings;

/// <summary>
/// What a save of one settings section changed, member by member, in the change history's
/// <c>{ "member": { "old": …, "new": … } }</c> shape.
/// </summary>
/// <remarks>
/// <para>
/// A section is stored as one JSON document and replaced whole, so an ordinary row history would
/// record the whole document twice on every save — credentials included. This compares the two
/// documents member by member and keeps only what differs.
/// </para>
/// <para>
/// A credential member (<see cref="AppSettingSections.SecretMembers"/>) is recorded as
/// <c>"set"</c> or null on either side, so the history says that the mail password was changed or
/// cleared, and by whom, without holding it.
/// </para>
/// <para>
/// "Old" is the stored document. A section that was never saved has none — it was running on the
/// deployment's configuration — and its first save records every member as new.
/// </para>
/// </remarks>
public static class AppSettingChanges
{
    /// <summary>What a credential member's value is recorded as when it holds one.</summary>
    public const string SecretSet = "set";

    /// <summary>The differing members, or null when the save changed nothing.</summary>
    public static Dictionary<string, Dictionary<string, object?>>? Diff(string section, string? before, string after)
    {
        var secrets = AppSettingSections.SecretMembers.GetValueOrDefault(section);
        var oldMembers = Members(before);
        var newMembers = Members(after);
        var changes = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);

        foreach (var name in oldMembers.Keys.Union(newMembers.Keys).Order(StringComparer.Ordinal))
        {
            // Looked up rather than defaulted: a missing member's default is an undefined element,
            // which compares as an error rather than as "absent".
            JsonElement? oldValue = oldMembers.TryGetValue(name, out var o) ? o : null;
            JsonElement? newValue = newMembers.TryGetValue(name, out var n) ? n : null;
            if (Same(oldValue, newValue))
            {
                continue;
            }

            var secret = secrets?.Contains(name) == true;
            changes[name] = new Dictionary<string, object?>
            {
                ["old"] = secret ? SecretOf(oldValue) : Plain(oldValue),
                ["new"] = secret ? SecretOf(newValue) : Plain(newValue),
            };
        }

        return changes.Count == 0 ? null : changes;
    }

    // A section that is not an object (the list of permission groups already seeded) is compared as
    // one value under the name "value".
    private static Dictionary<string, JsonElement> Members(string? json)
    {
        if (json is null)
        {
            return [];
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.Object
            ? root.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["value"] = root.Clone() };
    }

    private static bool Same(JsonElement? a, JsonElement? b) =>
        IsAbsent(a) && IsAbsent(b)
        || (a is { } x && b is { } y && JsonElement.DeepEquals(x, y));

    private static bool IsAbsent(JsonElement? value) => value is null || value.Value.ValueKind == JsonValueKind.Null;

    private static string? SecretOf(JsonElement? value) => value switch
    {
        null => null,
        { ValueKind: JsonValueKind.Null } => null,
        { ValueKind: JsonValueKind.String } v when string.IsNullOrEmpty(v.GetString()) => null,
        { ValueKind: JsonValueKind.Object } v when !v.EnumerateObject().Any() => null,
        _ => SecretSet,
    };

    // Scalars as themselves, so the history shows "false → true" and "365 → 90"; lists and nested
    // objects as their JSON text.
    private static object? Plain(JsonElement? value) => value switch
    {
        null => null,
        { ValueKind: JsonValueKind.Null } => null,
        { ValueKind: JsonValueKind.String } v => v.GetString(),
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.Number } v => v.TryGetInt64(out var l) ? l : v.GetDouble(),
        { } v => v.GetRawText(),
    };
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Json;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// When an earlier step's result may stand in for running a step again: when everything the
/// result could depend on is the same.
/// </summary>
public static class StepReuse
{
    /// <summary>
    /// SHA-256, lower-case hex, of the canonical JSON of
    /// <c>{ "type": "&lt;id@version&gt;", "params": "&lt;paramsHash&gt;", "inputs": { "&lt;port&gt;": ["&lt;path&gt;:&lt;sha256&gt;", …sorted] }, "tool": "&lt;version&gt;"|null }</c>.
    /// </summary>
    /// <remarks>
    /// Every input contributes the path it is given under as well as its content, so a renamed file
    /// is a different input; a port that carries one file contributes a list of one, like a port that
    /// carries many. The definition a plan was made from is not in the key: two definitions that give
    /// a step the same parameters and inputs give the same result. For a type whose result depends on
    /// its tool, a caller that does not know the tool's version makes no key at all rather than one
    /// with <c>null</c> — a key made without the version would match a result of another version.
    /// </remarks>
    /// <param name="typeAtVersion">The step's type, <c>id@version</c>.</param>
    /// <param name="paramsHash">The canonical hash of its parameters.</param>
    /// <param name="inputHashesByPort">Each input port's files as <c>path:sha256</c>, in any order.</param>
    /// <param name="toolVersion">The runner's tool version, for a type whose key includes it; otherwise null.</param>
    public static string Key(
        string typeAtVersion,
        string paramsHash,
        IReadOnlyDictionary<string, IReadOnlyList<string>> inputHashesByPort,
        string? toolVersion)
    {
        ArgumentNullException.ThrowIfNull(typeAtVersion);
        ArgumentNullException.ThrowIfNull(paramsHash);
        ArgumentNullException.ThrowIfNull(inputHashesByPort);
        var document = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = typeAtVersion,
            ["params"] = paramsHash,
            ["inputs"] = inputHashesByPort.ToDictionary(
                p => p.Key,
                p => p.Value.Order(StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal),
            ["tool"] = toolVersion,
        };
        return CanonicalJson.Hash(JsonSerializer.SerializeToElement(document));
    }

    /// <summary>
    /// The <c>tool</c> member of <see cref="Key"/>: the tool's version, followed by the fingerprint of
    /// the programs it runs besides itself when it reported one — <c>therion 6.3.4 [3f2a…]</c>. Two
    /// environments are two keys; a tool that reports none is keyed on its version alone.
    /// </summary>
    public static string? ToolEntry(string? version, string? environment) =>
        version is null ? null : environment is null ? version : $"{version} [{environment}]";

    /// <summary>One file as a step's input contributes it to <see cref="Key"/>: <c>path:sha256</c>.</summary>
    public static string InputEntry(string path, string sha256) => $"{path}:{sha256}";

    /// <summary>
    /// Whether a succeeded step's result may stand in for a later step with its key: not when the
    /// result says outputs are missing (<see cref="PipelinePlanner.OutputsMissingWarning"/>) for any
    /// other cause than a map too large for its page. That one the same inputs at the same scale give
    /// again; any other error that stopped the tool part way may not come again, and a result kept
    /// under the key would hold the missing outputs back from every later build of the same files.
    /// </summary>
    /// <param name="data">The step's result data, as it reported it.</param>
    public static bool Keeps(JsonElement? data) =>
        data is not { ValueKind: JsonValueKind.Object } given
        || !given.TryGetProperty("warning", out var warning) || warning.ValueKind != JsonValueKind.String
        || warning.GetString() != PipelinePlanner.OutputsMissingWarning
        || (given.TryGetProperty("mapTooLarge", out var tooLarge) && tooLarge.ValueKind == JsonValueKind.True);

    /// <summary>
    /// The member of the inputs of <see cref="Key"/> that lists, for a type whose key includes them,
    /// the tool version of each step it takes inputs from. No port can be named so.
    /// </summary>
    public const string InputToolsMember = "@tools";

    /// <summary>The step an input came from and the version of the tool it ran: <c>step=version</c>, empty when it reported none.</summary>
    public static string InputToolEntry(string stepId, string? toolVersion) => $"{stepId}={toolVersion}";
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A recorded conversation between a build worker and the server: the requests of one and the
/// answers of the other, in order. The routes' tests play the worker's half against the real routes,
/// and the worker program's tests play the server's half against the real program, so the two cannot
/// come to speak differently without one of them failing its own tests.
/// </summary>
/// <param name="Name">The conversation's name, its file's.</param>
/// <param name="About">What happens in it.</param>
/// <param name="Values">
/// The ids and secrets that are the recording's own — <c>task</c>, <c>lease</c>, <c>attempt</c>,
/// <c>run</c>. A player whose task has others reads the conversation <see cref="With"/> them.
/// </param>
/// <param name="Exchanges">The requests and their answers, in order.</param>
internal sealed record WorkerConversation(
    string Name, string About, IReadOnlyDictionary<string, string> Values, IReadOnlyList<WorkerExchange> Exchanges)
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "WorkerConversations");

    /// <summary>Every recorded conversation's name.</summary>
    public static IReadOnlyList<string> Names { get; } =
        [.. Directory.GetFiles(Folder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal)];

    public static WorkerConversation Read(string name) => Parse(File.ReadAllText(Path.Combine(Folder, name + ".json")));

    /// <summary>
    /// The conversation <paramref name="name"/> with some of its <see cref="Values"/> replaced
    /// wherever they appear: in the paths, the lease, the bodies.
    /// </summary>
    public static WorkerConversation Read(string name, IReadOnlyDictionary<string, string> values)
    {
        var text = File.ReadAllText(Path.Combine(Folder, name + ".json"));
        var recorded = Parse(text).Values;
        foreach (var (key, value) in values)
        {
            text = text.Replace(recorded[key], value, StringComparison.Ordinal);
        }

        return Parse(text);
    }

    private static WorkerConversation Parse(string text) =>
        JsonSerializer.Deserialize<WorkerConversation>(text, JsonSerializerOptions.Web)
        ?? throw new InvalidOperationException("The conversation is empty.");
}

/// <summary>One request and its answer.</summary>
/// <param name="What">What happens, in words.</param>
/// <param name="Meanwhile">
/// What has happened on the server since the exchange before, for a player of the worker's half to
/// bring about: <c>cancel_requested</c>, <c>lease_expired</c>, <c>right_withdrawn</c>,
/// <c>only_tasks_it_may_not_have</c>, <c>a_task_it_may_have</c>; null for nothing.
/// </param>
/// <param name="Repeats">The request is sent on a timer: it may come any number of times here, none included.</param>
/// <param name="Request">The worker's request.</param>
/// <param name="Answer">The server's answer; null when the request is answered by nobody.</param>
internal sealed record WorkerExchange(
    string What, string? Meanwhile, bool Repeats, WorkerExchangeRequest Request, WorkerExchangeAnswer? Answer);

/// <summary>A request of a conversation.</summary>
/// <param name="Method">The method.</param>
/// <param name="Path">The path below the workers' routes, with its query.</param>
/// <param name="Lease">The lease's secret, sent in its header; null when the route takes none.</param>
/// <param name="Schema">The schema of <paramref name="Body"/>, by its name in the protocol's schemas.</param>
/// <param name="Body">A JSON body; null when there is none.</param>
/// <param name="ContentSha256">An upload's hash, sent in its header.</param>
/// <param name="Content">An upload's bytes, as UTF-8 text.</param>
internal sealed record WorkerExchangeRequest(
    string Method, string Path, string? Lease, string? Schema, JsonElement? Body, string? ContentSha256, string? Content);

/// <summary>An answer of a conversation.</summary>
/// <param name="Status">The status.</param>
/// <param name="Schema">The schema of <paramref name="Body"/>.</param>
/// <param name="Body">A JSON body; null when there is none.</param>
/// <param name="Code">The stable code of a refusal's problem details.</param>
/// <param name="Content">A download's bytes, as UTF-8 text.</param>
internal sealed record WorkerExchangeAnswer(int Status, string? Schema, JsonElement? Body, string? Code, string? Content);

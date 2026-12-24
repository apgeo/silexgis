// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// How far a step running out of process has got, as it writes it: <c>progress.json</c>,
/// <see cref="StepContract.ProgressSchema"/>. It has no text: a stage is a code from
/// <see cref="StepProgressCodes"/>, which the client words in the reader's language.
/// </summary>
/// <param name="Schema"><see cref="StepContract.ProgressSchema"/>.</param>
/// <param name="AttemptId">The attempt it is about; a file that names another is ignored.</param>
/// <param name="Fraction">How far, from 0 to 1, where the step can tell.</param>
/// <param name="Code">The stage, from <see cref="StepProgressCodes.All"/>.</param>
/// <param name="At">When it was written.</param>
public sealed record StepProgressFile(string Schema, Guid AttemptId, double? Fraction, string? Code, DateTimeOffset At);

/// <summary>
/// The closed list of the stages a step reports, each with the English words that stand for it
/// where no translation is at hand — which is what a step's progress message holds. A code that is
/// not in this list is dropped where it is read, and the fraction beside it kept.
/// </summary>
public static partial class StepProgressCodes
{
    /// <summary>The longest a code may be; the column that holds it is this long.</summary>
    public const int MaxLength = 60;

    public const string FetchFetching = "fetch.fetching";

    public const string FetchReading = "fetch.reading";

    public const string InputsUnpacking = "inputs.unpacking";

    public const string InputsReading = "inputs.reading";

    public const string CompileWaiting = "compile.waiting";

    public const string CompileUnpacking = "compile.unpacking";

    public const string CompilePreparing = "compile.preparing";

    public const string CompileHandedOver = "compile.handed-over";

    public const string CompileReading = "compile.reading";

    public const string CompileCalculating = "compile.calculating";

    public const string CompileWriting = "compile.writing";

    public const string CompileCollecting = "compile.collecting";

    public const string WorkerWaiting = "worker.waiting";

    public const string WorkerFetching = "worker.fetching";

    public const string WorkerUploading = "worker.uploading";

    private static readonly Dictionary<string, string> Sentences = new(StringComparer.Ordinal)
    {
        [FetchFetching] = "Fetching the commit.",
        [FetchReading] = "Reading the commit's files.",
        [InputsUnpacking] = "Unpacking the repository.",
        [InputsReading] = "Reading what the build reads.",
        // On another machine: before the compile's own stages, and after them.
        [WorkerWaiting] = "Waiting for a worker.",
        [WorkerFetching] = "A worker is fetching the commit.",
        [CompileWaiting] = "Waiting for a free compiler.",
        [CompileUnpacking] = "Unpacking the repository.",
        [CompilePreparing] = "Preparing the build.",
        [CompileHandedOver] = "Compiling with Therion.",
        [CompileReading] = "Compiling with Therion: reading the survey.",
        [CompileCalculating] = "Compiling with Therion: calculating the survey.",
        [CompileWriting] = "Compiling with Therion: writing the outputs.",
        [CompileCollecting] = "Collecting what Therion wrote.",
        [WorkerUploading] = "The worker is sending the outputs.",
    };

    /// <summary>Every code, in the order a build passes through them.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Sentences.Keys];

    /// <summary>Whether <paramref name="code"/> is one of <see cref="All"/>.</summary>
    public static bool IsKnown(string? code) => code is not null && Sentences.ContainsKey(code);

    /// <summary>The English words for <paramref name="code"/>, or null for a code that is not in the list.</summary>
    public static string? Words(string? code) => code is not null && Sentences.TryGetValue(code, out var words) ? words : null;

    /// <summary>
    /// Whether <paramref name="code"/> has the form every code has: lower-case words joined by dots,
    /// at least two of them, no longer than <see cref="MaxLength"/>. The schema of the progress file
    /// holds the same pattern.
    /// </summary>
    public static bool IsWellFormed(string? code) => code is { Length: > 0 and <= MaxLength } && Pattern().IsMatch(code);

    /// <summary>The pattern of <see cref="IsWellFormed"/>, as the progress file's schema writes it.</summary>
    public const string PatternText = "^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+" + PipelineNames.EndOfText;

    [GeneratedRegex(PatternText, RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>What a test may change of the reading: the rules' version, and how much it may read.</summary>
/// <remarks>Not registered by the application: a step built without one reads by its own figures.</remarks>
public sealed class TherionInputsHooks
{
    /// <summary>The version written in place of <see cref="TherionInputs.ReaderVersion"/>.</summary>
    public int? ReaderVersion { get; set; }

    /// <summary>The budget used in place of <see cref="MentionBudget.Default"/>.</summary>
    public MentionBudget? Budget { get; set; }
}

/// <summary>
/// <c>therion.inputs@1</c>: the list of every file a build of the commit reads, with its hash, and
/// the hashes of the two configurations the build writes — the document the compile is keyed on.
/// </summary>
/// <remarks>
/// <para>
/// The commit is unpacked as the compile unpacks it — the same bounds, links skipped, the
/// repository's own top-level scratch folder left out — so the tree read is the tree compiled.
/// Nothing of the repository is run: its files are opened as ordinary files and read as text.
/// </para>
/// <para>
/// When the reading cannot tell what the build reads — a text too large, names that cannot be
/// matched, more to read than it may, a file it cannot open — the document holds the commit's own
/// snapshot hash in place of the list, so every commit is compiled. The same when the build is set
/// to compile every commit, with the list kept beside it.
/// </para>
/// </remarks>
public sealed class TherionInputsStep(IOptions<PipelineOptions> options, TherionInputsHooks? hooks = null) : IApiStep
{
    /// <summary>The document's name in <c>out/</c>.</summary>
    public const string DocumentFile = "inputs.json";

    /// <summary>The result's member giving the scale the configuration's own layout sets, when it sets one.</summary>
    public const string LayoutScaleMember = "layoutScale";

    /// <summary>The result's member giving the line of the configuration that sets it.</summary>
    public const string LayoutScaleLineMember = "layoutScaleLine";

    private const int BufferSize = 81920;

    public string Type => PipelineSteps.TherionInputs;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct, context.CancelRequested);
        var token = stopping.Token;
        var request = context.Request;
        var parameters = InputsParameters.Read(request.Parameters)
            ?? throw new ApiStepRefusal(PipelineFailureSentences.StepRefusedInput, "The reading's parameters could not be read.");
        var source = request.Inputs.SingleOrDefault(i => i.Port == "source")
            ?? throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "The reading was not given one snapshot.");
        var snapshot = StepFolders.ResolveUnder(Path.Combine(context.Folders.Input, source.Port), source.Path)
            ?? throw new ApiStepRefusal(PipelineFailureSentences.InputRefused, "The snapshot's path leaves the inputs folder.");

        Report(context, 0.05, StepProgressCodes.InputsUnpacking);
        var tree = Path.Combine(context.Folders.Root, StepContract.WorkFolder, "tree");
        var settings = options.Value;
        RepositorySnapshotReading unpacked;
        ScaffoldPreview preview;
        try
        {
            await using (var stream = File.OpenRead(snapshot))
            {
                // Exactly as the compile unpacks it, so the tree read is the tree compiled: the
                // repository's own scratch folder is not in either.
                unpacked = await RepositorySnapshot.ExtractAsync(
                    stream, tree, settings.MaxRepositoryBytes, settings.MaxRepositoryFiles, token, SandboxedTherionRunner.ScratchDirectoryName);
            }

            preview = RepositoryScaffold.Preview(
                tree, parameters.Thconfig, parameters.Exports, parameters.Scale, parameters.ScaleGiven, parameters.OwnExports);
        }
        catch (SurveyPipelineException e) when (e.Code is SurveyPipelineFailures.SourceMissing or SurveyPipelineFailures.SourceInvalid)
        {
            throw new ApiStepRefusal(e.Code, e.Message);
        }
        catch (SurveyPipelineException e)
        {
            context.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Failed(request, e.Code);
        }

        Report(context, 0.3, StepProgressCodes.InputsReading);
        var root = Path.GetFullPath(tree);
        var reading = MentionReader.Walk(
            new MentionIndex(unpacked.Files), preview.Thconfig, path => Read(root, path), hooks?.Budget ?? MentionBudget.Default, token);

        var files = new List<TherionInputFile>();
        var complete = reading.Complete;
        var reason = reading.Reason;
        if (complete)
        {
            foreach (var path in reading.Files)
            {
                token.ThrowIfCancellationRequested();
                if (await HashAsync(root, path, token) is not { } hashed)
                {
                    complete = false;
                    reason = TherionInputs.Unreadable;
                    files.Clear();
                    break;
                }

                files.Add(hashed);
            }
        }

        if (complete && parameters.EveryCommit)
        {
            complete = false;
            reason = TherionInputs.Policy;
        }

        var document = new TherionInputsDocument(
            hooks?.ReaderVersion ?? TherionInputs.ReaderVersion,
            preview.Thconfig,
            complete,
            reason,
            complete ? null : source.Sha256,
            Hash(preview.BuildConfig),
            Hash(preview.SourceCopy),
            files);
        var bytes = TherionInputs.ToBytes(document);
        await File.WriteAllBytesAsync(Path.Combine(context.Folders.Output, DocumentFile), bytes, token);

        context.Log.Write(StepLogStreams.Engine, reason switch
        {
            null => $"The build reads {files.Count} file(s) of the commit; {reading.TextFilesRead} text file(s) were read to find them.\n",
            TherionInputs.Policy => $"The build reads {files.Count} file(s) of the commit, and is set to compile every commit.\n",
            _ => $"What the build reads could not be told ({reason}), so the whole commit is what it is compiled from.\n",
        });

        // Where the configuration's own layout sets the scale, whether or not this build drew at it:
        // the line somebody changes in the repository to draw its maps at another scale.
        var layoutScale = TherionConfigText.LayoutScaleAt(System.Text.Encoding.Latin1.GetString(preview.SourceBytes));
        var data = new Dictionary<string, object?>
        {
            ["complete"] = complete,
            ["reason"] = reason,
            ["files"] = files.Count,
            ["bytes"] = files.Sum(f => f.SizeBytes),
            ["textFilesRead"] = reading.TextFilesRead,
            ["wordsTried"] = reading.WordsTried,
            ["outside"] = reading.Outside,
            ["absolute"] = reading.Absolute,
            ["scratchSkipped"] = unpacked.ScratchSkipped,
            [LayoutScaleMember] = layoutScale?.Scale,
            [LayoutScaleLineMember] = layoutScale?.Line,
        };
        return new StepResult(
            StepContract.ResultSchema,
            request.AttemptId,
            StepContract.StatusOk,
            null,
            null,
            [new StepResultOutput("inputs", DocumentFile, Hash(bytes), bytes.Length)],
            null,
            JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web));
    }

    /// <summary>One file of the tree for the walk: text read whole, anything else said for what it is.</summary>
    private static MentionFile Read(string root, string path)
    {
        if (Full(root, path) is not { } full)
        {
            return new MentionFile(MentionFileKind.Unreadable);
        }

        using var stream = UntrustedFiles.OpenRegularFile(full);
        if (stream is null)
        {
            return new MentionFile(MentionFileKind.Unreadable);
        }

        var head = new byte[MentionReader.TextProbeBytes];
        var length = 0;
        int count;
        while (length < head.Length && (count = stream.Read(head, length, head.Length - length)) > 0)
        {
            length += count;
        }

        if (!MentionReader.IsText(head.AsSpan(0, length)))
        {
            return new MentionFile(MentionFileKind.Binary);
        }

        if (stream.Length > MentionReader.MaxTextFileBytes)
        {
            return new MentionFile(MentionFileKind.TooLarge);
        }

        stream.Position = 0;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return new MentionFile(MentionFileKind.Text, bytes);
    }

    private static async Task<TherionInputFile?> HashAsync(string root, string path, CancellationToken ct)
    {
        if (Full(root, path) is not { } full)
        {
            return null;
        }

        await using var stream = UntrustedFiles.OpenRegularFile(full);
        if (stream is null)
        {
            return null;
        }

        var hash = await SHA256.HashDataAsync(stream, ct);
        return new TherionInputFile(path, Convert.ToHexStringLower(hash), stream.Length);
    }

    /// <summary>A path of the tree as a full path under it; null for one that leaves it or passes a link.</summary>
    private static string? Full(string root, string path)
    {
        var full = StepFolders.ResolveUnder(root, path);
        return full is null || UntrustedFiles.LinkOnTheWay(root, full) ? null : full;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Report(ApiStepContext context, double fraction, string code) =>
        context.Progress.Report(new StepProgress(context.Request.AttemptId, fraction, StepProgressCodes.Words(code), DateTimeOffset.UtcNow, code));

    private static StepResult Failed(StepRequest request, string code) =>
        new(StepContract.ResultSchema, request.AttemptId, StepContract.StatusFailed, code, null, [], null, null);

    /// <summary>The reading's parameters, as its plan gives them.</summary>
    /// <param name="Thconfig">The repository's configuration.</param>
    /// <param name="Scale">The build's scale.</param>
    /// <param name="ScaleGiven">Whether the scale was given for the build rather than being the installation's default.</param>
    /// <param name="Exports">The outputs the build asks for.</param>
    /// <param name="EveryCommit">Whether the build is set to compile every commit.</param>
    /// <param name="OwnExports">Whether the build keeps the configuration's own exports.</param>
    internal sealed record InputsParameters(
        string Thconfig, int Scale, bool ScaleGiven, IReadOnlyList<string> Exports, bool EveryCommit, bool OwnExports = false)
    {
        public static InputsParameters? Read(JsonElement parameters)
        {
            if (parameters.ValueKind != JsonValueKind.Object
                || !parameters.TryGetProperty("thconfig", out var thconfig) || thconfig.ValueKind != JsonValueKind.String
                || !parameters.TryGetProperty("scale", out var scale) || !scale.TryGetInt32(out var drawnAt)
                || !parameters.TryGetProperty("exports", out var exports) || exports.ValueKind != JsonValueKind.Array
                || exports.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
            {
                return null;
            }

            var given = !parameters.TryGetProperty("scaleGiven", out var stated) || stated.ValueKind != JsonValueKind.False;
            var everyCommit = parameters.TryGetProperty("everyCommit", out var every) && every.ValueKind == JsonValueKind.True;
            var ownExports = parameters.TryGetProperty("ownExports", out var own) && own.ValueKind == JsonValueKind.True;
            return new InputsParameters(
                thconfig.GetString()!, drawnAt, given, [.. exports.EnumerateArray().Select(e => e.GetString()!)], everyCommit, ownExports);
        }
    }
}

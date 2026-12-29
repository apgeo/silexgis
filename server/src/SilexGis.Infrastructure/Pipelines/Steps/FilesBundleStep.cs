// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>
/// <c>files.bundle@1</c>: writes one ZIP of a target's outputs, each at the path its compile wrote
/// it to, and of the files of earlier steps, in a folder of their own.
/// </summary>
/// <remarks>
/// The same files give the same bytes: the entries are in the order of their names and all bear one
/// fixed date. An output the compile did not make is left out and said so in the step's log, as the
/// release says it; a bundle of nothing fails.
/// </remarks>
public sealed class FilesBundleStep(SilexGisDbContext db, PipelineArtefactStore store) : IApiStep
{
    /// <summary>The most bytes one bundle takes in, before they are compressed.</summary>
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>The folder in the ZIP that holds the files of earlier steps.</summary>
    public const string StepsFolder = ExtraStepFile.StepsFolder;

    public string Type => PipelineSteps.FilesBundle;

    public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct, context.CancelRequested);
        var token = stopping.Token;
        var (target, file) = ExtraStepFile.Read(context.Request.Parameters);
        var entries = await ExtraStepFile.GatherAsync(db, context, target, MaxBytes, token);
        if (entries.Count == 0)
        {
            throw new ApiStepRefusal(PipelineFailureSentences.InputMissing, "The build made none of the files the bundle was to hold.");
        }

        return await ExtraStepFile.WriteAsync(
            context,
            file,
            output => ExtraStepFile.ZipAsync(output, entries.Select(e => (e.Name, (Func<Stream>)(() => store.OpenRead(e.Sha256)))), token),
            token);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>Everything a step that runs inside the application is handed.</summary>
/// <param name="Request">What the engine asks of the step.</param>
/// <param name="Folders">The attempt's folders.</param>
/// <param name="Log">Where its lines go.</param>
/// <param name="Progress">Where it says how far it has got.</param>
/// <param name="ProjectId">The pipeline project the run builds.</param>
/// <param name="CaveFeatureId">The cave the project belongs to.</param>
/// <param name="RequestedBy">Who the step acts for.</param>
/// <param name="CancelRequested">Cancelled when somebody asked the run to stop and the step may be stopped.</param>
public sealed record ApiStepContext(
    StepRequest Request,
    StepFolderPaths Folders,
    IStepLogSink Log,
    IProgress<StepProgress> Progress,
    Guid ProjectId,
    Guid CaveFeatureId,
    Guid? RequestedBy,
    CancellationToken CancelRequested);

/// <summary>A step type that runs inside the application, in a scope of its own.</summary>
public interface IApiStep
{
    /// <summary>The type it runs, <c>id@version</c>.</summary>
    string Type { get; }

    Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct);

    /// <summary>
    /// Whether what an earlier run of this step wrote outside the pipeline's store is still there, so
    /// that result may stand in for running the step again. Yes unless a step says otherwise.
    /// </summary>
    Task<bool> StillHoldsAsync(JsonElement resultData, CancellationToken ct) => Task.FromResult(true);
}

/// <summary>A step's refusal of what it was given, with its stable code: the attempt ends refused.</summary>
public sealed class ApiStepRefusal(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// Points inside a step job at which a test can act: plant a file among an attempt's inputs, ask the
/// run to stop between the job's first read and the opening of its attempt, or make the close fail.
/// The races the step job is built to survive happen in windows a few statements wide; this is how
/// a test lands in one on purpose rather than by luck.
/// </summary>
/// <remarks>
/// Not registered by the application: a step job built without one passes these points by.
/// </remarks>
public sealed class PipelineStepObserver
{
    /// <summary>After the job's first, unlocked read of its step, before the attempt is opened.</summary>
    public Func<Guid, Task>? AfterRead { get; set; }

    /// <summary>With the step's id and its attempt's folders, once the inputs are in place and before they are checked.</summary>
    public Action<string, StepFolderPaths>? AfterInputs { get; set; }

    /// <summary>Before the attempt is closed, with the step run's id; a throw here is a close that failed.</summary>
    public Func<Guid, Task>? BeforeClose { get; set; }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SilexGis.Domain.Json;

namespace SilexGis.Domain.Pipelines;

/// <summary>What carries a step out.</summary>
/// <param name="Shape"><c>in-process</c>, <c>service</c> or <c>container</c>.</param>
/// <param name="Capability">The worker capability it needs, for a step placed on a worker.</param>
/// <param name="MinVersion">The lowest tool version it may run on, when one matters.</param>
/// <param name="Image">An image digest, for the <c>container</c> shape only.</param>
public sealed record StepRunnerSpec(string Shape, string? Capability = null, string? MinVersion = null, string? Image = null)
{
    public const string InProcess = "in-process";

    public const string Service = "service";

    public const string Container = "container";
}

/// <summary>One input of a step: the output <paramref name="Output"/> of the step <paramref name="Step"/>, given on the port <paramref name="Name"/>.</summary>
public sealed record StepInputRef(string Name, string Step, string Output);

/// <summary>One output port a step of the plan writes.</summary>
public sealed record StepOutputSpec(string Name, string Kind, bool Many = false);

/// <summary>How much a step may take: its resource class and how long it may run.</summary>
public sealed record StepResources(string Class, int TimeoutSeconds);

/// <summary>One step of a plan.</summary>
/// <param name="Id">Its id within the plan.</param>
/// <param name="Type">The step type and its version, such as <c>therion.compile@2</c>.</param>
/// <param name="DependsOn">The ids of the steps it waits for.</param>
/// <param name="Placement">Where it runs (<see cref="StepPlacements"/>).</param>
/// <param name="Parameters">What it is run with, as a JSON object.</param>
/// <param name="Sandbox">What it is allowed, for a step that runs over the repository's content; null for one that does not.</param>
/// <param name="ParamsHash">The canonical hash of <paramref name="Parameters"/>.</param>
/// <param name="Runner">What carries it out.</param>
/// <param name="Inputs">Which outputs of earlier steps it is given, on which ports.</param>
/// <param name="Outputs">The output ports it writes.</param>
/// <param name="Resources">Its resource class and timeout.</param>
/// <param name="Cancellable">Whether it may be stopped midway.</param>
/// <param name="Target">The pipeline file's target it belongs to, for a step made for one.</param>
/// <remarks>The members after <paramref name="Sandbox"/> arrived with the second plan format; a first-format plan has none of them.</remarks>
public sealed record RunPlanStep(
    string Id,
    string Type,
    IReadOnlyList<string> DependsOn,
    string Placement,
    JsonElement Parameters,
    StepSandbox? Sandbox,
    string? ParamsHash = null,
    StepRunnerSpec? Runner = null,
    IReadOnlyList<StepInputRef>? Inputs = null,
    IReadOnlyList<StepOutputSpec>? Outputs = null,
    StepResources? Resources = null,
    bool Cancellable = false,
    string? Target = null);

/// <summary>Which build a plan is for.</summary>
/// <param name="Project">The pipeline project.</param>
/// <param name="Ref">The ref built.</param>
/// <param name="Commit">The commit built.</param>
/// <param name="DefinitionHash">The hash of the definition the plan was made from.</param>
/// <param name="Id">The run.</param>
/// <param name="Kind">The kind of project, <c>therion-project</c>.</param>
/// <param name="CommitTime">The commit's time, as the snapshot carries it.</param>
/// <param name="DefinitionSource"><c>project</c> or <c>repository</c>: whether the definition came from the project's settings or the commit's pipeline file.</param>
/// <param name="Template">The template the definition extends.</param>
/// <param name="RetryOf">The run this one runs again.</param>
/// <param name="RetryFrom">The step it runs again from.</param>
/// <param name="TrialScale">For a trial build, the scale it was asked to draw at in place of its definition's; it makes no version.</param>
/// <param name="JoinTrial">True for the trial build of a join, which makes no version either; absent otherwise.</param>
/// <remarks>The members after <paramref name="DefinitionHash"/> arrived with the second plan format.</remarks>
public sealed record RunPlanIdentity(
    Guid Project,
    string Ref,
    string Commit,
    string DefinitionHash,
    Guid? Id = null,
    string? Kind = null,
    DateTimeOffset? CommitTime = null,
    string? DefinitionSource = null,
    string? Template = null,
    Guid? RetryOf = null,
    string? RetryFrom = null,
    int? TrialScale = null,
    bool? JoinTrial = null);

/// <summary>Something the planner wants the reader to know about a plan that runs nonetheless.</summary>
public sealed record PlanWarning(string Code, string Message);

/// <summary>
/// What a run does, in a form that names no tool that carries it out: the steps, what each is
/// given, what each waits for and what it is allowed. Stored with the run, versioned by
/// <see cref="Schema"/>, and never changed once written.
/// </summary>
/// <remarks>
/// Two formats are read. The second (<see cref="CurrentSchema"/>) names every input, output and
/// resource a step has, and is the only one executed. The first (<see cref="SchemaV1"/>) is what
/// the first repository builds stored: it is read so those runs can be listed with their steps,
/// and never executed or retried.
/// </remarks>
public sealed partial record RunPlan(
    string Schema,
    RunPlanIdentity Run,
    IReadOnlyList<RunPlanStep> Steps,
    IReadOnlyList<PlanWarning>? Warnings = null)
{
    public const string SchemaV1 = "silexgis/run-plan@1";

    public const string CurrentSchema = "silexgis/run-plan@2";

    public const int MaxSteps = 64;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Whether this plan is of the format that is executed.</summary>
    [JsonIgnore]
    public bool IsExecutable => Schema == CurrentSchema;

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Whether <paramref name="id"/> has the form a plan's step ids have: lower-case letters, digits, '.', '_' and '-', at most 100.</summary>
    public static bool IsStepId(string? id) => id is not null && StepIdPattern().IsMatch(id);

    /// <summary>The plan stored as <paramref name="json"/>; null for anything that is not a plan of either format.</summary>
    public static RunPlan? Parse(string json)
    {
        RunPlan? plan;
        try
        {
            plan = JsonSerializer.Deserialize<RunPlan>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (plan is null || plan.Run is null || plan.Steps is null || (plan.Schema != SchemaV1 && plan.Schema != CurrentSchema))
        {
            return null;
        }

        // A step without its parameters — or no step at all where one was listed — is not a step
        // of either format; its missing element could not be cloned below.
        if (plan.Steps.Any(s => s is null || s.Parameters.ValueKind == JsonValueKind.Undefined))
        {
            return null;
        }

        // Elements read out of a document that is gone on return; cloned, they outlive it.
        return plan with { Steps = [.. plan.Steps.Select(s => s with { Parameters = s.Parameters.Clone() })] };
    }

    /// <summary>
    /// What is wrong with a plan, each as a sentence; empty when it can be run. Every check that
    /// needs no library is made here; the parameters' validity against each type's schema is checked
    /// beside this, where the schema validator is.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="find">Looks a step type up by <c>id@version</c>; null when there is none.</param>
    public static IReadOnlyList<string> Problems(RunPlan plan, Func<string, IStepType?> find)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(find);
        var problems = new List<string>();
        if (plan.Schema != CurrentSchema)
        {
            problems.Add($"The plan is of the format '{Clip(plan.Schema)}', and only {CurrentSchema} is executed.");
            return problems;
        }

        if (plan.Steps is not { Count: >= 1 and <= MaxSteps })
        {
            problems.Add($"A plan has from 1 to {MaxSteps} steps; this one has {plan.Steps?.Count ?? 0}.");
            return problems;
        }

        var byId = new Dictionary<string, RunPlanStep>(StringComparer.Ordinal);
        foreach (var step in plan.Steps)
        {
            if (step.Id is null || !StepIdPattern().IsMatch(step.Id))
            {
                problems.Add($"A step id '{Clip(step.Id)}' is not of the form a plan's step ids have.");
            }
            else if (!byId.TryAdd(step.Id, step))
            {
                problems.Add($"The step id '{step.Id}' is given to more than one step.");
            }

            if (step.Target is not null && !PipelineNames.IsName(step.Target))
            {
                problems.Add($"The step '{Clip(step.Id)}' is made for a target whose id is not a name a pipeline file can give.");
            }
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        foreach (var step in plan.Steps)
        {
            foreach (var dependency in step.DependsOn ?? [])
            {
                if (dependency == step.Id || !byId.ContainsKey(dependency))
                {
                    problems.Add($"The step '{step.Id}' waits for '{Clip(dependency)}', which is not another step of the plan.");
                }
            }
        }

        if (problems.Count == 0 && HasCycle(plan.Steps))
        {
            problems.Add("The steps wait for each other in a circle, so none of them could start.");
        }

        foreach (var step in plan.Steps)
        {
            problems.AddRange(StepProblems(step, byId, find));
        }

        return problems;
    }

    private static IEnumerable<string> StepProblems(RunPlanStep step, Dictionary<string, RunPlanStep> byId, Func<string, IStepType?> find)
    {
        var type = step.Type is null ? null : find(step.Type);
        if (type is null)
        {
            yield return $"The step '{step.Id}' is of a type this version does not have ('{Clip(step.Type)}').";
            yield break;
        }

        if (type.Retired)
        {
            yield return $"The step '{step.Id}' is of the retired type '{step.Type}', which is never run.";
            yield break;
        }

        if (step.Placement != type.Placement)
        {
            yield return $"The step '{step.Id}' is placed on '{Clip(step.Placement)}', and its type runs on '{type.Placement}'.";
        }

        if (step.Cancellable != type.Cancellable)
        {
            yield return $"The step '{step.Id}' says it {(step.Cancellable ? "can" : "cannot")} be stopped midway, which its type does not.";
        }

        if (step.Resources is null)
        {
            yield return $"The step '{step.Id}' has no resources.";
        }
        else
        {
            if (step.Resources.Class != type.ResourceClass)
            {
                yield return $"The step '{step.Id}' is of the resource class '{Clip(step.Resources.Class)}', and its type of '{type.ResourceClass}'.";
            }

            if (step.Resources.TimeoutSeconds is < 1 or > 86_400)
            {
                yield return $"The step '{step.Id}' has a timeout outside 1 second to a day.";
            }
        }

        if (step.Runner is null)
        {
            yield return $"The step '{step.Id}' names nothing to run it.";
        }

        if (step.Parameters.ValueKind != JsonValueKind.Object)
        {
            yield return $"The step '{step.Id}' has parameters that are not an object.";
        }
        else if (step.ParamsHash != CanonicalJson.Hash(step.Parameters))
        {
            yield return $"The step '{step.Id}' carries a parameters hash that is not the hash of its parameters.";
        }

        foreach (var problem in OutputProblems(step, type))
        {
            yield return problem;
        }

        foreach (var problem in InputProblems(step, type, byId))
        {
            yield return problem;
        }

        if (type.Sandbox is null && step.Sandbox is not null)
        {
            yield return $"The step '{step.Id}' carries a sandbox, and its type runs nothing that needs one.";
        }
        else if (type.Sandbox is not null && step.Sandbox is null)
        {
            yield return $"The step '{step.Id}' carries no sandbox, and its type asks for one.";
        }
        else if (type.Sandbox is not null && step.Sandbox is not null && !AsksNoLess(step.Sandbox, type.Sandbox))
        {
            yield return $"The step '{step.Id}' asks for a looser sandbox than its type does.";
        }
    }

    private static IEnumerable<string> OutputProblems(RunPlanStep step, IStepType type)
    {
        if (step.Outputs is null)
        {
            yield return $"The step '{step.Id}' lists no outputs.";
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in step.Outputs)
        {
            var port = type.Outputs.FirstOrDefault(p => p.Name == output.Name);
            if (!seen.Add(output.Name ?? string.Empty))
            {
                yield return $"The step '{step.Id}' lists its output '{Clip(output.Name)}' twice.";
            }
            else if (port is null || port.Kind != output.Kind || port.Many != output.Many)
            {
                yield return $"The step '{step.Id}' lists an output '{Clip(output.Name)}' its type does not have in that form.";
            }
        }
    }

    private static IEnumerable<string> InputProblems(RunPlanStep step, IStepType type, Dictionary<string, RunPlanStep> byId)
    {
        if (step.Inputs is null)
        {
            yield return $"The step '{step.Id}' lists no inputs.";
            yield break;
        }

        var dependsOn = step.DependsOn ?? [];
        var fed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var input in step.Inputs)
        {
            var port = type.Inputs.FirstOrDefault(p => p.Name == input.Name);
            if (port is null)
            {
                yield return $"The step '{step.Id}' is given an input on '{Clip(input.Name)}', a port its type does not have.";
                continue;
            }

            fed[port.Name] = fed.GetValueOrDefault(port.Name) + 1;
            if (fed[port.Name] == 2 && !port.Many)
            {
                yield return $"The step '{step.Id}' is given more than one input on '{port.Name}', which takes one.";
            }

            if (!dependsOn.Contains(input.Step))
            {
                yield return $"The step '{step.Id}' takes an input from '{Clip(input.Step)}', which it does not wait for.";
                continue;
            }

            var output = byId.GetValueOrDefault(input.Step)?.Outputs?.FirstOrDefault(o => o.Name == input.Output);
            if (output is null)
            {
                yield return $"The step '{step.Id}' takes '{Clip(input.Output)}' from '{input.Step}', which writes no such output.";
            }
            else if (output.Kind != port.Kind)
            {
                yield return $"The step '{step.Id}' takes '{input.Output}' of '{input.Step}' on '{port.Name}', and the two carry different kinds.";
            }
        }

        foreach (var port in type.Inputs.Where(p => !p.Optional && !fed.ContainsKey(p.Name)))
        {
            yield return $"The step '{step.Id}' is given nothing on '{port.Name}', which it needs.";
        }
    }

    /// <summary>Whether <paramref name="asked"/> holds a step to at least everything <paramref name="floor"/> does.</summary>
    private static bool AsksNoLess(StepSandbox asked, StepSandbox floor) =>
        (asked.Network == StepSandbox.NoNetwork || (asked.Network == StepSandbox.Egress && floor.Network == StepSandbox.Egress))
        && asked.Inputs == StepSandbox.ReadOnlyInputs
        && IsolationRank(asked.Isolation) >= 0
        && IsolationRank(asked.Isolation) >= IsolationRank(floor.Isolation);

    private static int IsolationRank(string? isolation) => isolation switch
    {
        null => 0,
        StepSandbox.Confined => 1,
        StepSandbox.PerJob => 2,
        _ => -1,
    };

    private static bool HasCycle(IReadOnlyList<RunPlanStep> steps)
    {
        // Kahn's algorithm: whatever cannot be ordered is on a circle or behind one.
        var waiting = steps.ToDictionary(s => s.Id, s => (s.DependsOn ?? []).Distinct().Count(), StringComparer.Ordinal);
        var ready = new Queue<string>(waiting.Where(w => w.Value == 0).Select(w => w.Key));
        var ordered = 0;
        while (ready.TryDequeue(out var done))
        {
            ordered++;
            foreach (var step in steps.Where(s => (s.DependsOn ?? []).Contains(done)))
            {
                if (--waiting[step.Id] == 0)
                {
                    ready.Enqueue(step.Id);
                }
            }
        }

        return ordered != steps.Count;
    }

    private static string Clip(string? text) =>
        text is null ? string.Empty : text.Length <= 40 ? text : text[..40];

    [GeneratedRegex("^[a-z0-9]([a-z0-9._-]{0,98}[a-z0-9])?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex StepIdPattern();
}

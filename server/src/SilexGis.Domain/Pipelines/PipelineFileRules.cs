// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Stages;
using SilexGis.Domain.Pipelines.Steps;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines;

/// <summary>What checking a definition gave: the resolved definition, or why there is none.</summary>
/// <param name="Definition">The definition; null when there are problems.</param>
/// <param name="Problems">What is wrong, in the order found; empty when nothing is.</param>
/// <param name="Document">
/// The document as it was validated, when the whole of it was: every plain scalar the schema wanted
/// as text put back as text. Null when there are problems, and from the rules alone.
/// </param>
public sealed record PipelineFileResult(
    PipelineFileDefinition? Definition, IReadOnlyList<PipelineProblem> Problems, JsonObject? Document = null);

/// <summary>
/// The checks a schema cannot make, on a definition already valid against its schema and with its
/// template resolved: no more targets than the server builds, ids unique and free of control
/// characters, every path inside the repository and in normal form, every export one the catalogue
/// has, no export asked for twice in a target, every taken file of a kind a build takes and from a
/// target that keeps its own exports, and every <c>publish</c> one its output can become.
/// </summary>
/// <remarks>
/// <para>
/// Problems carry the pointer into the resolved definition; the caller, which knows where each
/// resolved value came from in the file, adds lines and columns.
/// </para>
/// <para>
/// An id holding a control character is refused here whatever the schema's patterns say, so the
/// refusal of <c>"main\n"</c> does not rest on how one regular-expression dialect reads <c>$</c>.
/// A target's outputs are kept in the catalogue's order, the order Therion is asked for them in, so
/// two files listing the same outputs differently make one definition and one hash. Taken files
/// follow, in the file's order: each is copied out under its own id, and the order is the author's.
/// </para>
/// </remarks>
public static class PipelineFileRules
{
    /// <summary>The key of the steps that follow every build of the link's own branch.</summary>
    /// <remarks>
    /// Spelled as its sibling is, with a hyphen, rather than in the camel case of the other keys:
    /// the two are read side by side, and <c>after-publish</c> is the design's own spelling.
    /// </remarks>
    public const string AfterBuildKey = "after-build";

    /// <summary>The key of the steps that follow every applied publication.</summary>
    public const string AfterPublishKey = "after-publish";

    /// <summary>The key of the checks a build is held to.</summary>
    public const string ChecksKey = "checks";

    /// <summary>The key of the steps added after the compiles.</summary>
    public const string StepsKey = "steps";

    /// <summary>The key of the stages between a build and what the cave shows.</summary>
    public const string StagesKey = "stages";

    /// <summary>The key of the scans each release's survey is measured against.</summary>
    public const string ScansKey = "scans";

    /// <summary>Checks <paramref name="resolved"/> as no particular server would: every target the format allows, and both placements.</summary>
    public static PipelineFileResult Check(JsonObject resolved, string? template) => Check(resolved, template, PipelineFileLimits.Widest);

    /// <summary>Checks <paramref name="resolved"/> against what the file's format allows and what <paramref name="limits"/> say this server does.</summary>
    public static PipelineFileResult Check(JsonObject resolved, string? template, PipelineFileLimits limits)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        ArgumentNullException.ThrowIfNull(limits);
        var problems = new List<PipelineProblem>();
        var targets = new List<PipelineTarget>();
        if (resolved["targets"] is not JsonArray targetNodes || targetNodes.Count == 0)
        {
            return new PipelineFileResult(null, [new PipelineProblem(PipelineFile.Schema, "The definition names nothing to build.", Pointer: "/targets")]);
        }

        if (targetNodes.Count > limits.MaxTargets)
        {
            problems.Add(new PipelineProblem(
                PipelineFile.TargetsTooMany,
                $"This server builds at most {limits.MaxTargets} targets from one repository.",
                Pointer: JsonPointers.Append("/targets", limits.MaxTargets)));
        }

        var targetIds = new HashSet<string>(StringComparer.Ordinal);
        for (var t = 0; t < targetNodes.Count; t++)
        {
            var at = JsonPointers.Append("/targets", t);
            if (targetNodes[t] is not JsonObject target
                || Text(target["id"]) is not { } id
                || Text(target["thconfig"]) is not { } thconfigText)
            {
                problems.Add(new PipelineProblem(PipelineFile.Schema, $"Target {t + 1} lacks an id or a Therion configuration.", Pointer: at));
                continue;
            }

            if (HasControl(id))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.Schema, $"The id of target {t + 1} holds a control character.", Pointer: JsonPointers.Append(at, "id")));
                continue;
            }

            if (!targetIds.Add(id))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.IdDuplicate, $"Two targets have the id '{PipelineFile.Quote(id)}'.", Pointer: JsonPointers.Append(at, "id")));
            }

            var thconfig = PipelineDefinition.RelativePath(thconfigText);
            if (thconfig is null)
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.PathRefused,
                    $"The Therion configuration of target '{PipelineFile.Quote(id)}' is not a relative path inside the repository.",
                    Pointer: JsonPointers.Append(at, "thconfig")));
            }

            int? scale = null;
            if (target["scale"] is { } scaleNode)
            {
                if (PipelineFile.WholeNumber(scaleNode) is { } whole and >= PipelineDefinition.MinScale and <= PipelineDefinition.MaxScale)
                {
                    scale = (int)whole;
                }
                else
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.Schema,
                        $"The scale of target '{PipelineFile.Quote(id)}' is not a whole number from {PipelineDefinition.MinScale} to {PipelineDefinition.MaxScale}.",
                        Pointer: JsonPointers.Append(at, "scale")));
                }
            }

            var outputs = Outputs(target["outputs"], id, JsonPointers.Append(at, "outputs"), problems);
            var everyCommit = false;
            var ownExports = Flag(target, "ownExports", at, $"Whether target '{PipelineFile.Quote(id)}' keeps its own exports is not true or false.", problems);
            var caveRecord = CaveRecord(target["caveRecord"], id, JsonPointers.Append(at, "caveRecord"), problems);
            if (outputs is not null)
            {
                CheckPublishing(outputs, target["outputs"] as JsonArray, id, ownExports, JsonPointers.Append(at, "outputs"), problems);
            }

            if (target["everyCommit"] is { } everyNode)
            {
                if (everyNode is JsonValue value && value.TryGetValue<bool>(out var every))
                {
                    everyCommit = every;
                }
                else
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.Schema,
                        $"Whether target '{PipelineFile.Quote(id)}' compiles every commit is not true or false.",
                        Pointer: JsonPointers.Append(at, "everyCommit")));
                }
            }

            if (thconfig is not null)
            {
                targets.Add(new PipelineTarget(id, thconfig, scale, outputs) { EveryCommit = everyCommit, OwnExports = ownExports, CaveRecord = caveRecord });
            }
        }

        var afterBuild = Endpoints(resolved[AfterBuildKey], AfterBuildKey, problems);
        var afterPublish = Endpoints(resolved[AfterPublishKey], AfterPublishKey, problems);
        var checks = Checks(resolved[ChecksKey], targetIds, problems);
        var steps = Steps(resolved[StepsKey], targets, targetIds, problems);
        var stages = Stages(resolved[StagesKey], problems);
        var scans = Scans(resolved[ScansKey], targetIds, problems);
        return problems.Count > 0
            ? new PipelineFileResult(null, problems)
            : new PipelineFileResult(
                new PipelineFileDefinition(PipelineDefinition.CurrentVersion, PipelineDefinition.TherionProjectKind, template, targets)
                {
                    AfterBuild = afterBuild,
                    AfterPublish = afterPublish,
                    Checks = checks,
                    Steps = steps,
                    Stages = stages,
                    Scans = scans,
                },
                []);
    }

    /// <summary>
    /// The address keys a list of steps names, in its order. A key no address of this server has is
    /// no problem — a file is carried between installations — but one named twice in a list is.
    /// </summary>
    private static List<string> Endpoints(JsonNode? node, string key, List<PipelineProblem> problems)
    {
        var keys = new List<string>();
        if (node is not JsonArray steps)
        {
            return keys;
        }

        for (var i = 0; i < steps.Count; i++)
        {
            var at = JsonPointers.Append(JsonPointers.Append(JsonPointers.Append("/" + key, i), "with"), "endpoint");
            if (steps[i] is not JsonObject step || step["with"] is not JsonObject with || Text(with["endpoint"]) is not { } endpoint)
            {
                problems.Add(new PipelineProblem(PipelineFile.Schema, $"Step {i + 1} of '{key}' names no outside address.", Pointer: at));
                continue;
            }

            if (HasControl(endpoint))
            {
                problems.Add(new PipelineProblem(PipelineFile.Schema, $"The address of step {i + 1} of '{key}' holds a control character.", Pointer: at));
                continue;
            }

            if (keys.Contains(endpoint, StringComparer.Ordinal))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.EndpointTwice, $"Endpoint {PipelineFile.Quote(endpoint)} is named twice.", Pointer: at));
                continue;
            }

            keys.Add(endpoint);
        }

        return keys;
    }

    /// <summary>
    /// The checks a definition asks for, in its order; null for none. Each names a check this server
    /// makes and a target the definition has, and no check is asked for twice of one target — once
    /// for every target and once for this one included, since one of the two limits would be a guess.
    /// </summary>
    private static List<PipelineCheck>? Checks(JsonNode? node, HashSet<string> targetIds, List<PipelineProblem> problems)
    {
        if (node is not JsonArray { Count: > 0 } items)
        {
            return null;
        }

        var checks = new List<PipelineCheck>();
        for (var i = 0; i < items.Count; i++)
        {
            var at = JsonPointers.Append("/" + ChecksKey, i);
            if (items[i] is not JsonObject item || Text(item["uses"]) is not { } uses || item["with"] is not JsonObject with)
            {
                problems.Add(new PipelineProblem(PipelineFile.Schema, $"Check {i + 1} does not say what it checks, or when it fails or warns.", Pointer: at));
                continue;
            }

            if (!PipelineChecks.Kinds.TryGetValue(uses, out var kinds))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.CheckUnknown, $"This server makes no check '{PipelineFile.Quote(uses)}'.", Pointer: JsonPointers.Append(at, "uses")));
                continue;
            }

            var target = Text(item["target"]);
            if (target is not null && !targetIds.Contains(target))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.TargetUnknown,
                    $"Check {i + 1} names the target '{PipelineFile.Quote(target)}', which the definition does not have.",
                    Pointer: JsonPointers.Append(at, "target")));
                continue;
            }

            if (checks.Any(c => c.Uses == uses && (c.Target is null || target is null || c.Target == target)))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.CheckTwice, $"The check '{uses}' is asked for twice of the same target.", Pointer: at));
                continue;
            }

            checks.Add(new PipelineCheck(uses, target, Limits(with["fail-on"], kinds), Limits(with["warn-on"], kinds)));
        }

        return checks;
    }

    /// <summary>
    /// The steps a definition adds, in an order they can run in; null for none. Each belongs to one
    /// target, has a name no other step and no output of its target has, is given only outputs and
    /// steps the definition has, and none waits for itself, however far round.
    /// </summary>
    private static List<PipelineExtraStep>? Steps(
        JsonNode? node, List<PipelineTarget> targets, HashSet<string> targetIds, List<PipelineProblem> problems)
    {
        if (node is not JsonArray { Count: > 0 } items)
        {
            return null;
        }

        if (items.Count > ExtraSteps.MaxSteps)
        {
            problems.Add(new PipelineProblem(
                PipelineFile.StepsTooMany,
                $"A pipeline file adds at most {ExtraSteps.MaxSteps} steps.",
                Pointer: JsonPointers.Append("/" + StepsKey, ExtraSteps.MaxSteps)));
            return null;
        }

        var steps = new List<PipelineExtraStep>();
        var places = new Dictionary<string, string>(StringComparer.Ordinal);
        var before = problems.Count;
        for (var i = 0; i < items.Count; i++)
        {
            var at = JsonPointers.Append("/" + StepsKey, i);
            if (items[i] is not JsonObject item || Text(item["id"]) is not { } id || Text(item["uses"]) is not { } uses || HasControl(id))
            {
                problems.Add(new PipelineProblem(PipelineFile.Schema, $"Step {i + 1} has no name, or does not say what it does.", Pointer: at));
                continue;
            }

            if (!ExtraSteps.Extensions.ContainsKey(uses))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.StepUnknown, $"This server has no step '{PipelineFile.Quote(uses)}'.", Pointer: JsonPointers.Append(at, "uses")));
                continue;
            }

            if (!places.TryAdd(id, at))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.IdDuplicate, $"Two steps have the id '{PipelineFile.Quote(id)}'.", Pointer: JsonPointers.Append(at, "id")));
                continue;
            }

            var named = Text(item["target"]);
            if (named is null && targetIds.Count > 1)
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.StepTargetNeeded, $"Step '{PipelineFile.Quote(id)}' does not say which target it belongs to.", Pointer: at));
                continue;
            }

            if (named is not null && !targetIds.Contains(named))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.TargetUnknown,
                    $"Step '{PipelineFile.Quote(id)}' names the target '{PipelineFile.Quote(named)}', which the definition does not have.",
                    Pointer: JsonPointers.Append(at, "target")));
                continue;
            }

            // A target refused above is not here; what is wrong with it is told already.
            if (targets.FirstOrDefault(t => named is null || t.Id == named) is not { } target)
            {
                continue;
            }

            var given = target.Outputs?.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
            if (SurveyOutputs.Catalogue.Contains(id) || given?.Contains(id) == true)
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.IdDuplicate,
                    $"Step '{PipelineFile.Quote(id)}' has the name of an output of its target.",
                    Pointer: JsonPointers.Append(at, "id")));
                continue;
            }

            var with = item["with"] as JsonObject;
            var outputs = Names(with?["outputs"]);
            for (var o = 0; o < (outputs?.Count ?? 0); o++)
            {
                if (given is null ? !SurveyOutputs.Catalogue.Contains(outputs![o]) : !given.Contains(outputs![o]))
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.StepOutputUnknown,
                        $"Step '{PipelineFile.Quote(id)}' is given the output '{PipelineFile.Quote(outputs[o])}', which its target does not have.",
                        Pointer: JsonPointers.Append(JsonPointers.Append(JsonPointers.Append(at, "with"), "outputs"), o)));
                }
            }

            ShellCommand? command = null;
            if (uses == ExtraSteps.Shell)
            {
                if (Text(with?["image"]) is not { } image || Text(with?["script"]) is not { Length: <= ExtraSteps.MaxScript } script || script.Contains('\0', StringComparison.Ordinal))
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.Schema, $"Step '{PipelineFile.Quote(id)}' does not name an image and its commands.", Pointer: at));
                    continue;
                }

                command = new ShellCommand(image, script, PipelineFile.WholeNumber(with?["seconds"]) is { } most and >= 1 and <= ExtraSteps.MaxSeconds ? (int)most : null);
            }

            // Taking a step's file is needing the step, said once.
            var taken = Names(with?["steps"]) ?? [];
            steps.Add(new PipelineExtraStep(
                id, uses, target.Id, [.. (Names(item["needs"]) ?? []).Concat(taken).Distinct(StringComparer.Ordinal)], outputs, taken)
            {
                Command = command,
            });
        }

        foreach (var step in steps)
        {
            var at = places[step.Id];
            foreach (var unknown in step.Needs.Where(n => !places.ContainsKey(n)))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.NeedsUnknown,
                    $"Step '{PipelineFile.Quote(step.Id)}' needs '{PipelineFile.Quote(unknown)}', which is no step of the definition.",
                    Pointer: at));
            }
        }

        if (problems.Count > before)
        {
            return null;
        }

        var (ordered, circular) = NeedsOrder.Of(steps, s => s.Id, s => s.Needs);
        if (circular.Count > 0)
        {
            problems.Add(new PipelineProblem(
                PipelineFile.NeedsCycle,
                $"These steps wait for one another in a circle: {string.Join(", ", circular.Select(s => PipelineFile.Quote(s.Id)))}.",
                Pointer: places[circular[0].Id]));
            return null;
        }

        return [.. ordered];
    }

    /// <summary>
    /// The stages a definition describes, in its order; null for none. <c>live</c> is what publishing
    /// itself asks: it takes conditions and nothing else, and asks nothing it does not say.
    /// </summary>
    private static List<PipelineStageRule>? Stages(JsonNode? node, List<PipelineProblem> problems)
    {
        if (node is not JsonArray { Count: > 0 } items)
        {
            return null;
        }

        var stages = new List<PipelineStageRule>();
        var places = new Dictionary<string, string>(StringComparer.Ordinal);
        var before = problems.Count;
        for (var i = 0; i < items.Count; i++)
        {
            var at = JsonPointers.Append("/" + StagesKey, i);
            if (items[i] is not JsonObject item || Text(item["id"]) is not { } id || HasControl(id) || (Text(item["title"]) is { } said && HasControl(said)))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.Schema, $"Stage {i + 1} has no name, or a name or a title that holds a control character.", Pointer: at));
                continue;
            }

            var live = id == StageRules.Live;
            if (id == StageRules.Preview || (live && (item.ContainsKey("title") || item.ContainsKey("who"))))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.StageReserved,
                    live
                        ? "The stage 'live' is what publishing gives the cave: it takes 'needs' and 'checks' and nothing else."
                        : "The name 'preview' stands for the newest release and cannot be a stage.",
                    Pointer: JsonPointers.Append(at, "id")));
                continue;
            }

            if (!places.TryAdd(id, at))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.IdDuplicate, $"Two stages have the id '{PipelineFile.Quote(id)}'.", Pointer: JsonPointers.Append(at, "id")));
                continue;
            }

            stages.Add(new PipelineStageRule(
                id,
                Text(item["title"]),
                Text(item["who"]) ?? StageRules.WhoPublish,
                Text(item["checks"]) ?? (live ? StageRules.ChecksAny : StageRules.ChecksPassed),
                Names(item["needs"]) ?? []));
        }

        foreach (var stage in stages)
        {
            foreach (var unknown in stage.Needs.Where(n => !places.ContainsKey(n)))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.NeedsUnknown,
                    $"Stage '{PipelineFile.Quote(stage.Id)}' needs '{PipelineFile.Quote(unknown)}', which is no stage of the definition.",
                    Pointer: places[stage.Id]));
            }
        }

        if (problems.Count > before)
        {
            return null;
        }

        if (NeedsOrder.Of(stages, s => s.Id, s => s.Needs).Circular is { Count: > 0 } circular)
        {
            problems.Add(new PipelineProblem(
                PipelineFile.NeedsCycle,
                $"These stages wait for one another in a circle: {string.Join(", ", circular.Select(s => PipelineFile.Quote(s.Id)))}.",
                Pointer: places[circular[0].Id]));
            return null;
        }

        return stages;
    }

    /// <summary>
    /// The scans a definition names, in its order. Each has a name of its own, is named by an id and
    /// belongs to one target the definition has. Whether such a scan exists is not asked here: this
    /// runs where nothing of the installation is known, and it is not for a file's checker to tell.
    /// </summary>
    private static List<PipelineScan> Scans(JsonNode? node, HashSet<string> targetIds, List<PipelineProblem> problems)
    {
        var scans = new List<PipelineScan>();
        if (node is not JsonArray items)
        {
            return scans;
        }

        if (items.Count > PipelineScan.MaxScans)
        {
            problems.Add(new PipelineProblem(
                PipelineFile.ScansTooMany,
                $"A pipeline file names at most {PipelineScan.MaxScans} scans.",
                Pointer: JsonPointers.Append("/" + ScansKey, PipelineScan.MaxScans)));
            return scans;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var at = JsonPointers.Append("/" + ScansKey, i);
            if (items[i] is not JsonObject item || Text(item["id"]) is not { } id || HasControl(id) || Text(item["scan"]) is not { } named)
            {
                problems.Add(new PipelineProblem(PipelineFile.Schema, $"Scan {i + 1} has no name, or does not say which scan it is.", Pointer: at));
                continue;
            }

            if (!Guid.TryParseExact(named, "D", out var scan))
            {
                problems.Add(new PipelineProblem(PipelineFile.ScanId, ScanIdSentence(i), Pointer: JsonPointers.Append(at, "scan")));
                continue;
            }

            var target = Text(item["target"]);
            if (target is null && targetIds.Count > 1)
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.ScanTargetNeeded, $"Scan '{PipelineFile.Quote(id)}' does not say which target it is a scan of.", Pointer: at));
                continue;
            }

            if (target is not null && !targetIds.Contains(target))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.TargetUnknown,
                    $"Scan '{PipelineFile.Quote(id)}' names the target '{PipelineFile.Quote(target)}', which the definition does not have.",
                    Pointer: JsonPointers.Append(at, "target")));
                continue;
            }

            // No target at all is what is wrong then, and is told already.
            if ((target ?? targetIds.FirstOrDefault()) is not { } of)
            {
                continue;
            }

            if (scans.Any(s => s.Id == id))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.ScanTwice, $"Two scans have the id '{PipelineFile.Quote(id)}'.", Pointer: JsonPointers.Append(at, "id")));
                continue;
            }

            if (scans.Any(s => s.Scan == scan && s.Target == of))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.ScanTwice,
                    $"Scan '{PipelineFile.Quote(id)}' is named already for the target '{PipelineFile.Quote(of)}'.",
                    Pointer: JsonPointers.Append(at, "scan")));
                continue;
            }

            double? warnOver = null;
            if (item["warn-over"] is { } over)
            {
                warnOver = Number(over);
                if (warnOver is not (>= PipelineScan.LeastWarnOverM and <= PipelineScan.MostWarnOverM))
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.Schema,
                        FormattableString.Invariant(
                            $"The distance scan '{PipelineFile.Quote(id)}' warns over must be from {PipelineScan.LeastWarnOverM} to {PipelineScan.MostWarnOverM} metres: only stations with scanned rock within {PipelineScan.MostWarnOverM} metres are measured."),
                        Pointer: JsonPointers.Append(at, "warn-over")));
                    continue;
                }
            }

            scans.Add(new PipelineScan(id, scan, of, warnOver));
        }

        return scans;
    }

    /// <summary>What is wrong with scan <paramref name="index"/>, counted from 0, when it is not named by an id.</summary>
    public static string ScanIdSentence(int index) =>
        $"What scan {index + 1} is named by is not the id of a scan. Copy the id from the scan's card on the cave's page.";

    /// <summary>A list of names, each once, in its order; null when there is no list.</summary>
    private static List<string>? Names(JsonNode? node) =>
        node is JsonArray items ? [.. items.Select(Text).OfType<string>().Distinct(StringComparer.Ordinal)] : null;

    /// <summary>The limits a check gives, by kind, as the schema has already shaped them; null when it gives none.</summary>
    private static SortedDictionary<string, double>? Limits(JsonNode? node, IReadOnlyList<string> kinds)
    {
        if (node is not JsonObject given)
        {
            return null;
        }

        var limits = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (var kind in kinds)
        {
            if (Number(given[kind]) is { } limit)
            {
                limits[kind] = limit;
            }
        }

        return limits.Count > 0 ? limits : null;
    }

    private static List<PipelineOutput>? Outputs(JsonNode? node, string targetId, string at, List<PipelineProblem> problems)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonArray items)
        {
            problems.Add(new PipelineProblem(PipelineFile.Schema, $"The outputs of target '{PipelineFile.Quote(targetId)}' are not a list.", Pointer: at));
            return null;
        }

        var outputs = new List<PipelineOutput>();
        var takenOutputs = new List<PipelineOutput>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var exports = new HashSet<string>(StringComparer.Ordinal);
        for (var o = 0; o < items.Count; o++)
        {
            var itemAt = JsonPointers.Append(at, o);
            string? id;
            string? export;
            PipelineOutputPublish? publish = null;
            if (Text(items[o]) is { } shortName)
            {
                id = shortName;
                export = SurveyOutputs.Catalogue.Contains(shortName, StringComparer.Ordinal) ? shortName : null;
                if (export is null)
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.ExportUnknown,
                        $"Output {o + 1} of target '{PipelineFile.Quote(targetId)}' is not an export this server makes.",
                        Pointer: itemAt));
                    continue;
                }
            }
            else if (items[o] is JsonObject described && Text(described["id"]) is { } describedId)
            {
                if (HasControl(describedId))
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.Schema,
                        $"The id of output {o + 1} of target '{PipelineFile.Quote(targetId)}' holds a control character.",
                        Pointer: JsonPointers.Append(itemAt, "id")));
                    continue;
                }

                id = describedId;
                if (described.ContainsKey("from-thconfig"))
                {
                    if (Taken(described, id, targetId, itemAt, problems) is not { } taken)
                    {
                        continue;
                    }

                    if (!ids.Add(id))
                    {
                        problems.Add(new PipelineProblem(
                            PipelineFile.IdDuplicate,
                            $"Target '{PipelineFile.Quote(targetId)}' has two outputs with the id '{PipelineFile.Quote(id)}'.",
                            Pointer: itemAt));
                        continue;
                    }

                    takenOutputs.Add(taken with { Publish = Publish(described["publish"], JsonPointers.Append(itemAt, "publish"), problems) });
                    continue;
                }

                publish = Publish(described["publish"], JsonPointers.Append(itemAt, "publish"), problems);
                var spec = described["export"] as JsonObject;
                export = PipelineFile.ExportName(Text(spec?["type"]), Text(spec?["format"]), Text(spec?["projection"]));
                if (export is null)
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.ExportUnknown,
                        $"Output '{PipelineFile.Quote(id)}' of target '{PipelineFile.Quote(targetId)}' asks for an export this server does not make.",
                        Pointer: JsonPointers.Append(itemAt, "export")));
                    continue;
                }
            }
            else
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.Schema, $"Output {o + 1} of target '{PipelineFile.Quote(targetId)}' is neither an export's name nor an output with an id.", Pointer: itemAt));
                continue;
            }

            if (!exports.Add(export))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.ExportDuplicate,
                    $"Target '{PipelineFile.Quote(targetId)}' asks for the export '{export}' twice; Therion would write one file twice.",
                    Pointer: itemAt));
                continue;
            }

            if (!ids.Add(id))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.IdDuplicate,
                    $"Target '{PipelineFile.Quote(targetId)}' has two outputs with the id '{PipelineFile.Quote(id)}'.",
                    Pointer: itemAt));
                continue;
            }

            outputs.Add(new PipelineOutput(id, export) { Publish = publish });
        }

        // The catalogue's exports in its own order, then the taken files in the file's order.
        return [.. outputs.OrderBy(output => CatalogueIndex(output.Export!)), .. takenOutputs];
    }

    /// <summary>A taken file's output: its path in normal form and of a kind a build takes, or null with the problem added.</summary>
    private static PipelineOutput? Taken(JsonObject described, string id, string targetId, string itemAt, List<PipelineProblem> problems)
    {
        var pathAt = JsonPointers.Append(itemAt, "from-thconfig");
        var path = PipelineDefinition.RelativePath(Text(described["from-thconfig"]));
        if (path is null)
        {
            problems.Add(new PipelineProblem(
                PipelineFile.PathRefused,
                $"The file output '{PipelineFile.Quote(id)}' of target '{PipelineFile.Quote(targetId)}' takes is not a relative path inside the repository.",
                Pointer: pathAt));
            return null;
        }

        if (!PipelineFile.TakeExtensions.Contains(Publishing.PublishDefaults.Extension(path), StringComparer.Ordinal))
        {
            problems.Add(new PipelineProblem(
                PipelineFile.TakeExtension, "Only a PDF, SVG, model, KML, shapefile, CSV, SQL or HTML file can be taken.", Pointer: pathAt));
            return null;
        }

        return new PipelineOutput(id, null) { FromThconfig = path };
    }

    /// <summary>An output's <c>publish</c>, as the schema has already shaped it; null when the output gives none.</summary>
    private static PipelineOutputPublish? Publish(JsonNode? node, string at, List<PipelineProblem> problems)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonObject publish || Text(publish["to"]) is not { } to)
        {
            problems.Add(new PipelineProblem(PipelineFile.Schema, "What publishing an output does is not a mapping with a 'to'.", Pointer: at));
            return null;
        }

        bool? current = publish["current"] is JsonValue currentValue && currentValue.TryGetValue<bool>(out var asked) ? asked : null;
        PipelineOverlay? overlay = null;
        if (publish["overlay"] is JsonObject overlayNode)
        {
            overlay = new PipelineOverlay(Text(overlayNode["kind"]) ?? Publishing.PublishDefaults.MapSheet, Text(overlayNode["placement"]));
        }

        PipelineDataBind? bind = null;
        if (publish["bind"] is JsonObject bindNode)
        {
            bind = new PipelineDataBind(Text(bindNode["persons"]), Text(bindNode["sessions"]), Text(bindNode["entrances"]), Text(bindNode["leads"]));
        }

        return new PipelineOutputPublish(to, Text(publish["title"]), current, overlay) { Bind = bind };
    }

    /// <summary>A target's <c>caveRecord</c>, as the schema has already shaped it; null when the target gives none.</summary>
    private static PipelineCaveRecord? CaveRecord(JsonNode? node, string targetId, string at, List<PipelineProblem> problems)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonObject record)
        {
            problems.Add(new PipelineProblem(
                PipelineFile.Schema, $"What target '{PipelineFile.Quote(targetId)}' writes into the cave's record is not a mapping.", Pointer: at));
            return null;
        }

        return new PipelineCaveRecord(Text(record["length"]), Text(record["depth"]));
    }

    private static bool Flag(JsonObject target, string key, string at, string sentence, List<PipelineProblem> problems)
    {
        if (target[key] is not { } node)
        {
            return false;
        }

        if (node is JsonValue value && value.TryGetValue<bool>(out var flag))
        {
            return flag;
        }

        problems.Add(new PipelineProblem(PipelineFile.Schema, sentence, Pointer: JsonPointers.Append(at, key)));
        return false;
    }

    /// <summary>
    /// What publishing the outputs of one target asks, checked: a taken file needs the target's own
    /// exports; each <c>to</c> fits its output; only a plan in PDF is laid on the map, and never
    /// placed by the survey's extent, which is not built; no two outputs ask for the cave's current mark of one kind of model.
    /// </summary>
    private static void CheckPublishing(
        IReadOnlyList<PipelineOutput> outputs, JsonArray? items, string targetId, bool ownExports, string at,
        List<PipelineProblem> problems)
    {
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        string? data = null;
        foreach (var output in outputs)
        {
            var itemAt = JsonPointers.Append(at, IndexOf(items, output.Id));
            if (output.Taken && !ownExports)
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.OwnExportsRequired,
                    $"Target {PipelineFile.Quote(targetId)} takes a file its own exports write, so it must keep them: ownExports: true.",
                    Pointer: JsonPointers.Append(itemAt, "from-thconfig")));
            }

            if (output.Publish is { } publish)
            {
                var publishAt = JsonPointers.Append(itemAt, "publish");
                if (!Fits(output, publish))
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.PublishMismatch,
                        $"Output {PipelineFile.Quote(output.Id)} cannot be published as {PipelineFile.Quote(publish.To)}.",
                        Pointer: JsonPointers.Append(publishAt, "to")));
                }
                else if (publish.Overlay is { } overlay)
                {
                    if (output.Export != "plan-pdf")
                    {
                        problems.Add(new PipelineProblem(
                            PipelineFile.OverlayNotPlan, "Only a plan in PDF can be laid on the map.", Pointer: JsonPointers.Append(publishAt, "overlay")));
                    }
                    else if (!Geo.GeoreferencedMapPlacementSupport.Accepts(overlay.Placement))
                    {
                        problems.Add(new PipelineProblem(
                            PipelineFile.PlacementUnsupported,
                            "A map sheet is placed by its own georeferencing or by hand once, not by the survey's extent: placement: manual.",
                            Pointer: JsonPointers.Append(JsonPointers.Append(publishAt, "overlay"), "placement")));
                    }
                }
            }

            // One output of a target is what its survey's data is read from.
            if (output.Publish?.To == Publishing.PublishDefaults.Data && Fits(output, output.Publish))
            {
                if (data is not null)
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.DataTwice,
                        "Only one output of a target can be read as data.",
                        Pointer: JsonPointers.Append(JsonPointers.Append(itemAt, "publish"), "to")));
                }

                data ??= output.Id;
            }

            var resolved = Publishing.PublishDefaults.For(output);
            if (resolved.Current && PipelineFile.ModelKind(output) is { } kind && !current.TryAdd(kind, output.Id))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.CurrentTwice,
                    "Only one model can be the cave's current one.",
                    Pointer: output.Publish is null ? itemAt : JsonPointers.Append(JsonPointers.Append(itemAt, "publish"), "current")));
            }
        }
    }

    /// <summary>
    /// Whether an output can become what its <c>publish</c> asks: a model only from a model; a vector
    /// layer only from a KML or a shapefile, the catalogue's or a taken one; the survey's data only
    /// from the catalogue's SQL export or a taken SQL file; <c>current</c> only for a model, an overlay
    /// only for a document, and <c>bind</c> only for data.
    /// </summary>
    private static bool Fits(PipelineOutput output, PipelineOutputPublish publish)
    {
        var fits = publish.To switch
        {
            Publishing.PublishDefaults.SurveyModel => PipelineFile.ModelKind(output) is not null,
            Publishing.PublishDefaults.VectorLayer => PipelineFile.IsLayerSource(output),
            Publishing.PublishDefaults.Data => output.Export == "sql"
                || (output.Taken && Publishing.PublishDefaults.Extension(output.FromThconfig) == ".sql"),
            _ => true,
        };
        return fits
            && (publish.Current is null || publish.To == Publishing.PublishDefaults.SurveyModel)
            && (publish.Overlay is null || publish.To == Publishing.PublishDefaults.Document)
            && (publish.Bind is null || publish.To == Publishing.PublishDefaults.Data);
    }

    /// <summary>The place in the file's list of the output known by <paramref name="id"/>.</summary>
    private static int IndexOf(JsonArray? items, string id)
    {
        for (var i = 0; i < (items?.Count ?? 0); i++)
        {
            if (Text(items![i]) == id || (items[i] is JsonObject described && Text(described["id"]) == id))
            {
                return i;
            }
        }

        return 0;
    }

    private static int CatalogueIndex(string export)
    {
        for (var i = 0; i < SurveyOutputs.Catalogue.Count; i++)
        {
            if (string.Equals(SurveyOutputs.Catalogue[i], export, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    /// <summary>The value as a number, however the node holds it; null when it is not one.</summary>
    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != System.Text.Json.JsonValueKind.Number)
        {
            return null;
        }

        using var number = System.Text.Json.JsonDocument.Parse(value.ToJsonString());
        return number.RootElement.GetDouble();
    }

    private static bool HasControl(string text) => text.Any(char.IsControl);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

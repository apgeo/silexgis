// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>
/// The one sentence SilexGIS shows for each code a build's step or run can fail with.
/// </summary>
/// <remarks>
/// A step's and a run's error message is always one of these, never the step's or the tool's own
/// words: those can quote a repository's file names and a compiler's lines about stations, and a
/// reader who may see the cave but not change it must not be handed them. What a step said in its
/// own words goes to its log, which only those who may change the cave read. English; the client
/// translates by code and shows the sentence when it has no translation.
/// </remarks>
public static class PipelineFailureSentences
{
    public const string StepFailed = "pipeline.step_failed";

    public const string StepRefusedInput = "pipeline.step_refused_input";

    public const string StepTimeout = "pipeline.step_timeout";

    public const string StepLost = "pipeline.step_lost";

    public const string ResultInvalid = "pipeline.result_invalid";

    public const string ArtefactMismatch = "pipeline.artefact_mismatch";

    public const string OutputRefused = "pipeline.output_refused";

    public const string OutputTooLarge = "pipeline.output_too_large";

    public const string InputRefused = "pipeline.input_refused";

    public const string InputMissing = "pipeline.input_missing";

    /// <summary>
    /// A build was not started, or a step not run, for want of room: the disk of the build store has
    /// less free space than the installation keeps, or the builds of all repositories together are at
    /// their limit and no older build can be removed.
    /// </summary>
    public const string StoreFull = "pipeline.store_full";

    /// <summary>
    /// A build was not started: its repository's builds are at their space limit, and every build
    /// that could have been removed to make room is among the newest ones every limit keeps, kept, or
    /// a build of a release that is published.
    /// </summary>
    public const string ProjectStoreFull = "pipeline.project_store_full";

    public const string RequirementRefused = "pipeline.requirement_refused";

    public const string CapabilityMissing = "pipeline.capability_missing";

    public const string StepTypeUnknown = "pipeline.step_type_unknown";

    public const string PlanInvalid = "pipeline.plan_invalid";

    /// <summary>A trial build at another scale was asked of an installation that cannot compile a repository.</summary>
    public const string TrialNeedsCompiler = "pipeline.trial_needs_compiler";

    /// <summary>The join a trial build was of is gone, or its changed files are not the ones the build was asked for.</summary>
    public const string JoinGone = "pipeline.join_gone";

    /// <summary>A join's changed files do not fit the commit the build fetched.</summary>
    public const string JoinDoesNotFit = "pipeline.join_does_not_fit";

    public const string InterruptedByUpgrade = "pipeline.interrupted_by_upgrade";

    public const string RunCancelled = "pipeline.run_cancelled";

    /// <summary>
    /// A step stopped because another attempt of it may have been running: the lock its attempt held
    /// on it was lost. The queue tries it again; only on its last attempt is this a step's code.
    /// </summary>
    public const string StepBusy = "pipeline.step_busy";

    /// <summary>A compile waited longer for a free compiler than it may, and was not started; the queue tries it again.</summary>
    public const string CompilerBusy = "pipeline.compiler_busy";

    /// <summary>
    /// A compile ended without everything it started being confirmed ended: nothing it wrote was
    /// read, and its folder is kept as it is.
    /// </summary>
    public const string CompileUnsettled = "pipeline.compile_unsettled";

    /// <summary>
    /// A step offered to build workers was not taken in time, or its worker gave it back; the queue
    /// tries it again, and only on its last attempt is this a step's code.
    /// </summary>
    public const string WorkerUnavailable = "pipeline.worker_unavailable";

    /// <summary>The build worker that held a step went quiet; the queue tries it again.</summary>
    public const string WorkerLost = "pipeline.worker_lost";

    /// <summary>
    /// No build worker may be sent this repository and nothing here can run the step. It names no
    /// worker and says nothing of why: the reasons are the administrators' to see.
    /// </summary>
    public const string WorkerNotTrusted = "pipeline.worker_not_trusted";

    /// <summary>
    /// Build workers were issued for the step and none may take it now: they were withdrawn or
    /// switched off, or are not set up for it. Like <see cref="WorkerNotTrusted"/> it names none.
    /// </summary>
    public const string NoWorkerLeft = "pipeline.no_worker_left";

    /// <summary>The build worker would not, or could not, run the step; why is in the step's log.</summary>
    public const string WorkerRefused = "pipeline.worker_refused";

    /// <summary>The definition runs commands in an image the operator does not offer, or offers none.</summary>
    public const string ShellImageUnknown = "pipeline.shell_image_unknown";

    /// <summary>The definition runs commands and nobody allowed this repository to.</summary>
    public const string ShellNotAllowed = "pipeline.shell_not_allowed";

    /// <summary>
    /// The definition runs commands and the build was started by nobody who may start one with
    /// commands: by the watched branch, whose pusher is not known, or by an account without the right.
    /// </summary>
    public const string ShellStarter = "pipeline.shell_starter";

    /// <summary>The service that runs commands is not there, or is not what the operator configured.</summary>
    public const string ShellUnavailable = "pipeline.shell_unavailable";

    /// <summary>The commands ended with an error, or were ended for passing a limit.</summary>
    public const string ShellFailed = "pipeline.shell_failed";

    /// <summary>What the commands left is not ordinary files with ordinary names, or is too much or nothing.</summary>
    public const string ShellOutputRefused = "pipeline.shell_output_refused";

    public const string Unexpected = "pipeline.unexpected";

    private static readonly Dictionary<string, string> Sentences = new(StringComparer.Ordinal)
    {
        // Reading the repository.
        ["pipeline.git_auth"] = "The repository refused the access token, or asked for one that was not given.",
        ["pipeline.git_not_found"] = "No repository was found at the linked address.",
        ["pipeline.git_unreachable"] = "The repository's server could not be reached.",
        ["pipeline.git_timeout"] = "Reading the repository took longer than this server allows.",
        ["pipeline.git_failed"] = "The repository could not be read.",
        ["pipeline.git_unavailable"] = "This server cannot read git repositories: git is not installed.",
        ["pipeline.branch_missing"] = "The repository has no branch of the name the link watches.",
        ["pipeline.repository_too_large"] = "The commit is larger, or holds more files, than this server builds.",
        ["pipeline.private_address"] = "The repository's address leads into a private network, which this server does not reach.",
        ["pipeline.token_unreadable"] = "The stored access token could not be read; enter it again in the link's settings.",
        ["pipeline.unexpected"] = "The build stopped on an unexpected error; the server's log has the details.",

        // Building and importing the survey.
        ["survey_pipeline.source_missing"] = "The Therion configuration the build names is not in the commit.",
        ["survey_pipeline.source_invalid"] = "The commit's files could not be read as a Therion project.",
        ["survey_pipeline.config_refused"] = "The Therion configuration, or a file it inputs, asks for something a build does not allow.",
        ["survey_pipeline.files_missing"] = "A file the Therion configuration needs is not in the commit.",
        ["survey_pipeline.compile_failed"] = "Therion could not compile the project.",
        ["survey_pipeline.output_missing"] = "Therion ran and wrote none of the outputs asked for.",
        ["survey_pipeline.store_failed"] = "The build's outputs could not be stored.",
        ["survey_pipeline.archive_invalid"] = "The commit's snapshot could not be read as an archive.",
        ["survey_pipeline.archive_too_large"] = "The commit's snapshot is larger than this server accepts.",
        ["survey_pipeline.compiler_unavailable"] = "The Therion compiler could not be reached.",
        ["survey_pipeline.unexpected"] = "Importing the build stopped on an unexpected error; the server's log has the details.",
        ["pipeline.definition_invalid"] = "The repository link's build settings could not be read; save them again.",

        // The pipeline file.
        ["pipeline.file_not_regular"] = "The pipeline file in the commit is a link or a folder, not a file.",
        ["pipeline.file_too_large"] = "The pipeline file is larger than a pipeline file may be.",
        ["pipeline.file_encoding"] = "The pipeline file is not UTF-8 text, or holds a character that is not accepted.",
        ["pipeline.file_syntax"] = "The pipeline file is not valid YAML.",
        ["pipeline.file_multiple_documents"] = "The pipeline file holds more than one YAML document.",
        ["pipeline.file_directive"] = "The pipeline file starts with a YAML directive, which is not accepted.",
        ["pipeline.file_not_a_mapping"] = "The pipeline file is not a mapping of keys to values.",
        ["pipeline.file_anchor"] = "The pipeline file uses a YAML anchor, which is not accepted.",
        ["pipeline.file_alias"] = "The pipeline file uses a YAML alias, which is not accepted.",
        ["pipeline.file_tag"] = "The pipeline file uses a YAML tag, which is not accepted.",
        ["pipeline.file_merge_key"] = "The pipeline file uses a YAML merge key, which is not accepted.",
        ["pipeline.file_duplicate_key"] = "The pipeline file gives the same key twice in one mapping.",
        ["pipeline.file_complex_key"] = "The pipeline file uses a key that is not plain text.",
        ["pipeline.file_too_deep"] = "The pipeline file nests deeper than a pipeline file may.",
        ["pipeline.file_scalar_too_long"] = "The pipeline file holds a value longer than a value may be.",
        ["pipeline.file_number_range"] = "The pipeline file holds a number outside the range a pipeline file accepts.",
        ["pipeline.file_schema"] = "The pipeline file does not match the pipeline file's format.",
        ["pipeline.file_version_unsupported"] = "The pipeline file is of a version this server does not read.",
        ["pipeline.file_kind_unsupported"] = "The pipeline file describes a kind of project this server does not build.",
        ["pipeline.file_feature_unsupported"] = "The pipeline file asks for something this version of the format does not have.",
        ["pipeline.file_path"] = "The pipeline file names a path that is absolute, leaves the repository, or holds a character that is not accepted.",
        ["pipeline.file_id_duplicate"] = "The pipeline file gives the same id to two things.",
        ["pipeline.file_export_unknown"] = "The pipeline file asks for an output this server does not make.",
        ["pipeline.file_export_duplicate"] = "The pipeline file asks for the same output twice.",
        ["pipeline.file_inputs_without_template"] = "The pipeline file gives inputs but extends no template to give them to.",
        ["pipeline.file_targets_too_many"] = "The pipeline file names more targets than this server builds from one repository.",
        ["pipeline.file_own_exports_required"] = "The pipeline file takes a file its configuration's own exports write, but does not keep those exports.",
        ["pipeline.file_take_extension"] = "The pipeline file takes a file of a kind that cannot be taken.",
        ["pipeline.file_publish_mismatch"] = "The pipeline file publishes an output as something it cannot be.",
        ["pipeline.file_overlay_not_plan"] = "The pipeline file lays something other than the plan in PDF on the map.",
        ["pipeline.file_placement_unsupported"] = "The pipeline file places a map sheet by the survey's extent, which is not done; it is placed by hand.",
        ["pipeline.file_current_twice"] = "The pipeline file asks two models of one kind to be the cave's current one.",
        ["pipeline.file_endpoint_twice"] = "The pipeline file names one outside address twice after a build, or twice after a publication.",
        ["pipeline.file_data_twice"] = "The pipeline file asks two outputs of one target to be read as its survey's data.",
        ["pipeline.file_target_unknown"] = "The pipeline file names a target it does not have.",
        ["pipeline.file_check_unknown"] = "The pipeline file asks for a check this server does not make.",
        ["pipeline.file_check_twice"] = "The pipeline file asks for the same check of one target twice.",
        ["pipeline.file_step_unknown"] = "The pipeline file adds a step this server does not have.",
        ["pipeline.file_steps_too_many"] = "The pipeline file adds more steps than a pipeline file may.",
        ["pipeline.file_step_target_needed"] = "The pipeline file adds a step without saying which of its targets it belongs to.",
        ["pipeline.file_step_output_unknown"] = "The pipeline file gives a step an output its target does not have.",
        ["pipeline.file_needs_unknown"] = "The pipeline file has a step or a stage that needs one it does not have.",
        ["pipeline.file_needs_cycle"] = "The pipeline file has steps or stages that need one another in a circle.",
        ["pipeline.file_scan_id"] = "The pipeline file names a scan by something that is not the id of one.",
        ["pipeline.file_scan_twice"] = "The pipeline file names one scan twice, or gives two scans one name.",
        ["pipeline.file_scans_too_many"] = "The pipeline file names more scans than a pipeline file may.",
        ["pipeline.file_scan_target_needed"] = "The pipeline file names a scan and does not say which of its targets it is a scan of.",
        ["pipeline.file_stage_reserved"] = "The pipeline file gives a stage a name that means something else already.",
        ["pipeline.template_unknown"] = "The pipeline file extends a template this server does not have.",
        ["pipeline.template_inputs_invalid"] = "The pipeline file gives its template inputs the template does not accept.",

        // Running a step.
        [StepFailed] = "The step ended with an error.",
        [CompileUnsettled] = "The compile ended, but not everything it started could be confirmed stopped, so nothing it wrote was used. Its folder is kept for the administrator.",
        [StepRefusedInput] = "The step would not work on what it was given.",
        [StepTimeout] = "The step ran out of time.",
        [StepLost] = "The step stopped reporting, as many times as a step may, and was given up.",
        [ResultInvalid] = "The step ended without a usable account of what it did.",
        [ArtefactMismatch] = "An output of the step is missing, or is not what the step said it wrote.",
        [OutputRefused] = "An output of the step is not an ordinary file inside the step's outputs, or is named wrongly.",
        [OutputTooLarge] = "The step's outputs are larger, or more numerous, than a step may write.",
        [InputRefused] = "The step's inputs held a link, so the step was not started.",
        [InputMissing] = "An input of the step is no longer stored, so the step was not started.",
        [StoreFull] = "There is no room left on the server for builds, so the step was not started.",
        [ProjectStoreFull] = "This repository's builds have used all the space they may, and only its newest builds, its kept builds and the builds of its published releases are left, so the build was not started. Stop keeping a build, publish a newer release, or ask an administrator to raise the limit.",
        [RequirementRefused] = "The step needs a sandbox this server cannot hold it to, so it was not started.",
        [CapabilityMissing] = "Nothing on this server can run this kind of step.",
        [StepTypeUnknown] = "The build names a kind of step this version does not have.",
        [PlanInvalid] = "The build could not be planned because of an error in SilexGIS; the server's log has the details.",
        [TrialNeedsCompiler] = "A trial build needs a compiler, and this server has none that runs in a sandbox, so nothing was tried.",
        [JoinGone] = "The join was removed or changed while the build was starting, or may no longer be made, so it was not tried.",
        [JoinDoesNotFit] = "The changed files were made for other files than the commit holds; prepare the join again.",
        [InterruptedByUpgrade] = "The build was under way when SilexGIS was updated; build again.",
        [RunCancelled] = "The build was stopped before it finished.",
        [StepBusy] = "This step was stopped because another attempt of it may have been running. Run the build again.",
        [CompilerBusy] = "The compiler was busy for too long. The build was not started; run it again later.",

        // Running a step on another machine.
        [WorkerUnavailable] = "No worker took the step in time.",
        [WorkerLost] = "The worker that ran the step stopped answering.",
        [WorkerNotTrusted] = "No worker of this installation may receive this repository; an administrator can change that, or the build can run on this server's own compiler.",
        [NoWorkerLeft] = "The build workers that could run this step were withdrawn or switched off, or may not take it as they are set up now. An administrator can see why on the build workers' page; build again after that.",
        [WorkerRefused] = "The worker could not run the step.",

        // Running commands.
        [ShellImageUnknown] = "The build runs commands in an image this server does not offer.",
        [ShellNotAllowed] = "The build runs commands, and an administrator has not allowed this repository to.",
        [ShellStarter] = "The build runs commands, so somebody who may start this repository's builds has to start it by hand; a change of the branch alone does not.",
        [ShellUnavailable] = "The service that runs commands could not be reached.",
        [ShellFailed] = "The commands ended with an error; the step's log has what they printed.",
        [ShellOutputRefused] = "What the commands left was not used: it must be at least one ordinary file, with no links, plain names, and within the size a step may write.",
    };

    /// <summary>Every code that has a sentence of its own.</summary>
    public static IReadOnlyCollection<string> Codes => Sentences.Keys;

    /// <summary>The sentence for <paramref name="code"/>; a code with none gets the sentence of a step that failed.</summary>
    public static string For(string? code) =>
        code is not null && Sentences.TryGetValue(code, out var sentence) ? sentence : Sentences[StepFailed];
}

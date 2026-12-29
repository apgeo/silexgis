// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>One fixed sentence for every code a build's step or run can fail with.</summary>
public class PipelineFailureSentencesTests
{
    /// <summary>Every code that can reach a step or a run: kept from the first builds, of the pipeline file, and of running a step.</summary>
    public static TheoryData<string> Codes =>
    [
        "pipeline.git_auth", "pipeline.git_not_found", "pipeline.git_unreachable", "pipeline.git_timeout", "pipeline.git_failed",
        "pipeline.git_unavailable", "pipeline.branch_missing", "pipeline.repository_too_large", "pipeline.private_address",
        "pipeline.token_unreadable", "pipeline.unexpected",
        "survey_pipeline.source_missing", "survey_pipeline.source_invalid", "survey_pipeline.config_refused", "survey_pipeline.files_missing",
        "survey_pipeline.compile_failed", "survey_pipeline.output_missing", "survey_pipeline.store_failed", "survey_pipeline.archive_invalid",
        "survey_pipeline.archive_too_large", "survey_pipeline.compiler_unavailable", "survey_pipeline.unexpected",
        "pipeline.definition_invalid",
        "pipeline.file_not_regular", "pipeline.file_too_large", "pipeline.file_encoding", "pipeline.file_syntax",
        "pipeline.file_multiple_documents", "pipeline.file_directive", "pipeline.file_not_a_mapping", "pipeline.file_anchor",
        "pipeline.file_alias", "pipeline.file_tag", "pipeline.file_merge_key", "pipeline.file_duplicate_key", "pipeline.file_complex_key",
        "pipeline.file_too_deep", "pipeline.file_scalar_too_long", "pipeline.file_number_range", "pipeline.file_schema",
        "pipeline.file_version_unsupported", "pipeline.file_kind_unsupported", "pipeline.file_feature_unsupported", "pipeline.file_path",
        "pipeline.file_id_duplicate", "pipeline.file_export_unknown", "pipeline.file_export_duplicate",
        "pipeline.file_inputs_without_template", "pipeline.template_unknown", "pipeline.template_inputs_invalid",
        "pipeline.file_targets_too_many", "pipeline.file_own_exports_required", "pipeline.file_take_extension",
        "pipeline.file_publish_mismatch", "pipeline.file_overlay_not_plan", "pipeline.file_placement_unsupported",
        "pipeline.file_current_twice",
        "pipeline.file_endpoint_twice",
        "pipeline.step_failed", "pipeline.step_refused_input", "pipeline.step_timeout", "pipeline.step_lost", "pipeline.result_invalid",
        "pipeline.artefact_mismatch", "pipeline.output_refused", "pipeline.output_too_large", "pipeline.input_refused",
        "pipeline.input_missing", "pipeline.store_full", "pipeline.project_store_full", "pipeline.requirement_refused", "pipeline.capability_missing",
        "pipeline.step_type_unknown", "pipeline.plan_invalid", "pipeline.join_gone", "pipeline.join_does_not_fit",
        "pipeline.interrupted_by_upgrade",
        "pipeline.step_busy", "pipeline.compiler_busy",
        "pipeline.worker_unavailable", "pipeline.worker_lost", "pipeline.worker_not_trusted", "pipeline.no_worker_left", "pipeline.worker_refused",
    ];

    [Theory]
    [MemberData(nameof(Codes))]
    public void Every_code_that_can_reach_a_step_or_a_run_has_a_sentence_of_its_own(string code)
    {
        PipelineFailureSentences.Codes.ShouldContain(code);
        var sentence = PipelineFailureSentences.For(code);
        sentence.ShouldEndWith(".");
        if (code != PipelineFailureSentences.StepFailed)
        {
            sentence.ShouldNotBe(PipelineFailureSentences.For(PipelineFailureSentences.StepFailed));
        }
    }

    [Fact]
    public void A_code_with_no_sentence_gets_the_sentence_of_a_failed_step()
    {
        PipelineFailureSentences.For("club.something_else").ShouldBe(PipelineFailureSentences.For(PipelineFailureSentences.StepFailed));
        PipelineFailureSentences.For(null).ShouldBe(PipelineFailureSentences.For(PipelineFailureSentences.StepFailed));
    }

    [Fact]
    public void No_two_codes_share_a_sentence() =>
        PipelineFailureSentences.Codes.Select(PipelineFailureSentences.For).ShouldBeUnique();
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>Tries a build whose map was too large for its page again, at a smaller scale.</summary>
/// <param name="Scale">The scale to draw at, as 1 to this: a larger number than the build drew at.</param>
public sealed record TryPipelineScaleRequest(int Scale);

public sealed class TryPipelineScaleRequestValidator : AbstractValidator<TryPipelineScaleRequest>
{
    public TryPipelineScaleRequestValidator()
    {
        RuleFor(x => x.Scale)
            .Must(TrialScales.Allowed)
            .WithMessage($"Give the scale as a whole number from {SurveyUploadRunOptions.MinMapScale} to {SurveyUploadRunOptions.MaxMapScale}: 2000 draws at 1:2000.");
    }
}

/// <summary>
/// What taking a trial build's scale for good changes, and where. When the scale the repository is
/// built at comes from the link's settings, or from nowhere, the settings change; when it comes from
/// the repository's own files, the file and line to change, which SilexGIS does not write.
/// </summary>
/// <param name="Scale">The trial's scale, as 1 to this.</param>
/// <param name="Where">
/// <c>settings</c>: the link's settings give the scale, or nothing does; <c>pipeline-file</c>: the
/// repository's pipeline file decides the build; <c>layout</c>: the Therion configuration's own
/// layout gives the scale.
/// </param>
/// <param name="Path">The file to change, as a path of the repository; null for the settings.</param>
/// <param name="Line">The line to change, or to add after when <paramref name="Adds"/>, from 1; null when not known.</param>
/// <param name="Text">The line as it should read, such as <c>scale: 2000</c>; null for the settings.</param>
/// <param name="Adds">The line is added after <paramref name="Line"/> rather than replacing it.</param>
/// <param name="InSettings">Whether the scale can be taken into the link's settings: the repository has no pipeline file.</param>
/// <param name="CanEdit">Whether the caller may change the link's settings.</param>
public sealed record PipelineScaleChangeDto(
    int Scale, string Where, string? Path, int? Line, string? Text, bool Adds, bool InSettings, bool CanEdit);

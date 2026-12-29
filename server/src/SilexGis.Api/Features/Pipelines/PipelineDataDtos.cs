// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>What a linked repository's survey data stands at, per target.</summary>
/// <param name="Targets">Each target that publishes its survey's data, or did, in the targets' order.</param>
public sealed record PipelineDataDto(IReadOnlyList<TargetDataDto> Targets);

/// <summary>
/// One target's survey data: whether its reading was asked for and allowed, which kinds are read, and
/// how the last reading of its export went. Counts and states only — never a coordinate.
/// </summary>
/// <param name="TargetId">The target.</param>
/// <param name="Asked">The repository's own file asks for the reading and nobody allowed it yet: nothing is read.</param>
/// <param name="Allowed">Somebody allowed the reading; later readings need nothing more.</param>
/// <param name="Kinds">What is read for people to bind, of <c>persons</c>, <c>sessions</c>, <c>entrances</c>, <c>leads</c>.</param>
/// <param name="ExportStatus"><c>never</c>, <c>asked</c>, <c>queued</c>, <c>reading</c>, <c>ready</c> or <c>failed</c>.</param>
/// <param name="ErrorCode">Why the last reading failed; the evidence before it is kept.</param>
/// <param name="PublicationNumber">The publication whose export was read last; null when none, or the caller may not open it.</param>
/// <param name="ReadAt">When the export was last read.</param>
/// <param name="Surveys">Surveys the sessions read belong to.</param>
/// <param name="Sessions">Sessions read.</param>
/// <param name="People">Names the sessions give.</param>
/// <param name="HasModel">The target publishes a survey model.</param>
/// <param name="StationsFromOutput">The output of the model the station evidence was taken from.</param>
/// <param name="StationsModelGone">That model is no longer published.</param>
/// <param name="StationsOtherOutputs">The target's other published models, by output, the station evidence may be taken from instead.</param>
/// <param name="UnnamedStations">Flagged stations with no name of their own, left out.</param>
/// <param name="StationsReadAt">When the station evidence was taken.</param>
/// <param name="Refreshing">The station evidence is being taken again.</param>
/// <param name="Georeferenced">The target's survey is placed in a coordinate system.</param>
/// <param name="MayIncludeOtherSurveys">
/// The link has other targets, and no model's surveys filtered the sessions — none is published, or
/// its reading had not ended — so some may be of surveys outside this target.
/// </param>
/// <param name="LeftOut">Sessions of the export not kept: their surveys are not in this target's model, and the link has other targets.</param>
/// <param name="DrawnLeads">The leads drawn on the maps: <c>none</c> when the published release has no list of them, <c>waiting</c> until it is read, <c>read</c> or <c>failed</c>.</param>
/// <param name="DrawnLeadsError">Why that list could not be read; the leads of the one before it are kept.</param>
/// <param name="DrawnLeadsUnreadable">Lines of that list that could not be read and were left out.</param>
public sealed record TargetDataDto(
    string TargetId,
    bool Asked,
    bool Allowed,
    IReadOnlyList<string> Kinds,
    string ExportStatus,
    string? ErrorCode,
    int? PublicationNumber,
    DateTimeOffset? ReadAt,
    int Surveys,
    int Sessions,
    int People,
    bool HasModel,
    string? StationsFromOutput,
    bool StationsModelGone,
    IReadOnlyList<string> StationsOtherOutputs,
    int UnnamedStations,
    DateTimeOffset? StationsReadAt,
    bool Refreshing,
    bool Georeferenced,
    bool MayIncludeOtherSurveys,
    int LeftOut,
    string DrawnLeads,
    string? DrawnLeadsError,
    int DrawnLeadsUnreadable);

/// <summary>What a link's card shows of its survey data: counts, for its badge.</summary>
/// <param name="Asked">Targets whose reading the repository's file asks for and nobody allowed.</param>
/// <param name="Allowed">Targets whose reading is allowed.</param>
/// <param name="OpenItems">Names, sessions and stations of the survey that wait for a person.</param>
public sealed record PipelineDataSummaryDto(int Asked, int Allowed, int OpenItems);

/// <summary>Allows the reading of one target's survey data, as the repository's file asks.</summary>
/// <param name="Target">The target.</param>
public sealed record PipelineDataAllowRequest(string Target);

public sealed class PipelineDataAllowRequestValidator : AbstractValidator<PipelineDataAllowRequest>
{
    public PipelineDataAllowRequestValidator()
    {
        RuleFor(x => x.Target).NotEmpty().MaximumLength(40).Matches("^[a-z](?:-?[a-z0-9])*$")
            .WithMessage("Name the target by its id in the pipeline file.");
    }
}

/// <summary>What a link shows of its survey data, beside what it shows of its releases.</summary>
public sealed partial record PipelineProjectDto
{
    /// <summary>Its survey data, in counts; null when no target publishes or published any.</summary>
    public PipelineDataSummaryDto? Data { get; init; }
}

/// <summary>What the caller may do with the link's survey data.</summary>
public sealed partial record PipelineProjectRightsDto
{
    /// <summary>Allow the reading, read again, and bind or ignore what the survey gives: the right to change the link.</summary>
    public bool BindData { get; init; }
}

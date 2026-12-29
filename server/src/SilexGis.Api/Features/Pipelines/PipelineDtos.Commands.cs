// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Api.Common;

namespace SilexGis.Api.Features.Pipelines;

public sealed partial record PipelineProjectDto
{
    /// <summary>Whether the commands its pipeline file gives may run on this server.</summary>
    public PipelineCommandsDto? Commands { get; init; }
}

/// <summary>Whether a repository's own commands may run.</summary>
/// <param name="Allowed">A full administrator allowed them; off by default, and again when the repository or branch changes.</param>
/// <param name="By">Who allowed them; null while they are not allowed.</param>
/// <param name="At">When.</param>
/// <param name="CanSet">Whether the caller may change it: full administrators only.</param>
public sealed record PipelineCommandsDto(bool Allowed, PipelineOwnerDto? By, DateTimeOffset? At, bool CanSet);

/// <summary>Allows a repository's own commands, or stops allowing them.</summary>
/// <param name="Allowed">Whether they may run.</param>
/// <param name="Confirmed">
/// To allow them: true, saying that whoever can change the repository's files then decides what runs
/// in the sandbox. Ignored otherwise.
/// </param>
public sealed record PipelineCommandsRequest(bool Allowed, bool Confirmed = false);

public sealed class PipelineCommandsRequestValidator : AbstractValidator<PipelineCommandsRequest>
{
    public PipelineCommandsRequestValidator()
    {
        RuleFor(x => x.Confirmed)
            .Equal(true)
            .When(x => x.Allowed)
            .WithMessage("Allowing a repository's commands has to be confirmed.")
            .WithProblemCode(PipelineCommandEndpoints.ConfirmationRequiredCode);
    }
}

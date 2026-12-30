// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>Where a link to a repository on the installation's own git server fetches from.</summary>
public sealed partial record PipelineProjectDto
{
    /// <summary>The repository on the installation's own git server it builds; null for a repository at an address somebody typed.</summary>
    public PipelineHostedDto? Hosted { get; init; }
}

/// <summary>A repository on the installation's own git server, as a link that builds it shows it.</summary>
/// <param name="CloneUrl">Where people clone it from, with a token of their own.</param>
/// <param name="ProtectBranch">Whether nobody but SilexGIS may push the link's branch.</param>
/// <param name="Pushers">How many people are on the branch's push list besides SilexGIS.</param>
/// <param name="TagPublications">Whether each publication leaves a tag on its commit in the repository.</param>
public sealed record PipelineHostedDto(string Name, string CloneUrl, bool ProtectBranch, int Pushers, bool TagPublications);

/// <summary>A repository on the installation's own git server for a new link.</summary>
/// <param name="Name">The repository's name in the installation's organisation.</param>
/// <param name="Existing">The repository is already there, built by another link; otherwise it is made, empty.</param>
public sealed record PipelineHostedSourceRequest(string Name, bool Existing = false);

/// <summary>What the installation's own git server offers the dialog that links a repository.</summary>
/// <param name="Available">Whether a hosted repository may be made or attached now.</param>
/// <param name="ProposedName">
/// A repository name proposed from the link's name as the caller typed it (the route's <c>name</c>),
/// never from the cave's: people who can read the repository, and the installation's administrators,
/// see the name. Null when no name was given or nothing of it makes a valid name.
/// </param>
/// <param name="CloneUrlPrefix">
/// What every hosted repository's clone address starts with — the public address and the
/// organisation, ending in a slash: a repository's address is this, its name and <c>.git</c>.
/// </param>
/// <param name="Attachable">The hosted repositories of links the caller may change the source of.</param>
public sealed record PipelineGitServerOptionsDto(
    bool Available,
    string? PublicUrl,
    string CloneUrlPrefix,
    string? ProposedName,
    IReadOnlyList<PipelineAttachableRepositoryDto> Attachable);

/// <summary>A hosted repository a new link may build.</summary>
public sealed record PipelineAttachableRepositoryDto(string Name);

/// <summary>Who may push a hosted link's branch, and whether its publications are tagged.</summary>
/// <param name="ProtectBranch">True: SilexGIS alone. False: SilexGIS and the people who may change where the link fetches from. Left out, as it is.</param>
/// <param name="TagPublications">Whether each publication leaves a tag on its commit; left out, as it is.</param>
public sealed record PipelineDraftSettingsRequest(bool? ProtectBranch = null, bool? TagPublications = null);

public sealed class PipelineDraftSettingsRequestValidator : AbstractValidator<PipelineDraftSettingsRequest>
{
    public PipelineDraftSettingsRequestValidator()
    {
        RuleFor(x => x.ProtectBranch).Must(_ => true);
    }
}

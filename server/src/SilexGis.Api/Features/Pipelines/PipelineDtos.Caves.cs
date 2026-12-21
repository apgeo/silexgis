// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Api.Features.Pipelines;

/// <summary>Which cave a link hangs from, for a link listed on the page of a cave one of its targets is bound to.</summary>
public sealed partial record PipelineProjectDto
{
    /// <summary>The name of the link's own cave, whose page is where it is edited; null on an answer that shows no releases.</summary>
    public string? CaveName { get; init; }
}

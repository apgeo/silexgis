// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Api.Features.Pipelines;

public sealed partial record PipelineProjectDto
{
    /// <summary>
    /// How the outside addresses the link's definition names stand, counted; only for a caller who
    /// may change the link, and only when it names any.
    /// </summary>
    public PipelineWebhookCountsDto? Webhooks { get; init; }
}

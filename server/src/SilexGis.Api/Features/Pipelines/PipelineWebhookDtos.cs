// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The outside addresses a linked repository may tell, and what its newest definition names.
/// </summary>
/// <param name="Available">The addresses that admit this link: those a definition may name and be heard by.</param>
/// <param name="Named">Each key the newest definition names, after a build or after a publication, with its state.</param>
/// <param name="FromRepository">
/// Whether the newest definition is the repository's own file: the lists are then written there, and
/// the settings show them without changing them.
/// </param>
public sealed record LinkWebhooksDto(
    IReadOnlyList<AvailableEndpointDto> Available, IReadOnlyList<NamedEndpointDto> Named, bool FromRepository);

/// <summary>An outside address that admits a link, as the link's settings offer it.</summary>
/// <param name="Events">The kinds of event it takes.</param>
public sealed record AvailableEndpointDto(string Key, string Name, IReadOnlyList<string> Events);

/// <summary>A key a link's newest definition names, and what becomes of its events.</summary>
/// <param name="Kind"><c>build</c> or <c>publish</c>: which list names it.</param>
/// <param name="State">
/// <c>ok</c>; <c>asked</c> — named by the repository's file and not yet allowed; <c>paused</c>;
/// <c>protectedCave</c> — the link covers one, so nothing is sent; <c>unavailable</c> — no address
/// of that key admits the link, takes that kind of event and is switched on.
/// </param>
public sealed record NamedEndpointDto(string Kind, string Key, string State);

/// <summary>How the keys a link's definition names stand, counted, for whoever may change the link.</summary>
/// <param name="Named">Keys named, after a build and after a publication, each once.</param>
/// <param name="Asked">Named by the repository's file and not yet allowed.</param>
/// <param name="Unavailable">Named and not an address that admits the link here.</param>
public sealed record PipelineWebhookCountsDto(int Named, int Asked, int Unavailable);

/// <summary>An outside address, as administrators of the settings read it.</summary>
/// <param name="Host">The address's host, answered to every reader.</param>
/// <param name="HasPath">Whether the address has a path beyond <c>/</c>.</param>
/// <param name="HasQuery">Whether it has a query.</param>
/// <param name="Url">The whole address, only for a caller who may change the endpoint: a path or a query is often a credential.</param>
/// <param name="Scope"><c>club</c> or <c>installation</c>: whose repositories it admits.</param>
/// <param name="Active">Switched on by an administrator.</param>
/// <param name="PausedCode">Why it stopped by itself, until somebody resumes it.</param>
/// <param name="PreviousSecretInUse">Whether the secret before the last change still signs as well.</param>
public sealed record WebhookEndpointDto(
    Guid Id, string Key, string Name, string Host, bool HasPath, bool HasQuery, string? Url, IReadOnlyList<string> Events,
    string Scope, Guid? CavingGroupId, string? CavingGroupName, bool Active, string? PausedCode, DateTimeOffset? PausedSince,
    int ConsecutiveFailures, DateTimeOffset? LastSuccessAt, DateTimeOffset? LastFailureAt, bool PreviousSecretInUse,
    DateTimeOffset UpdatedAt);

/// <summary>An endpoint just made, and its signing secret — answered this once and never again.</summary>
public sealed record WebhookEndpointCreatedDto(WebhookEndpointDto Endpoint, string Secret);

/// <summary>An endpoint just changed; <paramref name="Secret"/> is its new secret when a change of host, port or scheme made one.</summary>
public sealed record WebhookEndpointChangedDto(WebhookEndpointDto Endpoint, string? Secret);

/// <summary>A new signing secret, answered this once.</summary>
public sealed record WebhookSecretDto(string Secret);

/// <summary>An outside address, as an administrator gives it.</summary>
/// <param name="Key">The id a pipeline file names it by: lower-case letters, digits and single hyphens.</param>
/// <param name="Url">An <c>https</c> address, without a user name, a password or a fragment.</param>
/// <param name="Events">The kinds of event it takes: <c>run.finished</c>, <c>release.published</c>.</param>
/// <param name="Scope"><c>club</c>, with <paramref name="CavingGroupId"/>, or <c>installation</c>, without.</param>
/// <param name="Active">Whether it is switched on; absent leaves it as it is, and makes a new one switched on.</param>
public sealed record WebhookEndpointRequest(
    string Key, string Name, string Url, IReadOnlyList<string> Events, string Scope, Guid? CavingGroupId, bool? Active);

public sealed class WebhookEndpointRequestValidator : AbstractValidator<WebhookEndpointRequest>
{
    public WebhookEndpointRequestValidator()
    {
        RuleFor(x => x.Key).Must(PipelineNames.IsName)
            .WithMessage("The id is lower-case letters, digits and single hyphens, starting with a letter, at most 40 characters.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Url).NotEmpty();
        RuleFor(x => x.Events).NotEmpty()
            .Must(e => e is null || e.All(t => PipelineEventTypes.Subscribable.Contains(t, StringComparer.Ordinal)))
            .WithMessage("The events are among: " + string.Join(", ", PipelineEventTypes.Subscribable) + ".");
        RuleFor(x => x.Scope).Must(s => s is WebhookScopes.Club or WebhookScopes.Installation)
            .WithMessage("The scope is 'club' or 'installation'.");
    }
}

/// <summary>The words of an endpoint's scope, as the routes give and take it.</summary>
public static class WebhookScopes
{
    public const string Club = "club";
    public const string Installation = "installation";
}

/// <summary>
/// One delivery of an event to an outside address, to read. The repository, and why the delivery was
/// withheld, only for a caller who may see that repository and place the caves it was judged by.
/// </summary>
public sealed record WebhookDeliveryDto(
    Guid Id, string EventType, DateTimeOffset CreatedAt, string Status, int Attempts, DateTimeOffset? NextAttemptAt,
    int? ResponseStatus, string? ErrorCode, Guid? ProjectId, string? ProjectName);

/// <summary>The check that was queued: its delivery's id.</summary>
public sealed record WebhookTestDto(Guid DeliveryId);

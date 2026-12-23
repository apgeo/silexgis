// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines.Events;

/// <summary>
/// Whether an outside address may be told about an event of a linked repository: the address is
/// there and switched on, takes events of that type, admits the repository by its scope, and no
/// cave the event is judged by has a protected location.
/// </summary>
/// <remarks>
/// <para>
/// Asked when an event is routed and again before every attempt to send it, with the facts as they
/// are then. A pause is not asked here: it is the router's to judge, so a delivery already waiting
/// its turn when the address pauses keeps its turn.
/// </para>
/// <para>
/// An address could be trusted with repositories of protected caves — the column exists — but
/// nothing offers it: <see cref="ProtectedCaveEndpointsOffered"/> holds the rule closed whatever the
/// column says, so that turning it on later is a decision about who may set it, and not a change of
/// what a message may be sent for.
/// </para>
/// </remarks>
public static class WebhookEndpointRules
{
    /// <summary>Whether any address may be told about a repository that covers a protected cave. It may not.</summary>
    public const bool ProtectedCaveEndpointsOffered = false;

    /// <summary>
    /// The shortest time between two checks of one address: a check is a signed request sent at
    /// once, and somebody who may send one must not be able to send them as fast as they can ask.
    /// </summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    /// <summary>Whether <paramref name="endpoint"/>'s scope admits <paramref name="link"/>: every repository, or the repositories of its one club.</summary>
    /// <remarks>A link bound to no club is admitted only by an address of the whole installation.</remarks>
    public static bool ScopeAdmits(PipelineWebhookEndpoint endpoint, PipelineProject link)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(link);
        return endpoint.Scope switch
        {
            PipelineWebhookScope.Installation => true,
            PipelineWebhookScope.Club => endpoint.CavingGroupId is { } club && link.CavingGroupId == club,
            _ => false,
        };
    }

    /// <summary>Whether <paramref name="endpoint"/> takes events of <paramref name="eventType"/>; a check is taken by every address.</summary>
    public static bool Takes(PipelineWebhookEndpoint endpoint, string eventType)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return eventType == PipelineEventTypes.Ping || endpoint.Events.Contains(eventType, StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether the address is, to this link, an address at all: there, switched on, taking the type
    /// and admitting the link by its scope. One that is not gets no delivery and is not named.
    /// </summary>
    public static bool Exists(PipelineWebhookEndpoint? endpoint, PipelineProject link, string eventType) =>
        endpoint is { Active: true } && Takes(endpoint, eventType) && ScopeAdmits(endpoint, link);

    /// <summary>Whether a delivery may go given whether a judged cave is protected; false whenever one is, while nothing offers otherwise.</summary>
    public static bool ProtectionAdmits(PipelineWebhookEndpoint endpoint, bool coversProtectedCave)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return !coversProtectedCave || (endpoint.ProtectedCaves && ProtectedCaveEndpointsOffered);
    }

    /// <summary>All four together: the address exists to the link and no judged cave is protected.</summary>
    public static bool Admits(PipelineWebhookEndpoint? endpoint, PipelineProject link, string eventType, bool coversProtectedCave) =>
        Exists(endpoint, link, eventType) && ProtectionAdmits(endpoint!, coversProtectedCave);
}

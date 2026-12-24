// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Which linked repositories an outside address may be told about.</summary>
public enum PipelineWebhookScope : short
{
    /// <summary>The repositories linked under one caving group.</summary>
    Club = 0,

    /// <summary>Every repository of the installation.</summary>
    Installation = 1,
}

/// <summary>
/// An outside address that linked repositories may tell about their builds and publications,
/// defined by an administrator of the installation's settings and named in a repository's
/// definition by its <see cref="Key"/> only. The address and its secret never appear in a
/// repository's file.
/// </summary>
/// <remarks>
/// <para>
/// A definition asks by naming the key; the address admits — one caving group's repositories or
/// all of them. An address that does not admit a repository is, to that repository, as if it did
/// not exist.
/// </para>
/// <para>
/// Kept out of the change history: it holds a secret. Its changes are audit rows written by hand
/// without either secret.
/// </para>
/// </remarks>
public class PipelineWebhookEndpoint : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The id a definition names; unique over the installation.</summary>
    public required string Key { get; set; }

    /// <summary>For people.</summary>
    public required string Name { get; set; }

    /// <summary>The <c>https</c> address, with no user name or password in it.</summary>
    public required string Url { get; set; }

    /// <summary>The signing secret, protected at rest with the installation's key ring.</summary>
    public required string ProtectedSecret { get; set; }

    /// <summary>The secret before the last change, while it still signs as well.</summary>
    public string? ProtectedPreviousSecret { get; set; }

    /// <summary>Until when the previous secret signs; set exactly when it is.</summary>
    public DateTimeOffset? PreviousSecretUntil { get; set; }

    /// <summary>The event types it takes.</summary>
    public string[] Events { get; set; } = ["release.published"];

    public PipelineWebhookScope Scope { get; set; } = PipelineWebhookScope.Club;

    /// <summary>The caving group whose repositories it admits; set exactly when the scope is a club.</summary>
    public Guid? CavingGroupId { get; set; }

    /// <summary>
    /// Whether it could be told about a repository that covers a cave whose location is protected.
    /// Nothing sets it; the rule that reads it is held off by a constant.
    /// </summary>
    public bool ProtectedCaves { get; set; }

    public bool Active { get; set; } = true;

    /// <summary>Why delivery stopped by itself; null while it has not.</summary>
    public string? PausedCode { get; set; }

    public DateTimeOffset? PausedSince { get; set; }

    /// <summary>Deliveries given up since the last one that arrived.</summary>
    public int ConsecutiveFailures { get; set; }

    public DateTimeOffset? LastSuccessAt { get; set; }

    public DateTimeOffset? LastFailureAt { get; set; }

    public Guid? CreatedBy { get; set; }

    public Guid? UpdatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

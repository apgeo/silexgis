// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// Keeps an outside address's signing secret unreadable at rest. It cannot be kept as a hash —
/// signing needs it — so it is protected with the application's own keys, kept where the web host
/// keeps them, which is why this is implemented there.
/// </summary>
/// <remarks>
/// The keys are a directory on disk: an installation restored without it can read none of the
/// secrets it protected, and every address then has to be given a new one.
/// </remarks>
public interface IWebhookSecretProtector
{
    string Protect(string secret);

    /// <summary>The secret, or null when the keys it was protected with are gone.</summary>
    string? Unprotect(string protectedSecret);
}

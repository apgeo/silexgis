// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>
/// Keeps a share's token unreadable at rest, so its address can be shown again to somebody who may
/// share now. The keys are the application's own, kept where the web host keeps them, which is why
/// this is implemented there. A public read never needs it: the token is looked up by its hash.
/// </summary>
public interface IPipelineShareTokenProtector
{
    string Protect(string token);

    /// <summary>The token, or null when the keys it was protected with are gone.</summary>
    string? Unprotect(string protectedToken);
}

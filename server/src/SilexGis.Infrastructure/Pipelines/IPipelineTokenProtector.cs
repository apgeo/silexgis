// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// Keeps a repository's read token unreadable at rest. The keys are the application's own, kept
/// where the web host keeps them, which is why this is implemented there.
/// </summary>
public interface IPipelineTokenProtector
{
    string Protect(string token);

    /// <summary>The token, or null when the keys it was protected with are gone.</summary>
    string? Unprotect(string protectedToken);
}

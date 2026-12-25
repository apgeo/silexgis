// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.CompilerServices;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A test that runs the real karstnet worker in its container, on a machine that says which image it
/// is: <c>SILEXGIS_TEST_KARSTNET</c> names it (built from <c>deploy/karstnet</c>). Elsewhere the test
/// is reported skipped. A named image that cannot be started is a failure, never a skip.
/// </summary>
public sealed class KarstnetFactAttribute : FactAttribute
{
    public const string Variable = "SILEXGIS_TEST_KARSTNET";

    public KarstnetFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (Image is null)
        {
            Skip = $"Needs the karstnet worker's image; name it in {Variable}.";
        }
    }

    /// <summary>The image these tests run, or null when none is named.</summary>
    public static string? Image =>
        Environment.GetEnvironmentVariable(Variable) is { } said && !string.IsNullOrWhiteSpace(said) ? said : null;
}

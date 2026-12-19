// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A link's settings as the simple form saves them: the shipped default template, with a Therion
/// configuration, at most a scale, and whether every commit is compiled. Tests that link a
/// repository and do not care how it is built send this as the request's <c>definition</c>.
/// </summary>
internal static class DefaultSettings
{
    public static JsonObject Document(string thconfig = "thconfig", int? scale = null, bool everyCommit = false)
    {
        var inputs = new JsonObject { ["thconfig"] = thconfig };
        if (scale is { } given)
        {
            inputs["scale"] = given;
        }

        if (everyCommit)
        {
            inputs["everyCommit"] = true;
        }

        return new JsonObject
        {
            ["version"] = PipelineDefinition.CurrentVersion,
            ["kind"] = PipelineDefinition.TherionProjectKind,
            ["extends"] = PipelineDefinition.DefaultTemplate,
            ["inputs"] = inputs,
        };
    }

    /// <summary>The same settings as JSON text, as a link stores them.</summary>
    public static string Json(string thconfig = "thconfig", int? scale = null, bool everyCommit = false) =>
        Document(thconfig, scale, everyCommit).ToJsonString();
}

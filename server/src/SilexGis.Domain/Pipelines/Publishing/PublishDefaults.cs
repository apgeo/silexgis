// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>
/// What publishing an output does when the pipeline file does not say, and the file's own
/// <c>publish</c> turned into the form a release records: where it goes, under what title, whether
/// a model asks for the cave's current mark, and how a plan is also laid on the map.
/// </summary>
/// <remarks>
/// <para>
/// An explicit <c>publish</c> always wins. Without one: the Loch model goes to the cave's survey
/// model and asks for the current mark; the Survex model goes to the survey model and does not; the
/// four drawings become documents; every other export of the catalogue is a download only, from
/// the release and from "latest". A file taken from the configuration's own exports becomes a
/// document when it is a PDF or an SVG, and a download otherwise — a KML included: a vector layer is
/// made only when the file asks for one.
/// </para>
/// <para>
/// The file names a model's destination <c>survey-model</c>; a release records it as <c>model</c>,
/// the name of the slot it is written through. A plan laid on the map stays a document, with the
/// sheet's placement beside it; a placement the file does not give is by hand.
/// </para>
/// </remarks>
public static class PublishDefaults
{
    /// <summary>The file's <c>to</c>: a download only.</summary>
    public const string None = "none";

    /// <summary>The file's <c>to</c> for a model.</summary>
    public const string SurveyModel = "survey-model";

    /// <summary>The file's <c>to</c>, and a release's, for a document.</summary>
    public const string Document = "document";

    /// <summary>The file's <c>to</c>, and a release's, for a vector layer.</summary>
    public const string VectorLayer = "vector-layer";

    /// <summary>
    /// The file's <c>to</c>, and a release's, for the SQL export read as the survey's data: to the
    /// publication it is a download, and it queues the reading of what the survey says.
    /// </summary>
    public const string Data = "data";

    /// <summary>A release's <c>to</c> for a model.</summary>
    public const string Model = "model";

    /// <summary>The one kind of overlay: a map sheet.</summary>
    public const string MapSheet = "map-sheet";

    /// <summary>A sheet placed by hand, once, and kept where it was put.</summary>
    public const string PlacementManual = "manual";

    /// <summary>
    /// A sheet placed by the survey's bounding box: a word the file may say, which is refused by name
    /// because it is not built (see <see cref="Geo.GeoreferencedMapPlacementSupport.BboxBuilt"/>).
    /// </summary>
    public const string PlacementBbox = "bbox";

    /// <summary>The <c>to</c> values a pipeline file may give.</summary>
    public static IReadOnlyList<string> FileDestinations { get; } = [None, SurveyModel, Document, VectorLayer, Data];

    /// <summary>What publishing <paramref name="output"/> does: the file's own <c>publish</c> when it gives one, else the default.</summary>
    public static OutputPublish For(PipelineOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Publish is { } given ? Resolved(given) : Default(output);
    }

    /// <summary>Whether the output is read as the survey's data once it is published.</summary>
    public static bool IsData(OutputPublish publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        return publish.To == Data;
    }

    /// <summary>Whether publishing does anything with the output beyond offering it as a download.</summary>
    public static bool IsAction(OutputPublish publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        return publish.To is not (None or Data);
    }

    /// <summary>The file's <c>publish</c> in the form a release records.</summary>
    public static OutputPublish Resolved(PipelineOutputPublish given)
    {
        ArgumentNullException.ThrowIfNull(given);
        var to = given.To == SurveyModel ? Model : given.To;
        return new OutputPublish(
            to,
            given.Title,
            to == Model && given.Current == true,
            given.Overlay is { } overlay ? overlay.Placement ?? PlacementManual : null)
        {
            Bind = to == Data ? (given.Bind ?? PipelineDataBind.All).Resolved() : null,
        };
    }

    private static OutputPublish Default(PipelineOutput output)
    {
        if (output.Export is { } export)
        {
            return export switch
            {
                "lox" => new OutputPublish(Model, Current: true),
                "3d" => new OutputPublish(Model),
                "plan-pdf" or "extended-pdf" or "plan-svg" or "extended-svg" => new OutputPublish(Document),
                _ => new OutputPublish(None),
            };
        }

        return Extension(output.FromThconfig) is ".pdf" or ".svg" ? new OutputPublish(Document) : new OutputPublish(None);
    }

    /// <summary>The file extension of a taken path, lower case with its dot; empty for none.</summary>
    public static string Extension(string? path)
    {
        if (path is null)
        {
            return "";
        }

        var name = path[(path.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? "" : name[dot..].ToLowerInvariant();
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>A release as publishing reads it: the planner's manifest, the rows it was read from, and what each target asks of its cave's record.</summary>
/// <param name="Manifest">The planner's view of the release.</param>
/// <param name="Outputs">The manifest's rows, in the order they were recorded.</param>
/// <param name="CaveRecord">Per target, which figures of the cave's record it writes.</param>
public sealed record ReadRelease(
    ReleaseManifest Manifest,
    IReadOnlyList<PipelineReleaseOutput> Outputs,
    IReadOnlyDictionary<string, CaveRecordAsk> CaveRecord);

/// <summary>Reads a release's rows into what the publication planner decides from.</summary>
/// <remarks>
/// The release's documents are written once, by the build that recorded it: <c>figures</c> holds per
/// target <c>lengthM</c>, <c>depthM</c>, <c>georeferenced</c> and — when the target's definition asks
/// it — <c>caveRecord</c> with <c>length</c> and <c>depth</c> each <c>keep</c> or <c>update</c>;
/// <c>missing</c> is a list of <c>{ target, output }</c>; each output's <c>publish</c> is
/// <c>{ to, title, current, placement }</c>. A member left out reads as its default.
/// </remarks>
public static class ReleaseManifests
{
    public static async Task<ReadRelease> LoadAsync(SilexGisDbContext db, PipelineRelease release, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(release);

        // Version 7 ids: their order is the order the rows were recorded in, which is the manifest's.
        var outputs = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id && o.Part == 0)
            .OrderBy(o => o.Id)
            .ToListAsync(ct);
        var manifestOutputs = outputs
            .Select(o => new ManifestOutput(o.TargetId, o.OutputId, o.Export, o.Path, o.Sha256, o.SizeBytes, PublishOf(o.Publish)))
            .ToList();

        var figures = new Dictionary<string, TargetFigures>(StringComparer.Ordinal);
        var asks = new Dictionary<string, CaveRecordAsk>(StringComparer.Ordinal);
        using (var document = Parse(release.Figures))
        {
            if (document?.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var target in document.RootElement.EnumerateObject())
                {
                    var value = target.Value;
                    figures[target.Name] = new TargetFigures(Number(value, "lengthM"), Number(value, "depthM"), Flag(value, "georeferenced"));
                    if (value.ValueKind == JsonValueKind.Object
                        && value.TryGetProperty("caveRecord", out var record)
                        && record.ValueKind == JsonValueKind.Object)
                    {
                        asks[target.Name] = new CaveRecordAsk(Text(record, "length") == "update", Text(record, "depth") == "update");
                    }
                }
            }
        }

        var missing = new List<MissingOutput>();
        using (var document = Parse(release.Missing))
        {
            if (document?.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (Text(item, "target") is { } target && Text(item, "output") is { } output)
                    {
                        missing.Add(new MissingOutput(target, output));
                    }
                }
            }
        }

        var targets = manifestOutputs.Select(o => o.TargetId)
            .Concat(figures.Keys.Order(StringComparer.Ordinal))
            .Concat(missing.Select(m => m.TargetId))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return new ReadRelease(
            new ReleaseManifest(release.Number, targets, manifestOutputs, missing, figures, release.ArchiveOnly),
            outputs,
            asks);
    }

    /// <summary>What the definition asked of an output, as the release recorded it.</summary>
    public static OutputPublish PublishOf(string? publish)
    {
        using var document = Parse(publish);
        if (document?.RootElement.ValueKind != JsonValueKind.Object)
        {
            return new OutputPublish("none");
        }

        var root = document.RootElement;
        PipelineDataBind? bind = null;
        if (root.TryGetProperty("bind", out var given) && given.ValueKind == JsonValueKind.Object)
        {
            bind = new PipelineDataBind(Text(given, "persons"), Text(given, "sessions"), Text(given, "entrances"), Text(given, "leads")).Resolved();
        }

        return new OutputPublish(Text(root, "to") ?? "none", Text(root, "title"), Flag(root, "current"), Text(root, "placement")) { Bind = bind };
    }

    private static JsonDocument? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}

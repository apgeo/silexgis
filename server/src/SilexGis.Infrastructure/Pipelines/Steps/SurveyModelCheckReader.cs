// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary><c>quality.survey-model</c>: the legs of no length, the longest leg and the legs without passage dimensions of the model a compile made.</summary>
/// <remarks>
/// Therion's own model is read before Survex's, which carries no dimensions leg by leg: with only
/// that one, how many legs lack them is left out, and a check asking for it is not made. A shot to
/// the wall and a leg on the surface are no legs here, as in a release's length.
/// </remarks>
public sealed class SurveyModelCheckReader(PipelineArtefactStore store) : ICheckReader
{
    public string Check => PipelineChecks.SurveyModel;

    public async Task<CheckMeasure> MeasureAsync(IReadOnlyList<PipelineArtefact> compiled, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        var reason = CheckMeasure.Unreadable;
        foreach (var file in compiled
                     .Where(a => a.Port == "outputs" && PublishDefaults.Extension(a.Path) is ".lox" or ".3d")
                     .OrderBy(a => PublishDefaults.Extension(a.Path) == ".lox" ? 0 : 1)
                     .ThenBy(a => a.Path, StringComparer.Ordinal))
        {
            if (!PipelineArtefactStore.IsBlobName(file.Sha256))
            {
                continue;
            }

            if (file.SizeBytes > ReleaseRecordStep.MaxModelBytes)
            {
                reason = CheckMeasure.TooLarge;
                continue;
            }

            try
            {
                await using var stream = store.OpenRead(file.Sha256);
                using var bytes = new MemoryStream((int)file.SizeBytes);
                await stream.CopyToAsync(bytes, ct);
                var model = CaveModelReader.Read(bytes.ToArray(), Path.GetFileName(file.Path));

                // An extended elevation is a drawing: its lengths are not the survey's.
                if (!model.IsExtendedElevation)
                {
                    return Measure(model);
                }
            }
            catch (Exception e) when (e is CaveFileFormatException or IOException)
            {
                // The next model, if there is one, may still be read.
            }
        }

        return CheckMeasure.Not(reason);
    }

    /// <summary>What <paramref name="model"/> shows, by kind.</summary>
    public static CheckMeasure Measure(CaveModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        int zero = 0, bare = 0;
        double longest = 0;
        foreach (var shot in SurveyWallShots.Flagged(model).Shots)
        {
            if ((shot.Flags & (CaveShotFlags.Surface | CaveShotFlags.Splay)) != 0)
            {
                continue;
            }

            var (from, to) = (shot.FromPosition, shot.ToPosition);
            var (dx, dy, dz) = (to.X - from.X, to.Y - from.Y, to.Z - from.Z);
            var length = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
            if (!double.IsFinite(length))
            {
                return CheckMeasure.Not(CheckMeasure.Unreadable);
            }

            // Written to the millimetre at best: a leg shorter than half of one has no length.
            zero += length < 0.0005 ? 1 : 0;
            longest = Math.Max(longest, length);
            bare += (shot.Flags & CaveShotFlags.NotLrud) != 0 || (!Given(shot.FromLrud) && !Given(shot.ToLrud)) ? 1 : 0;
        }

        var counts = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            [PipelineChecks.ZeroLength] = zero,
            [PipelineChecks.LongestLeg] = Math.Round(longest, 2),
        };
        if (model.SourceFormat == CaveSourceFormat.Lox)
        {
            counts[PipelineChecks.NoDimensions] = bare;
        }

        return new CheckMeasure(counts);
    }

    /// <summary>Whether a station has any passage dimension: the format writes one not measured as less than zero.</summary>
    private static bool Given(CaveLrud? lrud) => lrud is { } d && (d.Left > 0 || d.Right > 0 || d.Up > 0 || d.Down > 0);
}

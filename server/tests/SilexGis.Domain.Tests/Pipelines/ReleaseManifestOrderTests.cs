// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>A release's manifest is read back by its rows' ids, so the ids have to keep its order.</summary>
public sealed class ReleaseManifestOrderTests
{
    [Fact]
    public void Rows_recorded_in_one_moment_sort_in_the_order_they_were_given()
    {
        var names = Enumerable.Range(0, 50).Select(i => $"output-{i:00}").ToList();

        var rows = PipelineReleaseOutput.InOrder(
            names.Select(name => new PipelineReleaseOutput { TargetId = "main", OutputId = name, Path = name, Sha256 = "0" }),
            DateTimeOffset.UnixEpoch.AddYears(56));

        // As the database compares them: by their bytes, which is how they are written out.
        rows.OrderBy(r => r.Id.ToString(), StringComparer.Ordinal).Select(r => r.OutputId).ShouldBe(names);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Geo;

namespace SilexGis.Domain.Tests;

/// <summary>
/// What a pipeline file may ask for as a map sheet's placement. Placing by the build's bounding box
/// is not built — its corners are the stations' extremes, not the page's — so a file asking for it is
/// refused with a stable code rather than published into a sheet placed in the wrong spot.
/// </summary>
public class GeoreferencedMapPlacementSupportTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("manual")]
    public void A_sheet_placed_by_its_own_georeferencing_or_by_hand_is_accepted(string? placement) =>
        GeoreferencedMapPlacementSupport.Accepts(placement).ShouldBeTrue();

    [Theory]
    [InlineData("bbox")]
    [InlineData("Manual")]
    [InlineData("corners")]
    [InlineData("")]
    public void A_bounding_box_placement_and_anything_unknown_are_refused(string placement) =>
        GeoreferencedMapPlacementSupport.Accepts(placement).ShouldBeFalse();

    [Fact]
    public void The_bounding_box_placement_is_not_built_and_its_refusal_has_a_stable_code()
    {
        GeoreferencedMapPlacementSupport.BboxBuilt.ShouldBeFalse();
        GeoreferencedMapPlacementSupport.UnsupportedCode.ShouldBe("pipeline.file_placement_unsupported");
    }
}

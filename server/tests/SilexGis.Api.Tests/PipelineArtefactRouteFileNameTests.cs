// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Api.Features.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>The name a build's file is downloaded under, worked out from the name the build gave it.</summary>
public sealed class PipelineArtefactRouteFileNameTests
{
    [Theory]
    [InlineData("files/cave.pdf", "cave.pdf")]
    [InlineData("cave.pdf", "cave.pdf")]
    [InlineData("files\\sub\\cave.pdf", "cave.pdf")]
    [InlineData("files/sub\\cave.pdf", "cave.pdf")]
    [InlineData("files/a\"b.pdf", "a_b.pdf")]
    [InlineData("files/a\r\nb.pdf", "a__b.pdf")]
    [InlineData("files/a\tb\u0000.pdf", "a_b_.pdf")]
    [InlineData("files/a\u0085b.pdf", "a_b.pdf")]
    [InlineData("files/cave\u202Efdp.exe", "cave_fdp.exe")]
    [InlineData("files/\u200E\u200F\u061C\u202A\u202B\u202C\u202D\u2066\u2067\u2068\u2069x", "___________x")]
    [InlineData("files/peșteră Ș.pdf", "peșteră Ș.pdf")]
    [InlineData("files/", "file")]
    [InlineData("files/   ", "file")]
    [InlineData("", "file")]
    public void A_name_is_its_last_segment_with_nothing_that_could_split_a_header_or_turn_text_around(string path, string expected) =>
        PipelineRunEndpoints.FileNameOf(path).ShouldBe(expected);
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The tag a publication leaves in its repository: its name, what it says, and when it is tried again.</summary>
public class PublicationTagsTests
{
    private static readonly Guid Link = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private static readonly Guid OtherLink = Guid.Parse("00000000-0000-7000-8000-000000000002");

    [Fact]
    public void The_name_is_the_links_key_and_the_publications_number_and_gives_neither_id_away()
    {
        var name = PublicationTags.NameOf(Link, 7);

        name.ShouldMatch("^silexgis/live/[0-9a-f]{8}/00007$");
        name.ShouldBe(PublicationTags.NameOf(Link, 7));
        name.ShouldNotContain(Link.ToString("N")[..8]);
        name.ShouldNotContain(Link.ToString("N")[^8..]);
        PublicationTags.NameOf(OtherLink, 7).ShouldNotBe(name, "two links of one repository number their publications apart");
        string.CompareOrdinal(PublicationTags.NameOf(Link, 9), PublicationTags.NameOf(Link, 10)).ShouldBeLessThan(0);
    }

    [Fact]
    public void The_message_holds_numbers_a_kind_and_a_time_and_nothing_else()
    {
        var at = new DateTimeOffset(2026, 5, 4, 13, 2, 1, TimeSpan.FromHours(3));

        PublicationTags.MessageOf(12, 7, PipelinePublicationKind.Publish, at)
            .ShouldBe("Published by SilexGIS\n\nrelease: 12\npublication: 7\nkind: publish\ntime: 2026-05-04T10:02:01Z\n");
        PublicationTags.MessageOf(11, 8, PipelinePublicationKind.Rollback, at).ShouldContain("kind: rollback\n");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(7, 60)]
    [InlineData(500, 60)]
    public void Each_retry_waits_twice_as_long_up_to_an_hour(int retry, int minutes) =>
        PublicationTags.DelayBefore(retry).ShouldBe(TimeSpan.FromMinutes(minutes));
}

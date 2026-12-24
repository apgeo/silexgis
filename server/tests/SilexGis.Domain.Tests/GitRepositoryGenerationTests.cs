// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The number a hosted repository carries on the git server, and what a difference from its row's
/// says: only the server ahead shows a database older than the git data.
/// </summary>
public class GitRepositoryGenerationTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(987654321012345678L)]
    public void A_number_written_is_the_number_read(long generation) =>
        GitRepositoryGeneration.Read(GitRepositoryGeneration.Describe(generation)).ShouldBe(generation);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("An invented description somebody wrote by hand")]
    [InlineData("silexgis-generation:")]
    [InlineData("silexgis-generation:-3")]
    [InlineData("silexgis-generation:+3")]
    [InlineData("silexgis-generation: 3")]
    [InlineData("silexgis-generation:3 and more")]
    [InlineData("silexgis-generation:1234567890123456789")]
    [InlineData("SILEXGIS-GENERATION:3")]
    public void A_description_that_is_not_exactly_a_number_carries_none(string? description) =>
        GitRepositoryGeneration.Read(description).ShouldBeNull();

    [Fact]
    public void Only_the_server_ahead_shows_an_older_database()
    {
        GitRepositoryGeneration.DatabaseIsOlder(4, 5).ShouldBeTrue();
        GitRepositoryGeneration.DatabaseIsOlder(5, 5).ShouldBeFalse();
        GitRepositoryGeneration.DatabaseIsOlder(6, 5).ShouldBeFalse("the git data is older: the database knows at least what it holds");
        GitRepositoryGeneration.DatabaseIsOlder(6, null).ShouldBeFalse("a server that carries no number shows nothing");
    }

    [Fact]
    public void A_release_writes_past_both_sides()
    {
        GitRepositoryGeneration.Released(4, 9).ShouldBe(10);
        GitRepositoryGeneration.Released(9, 4).ShouldBe(10);
        GitRepositoryGeneration.Released(3, null).ShouldBe(4);
    }

    [Fact]
    public void A_negative_number_is_never_written() =>
        Should.Throw<ArgumentOutOfRangeException>(() => GitRepositoryGeneration.Describe(-1));
}

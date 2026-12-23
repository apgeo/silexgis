// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Domain.Tests;

public sealed class GitServerAccessDesiredTests
{
    private static readonly Guid First = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Second = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    private static readonly GitLinkStanding Reader = new(See: true, Logs: true, EditSource: false, Draft: false);
    private static readonly GitLinkStanding Writer = new(See: true, Logs: true, EditSource: true, Draft: false);

    [Fact]
    public void One_link_a_reader_reads_and_a_source_editor_writes()
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false)],
            [Account(1, (First, Reader)), Account(2, (First, Writer))]);

        desired.Levels[1].ShouldBe(GitCollaboration.Read);
        desired.Levels[2].ShouldBe(GitCollaboration.Write);
        desired.PushLists["main"].ShouldBe([2L]);
    }

    [Fact]
    public void Two_links_with_different_readers_let_in_only_who_reads_both()
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false), new(Second, "main", false)],
            [Account(1, (First, Reader)), Account(2, (First, Reader), (Second, Reader)), Account(3, (Second, Writer))]);

        desired.Levels[1].ShouldBe(GitCollaboration.None);
        desired.Levels[2].ShouldBe(GitCollaboration.Read);
        desired.Levels[3].ShouldBe(GitCollaboration.None);
    }

    [Fact]
    public void A_person_who_does_not_place_every_cave_of_the_set_is_let_in_nowhere()
    {
        // The set holds a cave no link covers any more: whoever does not place it is out, whatever
        // they hold on the links.
        var desired = GitServerAccess.Desired(
            [new(First, "main", false)],
            [Account(1, places: false, (First, Writer))]);

        desired.Levels[1].ShouldBe(GitCollaboration.None);
        desired.PushLists["main"].ShouldBeEmpty();
    }

    [Fact]
    public void See_without_Logs_is_not_a_reader()
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false)],
            [Account(1, (First, new GitLinkStanding(true, false, true, false)))]);

        desired.Levels[1].ShouldBe(GitCollaboration.None);
    }

    [Theory]
    [InlineData(GitAccountState.Closing)]
    [InlineData(GitAccountState.Pending)]
    public void A_closing_or_pending_account_is_let_in_nowhere(GitAccountState state)
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false)],
            [Account(1, (First, Writer)) with { State = state }]);

        desired.Levels[1].ShouldBe(GitCollaboration.None);
        desired.PushLists["main"].ShouldBeEmpty();
    }

    [Fact]
    public void A_suspended_account_keeps_its_level_and_a_closed_one_loses_it()
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false)],
            [
                Account(1, (First, Writer)) with { Standing = GitAccountStanding.Suspended },
                Account(2, (First, Writer)) with { Standing = GitAccountStanding.Closed },
            ]);

        desired.Levels[1].ShouldBe(GitCollaboration.Write);
        desired.Levels[2].ShouldBe(GitCollaboration.None);
    }

    [Fact]
    public void Draft_on_one_link_is_enough_to_write()
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false), new(Second, "work", false)],
            [Account(1, (First, Reader), (Second, new GitLinkStanding(true, true, false, true)))]);

        desired.Levels[1].ShouldBe(GitCollaboration.Write);

        // Draft does not put anybody on a push list: only the right to change the source does.
        desired.PushLists["main"].ShouldBeEmpty();
        desired.PushLists["work"].ShouldBeEmpty();
    }

    [Fact]
    public void Nobody_is_given_nothing_and_a_repository_no_link_uses_lets_nobody_in()
    {
        GitServerAccess.Desired([new(First, "main", false)], []).Levels.ShouldBeEmpty();

        var unused = GitServerAccess.Desired([], [Account(1, (First, Writer))]);
        unused.Levels[1].ShouldBe(GitCollaboration.None);
        unused.PushLists.ShouldBeEmpty();
    }

    [Fact]
    public void A_writer_without_the_right_to_change_a_link_s_source_is_not_on_its_branch_s_list()
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false), new(Second, "other", false)],
            [Account(1, (First, Writer), (Second, Reader)), Account(2, (First, Reader), (Second, Writer))]);

        desired.Levels[1].ShouldBe(GitCollaboration.Write);
        desired.Levels[2].ShouldBe(GitCollaboration.Write);
        desired.PushLists["main"].ShouldBe([1L]);
        desired.PushLists["other"].ShouldBe([2L]);
    }

    [Fact]
    public void Two_links_on_one_branch_give_the_intersection()
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false), new(Second, "main", false)],
            [Account(1, (First, Writer), (Second, Reader)), Account(2, (First, Writer), (Second, Writer))]);

        desired.PushLists.Keys.ShouldBe(["main"]);
        desired.PushLists["main"].ShouldBe([2L]);
    }

    [Fact]
    public void Only_SilexGIS_on_any_link_of_a_branch_leaves_its_list_empty()
    {
        var desired = GitServerAccess.Desired(
            [new(First, "main", false), new(Second, "main", true)],
            [Account(1, (First, Writer), (Second, Writer))]);

        desired.Levels[1].ShouldBe(GitCollaboration.Write);
        desired.PushLists["main"].ShouldBeEmpty();
    }

    private static GitAccessCandidate Account(long id, params (Guid Link, GitLinkStanding Standing)[] links) =>
        Account(id, places: true, links);

    private static GitAccessCandidate Account(long id, bool places, params (Guid Link, GitLinkStanding Standing)[] links) =>
        new(id, GitAccountState.Active, GitAccountStanding.Open, places, links.ToDictionary(l => l.Link, l => l.Standing));
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Settings;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The list of groups new accounts join is one line of text wherever it is kept, written by a
/// person in a settings file or by the application: both must come out as the same clean names.
/// </summary>
public class NewAccountSettingsTests
{
    [Theory]
    [InlineData("", new string[0])]
    [InlineData(" , ,", new string[0])]
    [InlineData("editors", new[] { "editors" })]
    [InlineData(" Editors, reviewers,editors ,", new[] { "editors", "reviewers" })]
    public void The_line_reads_as_clean_names_each_once(string line, string[] expected) =>
        new NewAccountSettings { DefaultPermissionGroups = line }.GroupSlugs().ShouldBe(expected);

    [Fact]
    public void What_is_joined_reads_back_as_itself()
    {
        NewAccountSettings.Joining(["editors", "reviewers"]).GroupSlugs().ShouldBe(["editors", "reviewers"]);
        NewAccountSettings.Joining([]).GroupSlugs().ShouldBeEmpty();
    }
}

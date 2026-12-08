// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Text;
using Shouldly;
using SilexGis.Domain.TestData;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The awkward rows a run lays over its tidy ones, and the TopoDroid archive a survey upload
/// carries — both deterministic, and the awkward rows only when asked for.
/// </summary>
public class TestDataRealismTests
{
    private static readonly TestDataProfile Small = TestDataProfiles.Small;

    [Fact]
    public void Edge_cases_lay_a_long_name_a_long_description_an_empty_cave_an_awkward_caver_and_an_emoji_title_over_the_plan()
    {
        var plan = TestDataPlanner.Plan(Small);

        plan.Caves[0].Name.Length.ShouldBe(TestDataEdgeCases.LongestName);
        plan.Caves[0].Name.ShouldStartWith("Peștera cu Numele Cel Mai Lung");
        plan.Caves[1].Description.Length.ShouldBeGreaterThan(30_000);
        plan.Caves[1].Description.ShouldContain("ă â î ș ț");
        plan.Caves[2].Valley.ShouldBeNull();
        plan.Caves[2].ClosestAddress.ShouldBeNull();
        plan.People.Cavers.Count(c => c.FullName == TestDataEdgeCases.AwkwardCaverName && c.Account is null).ShouldBe(1);
        plan.Activity.Trips.Count(t => t.Title == TestDataEdgeCases.EmojiTitle && !t.Future).ShouldBe(1);

        TestDataPlanner.Plan(Small).Caves.Select(c => c.Name).ShouldBe(plan.Caves.Select(c => c.Name));
    }

    [Fact]
    public void Without_edge_cases_the_plan_is_left_tidy()
    {
        var plan = TestDataPlanner.Plan(Small with { Realism = new TestDataRealismProfile { EdgeCases = false } });

        plan.Caves.ShouldAllBe(c => c.Name.Length < 80);
        plan.People.Cavers.ShouldNotContain(c => c.FullName == TestDataEdgeCases.AwkwardCaverName);
        plan.Activity.Trips.ShouldNotContain(t => t.Title == TestDataEdgeCases.EmojiTitle);
    }

    [Fact]
    public void A_topodroid_archive_holds_the_manifest_a_shot_per_leg_and_the_entrance_as_its_fixed_point()
    {
        var network = TestDataPlanner.Plan(Small).Caves.First(c => c.Network is not null).Network!;

        var bytes = TestDataTopoDroid.Archive(network, "Peștera Ursului", "Peștera Ursului", ["Ion A.", "Maria B."], 22.5, 46.7, 640);
        var again = TestDataTopoDroid.Archive(network, "Peștera Ursului", "Peștera Ursului", ["Ion A.", "Maria B."], 22.5, 46.7, 640);

        bytes.ShouldBe(again);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        zip.Entries.Select(e => e.FullName).Take(2).ShouldBe(["manifest", "survey.sql"]);
        var manifest = Read(zip, "manifest").Split('\n');
        manifest[0].ShouldBe(TestDataTopoDroid.AppVersion);
        manifest[1].ShouldBe(TestDataTopoDroid.DatabaseVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        manifest[2].ShouldBe(TestDataTherion.Keyword("Peștera Ursului"));
        var sql = Read(zip, "survey.sql");
        sql.Split('\n').Count(l => l.StartsWith("INSERT into shots", StringComparison.Ordinal)).ShouldBe(network.Legs.Count);
        sql.Split('\n').Count(l => l.StartsWith("INSERT into fixeds", StringComparison.Ordinal)).ShouldBe(1);
        sql.ShouldContain("22.5000000, 46.7000000");
    }

    private static string Read(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

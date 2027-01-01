// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Filters;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Filters;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Filters;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// A plan a linked repository publishes for an open cave while it covers one whose location is protected,
/// as a document and as a map sheet: made like any other, and shown only to people who may see exactly
/// where every cave it may draw is. For everybody else it does not exist, on any path that could tell of
/// it, whatever its audience — a member of the club, an editor who reads every document, an account that
/// reads the open cave it hangs on, a visitor. The document that keeps a sheet's files goes with the sheet.
/// </summary>
/// <remarks>
/// Each question is asked of both kinds, and beside each thing stands one of a repository of the open cave
/// alone, so that each path is seen to answer. Releases are written into the tables; publications go
/// through the route and their job, with the real writers. Every account, cave and file is invented.
/// </remarks>
[Collection(RasterScratchCollection.Name)]
public sealed class ProtectedCaveDrawingTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Plan = "document";
    private const string Sheet = "map-sheet";
    private const string Places = "read, write, share, viewExactLocation";
    private const string WorldBbox = "-180,-90,180,90";

    /// <summary>The commit every release here is of.</summary>
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private static readonly string[] ShutOut = ["member", "editor", "outsider"];
    private static readonly string[] LetIn = ["publisher", "owner", "placer"];

    private readonly string tag = Guid.NewGuid().ToString("N")[..8];
    private PipelineRightsWorld world = null!;
    private Guid openCave;
    private Guid hiddenCave;
    private Guid linkId;
    private Guid otherLink;

    /// <summary>The withheld thing's name, which is its output's too, and the contrast's.</summary>
    private string Hidden => $"hidden{tag}";

    private string Open => $"plain{tag}";

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString,
            configure: services => services.PostConfigure<PipelineOptions>(o => o.PublishEveryBuildOffered = true),
            settings: new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "true" });
        await world.AddAsync("publisher", GlobalRoles.Editor);
        await world.AddAsync("placer", GlobalRoles.Viewer);
        await world.AddAsync("member", GlobalRoles.Viewer);
        await world.EnrolAsync("member");
        await world.AddAsync("editor", GlobalRoles.Editor);
        await world.AddAsync("outsider", GlobalRoles.Viewer);
        openCave = await world.CreateCaveAsync();
        hiddenCave = await ProtectedCaveAsync();
        await LetInAsync(hiddenCave);
        linkId = await LinkAsync(openCave);
        otherLink = await LinkAsync(openCave);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    // ---- made and given a file ----------------------------------------------------------------------

    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task It_is_marked_as_it_is_made_and_the_person_is_told_who_will_see_it(string kind)
    {
        await BindAsync();
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);
        var offered = await PreviewAsync("publisher", 1);
        offered.GetProperty("outcome").GetString().ShouldBe("create");
        offered.GetProperty("onlyForPlacers").GetBoolean().ShouldBeTrue();
        offered.GetProperty("notOnCaveDocuments").GetBoolean().ShouldBeFalse("the cave it is made for is open");

        var number = await PublishAsync(linkId, 1);

        var id = await ThingAsync(linkId);
        (await CavesOnItAsync(kind, id)).ShouldNotBeNull().ShouldBe([openCave, hiddenCave], ignoreOrder: true);
        await ShownToThemAloneAsync(kind, id);
        var done = (await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/publications/{number}"))
            .GetProperty("actions").EnumerateArray().Single();
        done.GetProperty("entityId").GetGuid().ShouldBe(id);
        done.GetProperty("onlyForPlacers").GetBoolean().ShouldBeTrue();

        // Its own audience was not narrowed: the rule is asked at the read.
        (await VisibilityAsync(kind, id)).ShouldBe(Visibility.Authenticated);
    }

    /// <summary>
    /// With no protected cave among those a repository covers, nothing changes for anybody: everybody who
    /// reads the open cave reads the plan, on the cave's page as well, and nobody is told anything of it.
    /// </summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task With_every_cave_open_nothing_changes_for_anybody(string kind)
    {
        await ProtectAsync(hiddenCave, false);
        await BindAsync();
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);
        (await PreviewAsync("publisher", 1)).GetProperty("onlyForPlacers").GetBoolean().ShouldBeFalse();
        var number = await PublishAsync(linkId, 1);
        await ReleaseAsync(otherLink, kind, Open, [openCave]);
        await PublishAsync(otherLink, 1);
        var (of, alone) = (await ThingAsync(linkId), await ThingAsync(otherLink));

        (await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/publications/{number}"))
            .GetProperty("actions").EnumerateArray().Single().GetProperty("onlyForPlacers").GetBoolean().ShouldBeFalse();
        foreach (var account in ShutOut.Concat(LetIn))
        {
            (await StatusAsync(account, kind, of)).ShouldBe(HttpStatusCode.OK, account);
            (await StatusAsync(account, kind, alone)).ShouldBe(HttpStatusCode.OK, account);
            var lists = await world[account].Client.GetStringAsync(ListOf(kind));
            lists.ShouldContain(Hidden, customMessage: account);
            lists.ShouldContain(Open, customMessage: account);
        }

        // The files a sheet keeps are private to who published it and read by an editor, as before.
        if (kind == Sheet)
        {
            var (document, _) = await KeptInAsync(of);
            (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK);
            (await AskedAsync("publisher", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK);
            (await AskedAsync("outsider", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound);
        }
    }

    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task Going_back_to_an_earlier_version_does_not_open_it(string kind)
    {
        await ReleaseAsync(linkId, kind, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var id = await ThingAsync(linkId);
        (await StatusAsync("outsider", kind, id)).ShouldBe(HttpStatusCode.OK);

        await BindAsync();
        await ShownToThemAloneAsync(kind, id);
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);
        await PublishAsync(linkId, 2);
        await UnbindAsync();
        await ShownToThemAloneAsync(kind, id);

        await PublishAsync(linkId, 1, rollback: true);
        (await CavesOnItAsync(kind, id)).ShouldNotBeNull().ShouldContain(hiddenCave);
        await ShownToThemAloneAsync(kind, id);
    }

    /// <summary>A publication that has nothing to write still puts back what the thing is judged by.</summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task One_that_lost_its_caves_is_given_them_by_the_next_publication(string kind)
    {
        var id = await HiddenThingAsync(kind);
        await world.DbAsync(db => kind == Plan
            ? db.Documents.Where(d => d.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(d => d.BuildCaves, (Guid[]?)null).SetProperty(d => d.WrittenByRepository, false))
            : db.GeoreferencedMaps.Where(m => m.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(m => m.BuildCaves, (Guid[]?)null).SetProperty(m => m.CaveFeatureId, (Guid?)null)));

        await PublishAsync(linkId, 1);

        (await CavesOnItAsync(kind, id)).ShouldNotBeNull().ShouldBe([openCave, hiddenCave], ignoreOrder: true);
        await ShownToThemAloneAsync(kind, id);
    }

    /// <summary>
    /// Readers ask by the derived column of a cave's protection, so nothing is made of a cave that is marked
    /// protected while that column has not caught up: the neighbour, which only the repository names.
    /// </summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task None_is_made_while_the_protection_of_a_cave_it_may_draw_is_being_changed(string kind)
    {
        await BindAsync();
        await world.DbAsync(db => db.Features.Where(f => f.Id == hiddenCave).ExecuteUpdateAsync(s => s.SetProperty(f => f.IsProtectedEffective, false)));
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);

        var number = await PublishAsync(linkId, 1);

        var action = (await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/publications/{number}"))
            .GetProperty("actions").EnumerateArray().Single();
        action.GetProperty("outcome").GetString().ShouldBe("withheld");
        action.GetProperty("code").GetString().ShouldBe(PublishCodes.ChangedMeanwhile);
        (await world.DbAsync(db => db.Documents.CountAsync(d => d.Title == Hidden))).ShouldBe(0);
        (await world.DbAsync(db => db.GeoreferencedMaps.CountAsync(m => m.Name == Hidden))).ShouldBe(0);
    }

    /// <summary>The same of one that is there: it keeps the file it has, and is judged by the cave from then on.</summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task None_is_given_a_file_while_the_protection_of_a_cave_that_may_draw_is_being_changed(string kind)
    {
        await ReleaseAsync(linkId, kind, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var id = await ThingAsync(linkId);
        var before = await KeptAsync(kind, id);
        await BindAsync();
        await world.DbAsync(db => db.Features.Where(f => f.Id == hiddenCave).ExecuteUpdateAsync(s => s.SetProperty(f => f.IsProtectedEffective, false)));
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);

        var number = await PublishAsync(linkId, 2);

        var action = await world.DbAsync(db => db.PipelinePublicationOutputs.AsNoTracking()
            .Where(o => db.PipelinePublications.Any(p => p.Id == o.PipelinePublicationId && p.PipelineProjectId == linkId && p.Number == number))
            .Select(o => new { o.Outcome, o.Code }).SingleAsync());
        action.Outcome.ShouldBe(PipelinePublishOutcome.Withheld);
        action.Code.ShouldBe(PublishCodes.ChangedMeanwhile);
        (await KeptAsync(kind, id)).ShouldBe(before);
        (await CavesOnItAsync(kind, id)).ShouldNotBeNull().ShouldBe([openCave, hiddenCave], ignoreOrder: true);
        await ProtectAsync(hiddenCave, true);
        await ShownToThemAloneAsync(kind, id);
    }

    /// <summary>Nobody presses anything when a repository publishes each build by itself: what it makes, and what it writes again, is judged all the same.</summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task Published_automatically_it_is_shown_to_nobody_else_either(string kind)
    {
        await BindAsync();
        await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId).ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSeenCommit, Commit)));
        var mode = await world["publisher"].Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}/publish-mode",
            new { mode = "everyBuild", acknowledge = kind == Sheet ? new[] { PublishPowers.NewMapSheet } : [] });
        mode.StatusCode.ShouldBe(HttpStatusCode.OK, await mode.Content.ReadAsStringAsync());

        List<Guid> files = [];
        foreach (var number in new[] { 1, 2 })
        {
            var release = await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);
            await using (var scope = world.Factory.Services.CreateAsyncScope())
            {
                (await scope.ServiceProvider.GetServices<IProcessingJobHandler>().OfType<ReleaseFollowUpHandler>().Single()
                    .FollowUpAsync(release.Id, CancellationToken.None)).ShouldBe(ReleaseFollowUpOutcome.Published);
            }

            await RunPublicationAsync(linkId, number);
            var id = await ThingAsync(linkId);
            (await CavesOnItAsync(kind, id)).ShouldNotBeNull().ShouldBe([openCave, hiddenCave], ignoreOrder: true);
            await ShownToThemAloneAsync(kind, id);
            files.Add((await KeptAsync(kind, id)).File);
        }

        files.Distinct().Count().ShouldBe(2, "the second build gave it another file");
    }

    // ---- which caves decide, and what changes afterwards --------------------------------------------

    /// <summary>
    /// A cave beside its own that only some may read, and whose location is not protected, closes nothing: the
    /// plan is the open cave's, and is read by whoever reads that one. Nor does a rule that refuses somebody
    /// the neighbour. Protected, it closes the plan at once.
    /// </summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task A_cave_beside_it_that_is_private_but_not_protected_closes_nothing(string kind)
    {
        await MakePrivateAsync(hiddenCave);
        (await AskedAsync("outsider", $"/api/v1/caves/{hiddenCave}")).ShouldBe(HttpStatusCode.NotFound, "the fixture");
        await BindAsync();
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);
        (await PreviewAsync("publisher", 1)).GetProperty("onlyForPlacers").GetBoolean().ShouldBeFalse();
        await PublishAsync(linkId, 1);
        var id = await ThingAsync(linkId);
        (await CavesOnItAsync(kind, id)).ShouldNotBeNull().ShouldContain(hiddenCave, "kept, for the day it is protected");
        await world.GrantOnCaveAsync(hiddenCave,
            (world["publisher"].Id, Places, "allow"), (world["placer"].Id, Places, "allow"), (world["editor"].Id, "read", "deny"));

        var (document, file) = await KeptAsync(kind, id);
        foreach (var account in ShutOut.Concat(LetIn))
        {
            (await StatusAsync(account, kind, id)).ShouldBe(HttpStatusCode.OK, account);
            (await world[account].Client.GetStringAsync(ListOf(kind))).ShouldContain(Hidden, customMessage: account);
        }

        foreach (var address in new[] { $"/api/v1/documents/{document}", $"/api/v1/files/{file}" })
        {
            (await AskedAsync("editor", address)).ShouldBe(HttpStatusCode.OK, address);
        }

        await ProtectAsync(hiddenCave, true);
        await ShownToThemAloneAsync(kind, id);
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// A plan its owner keeps to themselves still reaches whoever reads the cave it hangs on, let in by a rule
    /// or as a member of its club, though they may not read a private cave beside it. Protected, that one closes
    /// it to them; and a drawing somebody saved out of a build asks of every cave, protected or not.
    /// </summary>
    [Fact]
    public async Task A_private_cave_beside_it_does_not_keep_the_plan_from_those_its_own_cave_lets_in()
    {
        await world.DbAsync(db => db.Features.Where(f => f.Id == openCave).ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.CavingGroup)));
        await world.GrantOnCaveAsync(openCave, (world["outsider"].Id, "read", "allow"), (world["publisher"].Id, Places, "allow"));
        await MakePrivateAsync(hiddenCave);
        var plan = await HiddenThingAsync(Plan);
        await world.DbAsync(db => db.Documents.Where(d => d.Id == plan)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Visibility, Visibility.Private).SetProperty(d => d.CavingGroupId, (Guid?)null)));
        var (_, file) = await KeptAsync(Plan, plan);

        async Task ReachesAsync(string account, bool reached)
        {
            (await AskedAsync(account, $"/api/v1/caves/{openCave}")).ShouldBe(HttpStatusCode.OK, "the fixture");
            (await AskedAsync(account, $"/api/v1/caves/{hiddenCave}")).ShouldBe(HttpStatusCode.NotFound, "the fixture");
            var expected = reached ? HttpStatusCode.OK : HttpStatusCode.NotFound;
            (await StatusAsync(account, Plan, plan)).ShouldBe(expected, account);
            (await AskedAsync(account, $"/api/v1/files/{file}")).ShouldBe(expected, account);
            (await world[account].Client.GetStringAsync(OnTheCave)).Contains(Hidden, StringComparison.Ordinal).ShouldBe(reached, account);
            await world.DbAsync(async db =>
            {
                var caller = await RosterHelper.AccessContextOfAsync(db, world[account].Id);
                (await FileAccessRules.ReadableFileIdsAsync(db, caller, [file], CancellationToken.None)).Contains(file).ShouldBe(reached, account);
                (await DocumentAccessRules.ReachedByAttachmentAsync(db, caller, [plan], CancellationToken.None)).Contains(plan).ShouldBe(reached, account);
            });
        }

        foreach (var account in new[] { "outsider", "member" })
        {
            await ReachesAsync(account, true);
        }

        (await StatusAsync("placer", Plan, plan)).ShouldBe(HttpStatusCode.NotFound, "reads the neighbour and not the cave it hangs on");

        await ProtectAsync(hiddenCave, true);
        foreach (var account in new[] { "outsider", "member" })
        {
            await ReachesAsync(account, false);
        }

        await ProtectAsync(hiddenCave, false);
        await world.DbAsync(db => db.Documents.Where(d => d.Id == plan).ExecuteUpdateAsync(s => s.SetProperty(d => d.WrittenByRepository, false)));
        foreach (var account in new[] { "outsider", "member" })
        {
            await ReachesAsync(account, false);
        }
    }

    /// <summary>The cave a sheet is tied to is its own: nobody is shown the sheet who may not read that one, protected or not.</summary>
    [Fact]
    public async Task The_cave_a_sheet_is_tied_to_is_asked_though_it_is_not_protected()
    {
        await MakePrivateAsync(hiddenCave);
        var sheet = (await GeoreferencedMapTestClient.UploadAsync(world["publisher"].Client, $"{Hidden}.pdf", Pdf("by hand"))).GetProperty("id").GetGuid();
        await DrawAsync();
        await TieAsync(sheet, openCave);
        (await StatusAsync("outsider", Sheet, sheet)).ShouldBe(HttpStatusCode.OK);

        await TieAsync(sheet, hiddenCave);

        (await StatusAsync("outsider", Sheet, sheet)).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync("placer", Sheet, sheet)).ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>Placing one of two protected caves is not placing both.</summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task Every_cave_it_may_draw_is_asked(string kind)
    {
        await BindAsync();
        var second = await ProtectedCaveAsync();
        await LetInAsync(second, "publisher");
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "north", second, world["owner"].Id));
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave, second]);
        await PublishAsync(linkId, 1);
        var id = await ThingAsync(linkId);

        (await StatusAsync("publisher", kind, id)).ShouldBe(HttpStatusCode.OK);
        (await StatusAsync("placer", kind, id)).ShouldBe(HttpStatusCode.NotFound);

        await LetInAsync(second);
        await ShownToThemAloneAsync(kind, id);
    }

    /// <summary>Its own audience, opened as wide as it goes, admits nobody past the caves; nor does a rule on it for a person.</summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task No_audience_and_no_rule_opens_it_to_somebody_who_may_not_place_every_cave(string kind)
    {
        var id = await HiddenThingAsync(kind);
        foreach (var audience in new[] { Visibility.CavingGroup, Visibility.Authenticated, Visibility.Public })
        {
            var club = audience == Visibility.CavingGroup ? world.ClubId : (Guid?)null;
            await world.DbAsync(db => kind == Plan
                ? db.Documents.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Visibility, audience).SetProperty(d => d.CavingGroupId, club))
                : db.GeoreferencedMaps.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Visibility, audience).SetProperty(m => m.CavingGroupId, club)));
            await ShutOutAsync(kind, id);
        }

        await RuleAsync(kind == Plan ? AccessDomain.Documents : AccessDomain.GeoreferencedMaps, id, ShutOut);
        await ShutOutAsync(kind, id);
    }

    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task Protecting_the_cave_later_withholds_it_at_once_and_lifting_the_protection_shows_it_again(string kind)
    {
        await ProtectAsync(hiddenCave, false);
        var id = await HiddenThingAsync(kind);
        (await StatusAsync("outsider", kind, id)).ShouldBe(HttpStatusCode.OK);

        await ProtectAsync(hiddenCave, true);
        await ShownToThemAloneAsync(kind, id);

        await ProtectAsync(hiddenCave, false);
        foreach (var account in ShutOut)
        {
            (await StatusAsync(account, kind, id)).ShouldBe(HttpStatusCode.OK, account);
        }

        (await VisibilityAsync(kind, id)).ShouldBe(Visibility.Authenticated);
    }

    /// <summary>
    /// The neighbour protected by a person, on the route that also narrows what was made of a protected cave:
    /// the plan of the open cave keeps its audience and its place on that cave, and is withheld by the rule.
    /// </summary>
    [Fact]
    public async Task Protecting_the_neighbour_by_its_own_route_does_not_narrow_the_plan_of_the_open_cave()
    {
        await ProtectAsync(hiddenCave, false);
        var id = await HiddenThingAsync(Plan);
        var name = await world.DbAsync(db => db.Features.Where(f => f.Id == hiddenCave).Select(f => f.Name).SingleAsync());

        object Cave(bool isProtected) => new
        {
            name, caveTypeId = world.CaveTypeId, visibility = "authenticated", locationProtected = isProtected,
            explorationStatus = "Unknown", isShowCave = false,
        };
        var saved = await world["owner"].Client.PutWithIfMatchAsync($"/api/v1/caves/{hiddenCave}", Cave(true));
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        await ShownToThemAloneAsync(Plan, id);
        (await VisibilityAsync(Plan, id)).ShouldBe(Visibility.Authenticated);

        saved = await world["owner"].Client.PutWithIfMatchAsync($"/api/v1/caves/{hiddenCave}", Cave(false));
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await StatusAsync("outsider", Plan, id)).ShouldBe(HttpStatusCode.OK, "nothing has to be put back");
    }

    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task A_protected_cave_added_to_the_link_counts_from_that_moment_for_good(string kind)
    {
        linkId = (await world.LinkAsync(openCave, world.Repository().Url, definition: PipelineSeveralCavesTests.TwoTargets())).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"));
        await ReleaseAsync(linkId, kind, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var id = await ThingAsync(linkId);
        (await StatusAsync("outsider", kind, id)).ShouldBe(HttpStatusCode.OK);

        var target = $"/api/v1/pipeline-projects/{linkId}/targets/second/cave";
        var bound = await world["owner"].Client.PutAsJsonAsync(target, new { caveId = hiddenCave });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        await ShownToThemAloneAsync(kind, id);

        // Taken back before anything else was published, it still counts.
        (await world["owner"].Client.DeleteAsync(target)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.DbAsync(db => db.PipelineProjectTargets.CountAsync(t => t.PipelineProjectId == linkId))).ShouldBe(0);
        await ShownToThemAloneAsync(kind, id);
    }

    /// <summary>A cave it is judged by through its link alone is kept on it when the link is unlinked.</summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task What_the_link_said_of_it_is_kept_when_it_is_unlinked(string kind)
    {
        await ReleaseAsync(linkId, kind, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var id = await ThingAsync(linkId);
        (await CavesOnItAsync(kind, id)).ShouldBe([openCave]);
        await BindAsync();
        await ShownToThemAloneAsync(kind, id);

        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await world.DbAsync(db => db.PipelineSlots.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(0, "nothing names it any more");
        await ShownToThemAloneAsync(kind, id);
    }

    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task A_cave_in_the_bin_or_gone_for_good_still_withholds_it(string kind)
    {
        var id = await HiddenThingAsync(kind);
        await world.DbAsync(db => db.Features.Where(f => f.Id == hiddenCave).ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow)));
        await ShutOutAsync(kind, id);
        await world.DbAsync(db => db.Features.IgnoreQueryFilters().Where(f => f.Id == hiddenCave).ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, (DateTimeOffset?)null)));

        await PurgeAsync(hiddenCave);

        await ShutOutAsync(kind, id);
        (await StatusAsync("placer", kind, id)).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync("admin", kind, id)).ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// It belongs to whoever published first; others publish into it since, over caves the first may not
    /// place. Owning it hands them nothing of that, their own first file neither, nor does a rule on it.
    /// </summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task Whoever_published_first_does_not_keep_what_others_published_since(string kind)
    {
        await world.AddAsync("second", GlobalRoles.Editor);
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (world["second"].Id, "read, share"));
        await ReleaseAsync(linkId, kind, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var id = await ThingAsync(linkId);
        var (document, first) = await KeptAsync(kind, id);
        (await AskedAsync("publisher", $"/api/v1/files/{first}")).ShouldBe(HttpStatusCode.OK);

        await world.GrantOnCaveAsync(hiddenCave, (world["placer"].Id, Places, "allow"), (world["second"].Id, Places, "allow"));
        await BindAsync();
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);
        await PublishAsync(linkId, 2, by: "second");
        await RuleAsync(AccessDomain.Documents, document, "publisher");
        var (still, drawn) = await KeptAsync(kind, id);
        still.ShouldBe(document);
        drawn.ShouldNotBe(first);

        foreach (var address in new[] { $"{RouteOf(kind)}/{id}", $"/api/v1/documents/{document}", $"/api/v1/files/{first}", $"/api/v1/files/{drawn}", $"/api/v1/files/{drawn}/versions" })
        {
            (await AskedAsync("publisher", address)).ShouldBe(HttpStatusCode.NotFound, address);
            (await AskedAsync("second", address)).ShouldBe(HttpStatusCode.OK, address);
        }

        foreach (var list in new[] { "/api/v1/documents/unfiled?pageSize=100", $"/api/v1/graph/search?q={tag}", $"/api/v1/search?q={tag}", OnTheCave })
        {
            var body = await world["publisher"].Client.GetStringAsync(list);
            new[] { id, document, first, drawn }.ShouldAllBe(x => !body.Contains(x.ToString()), list);
        }
    }

    // ---- the document behind a sheet ------------------------------------------------------------------

    /// <summary>
    /// A sheet somebody uploaded and tied to a protected cave: the document its files are kept in is withheld
    /// from an editor, who reads every other document, and stays with whoever uploaded it and with the people
    /// they let in by a rule. Untied, or once the cave is open, it is read as any document is.
    /// </summary>
    [Fact]
    public async Task The_document_of_a_sheet_tied_by_hand_goes_with_the_sheet_and_stays_with_its_owner()
    {
        var client = world["publisher"].Client;
        var sheet = (await GeoreferencedMapTestClient.UploadAsync(client, $"{Hidden}.pdf", Pdf("by hand"))).GetProperty("id").GetGuid();
        var plain = (await GeoreferencedMapTestClient.UploadAsync(client, $"{Open}.pdf", Pdf("by hand, open"))).GetProperty("id").GetGuid();
        await DrawAsync();
        var files = await FilesOfAsync(sheet);
        files.Count.ShouldBeGreaterThan(1, "the drawing keeps its picture beside the upload");
        var (document, _) = await KeptInAsync(sheet);
        var (openDocument, _) = await KeptInAsync(plain);
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK, "tied to nothing");

        await TieAsync(sheet, hiddenCave);
        await TieAsync(plain, openCave);

        (await AskedAsync("editor", $"/api/v1/documents/{openDocument}")).ShouldBe(HttpStatusCode.OK, "a sheet of an open cave");
        foreach (var address in files.Select(f => $"/api/v1/files/{f}").Append($"/api/v1/documents/{document}"))
        {
            (await AskedAsync("editor", address)).ShouldBe(HttpStatusCode.NotFound, address);
            (await AskedAsync("publisher", address)).ShouldBe(HttpStatusCode.OK, address);
        }

        (await world["editor"].Client.GetStringAsync("/api/v1/documents/unfiled?pageSize=100")).ShouldNotContain(document.ToString());

        // The owner keeps their own file even when they may no longer place the cave, as they do of a layer.
        await world.GrantOnCaveAsync(hiddenCave, (world["placer"].Id, Places, "allow"));
        (await AskedAsync("publisher", $"{RouteOf(Sheet)}/{sheet}")).ShouldBe(HttpStatusCode.NotFound);
        (await AskedAsync("publisher", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK);

        await RuleAsync(AccessDomain.Documents, document, "outsider");
        (await AskedAsync("outsider", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK, "its owner let them in");
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound);

        await ProtectAsync(hiddenCave, false);
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK, "nothing withholds it any more");
    }

    /// <summary>The upload, the drawn page, the small picture and the raster of a published sheet, each withheld with it.</summary>
    [Fact]
    public async Task Every_file_of_a_published_sheet_goes_with_the_sheet()
    {
        var sheet = await HiddenThingAsync(Sheet);
        await GeoreferencedMapTestClient.PlaceAsync(world["publisher"].Client, sheet, 25.60, 45.90, 25.61, 45.89);
        await RunQueuedAsync(ProcessingJobKinds.MapPlacementWarp);
        var files = await FilesOfAsync(sheet);
        files.Count.ShouldBeGreaterThanOrEqualTo(3);
        var (document, _) = await KeptInAsync(sheet);
        foreach (var address in files.Select(f => $"/api/v1/files/{f}").Append($"/api/v1/documents/{document}"))
        {
            foreach (var account in ShutOut)
            {
                (await AskedAsync(account, address)).ShouldBe(HttpStatusCode.NotFound, $"{account}, {address}");
            }

            (await AskedAsync("publisher", address)).ShouldBe(HttpStatusCode.OK, address);
        }

        // Hung on the open cave by the one who published it, it is still not handed to everybody who reads the cave.
        var hung = await world["publisher"].Client.PostAsJsonAsync("/api/v1/attachments", new
        {
            fileId = files[0], entityType = "feature", entityId = openCave, role = "document", caption = (string?)null, sortOrder = 0,
        });
        hung.StatusCode.ShouldBe(HttpStatusCode.Created, await hung.Content.ReadAsStringAsync());
        (await world["publisher"].Client.GetStringAsync(OnTheCave)).ShouldContain(files[0].ToString());
        foreach (var account in ShutOut)
        {
            (await AskedAsync(account, $"/api/v1/files/{files[0]}")).ShouldBe(HttpStatusCode.NotFound, account);
            (await world[account].Client.GetStringAsync(OnTheCave)).ShouldNotContain(files[0].ToString(), customMessage: account);
        }
    }

    /// <summary>A sheet deleted leaves its document, which stays withheld as the sheet was; so does one that went with its cave.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_document_kept_after_its_sheet_is_still_withheld(bool purged)
    {
        var link = await LinkAsync(hiddenCave);
        await ReleaseAsync(link, Sheet, Hidden, [hiddenCave]);
        await PublishAsync(link, 1);
        var sheet = await ThingAsync(link);
        var (document, file) = await KeptInAsync(sheet);

        if (purged)
        {
            await PurgeAsync(hiddenCave);
        }
        else
        {
            (await world["publisher"].Client.DeleteAsync($"{RouteOf(Sheet)}/{sheet}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await world.DbAsync(db => db.GeoreferencedMaps.AnyAsync(m => m.Id == sheet))).ShouldBeFalse();
        (await world.DbAsync(db => db.Documents.AnyAsync(d => d.Id == document))).ShouldBeTrue();
        foreach (var account in ShutOut)
        {
            (await AskedAsync(account, $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound, account);
            (await AskedAsync(account, $"/api/v1/files/{file}")).ShouldBe(HttpStatusCode.NotFound, account);
        }

        (await AskedAsync("publisher", $"/api/v1/documents/{document}")).ShouldBe(purged ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        (await AskedAsync("admin", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// What a deleted sheet of a repository leaves asks what the sheet asked: nothing of a neighbour that is
    /// private and not protected, and everything once it is protected.
    /// </summary>
    [Fact]
    public async Task The_document_a_deleted_sheet_leaves_asks_what_the_sheet_asked()
    {
        await MakePrivateAsync(hiddenCave);
        var sheet = await HiddenThingAsync(Sheet);
        await world.GrantOnCaveAsync(hiddenCave,
            (world["publisher"].Id, Places, "allow"), (world["placer"].Id, Places, "allow"), (world["editor"].Id, "read", "deny"));
        var (document, _) = await KeptInAsync(sheet);
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK);

        (await world["publisher"].Client.DeleteAsync($"{RouteOf(Sheet)}/{sheet}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await CavesOnItAsync(Plan, document)).ShouldNotBeNull().ShouldBe([openCave, hiddenCave], ignoreOrder: true);
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK, "no more withheld than the sheet was");
        await ProtectAsync(hiddenCave, true);
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound);
        (await AskedAsync("publisher", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// A publication that gives the sheet another cave while somebody deletes it: the removal waits for it,
    /// and the document that is left says that cave too.
    /// </summary>
    [Fact]
    public async Task A_sheet_deleted_while_a_publication_writes_it_leaves_the_caves_that_wrote()
    {
        await ReleaseAsync(linkId, Sheet, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var sheet = await ThingAsync(linkId);
        var (document, _) = await KeptInAsync(sheet);

        HttpResponseMessage deleted;
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var publication = await db.Database.BeginTransactionAsync();
            await GeoreferencedMapSql.LockAsync(db, sheet);
            Guid[] caves = [openCave, hiddenCave];
            await db.GeoreferencedMaps.Where(m => m.Id == sheet).ExecuteUpdateAsync(s => s.SetProperty(m => m.BuildCaves, caves));
            var asked = world["publisher"].Client.DeleteAsync($"{RouteOf(Sheet)}/{sheet}");
            await LockWaits.UntilParkedAsync(db, 1, asked, "the removal", behindThisSession: true);
            await publication.CommitAsync();
            deleted = await asked;
        }

        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
        (await CavesOnItAsync(Plan, document)).ShouldNotBeNull().ShouldBe([openCave, hiddenCave], ignoreOrder: true);
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// A sheet deleted between any two reads of one request: its document is withheld all the same, from the
    /// reader and from a page for visitors, found either through the sheet or by what the sheet left on it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sheet_deleted_in_the_middle_of_a_read_does_not_open_its_document(bool publicPage)
    {
        var sheet = (await GeoreferencedMapTestClient.UploadAsync(world["publisher"].Client, $"{Hidden}.pdf", Pdf("by hand"))).GetProperty("id").GetGuid();
        var (document, file) = await KeptInAsync(sheet);
        await RemoveSheetAsync(sheet);

        var moments = 0;
        for (var more = true; more; moments++)
        {
            await world.DbAsync(async db =>
            {
                await db.Documents.Where(d => d.Id == document).ExecuteUpdateAsync(s => s
                    .SetProperty(d => d.BuildCaves, (Guid[]?)null).SetProperty(d => d.LayerCaves, (Guid[]?)null).SetProperty(d => d.WrittenByRepository, false));
                await DrawnCaveRows.AddAsync(db, DrawnBy.SheetTiedByHand, document, file, hiddenCave);
            });
            var again = await world.DbAsync(db => db.GeoreferencedMaps.Where(m => m.FileId == file).Select(m => m.Id).SingleAsync());
            await using var scope = world.Factory.Services.CreateAsyncScope();
            var protection = scope.ServiceProvider.GetRequiredService<FeatureProtection>();
            var caller = await RosterHelper.AccessContextOfAsync(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), world["editor"].Id);
            var deletion = new BeforeCommand(moments + 1, () => RemoveSheetAsync(again));
            await using var reading = deletion.Over(scope.ServiceProvider.GetRequiredService<DbContextOptions<SilexGisDbContext>>());

            IEnumerable<Guid> withheld = publicPage
                ? await WithheldDrawings.HiddenFromPublicAsync(
                    reading, protection, reading.Documents.Where(d => d.Id == document).Select(d => d.Id), CancellationToken.None)
                : (await WithheldDrawings.ResolveAsync(reading, protection, caller, CancellationToken.None)).Uploaded;

            withheld.ShouldContain(document, $"deleted before read {moments + 1}");
            more = deletion.Happened;
            if (!more)
            {
                await RemoveSheetAsync(again);
            }
        }

        moments.ShouldBeGreaterThan(4, "the deletion was tried between the reads");
    }

    /// <summary>
    /// A sheet deleted while its link is taken away, or while a cave is added to the link: the answer says that
    /// something changed, nothing is done, and asked again it is done.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_sheet_deleted_while_its_link_changes_is_a_conflict_and_no_failure(bool unlinking)
    {
        linkId = (await world.LinkAsync(openCave, world.Repository().Url, definition: PipelineSeveralCavesTests.TwoTargets())).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"));
        await ReleaseAsync(linkId, Sheet, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var sheet = await ThingAsync(linkId);
        await world.GrantOnCaveAsync(hiddenCave, (world["publisher"].Id, Places, "allow"));
        var address = $"/api/v1/pipeline-projects/{linkId}";
        if (unlinking)
        {
            await BindAsync();
            address += "?deleteKept=true";
        }

        Task<HttpResponseMessage> AskAsync() => unlinking
            ? world["owner"].Client.DeleteAsync(address)
            : world["owner"].Client.PutAsJsonAsync($"{address}/targets/second/cave", new { caveId = hiddenCave });

        HttpResponseMessage answer;
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var removal = await db.Database.BeginTransactionAsync();
            (await db.GeoreferencedMaps.Where(m => m.Id == sheet).ExecuteDeleteAsync()).ShouldBe(1);
            var asked = AskAsync();
            await LockWaits.UntilParkedAsync(db, 1, asked, "the change of the link", behindThisSession: true);
            await removal.CommitAsync();
            answer = await asked;
        }

        answer.StatusCode.ShouldBe(HttpStatusCode.Conflict, await answer.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(PublishCodes.ChangedMeanwhile);
        (await world.DbAsync(db => db.PipelineProjects.AnyAsync(p => p.Id == linkId))).ShouldBeTrue();
        (await world.DbAsync(db => db.PipelineProjectTargets.AnyAsync(t => t.PipelineProjectId == linkId))).ShouldBe(unlinking, "nothing of it was done");

        answer = await AskAsync();

        answer.IsSuccessStatusCode.ShouldBeTrue(await answer.Content.ReadAsStringAsync());
        (await world.DbAsync(db => db.PipelineProjects.AnyAsync(p => p.Id == linkId))).ShouldBe(!unlinking);
        (await world.DbAsync(db => db.PipelineProjectTargets.AnyAsync(t => t.PipelineProjectId == linkId && t.CaveFeatureId == hiddenCave))).ShouldBe(!unlinking);
    }

    /// <summary>A sheet deleted between any two reads of keeping the caves of what a link wrote is no failure: there is nothing left to keep.</summary>
    [Fact]
    public async Task A_sheet_deleted_while_its_caves_are_kept_is_no_failure()
    {
        await ReleaseAsync(linkId, Sheet, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var sheet = await ThingAsync(linkId);
        var (document, file) = await KeptInAsync(sheet);
        await RemoveSheetAsync(sheet);

        var moments = 0;
        for (var more = true; more; moments++)
        {
            var again = await world.DbAsync(async db =>
            {
                await DrawnCaveRows.AddAsync(db, DrawnBy.PublishedSheet, document, file, openCave);
                var id = await db.GeoreferencedMaps.Where(m => m.FileId == file).Select(m => m.Id).SingleAsync();
                (await db.PipelineSlots.Where(s => s.PipelineProjectId == linkId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.GeoreferencedMapId, id))).ShouldBe(1);
                return id;
            });
            await using var scope = world.Factory.Services.CreateAsyncScope();
            var deletion = new BeforeCommand(moments + 1, () => RemoveSheetAsync(again));
            await using var keeping = deletion.Over(scope.ServiceProvider.GetRequiredService<DbContextOptions<SilexGisDbContext>>());

            await SlotCaves.KeepAsync(keeping, [linkId], CancellationToken.None);

            more = deletion.Happened;
            if (!more)
            {
                await RemoveSheetAsync(again);
            }
        }

        moments.ShouldBeGreaterThan(4, "the deletion was tried between the reads");
    }

    /// <summary>A person a cave is denied to does not get at what hangs on a sheet that draws it, whichever cave the sheet is tied to.</summary>
    [Fact]
    public async Task What_hangs_on_the_sheet_is_kept_from_whom_a_cave_it_draws_is_denied_to()
    {
        var sheet = await HiddenThingAsync(Sheet);
        var client = world["publisher"].Client;
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes($"invented notes {tag}")), "file", "notes.pdf" } };
        var uploaded = await client.PostAsync("/api/v1/files", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        var notes = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var hung = await client.PostAsJsonAsync("/api/v1/attachments", new
        {
            fileId = notes, entityType = "georeferencedMap", entityId = sheet, role = "document", caption = (string?)null, sortOrder = 0,
        });
        hung.StatusCode.ShouldBe(HttpStatusCode.Created, await hung.Content.ReadAsStringAsync());
        (await AskedAsync("editor", $"/api/v1/files/{notes}")).ShouldBe(HttpStatusCode.OK, "an editor reads every document");

        await world.GrantOnCaveAsync(hiddenCave,
            (world["publisher"].Id, Places, "allow"), (world["placer"].Id, Places, "allow"), (world["editor"].Id, "read", "deny"));

        (await AskedAsync("editor", $"/api/v1/files/{notes}")).ShouldBe(HttpStatusCode.NotFound);
        (await AskedAsync("placer", $"/api/v1/files/{notes}")).ShouldBe(HttpStatusCode.OK, "through the sheet");

        // Not protected, the cave closes neither the sheet nor what hangs on it, the rule on it notwithstanding.
        await ProtectAsync(hiddenCave, false);
        (await AskedAsync("editor", $"/api/v1/files/{notes}")).ShouldBe(HttpStatusCode.OK);
    }

    // ---- every path that could tell of it -----------------------------------------------------------

    /// <summary>
    /// The plan hangs on the open cave, whose page everybody reads: it is not named there, nor in the
    /// phone's set of that cave, to somebody who may not place the neighbour.
    /// </summary>
    [Fact]
    public async Task The_open_caves_page_and_a_phone_of_it_do_not_name_the_plan()
    {
        var (plan, plain) = await BothAsync(Plan);
        foreach (var account in ShutOut.Concat(LetIn))
        {
            var client = world[account].Client;
            var set = await client.PostAsJsonAsync("/api/v1/sync/sets/", new
            {
                name = $"Phone {tag}", uploadVisibility = "private", rootFeatureIds = new[] { openCave }, settings = new { },
            });
            set.StatusCode.ShouldBe(HttpStatusCode.Created, await set.Content.ReadAsStringAsync());
            var phone = (await set.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            foreach (var address in new[] { OnTheCave, $"/api/v1/sync/sets/{phone}/documents" })
            {
                var body = await client.GetStringAsync(address);
                body.ShouldContain(plain.ToString(), customMessage: $"{account}, {address}");
                (body.Contains(plan.ToString()) || body.Contains(Hidden)).ShouldBe(LetIn.Contains(account), $"{account}, {address}");
            }
        }
    }

    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task No_path_that_names_one_tells_anybody_else_of_it(string kind)
    {
        var (id, plain) = await BothAsync(kind);
        var (_, file) = await KeptAsync(kind, id);

        // Asked to change it, to delete it, to hang something on it: the words are those for one nobody made.
        var changes = new Dictionary<string, Func<HttpClient, Guid, Task<HttpResponseMessage>>>
        {
            ["deleting it"] = (c, x) => c.DeleteAsync($"{RouteOf(kind)}/{x}"),
        };
        if (kind == Sheet)
        {
            changes["a change of it"] = (c, x) => c.PutAsJsonAsync($"{RouteOf(kind)}/{x}", MapBody("Renamed", openCave));
            changes["drawing it again"] = (c, x) => c.PostAsJsonAsync($"{RouteOf(kind)}/{x}/render", new { page = 1 });
            changes["removing its place"] = (c, x) => c.DeleteAsync($"{RouteOf(kind)}/{x}/placement");
            changes["another file for it"] = (c, x) => GeoreferencedMapTestClient.ReplaceAsync(c, x, "invented.pdf", Pdf("another"));
        }

        foreach (var account in ShutOut)
        {
            foreach (var (path, ask) in changes)
            {
                using var withheld = await ask(world[account].Client, id);
                using var invented = await ask(world[account].Client, Guid.NewGuid());
                withheld.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"{account}, {path}");
                invented.StatusCode.ShouldBe(withheld.StatusCode, $"{account}, {path}");
                CodeOf(await withheld.Content.ReadAsStringAsync()).ShouldBe(CodeOf(await invented.Content.ReadAsStringAsync()), $"{account}, {path}");
            }
        }

        // Each path that names such things among others.
        var filtered = kind == Plan ? DocumentFilterWorld.Key : GeoreferencedMapFilterWorld.Key;
        var filter = new FilterQueryRequest(
            new FilterDocument
            {
                Scope = [new WorldScope(filtered, new ConditionNode(kind == Plan ? DocumentFilterFields.Title : CommonFilterFields.Name, FilterOp.Contains, [new TextValue(tag)]))],
            },
            PageSize: 100);
        var reslink = await ReslinkAsync(kind, id, plain);
        var lists = new Dictionary<string, Func<HttpClient, Task<HttpResponseMessage>>>
        {
            ["its list"] = c => c.GetAsync(ListOf(kind)),
            ["the filter's hits"] = c => c.PostAsJsonAsync("/api/v1/filters/query", filter),
            ["the search for a link's target"] = c => c.GetAsync($"/api/v1/graph/search?q={tag}"),
        };
        if (reslink is { } linked)
        {
            lists["a link between things"] = c => c.GetAsync($"/api/v1/reslinks/{linked}");
        }

        foreach (var (path, ask) in lists)
        {
            foreach (var account in ShutOut.Concat(LetIn))
            {
                using var answer = await ask(world[account].Client);
                var body = await answer.Content.ReadAsStringAsync();
                answer.StatusCode.ShouldBe(HttpStatusCode.OK, $"{account}, {path}: {body}");
                if (path != "the search for a link's target" || kind == Plan)
                {
                    body.ShouldContain(Open, customMessage: $"{account}, {path}");
                    body.Contains(Hidden).ShouldBe(LetIn.Contains(account), $"{account}, {path}");
                }
                else
                {
                    (ShutOut.Contains(account) && body.Contains(Hidden)).ShouldBeFalse($"{account}, {path}");
                }
            }
        }

        if (kind == Sheet)
        {
            foreach (var account in ShutOut.Concat(LetIn))
            {
                var counted = await world[account].Client.GetFromJsonAsync<JsonElement>("/api/v1/georeferenced-maps?pageSize=1");
                counted.GetProperty("totalItems").GetInt32().ShouldBe(LetIn.Contains(account) ? 2 : 1, account);
                var notice = await NoticeAsync(account, id);
                (await world[account].Client.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{notice}"))
                    .GetProperty("targetWithheld").GetBoolean().ShouldBe(ShutOut.Contains(account), account);
            }
        }

        file.ShouldNotBe(Guid.Empty);
    }

    /// <summary>
    /// Every address of the application that is only read, asked with the thing's id wherever an id goes and
    /// with its name wherever something is looked for: none answers a person shut out with its name, its id,
    /// its document or its file. An address added later is asked too.
    /// </summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task No_address_that_is_read_tells_a_person_shut_out_of_it(string kind)
    {
        var (id, _) = await BothAsync(kind);
        var (document, file) = await KeptAsync(kind, id);
        string[] traces = [Hidden, id.ToString(), document.ToString(), file.ToString()];
        var addresses = Addresses(kind, id, document, file);
        addresses.Count.ShouldBeGreaterThan(200, "the routes were not read from the application");

        async Task<List<string>> TellingAsync(string account)
        {
            List<string> telling = [];
            foreach (var address in addresses)
            {
                // What the question itself named says nothing.
                string[] looked = [.. traces.Where(t => !address.Contains(t, StringComparison.Ordinal))];
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try
                {
                    using var response = await world[account].Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, stop.Token);
                    var body = await response.Content.ReadAsStringAsync(stop.Token);
                    if (looked.Any(t => body.Contains(t, StringComparison.OrdinalIgnoreCase)))
                    {
                        telling.Add(address);
                    }
                }
                catch (OperationCanceledException)
                {
                    // An answer that never ends — a stream of changes — is no list.
                }
            }

            return telling;
        }

        // Read by somebody who is shown it, the same addresses do tell of it.
        var told = await TellingAsync("placer");
        told.Count.ShouldBeGreaterThan(3, string.Join('\n', told));
        foreach (var account in ShutOut)
        {
            (await TellingAsync(account)).ShouldBeEmpty(account);
        }
    }

    // ---- the repository's own pages -------------------------------------------------------------------

    /// <summary>
    /// The protected cave is linked no more, so the repository, its slots and its later publications are open
    /// to people who may not place it — and the thing, whose earlier files draw it, is not: they are told of
    /// the release before publishing word for word what they would be had the repository made none.
    /// </summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task A_repository_that_is_open_again_does_not_name_it(string kind)
    {
        var id = await HiddenThingAsync(kind);
        await UnbindAsync();
        await ReleaseAsync(linkId, kind, Hidden, [openCave]);
        await PublishAsync(linkId, 2);
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (world["editor"].Id, "read, share"), (world["placer"].Id, "read"));

        async Task<JsonElement> GetAsync(string account, string rest)
        {
            var response = await world[account].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/{rest}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{account}, {rest}: {await response.Content.ReadAsStringAsync()}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        (await GetAsync("editor", "publications/2")).GetProperty("actions").GetArrayLength().ShouldBe(0);
        (await GetAsync("editor", "slots")).GetArrayLength().ShouldBe(0);
        var second = (await GetAsync("placer", "publications/2")).GetProperty("actions").EnumerateArray().Single();
        second.GetProperty("entityId").GetGuid().ShouldBe(id);
        second.GetProperty("onlyForPlacers").GetBoolean().ShouldBeTrue("its earlier file draws the protected cave");
        (await GetAsync("placer", "slots")).EnumerateArray().Single().GetProperty("entityId").GetGuid().ShouldBe(id);

        async Task<JsonValueKind> WrittenByAsync(string account) =>
            (await world[account].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-slots/by-entity?kind={kind}&id={id}")).GetProperty("slot").ValueKind;
        (await WrittenByAsync("editor")).ShouldBe(JsonValueKind.Null);
        (await WrittenByAsync("placer")).ShouldBe(JsonValueKind.Object);

        (await PreviewAsync("publisher", 1)).GetProperty("entityId").GetGuid().ShouldBe(id);
        var offered = await PreviewAsync("editor", 2);
        offered.GetProperty("outcome").GetString().ShouldBe("create");
        await world.DbAsync(db => db.PipelineSlots.Where(s => s.PipelineProjectId == linkId).ExecuteDeleteAsync());
        offered.ToString().ShouldBe((await PreviewAsync("editor", 2)).ToString());
    }

    /// <summary>
    /// A share carries the file to the public only while every protected cave the thing may draw is one its
    /// confirmation names — one that only an earlier publication drew as well.
    /// </summary>
    [Theory]
    [InlineData(Plan)]
    [InlineData(Sheet)]
    public async Task A_visitor_is_given_its_file_only_by_a_share_that_names_every_protected_cave_it_may_draw(string kind)
    {
        await BindAsync();
        var release = await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave],
            also: new MadeUpOutput("main", "notes", "none", "invented notes"u8.ToArray(), "notes.pdf"));
        await world.DbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, release));
        await PublishAsync(linkId, 1);
        var id = await ThingAsync(linkId);
        using var visitor = world.Anonymous;
        (await visitor.GetAsync($"{RouteOf(kind)}/{id}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var made = await world["publisher"].Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/shares", new
        {
            title = "Invented share",
            items = new object[] { new { target = "main", output = Hidden }, new { target = "main", output = "notes" } },
            understood = true,
            @checked = true,
            coveredCaves = new[] { openCave, hiddenCave },
            protectedCaves = new[] { hiddenCave },
        });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        var page = $"/api/v1/public/builds/{address[(address.LastIndexOf('/') + 1)..]}";
        (await ShareOpening.OpenAsync(world["admin"].Client, share.GetProperty("id").GetGuid())).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await visitor.GetAsync($"{page}/files/main-{Hidden}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var other = await ProtectedCaveAsync();
        await LetInAsync(other);
        Guid[] caves = [openCave, hiddenCave, other];
        await world.DbAsync(db => kind == Plan
            ? db.Documents.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.BuildCaves, caves))
            : db.GeoreferencedMaps.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.BuildCaves, caves)));
        (await visitor.GetAsync($"{page}/files/main-{Hidden}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await visitor.GetAsync($"{page}/files/main-notes")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- set-up and reading -------------------------------------------------------------------------

    /// <summary>Deletes a sheet as its route and a purge do.</summary>
    private Task RemoveSheetAsync(Guid sheet) => world.DbAsync(async db =>
        await LayerRemoval.RemoveMapAsync(db, await db.GeoreferencedMaps.SingleAsync(m => m.Id == sheet), CancellationToken.None));

    /// <summary>A protected cave of no club: the members of a cave's own club may place it.</summary>
    private Task<Guid> ProtectedCaveAsync() => world.CreateCaveAsync(locationProtected: true, inClub: false);

    private Task LetInAsync(Guid cave, params string[] accounts) => world.GrantOnCaveAsync(
        cave, [.. (accounts.Length == 0 ? ["publisher", "placer"] : accounts).Select(a => (world[a].Id, Places, "allow"))]);

    private async Task<Guid> LinkAsync(Guid cave)
    {
        var link = (await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(link, (world["publisher"].Id, "read, share"));
        return link;
    }

    private Task BindAsync() => world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "south", hiddenCave, world["owner"].Id));

    private Task UnbindAsync() => world.DbAsync(db => db.PipelineProjectTargets.Where(t => t.PipelineProjectId == linkId).ExecuteDeleteAsync());

    private Task ProtectAsync(Guid cave, bool on) => world.DbAsync(db => db.Features.Where(f => f.Id == cave)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, on).SetProperty(f => f.IsProtectedEffective, on)));

    /// <summary>Has only the cave's owner, and whoever a rule lets in, read it, and protects nothing of it.</summary>
    private async Task MakePrivateAsync(Guid cave)
    {
        await ProtectAsync(cave, false);
        await world.DbAsync(db => db.Features.Where(f => f.Id == cave).ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private)));
    }

    /// <summary>A plan of its own bytes: what is after a file's end is passed over by whoever draws it.</summary>
    private static byte[] Pdf(string note) => [.. PdfSheetFixtures.PlainPdf(), .. Encoding.ASCII.GetBytes($"\n% {note} {Guid.NewGuid():N}\n")];

    private Task<PipelineRelease> ReleaseAsync(Guid link, string kind, string output, Guid[] covered, MadeUpOutput? also = null) =>
        world.DbAsync(db => PublishingTestData.ReleaseAsync(
            db,
            world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
            link,
            [new MadeUpOutput("main", output, kind, Pdf("plan"), $"{output}.pdf"), .. also is null ? Array.Empty<MadeUpOutput>() : [also]],
            covered));

    private async Task<int> PublishAsync(Guid link, int release, bool rollback = false, string by = "publisher")
    {
        var asked = await world[by].Client.PostAsJsonAsync(
            $"/api/v1/pipeline-projects/{link}/publications", new { release, rollback, acknowledge = new[] { PublishPowers.NewMapSheet } });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var number = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32();
        await RunPublicationAsync(link, number, by);
        return number;
    }

    private async Task RunPublicationAsync(Guid link, int number, string by = "publisher")
    {
        var jobId = await world.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == link && p.Number == number).Select(p => p.JobId).SingleAsync());
        var (end, failure) = await PublishJob.RunAsync(world.Factory.Services, jobId!.Value);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());

        // A sheet still waiting to be drawn takes no other file, so each is drawn as the queue would.
        await DrawAsync(by);
    }

    private async Task<JsonElement> PreviewAsync(string account, int release)
    {
        var asked = await world[account].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/{release}/publish-preview?rollback={(release == 1 ? "true" : "false")}");
        asked.StatusCode.ShouldBe(HttpStatusCode.OK, await asked.Content.ReadAsStringAsync());
        return (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("actions").EnumerateArray()
            .Single(a => a.GetProperty("outputId").GetString() == Hidden);
    }

    /// <summary>What the link's one slot names.</summary>
    private Task<Guid> ThingAsync(Guid link) => world.DbAsync(db => db.PipelineSlots
        .Where(s => s.PipelineProjectId == link && (s.DocumentId != null || s.GeoreferencedMapId != null))
        .Select(s => (s.DocumentId ?? s.GeoreferencedMapId)!.Value).SingleAsync());

    private async Task<Guid> HiddenThingAsync(string kind)
    {
        await BindAsync();
        await ReleaseAsync(linkId, kind, Hidden, [openCave, hiddenCave]);
        await PublishAsync(linkId, 1);
        return await ThingAsync(linkId);
    }

    private async Task<(Guid Hidden, Guid Plain)> BothAsync(string kind)
    {
        var id = await HiddenThingAsync(kind);
        await ReleaseAsync(otherLink, kind, Open, [openCave]);
        await PublishAsync(otherLink, 1);
        return (id, await ThingAsync(otherLink));
    }

    private Task<Guid[]?> CavesOnItAsync(string kind, Guid id) => world.DbAsync(db => kind == Plan
        ? db.Documents.Where(d => d.Id == id && d.WrittenByRepository).Select(d => d.BuildCaves).SingleAsync()
        : db.GeoreferencedMaps.Where(m => m.Id == id).Select(m => m.BuildCaves).SingleAsync());

    private Task<Visibility> VisibilityAsync(string kind, Guid id) => world.DbAsync(db => kind == Plan
        ? db.Documents.Where(d => d.Id == id).Select(d => d.Visibility).SingleAsync()
        : db.GeoreferencedMaps.Where(m => m.Id == id).Select(m => m.Visibility).SingleAsync());

    /// <summary>The document a thing's file is kept in — the plan itself is one — and that file.</summary>
    private Task<(Guid Document, Guid File)> KeptAsync(string kind, Guid id) => kind == Sheet
        ? KeptInAsync(id)
        : world.DbAsync(async db => (id, await (
                from version in db.DocumentVersions
                where version.DocumentId == id && version.IsCurrent
                join file in db.StoredFiles on version.Id equals file.DocumentVersionId
                select file.Id)
            .SingleAsync()));

    private Task<(Guid Document, Guid File)> KeptInAsync(Guid sheet) => world.DbAsync(async db =>
    {
        var file = await db.GeoreferencedMaps.Where(m => m.Id == sheet).Select(m => m.SourceFileId ?? m.FileId).SingleAsync();
        var version = await db.StoredFiles.Where(f => f.Id == file).Select(f => f.DocumentVersionId).SingleAsync();
        return (await db.DocumentVersions.Where(v => v.Id == version).Select(v => v.DocumentId).SingleAsync(), file);
    });

    /// <summary>Every file a sheet names, its upload first.</summary>
    private Task<List<Guid>> FilesOfAsync(Guid sheet) => world.DbAsync(async db =>
    {
        var map = await db.GeoreferencedMaps.AsNoTracking().SingleAsync(m => m.Id == sheet);
        return new[] { map.SourceFileId, map.FileId, map.MasterFileId, map.PreviewFileId }.OfType<Guid>().Distinct().ToList();
    });

    private Task DrawAsync(string by = "publisher") => RunQueuedAsync(ProcessingJobKinds.MapSheetRender, by);

    private async Task RunQueuedAsync(string kind, string by = "publisher")
    {
        var publisher = world[by].Id;
        var queued = await world.DbAsync(db => db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == kind && j.Status == ProcessingJobStatus.Queued && j.RequestedBy == publisher)
            .OrderBy(j => j.Id).Select(j => j.Id).ToListAsync());
        foreach (var jobId in queued)
        {
            (await QueuedJob.RunAsync(world.Factory.Services, jobId)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        }
    }

    private static object MapBody(string name, Guid? cave) => new
    {
        name,
        description = (string?)null,
        mapKind = "caveMap",
        minZoom = (int?)null,
        maxZoom = (int?)null,
        attribution = (string?)null,
        defaultOpacity = 0.8,
        caveFeatureId = cave,
        cavingGroupId = (Guid?)null,
        visibility = "authenticated",
    };

    private async Task TieAsync(Guid sheet, Guid cave)
    {
        var tied = await world["publisher"].Client.PutAsJsonAsync($"{RouteOf(Sheet)}/{sheet}", MapBody(Hidden, cave));
        tied.StatusCode.ShouldBe(HttpStatusCode.OK, await tied.Content.ReadAsStringAsync());
    }

    /// <summary>A rule on one thing that lets each of these accounts read, change and share it.</summary>
    private Task RuleAsync(AccessDomain domain, Guid id, params string[] accounts) => world.DbAsync(async db =>
    {
        db.AccessEntries.AddRange(accounts.Select(a => new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = world[a].Id,
            Effect = AccessEffect.Allow,
            Domain = domain,
            Actions = AccessAction.Read | AccessAction.Write | AccessAction.Share,
            ScopeKind = AccessScopeKind.Object,
            ScopeId = id,
            GrantedBy = world["owner"].Id,
        }));
        await db.SaveChangesAsync();
    });

    /// <summary>A link between two plans; none for sheets, which no link may name.</summary>
    private async Task<Guid?> ReslinkAsync(string kind, params Guid[] things)
    {
        if (kind == Sheet)
        {
            return null;
        }

        var made = await world["publisher"].Client.PostAsJsonAsync("/api/v1/reslinks", new
        {
            relationTypeId = (long?)null,
            description = (string?)null,
            members = things.Select((id, i) => new
            {
                targetType = "document", targetId = id, isMain = false, sortOrder = i, note = (string?)null,
                anchorKind = "whole", anchor = (object?)null, anchorFileId = (Guid?)null,
            }),
        });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<long> NoticeAsync(string account, Guid sheet) => world.DbAsync(async db =>
    {
        var recipient = world[account].Id;
        NotificationQueue.Enqueue(
            db, recipient, NotificationCategory.JobCompleted, MessageTemplateCatalog.NotifyJobCompleted,
            new Dictionary<string, string>(), NotificationTargetKind.GeoreferencedMap, sheet);
        await db.SaveChangesAsync();
        return await db.Notifications.Where(n => n.RecipientUserId == recipient && n.TargetId == sheet).Select(n => n.Id).SingleAsync();
    });

    /// <summary>Removes a cave for good.</summary>
    private async Task PurgeAsync(Guid cave)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().PurgeAsync(cave);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    /// <summary>What hangs on the open cave, as its page lists it.</summary>
    private string OnTheCave => $"/api/v1/attachments?entityType=feature&entityId={openCave}";

    private static string RouteOf(string kind) => kind == Plan ? "/api/v1/documents" : "/api/v1/georeferenced-maps";

    /// <summary>Where such things are listed: the sheets have a list of their own, and a plan is on its cave.</summary>
    private string ListOf(string kind) => kind == Plan ? OnTheCave : "/api/v1/georeferenced-maps?pageSize=100";

    private async Task<HttpStatusCode> AskedAsync(string account, string address) => (await world[account].Client.GetAsync(address)).StatusCode;

    private Task<HttpStatusCode> StatusAsync(string account, string kind, Guid id) => AskedAsync(account, $"{RouteOf(kind)}/{id}");

    private async Task ShutOutAsync(string kind, Guid id)
    {
        var (_, file) = await KeptAsync(kind, id);
        foreach (var account in ShutOut)
        {
            (await StatusAsync(account, kind, id)).ShouldBe(HttpStatusCode.NotFound, account);
            (await AskedAsync(account, $"/api/v1/files/{file}")).ShouldBe(HttpStatusCode.NotFound, account);
            (await world[account].Client.GetStringAsync(ListOf(kind))).ShouldNotContain(Hidden, customMessage: account);
        }
    }

    private async Task ShownToThemAloneAsync(string kind, Guid id)
    {
        await ShutOutAsync(kind, id);
        foreach (var account in LetIn)
        {
            (await StatusAsync(account, kind, id)).ShouldBe(HttpStatusCode.OK, account);
        }
    }

    private static string? CodeOf(string body)
    {
        try
        {
            var root = JsonDocument.Parse(body).RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Every address of the application read with GET, its parameters filled with the thing and what belongs to it.</summary>
    private List<string> Addresses(string kind, Guid id, Guid document, Guid file)
    {
        var type = kind == Plan ? "document" : "georeferencedMap";
        var query = $"?bbox={WorldBbox}&search={tag}&q={tag}&query={tag}&name={tag}&format=geojson&pageSize=100&limit=100"
            + $"&kind={kind}&id={id}&entityType=feature&entityId={openCave}&targetType={type}&targetId={id}&type={type}&caveId={openCave}&zoom=12";
        return
        [
            .. world.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") ?? false)
                .Select(e => "/" + (e.RoutePattern.RawText ?? string.Empty).Trim('/'))
                .Where(p => p.StartsWith("/api/v1/", StringComparison.Ordinal))
                .Distinct()
                .Order(StringComparer.Ordinal)
                .Select(p =>
                {
                    var segments = p.Split('/');
                    return string.Join('/', segments.Select((s, i) => s.Contains('{') ? Value(segments[i - 1], s) : s)) + query;
                }),
        ];

        string Value(string before, string parameter) => (before, parameter) switch
        {
            ("documents" or "photos" or "annotated-texts", _) => document.ToString(),
            ("files", _) => file.ToString(),
            ("caves" or "features", _) => openCave.ToString(),
            ("pipeline-projects", _) => linkId.ToString(),
            ("objects", _) => type,
            ("latest" or "outputs", _) => Hidden,
            (_, _) when parameter.Contains(":int", StringComparison.Ordinal) || parameter.Contains(":long", StringComparison.Ordinal) => "1",
            _ => id.ToString(),
        };
    }
}

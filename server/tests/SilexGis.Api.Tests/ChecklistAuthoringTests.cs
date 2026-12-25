// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Authoring a list over HTTP: that somebody can actually write one, that its lines keep the
/// order and the identity they were given, that an account with no right to a list is answered
/// as though it were not there, and that rewriting a line keeps the confirmations made against
/// it.
/// </summary>
public sealed class ChecklistAuthoringTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient outsider = null!;
    private Guid ownerId;
    private Guid outsiderId;

    public ChecklistAuthoringTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"cla-own-{suffix}@t.local");

        // A Viewer, deliberately: the seeded Editors group reads past visibility at the widest
        // scope by design, so "an editor could not see it" would say nothing about the audience.
        outsiderId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"cla-out-{suffix}@t.local");

        owner = await AuthHelper.BearerClientAsync(factory, $"cla-own-{suffix}@t.local");
        outsider = await AuthHelper.BearerClientAsync(factory, $"cla-out-{suffix}@t.local");
    }

    /// <summary>
    /// The door the domain exists for: one entry naming one list, authored through the same
    /// route every other shareable object is shared through. The list's own routes answer the
    /// outsider as though it were not there until the grant, read it afterwards, and refuse what
    /// the entry did not name; the sharing route itself refuses a reader who may not manage it.
    /// </summary>
    [Fact]
    public async Task One_list_is_handed_to_one_person_by_name_through_the_object_access_route()
    {
        var created = await owner.PostAsJsonAsync("/api/v1/checklists", new
        {
            title = $"Shared list {suffix}",
            description = (string?)null,
            visibility = (int)Visibility.Private,
            items = new[] { new { text = "Permit obtained" } },
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<ChecklistPayload>())!.Id;

        var grant = new
        {
            entries = new[]
            {
                new
                {
                    subjectKind = "user",
                    subjectId = outsiderId,
                    effect = "allow",
                    actions = "Read",
                    scopeKind = "object",
                },
            },
        };

        // Before the grant: the target parses, the route answers, and the outsider is admitted
        // to nothing — not to the list, and not to its rules, which would state that it exists.
        (await outsider.GetAsync($"/api/v1/checklists/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await outsider.PutAsJsonAsync($"/api/v1/objects/checklist/{id}/access", grant))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var granted = await owner.PutAsJsonAsync($"/api/v1/objects/checklist/{id}/access", grant);
        granted.StatusCode.ShouldBe(HttpStatusCode.OK, await granted.Content.ReadAsStringAsync());

        (await outsider.GetAsync($"/api/v1/checklists/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var listing = await outsider.GetFromJsonAsync<List<ChecklistPayload>>("/api/v1/checklists");
        listing.ShouldNotBeNull();
        listing.ShouldContain(x => x.Id == id);

        // Reading is not writing, and it is not managing: the entry named one action and confers
        // that one only. A reader who may not manage the rules is refused rather than hidden
        // from, because they already know the list exists.
        (await outsider.PutAsJsonAsync($"/api/v1/checklists/{id}", new
        {
            title = $"Renamed by grantee {suffix}",
            description = (string?)null,
            visibility = (int)Visibility.Private,
            items = new[] { new { text = "Permit obtained" } },
        })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await outsider.PutAsJsonAsync($"/api/v1/objects/checklist/{id}/access", grant))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var effective = await outsider.GetFromJsonAsync<System.Text.Json.JsonElement>(
            $"/api/v1/objects/checklist/{id}/effective-access");
        (effective.GetProperty("actions").GetString() ?? string.Empty).ShouldContain("Read");

        // Withdrawing the entry withdraws the reach, so the grant above is what admitted the
        // outsider rather than anything the account already held.
        var withdrawn = await owner.PutAsJsonAsync($"/api/v1/objects/checklist/{id}/access",
            new { entries = Array.Empty<object>() });
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await outsider.GetAsync($"/api/v1/checklists/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_list_is_written_read_back_rewritten_and_deleted()
    {
        var created = await owner.PostAsJsonAsync("/api/v1/checklists", new
        {
            title = "Before we set off",
            description = "The things that have to be settled.",
            visibility = (int)Visibility.Private,
            items = new[] { new { text = "Permit obtained" }, new { text = "Key collected" } },
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());

        var list = await created.Content.ReadFromJsonAsync<ChecklistPayload>();
        list.ShouldNotBeNull();
        list.OwnerUserId.ShouldBe(ownerId);
        list.Items.Select(x => x.Text).ShouldBe(["Permit obtained", "Key collected"]);
        list.Items.Select(x => x.SortOrder).ShouldBe([0, 1]);

        var read = await owner.GetFromJsonAsync<ChecklistPayload>($"/api/v1/checklists/{list.Id}");
        read.ShouldNotBeNull();
        read.Items.Select(x => x.Text).ShouldBe(["Permit obtained", "Key collected"]);

        var listing = await owner.GetFromJsonAsync<List<ChecklistPayload>>("/api/v1/checklists");
        listing.ShouldNotBeNull();
        listing.ShouldContain(x => x.Id == list.Id);

        // Reordered, reworded and extended in one request: the order is the order they arrive in.
        var keptId = list.Items[1].Id;
        var updated = await owner.PutAsJsonAsync($"/api/v1/checklists/{list.Id}", new
        {
            title = "Before we set off",
            description = (string?)null,
            visibility = (int)Visibility.Private,
            items = new object[]
            {
                new { id = keptId, text = "Key collected from the farm" },
                new { text = "Callout arranged" },
            },
        });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());

        var after = await updated.Content.ReadFromJsonAsync<ChecklistPayload>();
        after.ShouldNotBeNull();
        after.Items.Select(x => x.Text).ShouldBe(["Key collected from the farm", "Callout arranged"]);

        // The line named by id is the same row, so anything recorded against it still is.
        after.Items[0].Id.ShouldBe(keptId);

        // The line left out of the request is gone rather than kept somewhere invisible.
        after.Items.ShouldNotContain(x => x.Text == "Permit obtained");

        var deleted = await owner.DeleteAsync($"/api/v1/checklists/{list.Id}");
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.GetAsync($"/api/v1/checklists/{list.Id}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_list_is_refused_to_an_account_its_audience_does_not_reach_and_offered_when_it_does()
    {
        var response = await owner.PostAsJsonAsync("/api/v1/checklists", new
        {
            title = $"Private list {suffix}",
            visibility = (int)Visibility.Private,
            items = new[] { new { text = "Permit obtained" } },
        });
        var mine = await response.Content.ReadFromJsonAsync<ChecklistPayload>();
        mine.ShouldNotBeNull();

        // The unreadable state is constructed rather than assumed: an account with no grant of
        // any kind over this row, against a row whose audience is nobody but its owner.
        (await outsider.GetAsync($"/api/v1/checklists/{mine.Id}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);
        var hidden = await outsider.GetFromJsonAsync<List<ChecklistPayload>>("/api/v1/checklists");
        hidden.ShouldNotBeNull();
        hidden.ShouldNotContain(x => x.Id == mine.Id);

        // Writing it is refused as absent too, so that probing by writing says no more than
        // reading does.
        var refused = await outsider.PutAsJsonAsync($"/api/v1/checklists/{mine.Id}", new
        {
            title = "Taken over",
            visibility = (int)Visibility.Private,
            items = Array.Empty<object>(),
        });
        refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await outsider.DeleteAsync($"/api/v1/checklists/{mine.Id}")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);

        // And the positive half in the same test, so the refusals above are the audience
        // answering rather than the route being broken for everyone: the same account reads the
        // same row the moment its audience reaches them.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Checklists.Where(x => x.Id == mine.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Visibility, Visibility.Authenticated));
        }

        (await outsider.GetAsync($"/api/v1/checklists/{mine.Id}")).StatusCode
            .ShouldBe(HttpStatusCode.OK);
        var offered = await outsider.GetFromJsonAsync<List<ChecklistPayload>>("/api/v1/checklists");
        offered.ShouldNotBeNull();
        offered.ShouldContain(x => x.Id == mine.Id);

        // Reading it still is not writing it: a wider audience is not a wider right.
        var stillRefused = await outsider.PutAsJsonAsync($"/api/v1/checklists/{mine.Id}", new
        {
            title = "Taken over",
            visibility = (int)Visibility.Authenticated,
            items = Array.Empty<object>(),
        });
        stillRefused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_list_needs_a_title_and_lines_that_say_something_and_a_caller_at_all()
    {
        var untitled = await owner.PostAsJsonAsync("/api/v1/checklists", new
        {
            title = string.Empty,
            visibility = (int)Visibility.Private,
            items = Array.Empty<object>(),
        });
        (await untitled.RefusedFieldsAsync()).ShouldBe(["Title"]);

        var blankLine = await owner.PostAsJsonAsync("/api/v1/checklists", new
        {
            title = "A list",
            visibility = (int)Visibility.Private,
            items = new[] { new { text = "   " } },
        });
        (await blankLine.RefusedFieldsAsync()).ShouldBe(["Items[0].Text"]);

        // The same body with a title and a line that says something is accepted, so each refusal
        // above is the one field it names and not the shape of the request.
        var accepted = await owner.PostAsJsonAsync("/api/v1/checklists", new
        {
            title = "A list",
            visibility = (int)Visibility.Private,
            items = new[] { new { text = "Rope" } },
        });
        accepted.StatusCode.ShouldBe(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync());

        var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/checklists")).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);
        var anonymousWrite = await anonymous.PostAsJsonAsync("/api/v1/checklists", new
        {
            title = "A list",
            visibility = (int)Visibility.Private,
            items = Array.Empty<object>(),
        });
        anonymousWrite.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Deleting_a_list_purposes_name_is_asked_about_first_and_then_leaves_them_naming_none()
    {
        var response = await owner.PostAsJsonAsync("/api/v1/checklists", new
        {
            title = $"Named by a purpose {suffix}",
            visibility = (int)Visibility.Authenticated,
            items = new[] { new { text = "Permit obtained" } },
        });
        var list = await response.Content.ReadFromJsonAsync<ChecklistPayload>();
        list.ShouldNotBeNull();

        long tripTypeId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var type = new TripType
            {
                Code = $"cla-{suffix}",
                Name = $"Purpose {suffix}",
                DefaultChecklistId = list.Id,
            };
            db.TripTypes.Add(type);
            await db.SaveChangesAsync();
            tripTypeId = type.Id;
        }

        // Sent without a word about the purpose, the delete is refused, and says what it would clear.
        var use = await ShouldAskAboutUseAsync(owner, $"/api/v1/checklists/{list.Id}");
        use.GetProperty("tripTypeCount").GetInt32().ShouldBe(1);
        var purpose = use.GetProperty("tripTypes").EnumerateArray().ShouldHaveSingleItem();
        purpose.GetProperty("code").GetString().ShouldBe($"cla-{suffix}");
        purpose.GetProperty("name").GetString().ShouldBe($"Purpose {suffix}");

        // Agreeing to another number is not agreeing to this one: what the caller was shown is not
        // what the delete would do any more.
        await ShouldAskAboutUseAsync(owner, $"/api/v1/checklists/{list.Id}?clearsTripTypes=0");
        await ShouldAskAboutUseAsync(owner, $"/api/v1/checklists/{list.Id}?clearsTripTypes=2");
        (await owner.GetAsync($"/api/v1/checklists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Somebody who may read the list and not delete it is not told what names it.
        var notTheirs = await outsider.DeleteAsync($"/api/v1/checklists/{list.Id}?clearsTripTypes=1");
        notTheirs.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await notTheirs.Content.ReadAsStringAsync()).ShouldNotContain($"cla-{suffix}");

        (await owner.DeleteAsync($"/api/v1/checklists/{list.Id}?clearsTripTypes=1")).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var named = await db.TripTypes.AsNoTracking()
                .Where(x => x.Id == tripTypeId)
                .Select(x => x.DefaultChecklistId)
                .FirstAsync();

            // The purpose outlives the list, naming none — rather than the list being
            // undeletable because something points at it.
            named.ShouldBeNull();
        }
    }

    /// <summary>
    /// A purpose the caller may not read is counted in the question and not named in it: the number
    /// is what the delete does, the name is somebody else's to give.
    /// </summary>
    [Fact]
    public async Task A_purpose_the_caller_may_not_read_is_counted_and_not_named()
    {
        var list = await CreateAsync($"Named out of sight {suffix}", "Permit obtained");
        await AddPurposeAsync($"clb-{suffix}", list.Id);
        await AddEntryAsync(ownerId, AccessEffect.Deny, AccessDomain.Taxonomies, AccessAction.Read);

        var answer = await owner.DeleteAsync($"/api/v1/checklists/{list.Id}");
        var body = await answer.Content.ReadAsStringAsync();
        answer.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
        var use = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("use");
        use.GetProperty("tripTypeCount").GetInt32().ShouldBe(1);
        use.GetProperty("tripTypes").GetArrayLength().ShouldBe(0);
        body.ShouldNotContain($"clb-{suffix}");

        (await owner.DeleteAsync($"/api/v1/checklists/{list.Id}?clearsTripTypes=1")).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>
    /// A list shared with one caving group is read by its members and by nobody else, and taking
    /// the entry away takes the reading away.
    /// </summary>
    [Fact]
    public async Task One_list_is_handed_to_one_caving_group_and_taken_back()
    {
        var list = await CreateAsync($"For the club {suffix}", "Permit obtained");
        var strangerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"cla-str-{suffix}@t.local");
        using var stranger = await AuthHelper.BearerClientAsync(factory, $"cla-str-{suffix}@t.local");
        Guid clubId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var club = new CavingGroup { Name = $"Checklist club {suffix}", Slug = $"checklist-club-{suffix}" };
            var other = new CavingGroup { Name = $"Other club {suffix}", Slug = $"other-club-{suffix}" };
            db.CavingGroups.AddRange(club, other);
            await db.SaveChangesAsync();
            await RosterHelper.AddMemberAsync(db, club.Id, outsiderId);
            await RosterHelper.AddMemberAsync(db, other.Id, strangerId);
            clubId = club.Id;
        }

        await ShouldReadAsMissingAsync(outsider, list.Id);

        var granted = await owner.PutAsJsonAsync($"/api/v1/objects/checklist/{list.Id}/access",
            Share("cavingGroup", clubId, "read"));
        granted.StatusCode.ShouldBe(HttpStatusCode.OK, await granted.Content.ReadAsStringAsync());

        (await outsider.GetAsync($"/api/v1/checklists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await outsider.GetFromJsonAsync<List<ChecklistPayload>>("/api/v1/checklists"))!
            .ShouldContain(x => x.Id == list.Id);
        await ShouldReadAsMissingAsync(stranger, list.Id);

        (await owner.PutAsJsonAsync($"/api/v1/objects/checklist/{list.Id}/access",
            new { entries = Array.Empty<object>() })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ShouldReadAsMissingAsync(outsider, list.Id);
    }

    /// <summary>
    /// Somebody handed every right over one list and denied reading it can do nothing to it, and is
    /// answered as though it were not there.
    /// </summary>
    [Fact]
    public async Task A_person_denied_reading_a_list_cannot_write_delete_or_share_it()
    {
        var list = await CreateAsync($"Kept from one {suffix}", "Permit obtained");
        const string everything = "read, write, delete, managePermissions";
        object Entry(string effect, string actions) => new
        {
            subjectKind = "user", subjectId = outsiderId, effect, actions, scopeKind = "object",
        };

        async Task ShareAsync(params object[] entries)
        {
            var saved = await owner.PutAsJsonAsync($"/api/v1/objects/checklist/{list.Id}/access", new { entries });
            saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        }

        // The rights alone admit every act, so what refuses them below is the denied reading.
        await ShareAsync(Entry("allow", everything));
        (await outsider.PutAsJsonAsync($"/api/v1/checklists/{list.Id}", Body("Reworded", [(null, "Permit obtained")])))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await outsider.GetAsync($"/api/v1/objects/checklist/{list.Id}/access")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await ShareAsync(Entry("allow", everything), Entry("deny", "read"));
        await ShouldReadAsMissingAsync(outsider, list.Id);
        (await outsider.PutAsJsonAsync($"/api/v1/checklists/{list.Id}", Body("Taken over", [(null, "Permit obtained")])))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await outsider.PutAsJsonAsync($"/api/v1/objects/checklist/{list.Id}/access",
            new { entries = Array.Empty<object>() })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await outsider.DeleteAsync($"/api/v1/checklists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var after = await owner.GetFromJsonAsync<ChecklistPayload>($"/api/v1/checklists/{list.Id}");
        after!.Title.ShouldBe("Reworded");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        outsider?.Dispose();
        factory.Dispose();
    }

    /// <summary>
    /// The audience arrives as the name the wire uses rather than as the enum, because that is
    /// what the client is handed and reading it any other way here would test a shape nobody
    /// receives.
    /// </summary>
    /// <summary>
    /// A caller with no account reaches none of a list's routes, and the answer is the same for a
    /// list that exists as for one that does not.
    /// </summary>
    /// <remarks>
    /// The update and delete handlers carry their own "no caller" branch beside the group's
    /// authorisation; this is what pins the answer either way, against a real list whose owner
    /// reads it in the same test.
    /// </remarks>
    [Fact]
    public async Task A_caller_with_no_account_reads_rewrites_and_deletes_nothing()
    {
        var list = await CreateAsync($"Not for strangers {suffix}", "Permit obtained");
        (await owner.GetAsync($"/api/v1/checklists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var anonymous = factory.CreateClient();
        (await anonymous.GetAsync($"/api/v1/checklists/{list.Id}")).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PutAsJsonAsync($"/api/v1/checklists/{list.Id}", Body("Taken", [])))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync($"/api/v1/checklists/{list.Id}")).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);

        var after = await owner.GetFromJsonAsync<ChecklistPayload>($"/api/v1/checklists/{list.Id}");
        after!.Title.ShouldBe(list.Title);
        after.Items.Select(x => x.Text).ShouldBe(["Permit obtained"]);
    }

    /// <summary>
    /// More lines than a list may hold is refused whole on a rewrite, as it is on a create.
    /// </summary>
    [Fact]
    public async Task A_rewrite_with_more_lines_than_a_list_may_hold_is_refused_and_changes_nothing()
    {
        var list = await CreateAsync($"Bounded {suffix}", "Permit obtained");

        var refused = await owner.PutAsJsonAsync($"/api/v1/checklists/{list.Id}", new
        {
            title = list.Title,
            visibility = (int)Visibility.Private,
            items = Enumerable.Range(1, 201).Select(i => new { text = $"Line {i}" }).ToArray(),
        });
        (await refused.RefusedFieldsAsync()).ShouldBe(["Items"]);

        var untouched = await owner.GetFromJsonAsync<ChecklistPayload>($"/api/v1/checklists/{list.Id}");
        untouched!.Items.Select(x => x.Text).ShouldBe(["Permit obtained"]);

        var exactly = await owner.PutAsJsonAsync($"/api/v1/checklists/{list.Id}", new
        {
            title = list.Title,
            visibility = (int)Visibility.Private,
            items = Enumerable.Range(1, 200).Select(i => new { text = $"Line {i}" }).ToArray(),
        });
        exactly.StatusCode.ShouldBe(HttpStatusCode.OK, await exactly.Content.ReadAsStringAsync());
        (await exactly.Content.ReadFromJsonAsync<ChecklistPayload>())!.Items.Count.ShouldBe(200);
    }

    /// <summary>
    /// A line naming a line of somebody else's list is a new line here, and the other list's line
    /// — and its text — is left exactly as it was.
    /// </summary>
    /// <remarks>
    /// The id is how a rewrite keeps the confirmations made against a line, so it is only ever
    /// looked up among this list's own lines. Looking it up anywhere else would let one author
    /// move, reword or take over a line of a list they may not write.
    /// </remarks>
    [Fact]
    public async Task A_line_naming_another_lists_line_is_a_new_line_and_the_other_list_is_untouched()
    {
        var theirs = await CreateAsync($"Theirs {suffix}", "Rope checked");
        var mine = await CreateAsync($"Mine {suffix}", "Permit obtained");
        var foreignLine = theirs.Items.Single().Id;

        var rewritten = await owner.PutAsJsonAsync(
            $"/api/v1/checklists/{mine.Id}",
            Body(mine.Title, [(foreignLine, "Borrowed line")]));
        rewritten.StatusCode.ShouldBe(HttpStatusCode.OK, await rewritten.Content.ReadAsStringAsync());
        var line = (await rewritten.Content.ReadFromJsonAsync<ChecklistPayload>())!.Items.ShouldHaveSingleItem();
        line.Id.ShouldNotBe(foreignLine);
        line.Text.ShouldBe("Borrowed line");

        var other = await owner.GetFromJsonAsync<ChecklistPayload>($"/api/v1/checklists/{theirs.Id}");
        other!.Items.ShouldHaveSingleItem().Id.ShouldBe(foreignLine);
        other.Items.Single().Text.ShouldBe("Rope checked");
    }

    /// <summary>
    /// Naming one line twice in one rewrite is refused, and the list is left as it was.
    /// </summary>
    /// <remarks>
    /// One row cannot stand in two places of one list. Accepted, the answer would list the line
    /// twice while the store held it once, at whichever place came last.
    /// </remarks>
    [Fact]
    public async Task A_rewrite_naming_one_line_twice_is_refused_and_changes_nothing()
    {
        var list = await CreateAsync($"Twice {suffix}", "Permit obtained", "Rope checked");
        var first = list.Items.Single(x => x.Text == "Permit obtained").Id;

        var refused = await owner.PutAsJsonAsync(
            $"/api/v1/checklists/{list.Id}",
            Body(list.Title, [(first, "Permit obtained"), (first, "Permit obtained again")]));
        var body = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
        // Its own code rather than the generic one, so a screen can say what is wrong without
        // parsing the message.
        System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("code").GetString()
            .ShouldBe("checklist.line_repeated");

        var after = await owner.GetFromJsonAsync<ChecklistPayload>($"/api/v1/checklists/{list.Id}");
        after!.Items.OrderBy(x => x.SortOrder).Select(x => x.Text).ShouldBe(["Permit obtained", "Rope checked"]);

        // A request with that problem and another one as well is described by neither code alone,
        // and falls back to the generic answer that lists both.
        using var twoProblems = await owner.PutAsJsonAsync(
            $"/api/v1/checklists/{list.Id}",
            Body(string.Empty, [(first, "Permit obtained"), (first, "Permit obtained again")]));
        var both = await twoProblems.Content.ReadAsStringAsync();
        twoProblems.StatusCode.ShouldBe(HttpStatusCode.BadRequest, both);
        System.Text.Json.JsonDocument.Parse(both).RootElement.GetProperty("code").GetString()
            .ShouldBe("validation.failed");

        // The same rewrite naming each line once goes through.
        var second = list.Items.Single(x => x.Text == "Rope checked").Id;
        using var allowed = await owner.PutAsJsonAsync(
            $"/api/v1/checklists/{list.Id}",
            Body(list.Title, [(second, "Rope checked"), (first, "Permit obtained")]));
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Each row of the listing carries the version a read of that one list hands out, so an edit
    /// opened from the listing sends the version the row was shown at: accepted while it is
    /// current, refused as stale once the list has changed since.
    /// </summary>
    [Fact]
    public async Task Each_listed_list_carries_its_version_and_an_edit_sent_with_it_is_checked()
    {
        var first = await CreateAsync($"Versioned list A {suffix}", "Permit obtained");
        var second = await CreateAsync($"Versioned list B {suffix}", "Rope checked");

        var listing = await owner.GetAsync("/api/v1/checklists");
        listing.StatusCode.ShouldBe(HttpStatusCode.OK, await listing.Content.ReadAsStringAsync());
        var rows = System.Text.Json.JsonDocument.Parse(await listing.Content.ReadAsStringAsync())
            .RootElement.EnumerateArray()
            .ToDictionary(
                x => x.GetProperty("id").GetGuid(),
                x => x.TryGetProperty("version", out var v) ? v.GetString() : null);

        foreach (var id in new[] { first.Id, second.Id })
        {
            var one = await owner.GetAsync($"/api/v1/checklists/{id}");
            one.StatusCode.ShouldBe(HttpStatusCode.OK);
            rows[id].ShouldNotBeNullOrEmpty();
            rows[id].ShouldBe(one.Headers.ETag!.Tag);
        }

        using var current = await owner.PutWithIfMatchAsync(
            $"/api/v1/checklists/{first.Id}",
            Body(first.Title, [(first.Items[0].Id, "Permit obtained and filed")]),
            rows[first.Id]!);
        current.StatusCode.ShouldBe(HttpStatusCode.OK, await current.Content.ReadAsStringAsync());

        // The row was shown before that edit: sending its version again is a stale write.
        using var stale = await owner.PutWithIfMatchAsync(
            $"/api/v1/checklists/{first.Id}",
            Body(first.Title, [(first.Items[0].Id, "Permit lost")]),
            rows[first.Id]!);
        stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed, await stale.Content.ReadAsStringAsync());
    }

    private async Task<ChecklistPayload> CreateAsync(string title, params string[] lines)
    {
        var created = await owner.PostAsJsonAsync("/api/v1/checklists", new
        {
            title,
            visibility = (int)Visibility.Private,
            items = lines.Select(text => new { text }).ToArray(),
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<ChecklistPayload>())!;
    }

    /// <summary>
    /// A list this caller may not read is answered in every byte as one that was never there.
    /// </summary>
    private static async Task ShouldReadAsMissingAsync(HttpClient client, Guid id)
    {
        var hidden = await client.GetAsync($"/api/v1/checklists/{id}");
        var missing = await client.GetAsync($"/api/v1/checklists/{Guid.CreateVersion7()}");
        hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        Said(await hidden.Content.ReadAsStringAsync()).ShouldBe(Said(await missing.Content.ReadAsStringAsync()));

        // Everything but the request's own trace id, which differs between any two answers.
        static string Said(string body) => string.Join('\n', System.Text.Json.JsonDocument.Parse(body)
            .RootElement.EnumerateObject()
            .Where(p => p.Name is not "traceId" and not "instance")
            .Select(p => $"{p.Name}={p.Value.GetRawText()}"));
    }

    private static async Task<System.Text.Json.JsonElement> ShouldAskAboutUseAsync(HttpClient client, string route)
    {
        var answer = await client.DeleteAsync(route);
        var body = await answer.Content.ReadAsStringAsync();
        answer.StatusCode.ShouldBe(HttpStatusCode.Conflict, body);
        var problem = System.Text.Json.JsonDocument.Parse(body).RootElement;
        problem.GetProperty("code").GetString().ShouldBe("checklist.in_use");
        return problem.GetProperty("use");
    }

    private static object Share(string subjectKind, Guid subjectId, string actions) => new
    {
        entries = new[] { new { subjectKind, subjectId, effect = "allow", actions, scopeKind = "object" } },
    };

    private async Task AddPurposeAsync(string code, Guid checklistId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.TripTypes.Add(new TripType { Code = code, Name = $"Purpose {code}", DefaultChecklistId = checklistId });
        await db.SaveChangesAsync();
    }

    private async Task AddEntryAsync(Guid userId, AccessEffect effect, AccessDomain domain, AccessAction actions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = effect,
            Domain = domain,
            Actions = actions,
            ScopeKind = AccessScopeKind.All,
        });
        await db.SaveChangesAsync();
    }

    private static object Body(string title, (Guid? Id, string Text)[] lines) => new
    {
        title,
        visibility = (int)Visibility.Private,
        items = lines.Select(line => new { id = line.Id, text = line.Text }).ToArray(),
    };

    private sealed record ChecklistPayload(
        Guid Id,
        string Title,
        string? Description,
        Guid OwnerUserId,
        Guid? CavingGroupId,
        string Visibility,
        List<ChecklistItemPayload> Items);

    private sealed record ChecklistItemPayload(Guid Id, string Text, int SortOrder);
}

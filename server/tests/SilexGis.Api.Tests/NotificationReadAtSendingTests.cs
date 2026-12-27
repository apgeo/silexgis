// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Notifications;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A mail names what it is about, so whether its recipient may read that is decided when it is
/// sent and not only when it was queued: the inbox's own answer, asked at the last moment before
/// the words leave. What the recipient may not read sends nothing; the inbox keeps the line, with
/// its category and its date alone.
/// </summary>
/// <remarks>
/// Every refusal is paired with the same notice reaching people the rule does not name, over the
/// same cave. Nobody without an account is ever sent a notice.
/// </remarks>
public sealed class NotificationReadAtSendingTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];
    private readonly TestTimeProvider clock = new(DateTimeOffset.UtcNow);

    private Person owner = null!;
    private Person denied = null!;
    private Person bystander = null!;
    private Person administrator = null!;
    private Guid cave;

    public NotificationReadAtSendingTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?> { ["Auth:RateLimitPerMinute"] = "500" },
            services => services.AddSingleton<TimeProvider>(clock));

    public async ValueTask InitializeAsync()
    {
        owner = await PersonAsync(GlobalRoles.Editor, "own");
        denied = await PersonAsync(GlobalRoles.Viewer, "den");
        bystander = await PersonAsync(GlobalRoles.Viewer, "bys");
        administrator = await PersonAsync(GlobalRoles.Admin, "adm");

        long caveTypeId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
        }

        cave = await CreatedAsync(await owner.Client.PostAsJsonAsync("/api/v1/caves", new
        {
            name = CaveName,
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        }));

        // A drain settles whatever is due in the class's database, whoever it is for.
        await using var cleaning = factory.Services.CreateAsyncScope();
        await cleaning.ServiceProvider.GetRequiredService<SilexGisDbContext>().Notifications.ExecuteDeleteAsync();
        factory.Messages.Clear();
    }

    private string CaveName => $"Invented cave {tag}";

    private IEnumerable<Person> Everybody => [owner, denied, bystander, administrator];

    [Fact]
    public async Task A_survey_upload_s_notice_is_not_mailed_to_somebody_since_refused_the_cave()
    {
        await QueueUploadNoticesAsync($"Invented survey {tag}");
        await RefuseAsync(denied, administrator);
        await DrainAsync();

        MailTo(denied).Count.ShouldBe(0);
        (await DeliveriesAsync(denied)).ShouldBeEmpty("a mail not sent is not left waiting either");
        foreach (var person in new[] { owner, bystander, administrator })
        {
            var mail = MailTo(person).ShouldHaveSingleItem(person.Email);
            mail.Body.ShouldContain(CaveName);
        }

        // What the inbox says of the same notice, which the mail now follows.
        var line = await InboxLineAsync(denied);
        line.GetProperty("targetWithheld").GetBoolean().ShouldBeTrue();
        line.GetRawText().ShouldNotContain(CaveName);
        (await InboxLineAsync(bystander)).GetProperty("targetWithheld").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_daily_summary_leaves_out_the_line_and_keeps_the_others()
    {
        foreach (var person in Everybody)
        {
            await DailyAsync(person);
        }

        // A line of a summary is the notice's subject, which names the survey.
        var closed = $"Invented closed survey {tag}";
        var open = $"Invented open survey {tag}";
        await QueueUploadNoticesAsync(closed);
        await QueueUploadNoticesAsync(open, await AnotherCaveAsync($"Invented neighbour {tag}"));
        await DrainAsync();
        Everybody.SelectMany(MailTo).ShouldBeEmpty("held for the summary");

        await RefuseAsync(denied, administrator);
        await MakeSummariesDueAsync();
        await SummariseAsync();

        var summary = MailTo(denied).ShouldHaveSingleItem();
        summary.Body.ShouldContain(open);
        summary.Body.ShouldNotContain(closed);
        foreach (var person in new[] { owner, bystander, administrator })
        {
            var whole = MailTo(person).ShouldHaveSingleItem(person.Email);
            whole.Body.ShouldContain(open);
            whole.Body.ShouldContain(closed);
        }
    }

    /// <summary>
    /// A rule may give somebody an action without Read, or give Read to somebody a deny already
    /// keeps out. Neither may learn from the mail about the rule what the record is called.
    /// </summary>
    [Theory]
    [InlineData("event")]
    [InlineData("checklist")]
    [InlineData("tripLog")]
    public async Task A_mail_about_changed_rights_goes_only_to_who_may_read_the_record(string kind)
    {
        var name = $"Invented {kind} {tag}";
        var id = await PrivateRecordAsync(kind, name);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Notifications.ExecuteDeleteAsync();
        }

        var saved = await owner.Client.PutAsJsonAsync($"/api/v1/objects/{kind}/{id}/access", new
        {
            entries = new[]
            {
                new { subjectKind = "user", subjectId = denied.Id, effect = "allow", actions = "write", scopeKind = "object" },
                new { subjectKind = "user", subjectId = bystander.Id, effect = "allow", actions = "read", scopeKind = "object" },
                new { subjectKind = "user", subjectId = administrator.Id, effect = "allow", actions = "write", scopeKind = "object" },
            },
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        await DrainAsync();

        MailTo(denied).Count.ShouldBe(0);
        MailTo(bystander).ShouldHaveSingleItem().Body.ShouldContain(name);
        MailTo(administrator).ShouldHaveSingleItem().Body.ShouldContain(name);

        var inbox = await denied.Client.GetAsync("/api/v1/notifications/");
        (await inbox.Content.ReadAsStringAsync()).ShouldNotContain(name);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        foreach (var person in new[] { owner, denied, bystander, administrator })
        {
            person?.Client.Dispose();
        }

        factory.Dispose();
    }

    // ---- helpers

    private sealed record Person(Guid Id, string Email, HttpClient Client);

    private async Task<Person> PersonAsync(string role, string who)
    {
        var email = $"nrs-{who}-{tag}@t.local";
        var id = await AuthHelper.CreateUserAsync(factory, role, email);
        return new Person(id, email, await AuthHelper.BearerClientAsync(factory, email));
    }

    private IReadOnlyList<SentMessage> MailTo(Person person) =>
        [.. factory.Messages.Messages.Where(m => string.Equals(m.Recipient, person.Email, StringComparison.OrdinalIgnoreCase))];

    /// <summary>The notice each person gets when an upload of the cave's survey they asked for ends.</summary>
    private async Task QueueUploadNoticesAsync(string title, Guid? of = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        foreach (var person in Everybody)
        {
            var upload = new SurveyUpload
            {
                SurveyTitle = title,
                CaveFeatureId = of ?? cave,
                CaveSurveyId = Guid.NewGuid(),
                UploadBatchId = Guid.NewGuid(),
                RequestedBy = person.Id,
            };
            await SurveyUploadNotices.QueueAsync(db, upload, succeeded: true, CancellationToken.None);
        }

        await db.SaveChangesAsync();
    }

    private async Task RefuseAsync(params Person[] people)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.AddRange(people.Select(person => new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User, SubjectId = person.Id, Effect = AccessEffect.Deny,
            Domain = AccessDomain.Features, Actions = AccessAction.Read,
            ScopeKind = AccessScopeKind.Object, ScopeFeatureId = cave,
        }));
        await db.SaveChangesAsync();
    }

    private async Task DrainAsync()
    {
        int pass;
        do
        {
            await using var scope = factory.Services.CreateAsyncScope();
            pass = await scope.ServiceProvider.GetRequiredService<NotificationDeliveryService>().RunOnceAsync(CancellationToken.None);
        }
        while (pass > 0);
    }

    /// <summary>Sends every due summary; a pass takes one recipient.</summary>
    private async Task SummariseAsync()
    {
        int pass;
        do
        {
            await using var scope = factory.Services.CreateAsyncScope();
            pass = await scope.ServiceProvider.GetRequiredService<NotificationDeliveryService>().RunDigestAsync(CancellationToken.None);
        }
        while (pass > 0);
    }

    private static async Task DailyAsync(Person person)
    {
        var saved = await person.Client.PutAsJsonAsync("/api/v1/me/notifications/", new
        {
            categories = new[] { new { category = "jobCompleted", channels = new[] { new { channel = "email", choice = "daily" } } } },
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }

    private async Task MakeSummariesDueAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.NotificationDeliveries.Where(d => d.Status == NotificationDeliveryStatus.Deferred)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.NotBefore, clock.Now.AddMinutes(-1)));
    }

    private async Task<List<NotificationDelivery>> DeliveriesAsync(Person person)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().NotificationDeliveries.AsNoTracking()
            .Where(d => d.RecipientUserId == person.Id).ToListAsync();
    }

    private static async Task<JsonElement> InboxLineAsync(Person person)
    {
        var page = await person.Client.GetFromJsonAsync<JsonElement>("/api/v1/notifications/");
        return page.GetProperty("items").EnumerateArray().ShouldHaveSingleItem(person.Email);
    }

    private async Task<Guid> AnotherCaveAsync(string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        return await CreatedAsync(await owner.Client.PostAsJsonAsync("/api/v1/caves", new
        {
            name, caveTypeId, visibility = "authenticated", locationProtected = false, explorationStatus = "Unknown", isShowCave = false,
        }));
    }

    private async Task<Guid> PrivateRecordAsync(string kind, string name) => kind switch
    {
        "event" => await CreatedAsync(await owner.Client.PostAsJsonAsync("/api/v1/events", new
        {
            title = name, kind = "clubMeeting", startDate = "2026-07-02", visibility = "private",
        })),
        "checklist" => await OwnedRowAsync(new Checklist { Title = name, OwnerUserId = owner.Id, Visibility = Visibility.Private }),
        _ => await OwnedRowAsync(new TripLog
        {
            Title = name, TripDate = new DateOnly(2026, 7, 2), OwnerUserId = owner.Id, Visibility = Visibility.Private,
        }),
    };

    private async Task<Guid> OwnedRowAsync(IProtectedEntity row)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private static async Task<Guid> CreatedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }
}

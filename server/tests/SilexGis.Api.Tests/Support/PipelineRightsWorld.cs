// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// The accounts, the club, the caves and the linked repositories the rights of a link are tried
/// against: each account holds what it holds through the routes an installation uses — a club's
/// roster, a seeded group, a grant on the cave, a grant on the link — never by a row written past
/// them, except the one membership of the Administrators group, which has no route of its own.
/// </summary>
/// <remarks>
/// Every repository is made on disk of an invented Therion project and read through a
/// <c>file://</c> address the host allows. Nothing here is a real cave or a real person.
/// </remarks>
internal sealed class PipelineRightsWorld : IAsyncDisposable
{
    public const string InventedConfig =
        "encoding utf-8\n"
        + "source cave.th\n"
        + "layout local\n  scale 1 500\nendlayout\n"
        + "export map -o cave.pdf -layout local\n";

    public const string InventedSurvey =
        "encoding utf-8\n"
        + "survey invented_cave\n"
        + "  centreline\n"
        + "    data normal from to length compass clino\n"
        + "    1 2 10.0 0 0\n"
        + "    2 3 8.5 90 -5\n"
        + "  endcentreline\n"
        + "endsurvey\n";

    public const string AllLinkActions = "read, write, execute, delete, managePermissions, share";

    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly Dictionary<string, Account> accounts = [];

    private PipelineRightsWorld(SilexGisApiFactory factory, string filesRoot, FakeSurveyCompiler compiler)
    {
        Factory = factory;
        FilesRoot = filesRoot;
        Compiler = compiler;
    }

    public SilexGisApiFactory Factory { get; }

    /// <summary>Where the application of a world on a socket is reached.</summary>
    public string Address => Factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    public string FilesRoot { get; }

    public FakeSurveyCompiler Compiler { get; }

    public long CaveTypeId { get; private set; }

    public Guid ClubId { get; private set; }

    public HttpClient Anonymous => Factory.CreateClient();

    public Account this[string name] => accounts[name];

    public IReadOnlyCollection<Account> Accounts => accounts.Values;

    /// <summary>An account of the world: its id and a signed-in client.</summary>
    public sealed record Account(string Name, Guid Id, HttpClient Client);

    public static SilexGisApiFactory Host(
        string connectionString,
        string filesRoot,
        FakeSurveyCompiler compiler,
        bool enabled = true,
        Action<IServiceCollection>? configure = null,
        IReadOnlyDictionary<string, string?>? settings = null) => new(
        connectionString,
        new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Pipeline:Enabled"] = enabled ? "true" : "false",
            ["Pipeline:AllowLocalRepositories"] = "true",
            ["Pipeline:StoreMinFreeBytes"] = "1048576",
        }.Concat(settings ?? new Dictionary<string, string?>()).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value),
        services =>
        {
            // The tests run every job and every watch themselves.
            JobWorkers.RemoveFrom(services);
            foreach (var scheduler in services.Where(s => s.ImplementationType == typeof(PipelineScheduler)).ToList())
            {
                services.Remove(scheduler);
            }

            services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(compiler));
            configure?.Invoke(services);
        });

    /// <summary>
    /// The world with its owner (an Editor, on the club's roster) and a full administrator; the
    /// other accounts are added by name as a test needs them.
    /// </summary>
    /// <param name="compiler">The stand-in compiler builds use; one that writes every output unless given.</param>
    /// <param name="configure">Changes to the host's services after the world's own: stand-ins a test needs.</param>
    /// <param name="settings">Settings beside the world's own, which they override.</param>
    /// <param name="onSocket">
    /// The application listens on a port of this machine (<see cref="Address"/>), for a program beside
    /// the test. The world's clients speak to it there as well.
    /// </param>
    public static async Task<PipelineRightsWorld> CreateAsync(
        string connectionString,
        bool enabled = true,
        FakeSurveyCompiler? compiler = null,
        Action<IServiceCollection>? configure = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        bool onSocket = false)
    {
        var filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-pipeline-rights-{Guid.NewGuid():N}");
        compiler ??= new FakeSurveyCompiler();
        var factory = Host(connectionString, filesRoot, compiler, enabled, configure, settings);
        if (onSocket)
        {
            factory.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
            factory.StartServer();
        }

        var world = new PipelineRightsWorld(factory, filesRoot, compiler);
        await world.AddAsync("admin", GlobalRoles.Admin);
        await world.AddAsync("owner", GlobalRoles.Editor);
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            world.CaveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes
                .Select(t => t.Id).FirstAsync();
        }

        var club = await world["admin"].Client.PostAsJsonAsync("/api/v1/caving-groups", new
        {
            name = $"Invented Club {world.suffix}",
            description = (string?)null,
            website = (string?)null,
        });
        club.StatusCode.ShouldBe(HttpStatusCode.Created, await club.Content.ReadAsStringAsync());
        world.ClubId = (await club.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await world.EnrolAsync("owner");
        return world;
    }

    public async Task<Account> AddAsync(string name, string role)
    {
        var email = $"rights-{name}-{suffix}@t.local";
        var id = await AuthHelper.CreateUserAsync(Factory, role, email);
        var account = new Account(name, id, await AuthHelper.BearerClientAsync(Factory, email));
        accounts[name] = account;
        return account;
    }

    /// <summary>Puts the account on the club's roster as an ordinary member, through the route.</summary>
    public async Task EnrolAsync(string name) =>
        (await this["admin"].Client.PostAsJsonAsync($"/api/v1/caving-groups/{ClubId}/members", new
        {
            caverId = await RosterHelper.CaverIdForAsync(Factory, this[name].Id),
            role = "member",
        })).StatusCode.ShouldBe(HttpStatusCode.OK);

    /// <summary>
    /// Makes the account a member of the shipped Administrators group — which holds the right to
    /// delete accounts and most of every domain without being the full administrators.
    /// </summary>
    public async Task JoinAdministratorsAsync(string name)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var group = await db.PermissionGroups.SingleAsync(g => g.Slug == SeededPermissionGroups.AdministratorsSlug);
        db.PermissionGroupMembers.Add(new PermissionGroupMember
        {
            PermissionGroupId = group.Id,
            MemberKind = AccessSubjectKind.User,
            MemberId = this[name].Id,
        });
        await db.SaveChangesAsync();
    }

    public async Task<Guid> CreateCaveAsync(
        string by = "owner", bool locationProtected = false, string visibility = "authenticated", bool inClub = true)
    {
        var response = await this[by].Client.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Rights Cave {Guid.NewGuid():N}"[..28],
            caveTypeId = CaveTypeId,
            visibility,
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
            cavingGroupId = inClub ? ClubId : (Guid?)null,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>A repository on disk holding an invented project, committed once.</summary>
    public TestGitRepository Repository()
    {
        var repository = TestGitRepository.Create(FilesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        return repository;
    }

    public static object LinkBody(
        string url,
        string name = "Invented repository",
        string branch = "main",
        string? username = null,
        string? token = null,
        bool clearToken = false,
        bool watching = false,
        string? visibility = null,
        Guid? cavingGroupId = null,
        JsonObject? definition = null) => new
        {
            name,
            repositoryUrl = url,
            branch,
            username,
            token,
            clearToken,
            definition = definition ?? DefaultSettings.Document(),
            watching,
            visibility,
            cavingGroupId,
        };

    public async Task<JsonElement> LinkAsync(Guid caveId, string url, string by = "owner", string? token = null,
        bool watching = false, string? visibility = null, Guid? cavingGroupId = null, JsonObject? definition = null)
    {
        var response = await this[by].Client.PostAsJsonAsync(
            $"/api/v1/caves/{caveId}/pipeline-projects",
            LinkBody(url, token: token, watching: watching, visibility: visibility, cavingGroupId: cavingGroupId, definition: definition));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Replaces the rules anchored on an object, as its permissions page does.</summary>
    public async Task<HttpResponseMessage> GrantAsync(
        string by, string entityType, Guid id, params (Guid Subject, string Actions, string Effect)[] entries) =>
        await this[by].Client.PutAsJsonAsync($"/api/v1/objects/{entityType}/{id}/access", new
        {
            entries = entries.Select(e => new
            {
                subjectKind = "user",
                subjectId = e.Subject,
                effect = e.Effect,
                actions = e.Actions,
                scopeKind = "object",
            }).ToArray(),
        });

    public async Task GrantOnLinkAsync(Guid linkId, params (Guid Subject, string Actions)[] entries) =>
        (await GrantAsync("owner", "pipelineProject", linkId, [.. entries.Select(e => (e.Subject, e.Actions, "allow"))]))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

    public async Task GrantOnCaveAsync(Guid caveId, params (Guid Subject, string Actions, string Effect)[] entries)
    {
        var response = await GrantAsync("owner", "feature", caveId, entries);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    public async Task<Guid> BuildAsync(Guid linkId, string by = "owner")
    {
        var response = await this[by].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/builds", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    public async Task<T> DbAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    public async Task DbAsync(Func<SilexGisDbContext, Task> write)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await write(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    /// <summary>Runs one look of the watch over every watched link, as its job would.</summary>
    public async Task PollAsync()
    {
        var jobId = await DbAsync(async db =>
        {
            var job = new ProcessingJob { Kind = ProcessingJobKinds.PipelinePoll };
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync();
            return job.Id;
        });
        await QueuedJob.RunAsync(Factory.Services, jobId);
    }

    /// <summary>
    /// Turns the pipeline lane until no step is ready — the fetch, the plan, the compile and the
    /// release, each a job of its own — and answers the release the build ended with, if any.
    /// </summary>
    public async Task<Guid?> RunBuildAsync(Guid runId)
    {
        var lane = new QueuePipeline.LaneWorker(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(), Factory.Services.GetRequiredService<IConfiguration>());
        for (var turn = 0; turn < 20; turn++)
        {
            await DbAsync(db => db.ProcessingJobs
                .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued && j.NotBefore != null)
                .ExecuteUpdateAsync(x => x.SetProperty(j => j.NotBefore, (DateTimeOffset?)null)));
            if (!await lane.TurnAsync(CancellationToken.None))
            {
                break;
            }
        }

        return await DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == runId)
            .Select(r => r.ReleaseId).SingleAsync());
    }

    /// <summary>Makes a link due a look again, as the passing of the interval would.</summary>
    public Task ForgetLastPollAsync(Guid linkId) => DbAsync(db => db.PipelineProjects
        .Where(p => p.Id == linkId)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastPolledAt, (DateTimeOffset?)null)));

    /// <summary>
    /// What a route answered, in the words of the matrix: <c>ok</c> when the rights let the
    /// request through (whatever the state of the link then said), <c>404</c> when the caller was
    /// told there is nothing there, <c>403</c> for a plain refusal, <c>cave</c> when Write on the
    /// cave was missing, <c>exceeds</c> when the caller may not give ownership, <c>401</c> without
    /// a session.
    /// </summary>
    public static async Task<string> VerdictAsync(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        if (status == 401)
        {
            return "401";
        }

        if (status < 400 || status is 409 or 422)
        {
            return "ok";
        }

        var code = await CodeAsync(response);
        return status switch
        {
            404 when code == "pipeline_step.not_found" => "ok",
            404 => "404",
            403 when code == "pipeline_project.cave_write_required" => "cave",
            403 when code == "pipeline_project.hand_over_exceeds" => "exceeds",
            403 => "403",
            _ => $"{status}:{code}",
        };
    }

    public static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        if (Directory.Exists(FilesRoot))
        {
            Directory.Delete(FilesRoot, recursive: true);
        }
    }
}

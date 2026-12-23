// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The accounts and tokens half of the application's client, against a running git server: what
/// each call asks of it, and what its refusals are read as.
/// </summary>
[Collection(GitServerContainerFixture.Collection)]
public sealed class ForgejoGitServerAccountTests(GitServerContainerFixture git, PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task An_account_is_made_listed_renamed_closed_to_sign_in_reopened_and_deleted()
    {
        var server = git.Server();
        var name = Unique("acct");

        var made = await server.CreateUserAsync(name, name + "@users.git.invalid", Password(), None);

        made.Username.ShouldBe(name);
        made.SignInAllowed.ShouldBeTrue();
        made.Administrator.ShouldBeFalse();
        (await server.ListUsersAsync(None)).ShouldContain(u => u.Id == made.Id && u.Email == name + "@users.git.invalid");

        var again = await Should.ThrowAsync<GitServerException>(() => server.CreateUserAsync(name, name + "-2@users.git.invalid", Password(), None));
        again.Failure.ShouldBe(GitServerFailure.Conflict);

        var renamed = name + "-r";
        await server.RenameUserAsync(made.Id, renamed, None);
        (await server.ListUsersAsync(None)).Single(u => u.Id == made.Id).Username.ShouldBe(renamed);

        await server.SetSignInAllowedAsync(made.Id, false, None);
        (await server.ListUsersAsync(None)).Single(u => u.Id == made.Id).SignInAllowed.ShouldBeFalse();
        await server.SetSignInAllowedAsync(made.Id, true, None);
        (await server.ListUsersAsync(None)).Single(u => u.Id == made.Id).SignInAllowed.ShouldBeTrue();

        await server.DeleteUserAsync(made.Id, None);
        (await server.ListUsersAsync(None)).ShouldNotContain(u => u.Id == made.Id);
    }

    [Theory]
    [InlineData("-leading")]
    [InlineData("has space")]
    public async Task A_name_the_server_does_not_take_is_a_refusal_not_a_failure(string name)
    {
        var refused = await Should.ThrowAsync<GitServerException>(() => git.Server().CreateUserAsync(name, Unique("bad") + "@users.git.invalid", Password(), None));

        refused.Failure.ShouldBe(GitServerFailure.Refused);
    }

    [Fact]
    public async Task A_token_is_made_with_one_scope_listed_without_its_secret_its_name_unique_and_deleted()
    {
        var server = git.Server();
        var user = await server.CreateUserAsync(Unique("tok"), Unique("tok") + "@users.git.invalid", Password(), None);
        var tokenName = GitTokenRules.RemoteName(Guid.CreateVersion7());

        var made = await server.CreateTokenAsync(user.Id, tokenName, GitTokenAccess.Read, None);

        made.Secret.ShouldNotBeNullOrEmpty();
        made.Name.ShouldBe(tokenName);
        var listed = (await server.ListTokensAsync(user.Id, None)).ShouldHaveSingleItem();
        listed.Id.ShouldBe(made.Id);
        listed.Secret.ShouldBeNull();

        var twice = await Should.ThrowAsync<GitServerException>(() => server.CreateTokenAsync(user.Id, tokenName, GitTokenAccess.Write, None));
        twice.Failure.ShouldBe(GitServerFailure.Conflict);

        // A read token reaches the API as its holder, and nothing an administrator may.
        using var holder = git.Client(asService: false);
        holder.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("token", made.Secret);
        (await holder.GetAsync(new Uri("api/v1/admin/users", UriKind.Relative))).StatusCode.ShouldNotBe(HttpStatusCode.OK);

        await server.DeleteTokenAsync(user.Id, made.Id, None);
        (await server.ListTokensAsync(user.Id, None)).ShouldBeEmpty();
        await server.DeleteUserAsync(user.Id, None);
    }

    [Fact]
    public async Task The_organisation_is_made_private_and_made_again_is_left_as_it_is()
    {
        var server = git.Server();

        await server.EnsureOrganizationAsync(None);
        await server.EnsureOrganizationAsync(None);

        using var service = git.Client(asService: true);
        var organisation = await service.GetFromJsonAsync<System.Text.Json.JsonElement>(
            new Uri($"api/v1/orgs/{GitServerContainerFixture.Organization}", UriKind.Relative));
        organisation.GetProperty("visibility").GetString().ShouldBe("private");
    }

    [Fact]
    public async Task A_token_made_through_the_route_clones_a_repository_its_holder_may_read()
    {
        using var factory = Application();
        await AdoptedAsync(factory);
        var email = Unique("clone") + "@test.local";
        await AuthHelper.CreateUserAsync(factory, SilexGis.Domain.GlobalRoles.Viewer, email);
        using var client = await AuthHelper.BearerClientAsync(factory, email);
        var username = Unique("cloner");
        (await client.PostAsJsonAsync("/api/v1/me/git-account", new { username })).StatusCode.ShouldBe(HttpStatusCode.Created);
        var (_, secret) = await GitAccessWorld.TokenAsync(client, "laptop");

        // The repository and the reading right are made here by the service account itself: making
        // repositories is the other half of the client.
        var repository = Unique("survey");
        using var service = git.Client(asService: true);
        (await service.PostAsJsonAsync(new Uri($"api/v1/orgs/{GitServerContainerFixture.Organization}/repos", UriKind.Relative),
            new { name = repository, @private = true, auto_init = true, default_branch = "main" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await service.PutAsJsonAsync(new Uri($"api/v1/repos/{GitServerContainerFixture.Organization}/{repository}/collaborators/{username}", UriKind.Relative),
            new { permission = "read" })).IsSuccessStatusCode.ShouldBeTrue();

        var target = Path.Combine(TestScratch.Root, "silexgis-test-clone-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var address = new UriBuilder(git.BaseAddress) { UserName = username, Password = secret, Path = $"{GitServerContainerFixture.Organization}/{repository}.git" };
            Git("clone", "--quiet", address.Uri.AbsoluteUri, target).ShouldBe(0);
            File.Exists(Path.Combine(target, "README.md")).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
        }
    }

    private SilexGisApiFactory Application() => new(postgres.ConnectionString, new Dictionary<string, string?>
    {
        ["Pipeline:GitServer:Enabled"] = "true",
        ["Pipeline:GitServer:InternalUrl"] = git.Options.InternalUrl,
        ["Pipeline:GitServer:PublicUrl"] = git.Options.PublicUrl,
        ["Pipeline:GitServer:Organization"] = git.Options.Organization,
        ["Pipeline:GitServer:ServiceUser"] = git.Options.ServiceUser,
        ["Pipeline:GitServer:ServicePassword"] = git.Options.ServicePassword,
    }, services =>
    {
        JobWorkers.RemoveFrom(services);
        foreach (var scheduler in services.Where(s => s.ImplementationType == typeof(GitServerScheduler)).ToList())
        {
            services.Remove(scheduler);
        }
    });

    /// <summary>
    /// The container is shared with the other tests of its collection, whose accounts and
    /// repositories a first look would read as somebody else's; this installation is told it has
    /// looked already.
    /// </summary>
    private static async Task AdoptedAsync(SilexGisApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var state = await GitServerSql.StateAsync(db, None);
        state.AdoptedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }

    private static string Unique(string stem) => $"{stem}-{Guid.NewGuid().ToString("N")[..8]}";

    private static string Password() => "Invented-" + Guid.NewGuid().ToString("N");

    private static int Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = Process.Start(start)!;
        process.WaitForExit(TimeSpan.FromMinutes(2));
        return process.ExitCode;
    }
}

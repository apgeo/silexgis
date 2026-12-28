// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Shouldly;
using SilexGis.Api.Auth;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// An installation that kept a password from the sample settings file is told so: in the log at
/// every start, and on the settings page to its full administrators and to nobody else. It is told
/// where, never what the password is, and the list of samples is held to the file that ships them.
/// </summary>
public sealed partial class SamplePasswordTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/admin/settings/sample-passwords";
    private const string Sample = "change-me-please";

    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private Guid adminId;
    private HttpClient admin = null!;

    public SamplePasswordTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            configureServices: static services => services.AddSingleton<IHostEnvironment>(new ProductionHost()));

    public async ValueTask InitializeAsync()
    {
        adminId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"spw-adm-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"spw-adm-{suffix}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        admin.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task An_administrator_who_kept_the_sample_password_is_named_until_it_is_changed()
    {
        var name = $"Kept It {suffix}";
        var keptId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"spw-kept-{suffix}@t.local");
        await SetPasswordAsync(keptId, Sample, name);
        (await NamedAsync()).ShouldContain(name);

        await SetPasswordAsync(keptId, "a-long-password-of-its-own", name);
        (await NamedAsync()).ShouldNotContain(name, "the answer is not kept past the password it was about");
    }

    [Fact]
    public async Task An_ordinary_account_is_not_reported()
    {
        // Its holder chose it, and it opens nothing but their own account; the sample was handed
        // out for the administrator.
        var name = $"Ordinary {suffix}";
        var id = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"spw-ord-{suffix}@t.local");
        await SetPasswordAsync(id, Sample, name);
        (await NamedAsync()).ShouldNotContain(name);
    }

    [Fact]
    public async Task Only_a_full_administrator_is_told()
    {
        // Everything of the installation but the permission model — and the settings page with it.
        var email = $"spw-man-{suffix}@t.local";
        var managerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.AccessEntries.Add(new SilexGis.Domain.Entities.AccessEntry
            {
                SubjectKind = SilexGis.Domain.Access.AccessSubjectKind.User,
                SubjectId = managerId,
                Effect = SilexGis.Domain.Access.AccessEffect.Allow,
                Domain = SilexGis.Domain.Access.AccessDomain.Settings,
                Actions = SilexGis.Domain.Access.AccessAction.Read | SilexGis.Domain.Access.AccessAction.Write,
                ScopeKind = SilexGis.Domain.Access.AccessScopeKind.All,
            });
            await db.SaveChangesAsync();
        }

        using var manager = await AuthHelper.BearerClientAsync(factory, email);
        using var visitor = factory.CreateClient();
        (await manager.GetAsync("/api/v1/admin/settings")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await manager.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await visitor.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await admin.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_log_says_it_at_every_start_and_never_says_the_password()
    {
        await SetPasswordAsync(adminId, Sample, $"Kept It {suffix}");

        var lines = await WarningsAsync(new ProductionHost(), "Host=db;Username=silexgis;Password=change-me");
        lines.Count.ShouldBe(2, string.Join('\n', lines));
        lines.ShouldContain(l => l.Contains("database password", StringComparison.Ordinal));
        lines.ShouldContain(l => l.Contains("full administrator", StringComparison.Ordinal));
        lines.ShouldAllBe(l => !l.Contains("change-me", StringComparison.Ordinal) && !l.Contains("@t.local", StringComparison.Ordinal));

        // The same installation in development, where the shipped passwords are the ones in use.
        (await WarningsAsync(new ProductionHost { EnvironmentName = Environments.Development },
            "Host=db;Username=silexgis;Password=change-me")).ShouldBeEmpty();

        // A database password of its own leaves only the account to report.
        (await WarningsAsync(new ProductionHost(), "Host=db;Username=silexgis;Password=one-of-its-own")).Count.ShouldBe(1);
    }

    /// <summary>
    /// Every password the sample file gives a value to is on the list, or is one of the two here
    /// with a reason. A placeholder reworded in the file alone would switch the warning off in
    /// silence, for exactly the installations that copied the new file.
    /// </summary>
    [Fact]
    public void The_list_is_what_the_sample_file_ships()
    {
        string[] notOurs =
        [
            // Printed on the sign-in page of an installation that switches the test logins on.
            "SILEXGIS__TestLogins__Password",
            // Another company's mail server; it was never a password anything here accepts.
            "SILEXGIS__Mail__Password",
        ];
        var shipped = File.ReadLines(Path.Combine(WorkingTree(), "deploy", ".env.example"))
            .Select(line => PasswordLine().Match(line))
            .Where(m => m.Success)
            .Select(m => (Name: m.Groups["name"].Value, Value: m.Groups["value"].Value.Trim()))
            .ToList();

        shipped.Select(s => s.Name).ShouldContain("SILEXGIS_DB_PASSWORD");
        shipped.Select(s => s.Name).ShouldContain("SILEXGIS_ADMIN_PASSWORD");
        notOurs.ShouldAllBe(name => shipped.Any(s => s.Name == name));

        shipped.Where(s => !notOurs.Contains(s.Name) && !SamplePasswords.Includes(s.Value))
            .Select(s => s.Name).ShouldBeEmpty("SamplePasswords.All does not know what these are shipped with");
        SamplePasswords.All.Except(shipped.Select(s => s.Value)).ShouldBeEmpty("no longer shipped");
    }

    [GeneratedRegex(@"^#?\s*(?<name>[A-Z][A-Za-z0-9_]*PASSWORD)=(?<value>\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordLine();

    private async Task<string[]> NamedAsync()
    {
        var answer = await admin.GetAsync(Route);
        var text = await answer.Content.ReadAsStringAsync();
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        text.ShouldNotContain("change-me");
        return [.. JsonDocument.Parse(text).RootElement.GetProperty("administrators").EnumerateArray().Select(n => n.GetString()!)];
    }

    private async Task SetPasswordAsync(Guid userId, string password, string displayName)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SilexGisUser>>();
        var user = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        user.DisplayName = displayName;
        (await users.RemovePasswordAsync(user)).Succeeded.ShouldBeTrue();
        (await users.AddPasswordAsync(user, password)).Succeeded.ShouldBeTrue();
    }

    private async Task<List<string>> WarningsAsync(IHostEnvironment environment, string connectionString)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<SilexGisDbContext>();
        // The other administrators of the shared database are this class's own; none keeps a sample
        // but the one each test sets.
        (await db.Users.CountAsync()).ShouldBeGreaterThan(0);
        var check = new SamplePasswordCheck(
            db,
            services.GetRequiredService<IPasswordHasher<SilexGisUser>>(),
            services.GetRequiredService<IOptions<IdentityOptions>>(),
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Db:ConnectionString"] = connectionString })
                .Build(),
            services.GetRequiredService<IMemoryCache>(),
            environment);
        var sink = new Lines();
        using (var log = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger())
        {
            await check.WarnAsync(log);
        }

        sink.Events.ShouldAllBe(e => e.Level == LogEventLevel.Warning);
        return [.. sink.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture))];
    }

    private static string WorkingTree()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "deploy", ".env.example")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The working tree was not found above the test's output.");
    }

    private sealed class Lines : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    /// <summary>An installation outside development; the suite's own applications run as development.</summary>
    private sealed class ProductionHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;

        public string ApplicationName { get; set; } = "SilexGis.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

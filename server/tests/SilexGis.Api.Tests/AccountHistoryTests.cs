// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// What happens to an account is in the change history as a named act — who did it and, where
/// there is one, the value that moved — and a refused attempt leaves nothing behind. A credential
/// is never in a row.
/// </summary>
public sealed class AccountHistoryTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private HttpClient admin = null!;
    private Guid adminId;

    public AccountHistoryTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        var email = $"account-history-admin-{Guid.NewGuid():N}@t.local";
        adminId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, email);
        admin = await AuthHelper.BearerClientAsync(factory, email);
    }

    [Fact]
    public async Task An_administrator_creating_locking_unlocking_and_deleting_an_account_is_recorded_once_each()
    {
        var email = $"made-{Guid.NewGuid():N}@t.local";
        using var created = await admin.PostAsJsonAsync("/api/v1/users", new { email, displayName = "Made Here" });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("user").GetProperty("id").GetGuid();

        (await admin.PutAsJsonAsync($"/api/v1/users/{id}", new { locked = true })).IsSuccessStatusCode.ShouldBeTrue();
        // Saying "locked" again changes nothing, so it is not an act.
        (await admin.PutAsJsonAsync($"/api/v1/users/{id}", new { locked = true })).IsSuccessStatusCode.ShouldBeTrue();
        (await admin.PutAsJsonAsync($"/api/v1/users/{id}", new { locked = false })).IsSuccessStatusCode.ShouldBeTrue();
        (await admin.DeleteAsync($"/api/v1/users/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var rows = await RowsAsync(id);
        rows.Select(r => r.Action).ShouldBe(
        [
            AuditActions.AccountCreated, AuditActions.AccountLocked, AuditActions.AccountUnlocked,
            AuditActions.AccountDeleted,
        ]);
        rows.ShouldAllBe(r => r.UserId == adminId);
        Changes(rows[^1]).GetProperty("Email").GetProperty("old").GetString().ShouldBe(email);
    }

    [Fact]
    public async Task A_password_change_is_recorded_as_the_holders_act_and_a_refused_one_is_not()
    {
        var email = $"holder-{Guid.NewGuid():N}@t.local";
        var id = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        using var holder = await AuthHelper.BearerClientAsync(factory, email);

        (await holder.PutAsJsonAsync("/api/v1/me/password", new
        {
            currentPassword = "not-the-password-1",
            newPassword = "a-new-pass-phrase-2",
        })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await RowsAsync(id)).ShouldBeEmpty();

        (await holder.PutAsJsonAsync("/api/v1/me/password", new
        {
            currentPassword = AuthHelper.Password,
            newPassword = "a-new-pass-phrase-2",
        })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var rows = await RowsAsync(id);
        rows.Select(r => r.Action).ShouldBe([AuditActions.PasswordChanged]);
        rows[0].UserId.ShouldBe(id);
        rows[0].Changes.ShouldBeNull();
    }

    [Fact]
    public async Task A_new_sign_in_name_is_recorded_with_both_names()
    {
        var email = $"renamer-{Guid.NewGuid():N}@t.local";
        var id = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        using var holder = await AuthHelper.BearerClientAsync(factory, email);
        var handle = $"handle{Guid.NewGuid():N}"[..20];

        (await holder.PutAsJsonAsync("/api/v1/me/username", new { username = handle })).IsSuccessStatusCode.ShouldBeTrue();

        var row = (await RowsAsync(id)).ShouldHaveSingleItem();
        row.Action.ShouldBe(AuditActions.UsernameChanged);
        var change = Changes(row).GetProperty(nameof(SilexGisUser.UserName));
        change.GetProperty("old").GetString().ShouldBe(email);
        change.GetProperty("new").GetString().ShouldBe(handle);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();

    private static JsonElement Changes(AuditEntry row) => JsonSerializer.Deserialize<JsonElement>(row.Changes!);

    private async Task<List<AuditEntry>> RowsAsync(Guid accountId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(SilexGisUser) && a.EntityId == accountId.ToString())
            .OrderBy(a => a.Id)
            .ToListAsync();
    }
}

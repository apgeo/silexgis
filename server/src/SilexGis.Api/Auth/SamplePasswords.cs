// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Auth;

/// <summary>
/// The passwords the sample settings file is published with. They stand in a public repository, so
/// an installation that kept one has a password everybody can read.
/// </summary>
/// <remarks>
/// Every password value of <c>deploy/.env.example</c> belongs here, and a test holds the two
/// together: a placeholder reworded there without this list would switch the warning off in
/// silence. Left out on purpose is the password of the ready-made test logins: an operator who
/// switches those on wants them signed in with, and the settings file says so beside the switch.
/// </remarks>
public static class SamplePasswords
{
    public static IReadOnlyList<string> All { get; } = ["change-me", "change-me-please"];

    public static bool Includes(string? password) =>
        password is not null && All.Contains(password, StringComparer.Ordinal);
}

/// <summary>
/// What still uses a published sample password: the database account the application connects as,
/// and the accounts that hold full administration.
/// </summary>
public sealed record SamplePasswordFindings(bool Database, IReadOnlyList<Guid> Administrators)
{
    public static SamplePasswordFindings None { get; } = new(false, []);

    public bool Any => Database || Administrators.Count > 0;
}

/// <summary>
/// Looks for the published sample passwords on the running installation. The answer says where one
/// is in use and never what it is, and the check itself never stops anything: an installation that
/// kept one starts and works, and is told about it at every start and on the settings page.
/// </summary>
/// <remarks>
/// <para>
/// Asked of the stored password hashes rather than of the configuration, because the configured
/// administrator password is read once, when the account is first made. An installation whose
/// administrator changed it since is fine with the sample still standing in its settings file, and
/// one that took the sample out of the file without changing the account's password is not.
/// </para>
/// <para>
/// Verifying a hash is slow on purpose, so an account's answer is kept for as long as its
/// credentials stand still: the security stamp changes with every password change and is part of
/// the key.
/// </para>
/// <para>Silent in development, where the shipped passwords are simply the ones in use.</para>
/// </remarks>
public sealed class SamplePasswordCheck(
    SilexGisDbContext db,
    IPasswordHasher<SilexGisUser> hasher,
    IOptions<IdentityOptions> identity,
    IConfiguration configuration,
    IMemoryCache cache,
    IHostEnvironment environment)
{
    private static readonly TimeSpan KeepAnswer = TimeSpan.FromHours(12);

    public async Task<SamplePasswordFindings> FindAsync(CancellationToken ct = default)
    {
        if (environment.IsDevelopment())
        {
            return SamplePasswordFindings.None;
        }

        var ids = await FullAdministrators.LiveMemberIdsAsync(db, ct);
        var administrators = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToListAsync(ct);
        return new SamplePasswordFindings(
            DatabaseUsesOne(), [.. administrators.Where(AccountUsesOne).Select(u => u.Id)]);
    }

    /// <summary>Says each finding in the log. Counts only: no password, no account, no address.</summary>
    public async Task WarnAsync(Serilog.ILogger log, CancellationToken ct = default)
    {
        var found = await FindAsync(ct);
        if (found.Database)
        {
            log.Warning(
                "INSECURE: the database password is the one published in the sample settings file. Anybody who can "
                + "reach the database can read and change everything in it. Change it: the installation guide says how");
        }

        if (found.Administrators.Count > 0)
        {
            log.Warning(
                "INSECURE: {Count} full administrator account(s) still use the password published in the sample "
                + "settings file. Anybody who can reach this installation can sign in and do anything. Sign in and "
                + "change it now, on the account page",
                found.Administrators.Count);
        }
    }

    private bool DatabaseUsesOne() =>
        configuration.GetValue<string>("Db:ConnectionString") is { } connection
        && SamplePasswords.Includes(new NpgsqlConnectionStringBuilder(connection).Password);

    private bool AccountUsesOne(SilexGisUser user)
    {
        if (user.PasswordHash is not { } hash)
        {
            return false;
        }

        return cache.GetOrCreate(("sample-password", user.Id, user.SecurityStamp), entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = KeepAnswer;
            // A sample too short to be any account's password is not worth a slow hash.
            return SamplePasswords.All
                .Where(sample => sample.Length >= identity.Value.Password.RequiredLength)
                .Any(sample => hasher.VerifyHashedPassword(user, hash, sample) != PasswordVerificationResult.Failed);
        });
    }
}

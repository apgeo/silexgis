// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Options;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The installation's own git server: whether it has one, where the application and people reach
/// it, the account SilexGIS administers it with, and the bounds on tokens.
/// </summary>
/// <remarks>
/// Off unless switched on; the overlay that starts the git server switches it on. Off, nothing about
/// it is offered, nothing is reached, and every route about it but the two that say so answers that
/// it is not enabled.
/// </remarks>
public sealed class GitServerOptions
{
    public const string SectionName = "Pipeline:GitServer";

    public bool Enabled { get; set; }

    /// <summary>Where the application reaches the git server, on the network the two share.</summary>
    public string InternalUrl { get; set; } = "http://git:3000";

    /// <summary>Where people reach it: the base of every clone address.</summary>
    public string? PublicUrl { get; set; }

    /// <summary>The one organisation hosted repositories live in.</summary>
    public string Organization { get; set; } = "silexgis";

    /// <summary>The account SilexGIS administers the git server with.</summary>
    public string ServiceUser { get; set; } = "silexgis-service";

    /// <summary>That account's password. Never logged, and never given to a git process.</summary>
    public string? ServicePassword { get; set; }

    /// <summary>The domain of the addresses SilexGIS gives the accounts it makes; also how they are told from others.</summary>
    public string NoReplyDomain { get; set; } = "users.git.invalid";

    /// <summary>How often the git server is reconciled with what SilexGIS says; a minute at least.</summary>
    public TimeSpan SyncInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The most the git server as a whole may hold: what its quota counts is the organisation's repositories.</summary>
    public long MaxServerBytes { get; set; } = 20L * 1024 * 1024 * 1024;

    public int TokenDefaultDays { get; set; } = 365;

    public int TokenMaxDays { get; set; } = 365;

    public int MaxTokensPerAccount { get; set; } = 10;

    /// <summary>
    /// How many repositories one person may have made on the git server, archived ones included
    /// until a full administrator deletes them. Each is a name used for good and a row every
    /// reconciliation reads, so a person linking and unlinking in a loop would otherwise grow the
    /// server's lists without end.
    /// </summary>
    public int MaxRepositoriesPerAccount { get; set; } = 20;
}

/// <summary>
/// Refuses start-up, naming the setting, on a git server switched on without where to reach it or
/// how to sign in to it, and on bounds that would refuse everything.
/// </summary>
public sealed class GitServerOptionsValidator : IValidateOptions<GitServerOptions>
{
    private static readonly TimeSpan ShortestInterval = TimeSpan.FromMinutes(1);

    public ValidateOptionsResult Validate(string? name, GitServerOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        var failures = new List<string>();
        if (o.SyncInterval < ShortestInterval)
        {
            failures.Add(Setting(nameof(GitServerOptions.SyncInterval)) + " must be one minute or more.");
        }

        if (o.MaxServerBytes <= 0)
        {
            failures.Add(Setting(nameof(GitServerOptions.MaxServerBytes)) + " must be above 0.");
        }

        if (o.TokenMaxDays is < 1 or > 365)
        {
            failures.Add(Setting(nameof(GitServerOptions.TokenMaxDays)) + " must be 1 to 365.");
        }

        if (o.TokenDefaultDays < 1 || o.TokenDefaultDays > o.TokenMaxDays)
        {
            failures.Add(Setting(nameof(GitServerOptions.TokenDefaultDays)) + " must be 1 or more and no more than "
                + Setting(nameof(GitServerOptions.TokenMaxDays)) + ".");
        }

        if (o.MaxTokensPerAccount < 1)
        {
            failures.Add(Setting(nameof(GitServerOptions.MaxTokensPerAccount)) + " must be above 0.");
        }

        if (o.MaxRepositoriesPerAccount < 1)
        {
            failures.Add(Setting(nameof(GitServerOptions.MaxRepositoriesPerAccount)) + " must be above 0.");
        }

        if (o.Enabled)
        {
            if (!Uri.TryCreate(o.InternalUrl, UriKind.Absolute, out var inside) || inside.Scheme is not ("http" or "https"))
            {
                failures.Add(Setting(nameof(GitServerOptions.InternalUrl)) + " must be an http or https address when the git server is enabled.");
            }

            if (!Uri.TryCreate(o.PublicUrl, UriKind.Absolute, out var outside)
                || !(outside.Scheme == "https" || (outside.Scheme == "http" && outside.IsLoopback)))
            {
                failures.Add(Setting(nameof(GitServerOptions.PublicUrl))
                    + " must be an https address — or http on this machine only — when the git server is enabled.");
            }

            if (string.IsNullOrWhiteSpace(o.ServicePassword))
            {
                failures.Add(Setting(nameof(GitServerOptions.ServicePassword)) + " must be set when the git server is enabled.");
            }

            if (!GitAccountRules.NameFitsPattern(o.ServiceUser))
            {
                failures.Add(Setting(nameof(GitServerOptions.ServiceUser)) + " must be a name the git server takes.");
            }

            if (!GitAccountRules.NameFitsPattern(o.Organization))
            {
                failures.Add(Setting(nameof(GitServerOptions.Organization)) + " must be a name the git server takes.");
            }

            if (string.IsNullOrWhiteSpace(o.NoReplyDomain) || Uri.CheckHostName(o.NoReplyDomain) != UriHostNameType.Dns)
            {
                failures.Add(Setting(nameof(GitServerOptions.NoReplyDomain)) + " must be a domain name.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static string Setting(string property) => $"{GitServerOptions.SectionName}:{property}";
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// The git server's settings, checked at start: off, the defaults pass and nothing else is asked;
/// on, the application does not start without where to reach it and how to sign in to it.
/// </summary>
public sealed class GitServerOptionsTests
{
    private static readonly GitServerOptionsValidator Validator = new();

    [Fact]
    public void An_installation_without_a_git_server_starts_on_the_defaults()
    {
        Validator.Validate(null, new GitServerOptions()).Succeeded.ShouldBeTrue();
    }

    [Fact]
    public void Switched_on_it_needs_a_public_address_and_the_service_accounts_password()
    {
        var result = Validator.Validate(null, new GitServerOptions { Enabled = true });

        result.Failed.ShouldBeTrue();
        result.Failures.ShouldContain(f => f.Contains("Pipeline:GitServer:PublicUrl", StringComparison.Ordinal));
        result.Failures.ShouldContain(f => f.Contains("Pipeline:GitServer:ServicePassword", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("https://git.club.invalid", true)]
    [InlineData("http://127.0.0.1:3080", true)]
    [InlineData("http://localhost:3080", true)]
    [InlineData("http://git.club.invalid", false)]
    [InlineData("git.club.invalid", false)]
    public void The_public_address_is_https_unless_it_is_this_machine(string address, bool accepted)
    {
        var result = Validator.Validate(null, new GitServerOptions { Enabled = true, PublicUrl = address, ServicePassword = "invented" });

        result.Succeeded.ShouldBe(accepted, string.Join(" ", result.Failures ?? []));
    }

    [Fact]
    public void Bounds_that_would_refuse_everything_stop_the_start()
    {
        var result = Validator.Validate(null, new GitServerOptions
        {
            SyncInterval = TimeSpan.FromSeconds(30),
            MaxServerBytes = 0,
            TokenMaxDays = 400,
            TokenDefaultDays = 0,
            MaxTokensPerAccount = 0,
        });

        result.Failures!.Count().ShouldBe(5);
    }

    [Fact]
    public void Switched_on_the_service_account_and_organisation_must_be_names_the_git_server_takes()
    {
        var result = Validator.Validate(null, new GitServerOptions
        {
            Enabled = true,
            PublicUrl = "https://git.club.invalid",
            ServicePassword = "invented",
            ServiceUser = "Silex GIS",
            Organization = "-club",
        });

        result.Failures!.Count().ShouldBe(2);
    }
}

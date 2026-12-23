// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using Shouldly;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// The real git server the container tests run against starts from what the overlay ships, and
/// the application's client reaches it.
/// </summary>
[Collection(GitServerContainerFixture.Collection)]
public sealed class GitServerContainerTests(GitServerContainerFixture git)
{
    [Fact]
    public void The_fixture_starts_the_image_and_the_environment_the_overlay_ships()
    {
        var overlay = GitServerContainerFixture.Overlay.Read(GitServerContainerFixture.OverlayPath);

        git.Image.ShouldBe(overlay.Image);
        git.Image.ShouldStartWith("codeberg.org/forgejo/forgejo:");
        overlay.Environment["FORGEJO__service__DISABLE_REGISTRATION"].ShouldBe("true");
        overlay.Environment["FORGEJO__quota.default__TOTAL"].ShouldBe("21474836480");
        overlay.Environment.ShouldNotContainKey("FORGEJO__server__ROOT_URL", "a required setting the fixture gives itself");
        git.BaseAddress.Host.ShouldBe("127.0.0.1");
    }

    [Fact]
    public async Task The_application_reaches_the_git_server_and_reads_its_version()
    {
        var info = await git.Server().InfoAsync(CancellationToken.None);

        info.Reachable.ShouldBeTrue();
        info.Version.ShouldNotBeNull();
        info.Version.ShouldStartWith(git.Image[(git.Image.LastIndexOf(':') + 1)..].Replace("-rootless", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_service_account_administers_the_git_server_and_nobody_signed_out_reads_it()
    {
        using var service = git.Client(asService: true);
        (await service.GetAsync(new Uri("api/v1/admin/users?limit=50", UriKind.Relative))).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var anonymous = git.Client(asService: false);
        (await anonymous.GetAsync(new Uri("api/v1/version", UriKind.Relative))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await anonymous.GetAsync(new Uri("api/v1/admin/users", UriKind.Relative))).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }
}

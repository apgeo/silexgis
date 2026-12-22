// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests.Support;

/// <summary>The tests that run against a real git server, all sharing one container.</summary>
[CollectionDefinition(GitServerContainerFixture.Collection)]
public sealed class GitServerCollection : ICollectionFixture<GitServerContainerFixture>
{
}

/// <summary>
/// A real Forgejo for the collection: the image the overlay pins, with the overlay's environment,
/// both read from <c>deploy/docker-compose.git.yml</c> so that what is tested is what ships. Its
/// port is published on this machine's loopback only, and the container goes with its volumes when
/// the collection ends.
/// </summary>
/// <remarks>
/// The overlay's own variables take their defaults; the one it requires, the public address, is
/// given here. The service account is made in the container as the installation's set-up makes it.
/// Where Docker cannot start the container, the collection fails, as it does for the database.
/// </remarks>
public sealed partial class GitServerContainerFixture : IAsyncLifetime
{
    public const string Collection = "git-server";
    public const string ServiceUser = "silexgis-service";
    public const string Organization = "silexgis";

    private const int Port = 3000;

    private IContainer? container;

    /// <summary>The service account's password, made for this run.</summary>
    public string ServicePassword { get; } = "Invented-" + Convert.ToHexString(Guid.NewGuid().ToByteArray());

    /// <summary>The image the overlay pins.</summary>
    public string Image { get; private set; } = string.Empty;

    /// <summary>Where the git server answers, on this machine.</summary>
    public Uri BaseAddress { get; private set; } = null!;

    /// <summary>The settings an installation with this git server would have.</summary>
    public GitServerOptions Options => new()
    {
        Enabled = true,
        InternalUrl = BaseAddress.ToString().TrimEnd('/'),
        PublicUrl = BaseAddress.ToString().TrimEnd('/'),
        Organization = Organization,
        ServiceUser = ServiceUser,
        ServicePassword = ServicePassword,
    };

    public async ValueTask InitializeAsync()
    {
        var overlay = Overlay.Read(OverlayPath);
        Image = overlay.Image;
        var builder = new ContainerBuilder(overlay.Image)
            .WithEnvironment(overlay.Environment)
            .WithEnvironment("FORGEJO__server__ROOT_URL", "http://localhost:3000/")
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithCreateParameterModifier(create =>
            {
                // Published on loopback only, and with the overlay's hardening.
                create.HostConfig ??= new HostConfig();
                create.HostConfig.PortBindings = new Dictionary<string, IList<PortBinding>>
                {
                    [$"{Port}/tcp"] = [new PortBinding { HostIP = "127.0.0.1", HostPort = string.Empty }],
                };
                create.HostConfig.CapDrop = ["ALL"];
                create.HostConfig.SecurityOpt = ["no-new-privileges:true"];
            })
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(Port).ForPath("/api/healthz")));
        var runLabel = Environment.GetEnvironmentVariable("SILEXGIS_TEST_CONTAINER_LABEL");
        if (!string.IsNullOrEmpty(runLabel))
        {
            builder = builder.WithLabel("silexgis.test-run", runLabel);
        }

        container = builder.Build();
        await container.StartAsync();
        BaseAddress = new Uri($"http://127.0.0.1:{container.GetMappedPublicPort(Port)}/");

        var made = await container.ExecAsync(
        [
            "forgejo", "admin", "user", "create", "--admin", "--username", ServiceUser, "--password", ServicePassword,
            "--email", ServiceUser + "@users.git.invalid", "--must-change-password=false",
        ]);
        if (made.ExitCode != 0)
        {
            throw new InvalidOperationException($"The git server's service account could not be made (exit {made.ExitCode}).");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (container is not null)
        {
            await container.DisposeAsync();
        }
    }

    /// <summary>The application's client for this git server.</summary>
    public ForgejoGitServer Server() =>
        new(new OneClient(BaseAddress), Microsoft.Extensions.Options.Options.Create(Options));

    /// <summary>A plain client, signed in as the service account by its password, or as nobody.</summary>
    public HttpClient Client(bool asService)
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = BaseAddress };
        if (asService)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ServiceUser}:{ServicePassword}")));
        }

        return client;
    }

    /// <summary>The overlay that starts the installation's git server.</summary>
    internal static string OverlayPath => Path.Combine(WorkingTree(), "deploy", "docker-compose.git.yml");

    private static string WorkingTree()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "server", "SilexGis.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("No working tree above the test assembly.");
    }

    private sealed class OneClient(Uri baseAddress) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = baseAddress };
    }

    /// <summary>
    /// The git service of the overlay: its image and environment, each <c>${VARIABLE:-default}</c>
    /// taken at its default. A variable the overlay requires and gives no default is left out; the
    /// fixture sets it.
    /// </summary>
    internal sealed partial record Overlay(string Image, IReadOnlyDictionary<string, string> Environment)
    {
        public static Overlay Read(string path)
        {
            var text = File.ReadAllText(path);
            var image = ImageLine().Match(text);
            if (!image.Success)
            {
                throw new InvalidOperationException("The overlay names no image for its git service.");
            }

            var environment = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match line in EnvironmentLine().Matches(text))
            {
                var value = Unquote(line.Groups["value"].Value.Trim());
                if (Required().IsMatch(value))
                {
                    continue;
                }

                environment[line.Groups["key"].Value] = Defaults().Replace(value, m => m.Groups["default"].Value);
            }

            return new Overlay(Defaults().Replace(image.Groups["image"].Value.Trim(), m => m.Groups["default"].Value), environment);
        }

        private static string Unquote(string value) =>
            value.Length >= 2 && value[0] == '"' && value[^1] == '"' ? value[1..^1] : value;

        [GeneratedRegex(@"^  git:\s*\n(?:    .*\n)*?    image:\s*(?<image>\S+)\s*$", RegexOptions.Multiline)]
        private static partial Regex ImageLine();

        [GeneratedRegex(@"^      (?<key>FORGEJO__[A-Za-z0-9_.]+):\s*(?<value>.+?)\s*$", RegexOptions.Multiline)]
        private static partial Regex EnvironmentLine();

        [GeneratedRegex(@"\$\{[A-Z0-9_]+:-(?<default>[^}]*)\}")]
        private static partial Regex Defaults();

        [GeneratedRegex(@"\$\{[A-Z0-9_]+:\?[^}]*\}")]
        private static partial Regex Required();
    }
}

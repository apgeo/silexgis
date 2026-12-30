// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Auth;
using SilexGis.Api.Diagnostics;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Messaging;
using SilexGis.Infrastructure.Email;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Sms;

namespace SilexGis.Api.Tests;

/// <summary>
/// An installation without a mail server or an SMS gateway logs that a message was due, to whom and
/// under what subject — and never the message, which is where the links and codes are.
/// </summary>
/// <remarks>
/// Driven through the real dispatcher, the real templates and the real logging transports, once per
/// message that carries a credential, with a marker as the credential so that finding it anywhere in
/// what was logged — rendered text or structured property — is a failure.
/// </remarks>
public sealed class LoggedMessageSecretsTests : IClassFixture<PostgresFixture>
{
    private const string Secret = "S3CR3T-MARKER-0123456789";
    private readonly PostgresFixture postgres;

    public LoggedMessageSecretsTests(PostgresFixture postgres) => this.postgres = postgres;

    private static SilexGisUser Person() => new()
    {
        Email = "person@example.test",
        UserName = "person@example.test",
        DisplayName = "Person",
        PhoneNumber = "+40700000000",
        Locale = "en",
    };

    private sealed record Case(string Name, Func<IMessageDispatcher, IConfiguration, SilexGisUser, Task<MessageResult>> Send);

    public static IEnumerable<TheoryDataRow<string>> Messages() =>
        Cases.Select(c => new TheoryDataRow<string>(c.Name));

    private static readonly Case[] Cases =
    [
        new("email confirmation", (d, c, u) => AccountMessages.SendEmailConfirmationAsync(d, c, u, Secret)),
        new("email change", (d, c, u) => AccountMessages.SendEmailChangeAsync(d, c, u, "new@example.test", Secret)),
        new("password reset", (d, c, u) => AccountMessages.SendPasswordResetAsync(d, c, u, Secret)),
        new("account invitation", (d, c, u) => AccountMessages.SendAccountInvitationAsync(d, c, u, Secret)),
        new("two-factor code by email", (d, _, u) =>
            AccountMessages.SendTwoFactorCodeAsync(d, u, TwoFactorMethod.Email, Secret, 10)),
        new("two-factor code by text", (d, _, u) =>
            AccountMessages.SendTwoFactorCodeAsync(d, u, TwoFactorMethod.Sms, Secret, 10)),
        new("phone verification", (d, _, u) =>
            AccountMessages.SendPhoneVerificationAsync(d, u, u.PhoneNumber!, Secret, 10)),
        // A notification email carries an opt-out link with a signed token in its values.
        new("notification email with an unsubscribe link", (d, _, u) =>
            d.SendAsync(
                MessageTemplateCatalog.NotifyDigest,
                u.Email!,
                u.Locale,
                new Dictionary<string, string> { ["unsubscribeUrl"] = "https://caves.example.test/unsubscribe?token=" + Secret })),
    ];

    [Theory]
    [MemberData(nameof(Messages))]
    public async Task A_message_with_no_transport_configured_is_logged_without_its_credential(string name)
    {
        var logs = new LogCapture();
        using var factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>(),
            services =>
            {
                // The two logging fallbacks themselves, in place of the capturing fakes.
                services.AddScoped<IEmailSender, LoggingEmailSender>();
                services.AddScoped<HttpSmsSender>();
                services.AddScoped<ISmsSender>(sp => sp.GetRequiredService<HttpSmsSender>());
                services.AddSingleton<Serilog.Core.ILogEventSink>(logs);
            });
        await using var scope = factory.Services.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IMessageDispatcher>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        var result = await Cases.Single(c => c.Name == name).Send(dispatcher, configuration, Person());

        result.Sent.ShouldBeTrue();

        // The positive half: the send was logged, with the recipient the log is for.
        var written = logs.Events
            .Where(e => e.RenderMessage().Contains("not sent", StringComparison.Ordinal))
            .ToList();
        written.Count.ShouldBe(1, "exactly one line says that the message went nowhere");
        written[0].RenderMessage().ShouldContain(
            name.Contains("text", StringComparison.Ordinal) || name.Contains("phone", StringComparison.Ordinal)
                ? "+40700000000"
                : "example.test");

        // The negative half: the credential is in no event, in no property, in any form.
        foreach (var e in logs.Events)
        {
            e.RenderMessage().ShouldNotContain(Secret);
            foreach (var property in e.Properties.Values)
            {
                property.ToString().ShouldNotContain(Secret);
            }
        }
    }

    /// <summary>
    /// A text sent through a gateway that takes its key, the number and the text in its address
    /// leaves none of the three in the log: many gateways offer nothing but such an address.
    /// </summary>
    [Fact]
    public async Task A_text_sent_through_a_gateway_leaves_nothing_of_its_address_in_the_log()
    {
        var logs = new LogCapture();
        var gateway = new AnsweringServer();
        using var factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Sms:Enabled"] = "true",
                ["Sms:Method"] = "GET",
                ["Sms:Url"] = $"http://sms-gateway.invalid/{Secret}/send?key={Secret}&to={{to}}&text={{text}}",
            },
            services =>
            {
                services.AddScoped<HttpSmsSender>();
                services.AddHttpClient(HttpSmsSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => gateway);
                services.AddSingleton<Serilog.Core.ILogEventSink>(logs);
            });
        await using var scope = factory.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<HttpSmsSender>().SendAsync("+40700000000", "Code 314159");

        gateway.Asked.ShouldHaveSingleItem().ShouldContain($"/{Secret}/send?key={Secret}");
        Written(logs).ShouldAllBe(line => !line.Contains(Secret, StringComparison.Ordinal));
        Written(logs).ShouldAllBe(line => !line.Contains("314159", StringComparison.Ordinal));
    }

    /// <summary>
    /// Every client that sends to an address which may itself be a credential — typed by the
    /// operator, or built by the other side around a token — writes no address of its own to the log.
    /// </summary>
    [Theory]
    [InlineData(HttpSmsSender.HttpClientName)]
    [InlineData(SilexGis.Infrastructure.Pipelines.Events.WebhookSender.HttpClientName)]
    [InlineData(SilexGis.Infrastructure.PhotoLibraries.ImmichClient.HttpClientName)]
    [InlineData(SilexGis.Infrastructure.PhotoLibraries.PhotoPrismClient.HttpClientName)]
    [InlineData(SilexGis.Infrastructure.GitServer.ForgejoGitServer.HttpClientName)]
    [InlineData(SilexGis.Infrastructure.Basemap.ProtomapsBuildList.HttpClientName)]
    public async Task A_client_whose_address_may_be_a_credential_does_not_log_it(string client)
    {
        var logs = new LogCapture();
        var server = new AnsweringServer();
        using var factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>(),
            services =>
            {
                services.AddHttpClient(client).ConfigurePrimaryHttpMessageHandler(() => server);
                services.AddSingleton<Serilog.Core.ILogEventSink>(logs);
            });

        using var http = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient(client);
        using var response = await http.GetAsync(new Uri($"http://elsewhere.invalid/{Secret}/resource"));

        server.Asked.ShouldHaveSingleItem().ShouldContain(Secret);
        Written(logs).ShouldAllBe(line => !line.Contains(Secret, StringComparison.Ordinal));
    }

    /// <summary>Every event with its properties, because a structured sink writes those whether the message shows them or not.</summary>
    private static IReadOnlyList<string> Written(LogCapture logs) =>
        [.. logs.Events.Select(e => e.RenderMessage() + " " + string.Join(' ', e.Properties.Values) + " " + e.Exception)];

    /// <summary>Answers every request with success, keeping the addresses it was asked at.</summary>
    private sealed class AnsweringServer : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> asked = [];

        public IReadOnlyCollection<string> Asked => asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            asked.Enqueue(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    /// <summary>The addresses that carry a credential in the query are redacted wherever they are written.</summary>
    [Theory]
    [InlineData("/reset-password?email=a%40b.test&token=" + Secret, "/reset-password?email=a%40b.test&token=[redacted]")]
    [InlineData("/confirm-email?user=1&token=" + Secret, "/confirm-email?user=1&token=[redacted]")]
    [InlineData("/reset-password?email=a%40b.test&token=" + Secret + "&invite=1",
        "/reset-password?email=a%40b.test&token=[redacted]&invite=1")]
    [InlineData("/settings/emails?confirm=" + Secret, "/settings/emails?confirm=[redacted]")]
    public void The_credential_in_an_account_flow_address_is_redacted(string address, string expected)
    {
        CredentialUrlScrubber.Scrub(address).ShouldBe(expected);
        // And twice over is the same as once, because two scrubbing points can meet on one line.
        CredentialUrlScrubber.Scrub(CredentialUrlScrubber.Scrub(address)).ShouldBe(expected);
    }

    /// <summary>A parameter called confirm is only a credential on the page that uses it for one.</summary>
    [Fact]
    public void A_confirm_flag_elsewhere_is_left_alone()
    {
        CredentialUrlScrubber.Scrub("/api/v1/things?confirm=true").ShouldBe("/api/v1/things?confirm=true");
    }
}

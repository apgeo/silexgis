// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;

namespace SilexGis.Api.Tests;

/// <summary>
/// Messages to an outside address, sent to a receiver on this machine: delivered on a 2xx with the
/// headers and a signature the receiver checks; the same delivery id and message at every attempt; the
/// ladder to its end; a 4xx and a redirect given up at once; a 410 and twenty failures pausing the
/// address and telling the account once; a paused address's new events withheld while what was
/// already waiting keeps its turn; twenty-five deliveries to a slow receiver with two senders running
/// sent once each; a secret that cannot be read; two secrets for a day; the prune; and a log that
/// holds neither the secret, nor the signature, nor the address's path.
/// </summary>
/// <remarks>
/// The receiver listens on <c>127.0.0.1</c> and is reachable only because the development switch is
/// on. The outbox is driven by hand; the worker never runs in tests. Every repository, address and
/// account is invented.
/// </remarks>
public sealed class PipelineWebhookDeliveryTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private WebhookDeliveryWorld w = null!;

    public async ValueTask InitializeAsync() => w = await WebhookDeliveryWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await w.DisposeAsync();

    [Fact]
    public async Task Twenty_five_due_deliveries_to_a_slow_receiver_with_two_senders_running_are_each_sent_once()
    {
        var (id, _) = await w.EndpointAsync("slow-site");
        for (var i = 0; i < 25; i++)
        {
            await w.PingAsync(id);
        }

        // Each answer takes a while: a batch claimed under one lease would have its last rows still
        // waiting when the other sender's pass came round, and they would go twice.
        w.Receiver.Answer = _ => new ReceiverAnswer(200, TimeSpan.FromMilliseconds(150));
        await Task.WhenAll(w.DeliverDueAsync(), w.DeliverDueAsync());

        var received = w.Receiver.Received;
        received.Count.ShouldBe(25);
        received.Select(r => r.Headers["X-SilexGIS-Delivery"]).Distinct().Count().ShouldBe(25);
        (await w.DeliveriesAsync(id)).ShouldAllBe(d => d.Status == PipelineWebhookDeliveryStatus.Delivered && d.Attempts == 1);
    }

    [Fact]
    public async Task A_2xx_delivers_with_the_headers_and_a_signature_the_receiver_verifies()
    {
        var (id, secret) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        var number = await w.PublishOnceAsync("atlas 1");
        await w.RouteAsync();
        (await w.DeliverDueAsync()).ShouldBe(1);

        var got = w.Receiver.Received.ShouldHaveSingleItem();
        got.PathAndQuery.ShouldBe(WebhookDeliveryWorld.SecretPath + "?" + WebhookDeliveryWorld.SecretQuery);
        got.Headers["Content-Type"].ShouldBe("application/json; charset=utf-8");
        got.Headers["User-Agent"].ShouldBe("SilexGIS-Webhook/1");
        got.Headers["X-SilexGIS-Event"].ShouldBe(PipelineEventTypes.ReleasePublished);
        Verifies(got, secret).ShouldBeTrue();

        using var body = JsonDocument.Parse(got.Body);
        var root = body.RootElement;
        root.GetProperty("type").GetString().ShouldBe(PipelineEventTypes.ReleasePublished);
        root.GetProperty("id").GetString().ShouldBe(got.Headers["X-SilexGIS-Event-Id"]);
        root.GetProperty("project").GetProperty("id").GetGuid().ShouldBe(w.Publishing.LinkId);
        root.GetProperty("publication").GetProperty("number").GetInt32().ShouldBe(number);
        var output = root.GetProperty("outputs").EnumerateArray().ShouldHaveSingleItem();
        output.GetProperty("id").GetString().ShouldBe("atlas");
        output.GetProperty("changed").GetBoolean().ShouldBeTrue();

        var delivery = (await w.DeliveriesAsync(id)).ShouldHaveSingleItem();
        delivery.Status.ShouldBe(PipelineWebhookDeliveryStatus.Delivered);
        delivery.Id.ToString().ShouldBe(got.Headers["X-SilexGIS-Delivery"]);
        delivery.Body.ShouldBeNull();
        delivery.ResponseStatus.ShouldBe((short)200);
        (await w.EndpointRowAsync(id)).LastSuccessAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Every_attempt_carries_the_same_delivery_id_and_message_at_a_new_time()
    {
        var (id, secret) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        await w.PublishOnceAsync("atlas 1");
        await w.RouteAsync();
        w.Receiver.Answer = n => new ReceiverAnswer(n == 1 ? 503 : 200);

        await w.DeliverDueAsync();
        var waiting = (await w.DeliveriesAsync(id)).ShouldHaveSingleItem();
        waiting.Status.ShouldBe(PipelineWebhookDeliveryStatus.Pending);
        waiting.ErrorCode.ShouldBe("pipeline_webhook.http_503");
        waiting.NotBefore.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddSeconds(30));

        // The name of the link changes before the second attempt: the message was rendered once and
        // goes byte for byte, so what the receiver checks is the same text.
        await w.Publishing.UpdateLinkAsync(p => p.Name = "Renamed invented survey");
        await Task.Delay(1100);
        await w.MakeDueAsync();
        await w.DeliverDueAsync();

        var attempts = w.Receiver.Received;
        attempts.Count.ShouldBe(2);
        attempts[1].Body.ShouldBe(attempts[0].Body);
        attempts[1].Headers["X-SilexGIS-Delivery"].ShouldBe(attempts[0].Headers["X-SilexGIS-Delivery"]);
        attempts[1].Headers["X-SilexGIS-Signature"].ShouldNotBe(attempts[0].Headers["X-SilexGIS-Signature"]);
        attempts.ShouldAllBe(a => Verifies(a, secret));
        (await w.DeliveryAsync(waiting.Id)).Status.ShouldBe(PipelineWebhookDeliveryStatus.Delivered);
    }

    [Fact]
    public async Task The_ladder_ends_dead_and_an_answer_that_the_message_is_wrong_ends_it_at_once()
    {
        var (id, _) = await w.EndpointAsync("down-site");
        var climbing = await w.PingAsync(id);
        w.Receiver.Answer = _ => new ReceiverAnswer(500);
        for (var attempt = 1; attempt <= WebhookRetry.MaxAttempts; attempt++)
        {
            await w.MakeDueAsync();
            await w.DeliverDueAsync();
        }

        var dead = await w.DeliveryAsync(climbing);
        dead.Status.ShouldBe(PipelineWebhookDeliveryStatus.Dead);
        dead.Attempts.ShouldBe(WebhookRetry.MaxAttempts);
        dead.ErrorCode.ShouldBe("pipeline_webhook.http_500");
        dead.Body.ShouldBeNull();
        w.Receiver.Received.Count.ShouldBe(WebhookRetry.MaxAttempts);

        w.Receiver.Answer = _ => new ReceiverAnswer(422);
        var wrong = await w.PingAsync(id);
        await w.DeliverDueAsync();
        var refused = await w.DeliveryAsync(wrong);
        refused.Status.ShouldBe(PipelineWebhookDeliveryStatus.Dead);
        refused.Attempts.ShouldBe(1);
        refused.ErrorCode.ShouldBe("pipeline_webhook.http_422");
        (await w.EndpointRowAsync(id)).ConsecutiveFailures.ShouldBe(2);
    }

    [Fact]
    public async Task A_redirect_is_never_followed()
    {
        var (id, _) = await w.EndpointAsync("moved-site");
        w.Receiver.Answer = _ => new ReceiverAnswer(302, Location: w.Receiver.BaseUrl + "/elsewhere");
        var delivery = await w.PingAsync(id);
        await w.DeliverDueAsync();

        w.Receiver.Received.ShouldHaveSingleItem().PathAndQuery.ShouldStartWith(WebhookDeliveryWorld.SecretPath);
        var row = await w.DeliveryAsync(delivery);
        row.Status.ShouldBe(PipelineWebhookDeliveryStatus.Dead);
        row.ErrorCode.ShouldBe(DataOutCodes.Webhook.Redirect);
    }

    [Fact]
    public async Task A_410_pauses_the_address_and_tells_the_account_that_last_changed_it_once()
    {
        var (id, _) = await w.EndpointAsync("gone-site");
        w.Receiver.Answer = _ => new ReceiverAnswer(410);
        await w.PingAsync(id);
        await w.PingAsync(id);
        await w.DeliverDueAsync();

        var endpoint = await w.EndpointRowAsync(id);
        endpoint.PausedCode.ShouldBe(DataOutCodes.Webhook.Gone);
        endpoint.PausedSince.ShouldNotBeNull();
        (await PausedNoticesAsync()).Count.ShouldBe(1);
        (await w.DeliveriesAsync(id)).ShouldAllBe(d => d.Status == PipelineWebhookDeliveryStatus.Dead && d.ErrorCode == "pipeline_webhook.http_410");
    }

    [Fact]
    public async Task Twenty_deliveries_given_up_in_a_row_pause_the_address_and_tell_once()
    {
        var (id, _) = await w.EndpointAsync("broken-site");
        await w.ChangeEndpointAsync(id, e => e.ConsecutiveFailures = WebhookRetry.PauseAfterFailures - 2);
        w.Receiver.Answer = _ => new ReceiverAnswer(400);
        await w.PingAsync(id);
        await w.DeliverDueAsync();
        (await w.EndpointRowAsync(id)).PausedCode.ShouldBeNull();

        await w.PingAsync(id);
        await w.PingAsync(id);
        await w.DeliverDueAsync();
        var endpoint = await w.EndpointRowAsync(id);
        endpoint.ConsecutiveFailures.ShouldBe(WebhookRetry.PauseAfterFailures + 1);
        endpoint.PausedCode.ShouldBe("pipeline_webhook.http_400");
        (await PausedNoticesAsync()).Count.ShouldBe(1);

        // The pause is an audit row with no actor, as every pause by the server is.
        var audits = await w.World.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WebhookEndpointChanged && a.EntityId == id.ToString() && a.UserId == null)
            .ToListAsync());
        audits.ShouldHaveSingleItem().Changes!.ShouldContain("\"paused\"");
    }

    [Fact]
    public async Task A_paused_address_withholds_new_events_while_a_delivery_already_waiting_keeps_its_turn()
    {
        var (id, _) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        await w.PublishOnceAsync("atlas 1");
        await w.RouteAsync();
        w.Receiver.Answer = n => new ReceiverAnswer(n == 1 ? 503 : 200);
        await w.DeliverDueAsync();
        var waiting = (await w.DeliveriesAsync(id)).ShouldHaveSingleItem();
        waiting.Status.ShouldBe(PipelineWebhookDeliveryStatus.Pending);

        await w.ChangeEndpointAsync(id, e =>
        {
            e.PausedCode = "pipeline_webhook.http_503";
            e.PausedSince = DateTimeOffset.UtcNow;
        });
        await w.PublishOnceAsync("atlas 2");
        await w.RouteAsync();
        var rows = await w.DeliveriesAsync(id);
        rows.Count.ShouldBe(2);
        var withheld = rows.Single(d => d.Id != waiting.Id);
        withheld.Status.ShouldBe(PipelineWebhookDeliveryStatus.Withheld);
        withheld.ErrorCode.ShouldBe(DataOutCodes.Webhook.Paused);
        withheld.Body.ShouldBeNull();

        await w.MakeDueAsync();
        await w.DeliverDueAsync();
        (await w.DeliveryAsync(waiting.Id)).Status.ShouldBe(PipelineWebhookDeliveryStatus.Delivered);
        w.Receiver.Received.Count.ShouldBe(2);

        // Resumed, the next event is told again.
        (await w.Admin.PostAsync($"{WebhookDeliveryWorld.Route}/{id}/resume", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await w.PublishOnceAsync("atlas 3");
        await w.RouteAsync();
        await w.DeliverDueAsync();
        w.Receiver.Received.Count.ShouldBe(3);
        (await w.EndpointRowAsync(id)).PausedCode.ShouldBeNull();
    }

    [Fact]
    public async Task A_secret_that_cannot_be_read_ends_the_delivery_dead_and_pauses_the_address()
    {
        var (id, _) = await w.EndpointAsync("lost-key-site");
        var delivery = await w.PingAsync(id);
        await w.ChangeEndpointAsync(id, e => e.ProtectedSecret = "a value no key of this installation protected");
        await w.DeliverDueAsync();

        w.Receiver.Received.ShouldBeEmpty();
        var row = await w.DeliveryAsync(delivery);
        row.Status.ShouldBe(PipelineWebhookDeliveryStatus.Dead);
        row.ErrorCode.ShouldBe(DataOutCodes.Webhook.SecretUnreadable);
        (await w.EndpointRowAsync(id)).PausedCode.ShouldBe(DataOutCodes.Webhook.SecretUnreadable);

        // Resuming is refused until a new secret is made.
        (await w.Admin.PostAsync($"{WebhookDeliveryWorld.Route}/{id}/resume", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_new_secret_leaves_the_old_one_signing_as_well_for_a_day()
    {
        var (id, old) = await w.EndpointAsync("club-site");
        var renewed = await w.Admin.PostAsJsonAsync($"{WebhookDeliveryWorld.Route}/{id}/secret", new { immediately = false });
        renewed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var fresh = (await renewed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;

        await w.PingAsync(id);
        await w.DeliverDueAsync();
        var got = w.Receiver.Received.ShouldHaveSingleItem();
        got.Headers["X-SilexGIS-Signature"].Split(',').Count(p => p.StartsWith("v1=", StringComparison.Ordinal)).ShouldBe(2);
        Verifies(got, fresh).ShouldBeTrue();
        Verifies(got, old).ShouldBeTrue();

        // Its day over, the old one signs nothing, whether or not the prune has cleared it.
        await w.ChangeEndpointAsync(id, e => e.PreviousSecretUntil = DateTimeOffset.UtcNow.AddMinutes(-1));
        await w.PingAsync(id);
        await w.DeliverDueAsync();
        var later = w.Receiver.Received[1];
        Verifies(later, fresh).ShouldBeTrue();
        Verifies(later, old).ShouldBeFalse();
    }

    [Fact]
    public async Task The_prune_drops_old_finished_events_and_previous_secrets_past_their_time_and_keeps_the_rest()
    {
        var (id, _) = await w.EndpointAsync("club-site");
        var finished = await w.PingAsync(id);
        var waiting = await w.PingAsync(id);
        await w.World.DbAsync(db => db.PipelineWebhookDeliveries.Where(d => d.Id == finished)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, PipelineWebhookDeliveryStatus.Delivered)));
        await w.World.DbAsync(db => db.PipelineEvents.ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, DateTimeOffset.UtcNow.AddDays(-31))));
        var renewed = await w.Admin.PostAsJsonAsync($"{WebhookDeliveryWorld.Route}/{id}/secret", new { immediately = false });
        renewed.StatusCode.ShouldBe(HttpStatusCode.OK);
        await w.ChangeEndpointAsync(id, e => e.PreviousSecretUntil = DateTimeOffset.UtcNow.AddMinutes(-1));

        await w.ServiceAsync(async s =>
        {
            await s.PruneAsync(CancellationToken.None);
            return 0;
        });

        var left = await w.DeliveriesAsync(id);
        left.Select(d => d.Id).ShouldBe([waiting]);
        var endpoint = await w.EndpointRowAsync(id);
        endpoint.ProtectedPreviousSecret.ShouldBeNull();
        endpoint.PreviousSecretUntil.ShouldBeNull();
    }

    [Fact]
    public async Task The_log_holds_neither_the_secret_nor_the_signature_nor_the_addresss_path()
    {
        var (id, secret) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        await w.PublishOnceAsync("atlas 1");
        await w.RouteAsync();
        w.Logs.Clear();
        w.Receiver.Answer = n => new ReceiverAnswer(n == 1 ? 500 : 200);
        await w.DeliverDueAsync();
        await w.MakeDueAsync();
        await w.DeliverDueAsync();
        await w.PingAsync(id);
        await w.DeliverDueAsync();

        var received = w.Receiver.Received;
        received.Count.ShouldBe(3);
        var signatures = received.SelectMany(r => r.Headers["X-SilexGIS-Signature"].Split(',')).Where(p => p.StartsWith("v1=", StringComparison.Ordinal))
            .Select(p => p[3..]).ToList();
        w.Logs.Events.ShouldNotBeEmpty();
        w.Logs.Lines.ShouldContain(l => l.Contains("club-site", StringComparison.Ordinal) && l.Contains("127.0.0.1", StringComparison.Ordinal));
        foreach (var e in w.Logs.Events)
        {
            var text = e.RenderMessage() + string.Join(" ", e.Properties.Values.Select(v => v.ToString()))
                + (e.Exception?.ToString() ?? "");
            text.ShouldNotContain(secret);
            text.ShouldNotContain("path-credential-never-logged");
            text.ShouldNotContain("query-credential-never-logged");
            foreach (var signature in signatures)
            {
                text.ShouldNotContain(signature);
            }
        }
    }

    [Fact]
    public async Task A_check_is_refused_for_an_address_that_is_switched_off()
    {
        var (id, _) = await w.EndpointAsync("club-site");
        await w.ChangeEndpointAsync(id, e => e.Active = false);
        var response = await w.Admin.PostAsync($"{WebhookDeliveryWorld.Route}/{id}/test", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(DataOutCodes.Webhook.Inactive);
        (await w.Admin.PostAsync($"{WebhookDeliveryWorld.Route}/{Guid.NewGuid()}/test", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_second_check_of_one_address_within_a_few_seconds_is_told_to_wait_and_another_address_is_not()
    {
        var (first, _) = await w.EndpointAsync("club-site");
        var (second, _) = await w.EndpointAsync("other-site");
        await w.PingAsync(first);

        var again = await w.Admin.PostAsync($"{WebhookDeliveryWorld.Route}/{first}/test", null);
        again.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, await again.Content.ReadAsStringAsync());
        (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(DataOutCodes.Webhook.CheckTooSoon);
        again.Headers.RetryAfter.ShouldNotBeNull();
        await w.PingAsync(second);

        // Once the interval has passed, the address may be checked again.
        await w.World.DbAsync(db => db.PipelineEvents.Where(e => e.EndpointId == first)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, e => e.CreatedAt - WebhookEndpointRules.CheckInterval)));
        await w.PingAsync(first);
    }

    private Task<List<Notification>> PausedNoticesAsync() =>
        w.World.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == MessageTemplateCatalog.NotifyPipelineWebhookPaused && n.RecipientUserId == w.World["admin"].Id)
            .ToListAsync());

    /// <summary>The receiver's check, as the guide writes it.</summary>
    private static bool Verifies(ReceivedWebhook message, string secret)
    {
        var parts = message.Headers["X-SilexGIS-Signature"].Split(',').Select(p => p.Split('=', 2)).ToList();
        var t = parts.Single(p => p[0] == "t")[1];
        if (Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(t, CultureInfo.InvariantCulture)) > 300)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(t + "." + message.Body));
        return parts.Where(p => p[0] == "v1").Any(p => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(p[1]), expected));
    }
}

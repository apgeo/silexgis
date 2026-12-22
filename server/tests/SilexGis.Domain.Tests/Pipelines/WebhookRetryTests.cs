// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// The ladder of a failed delivery and what each answer or failure makes of it: waited again, given
/// up at once, or given up and the address paused.
/// </summary>
public sealed class WebhookRetryTests
{
    [Fact]
    public void The_ladder_is_six_waits_and_seven_attempts()
    {
        Enumerable.Range(1, 6).Select(WebhookRetry.DelayAfter).ShouldBe(
        [
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30),
            TimeSpan.FromHours(2), TimeSpan.FromHours(6), TimeSpan.FromHours(12),
        ]);
        WebhookRetry.MaxAttempts.ShouldBe(7);
        WebhookRetry.DelayAfter(0).ShouldBe(TimeSpan.FromMinutes(1));
        WebhookRetry.DelayAfter(40).ShouldBe(TimeSpan.FromHours(12));
    }

    [Theory]
    [InlineData(408)]
    [InlineData(425)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(599)]
    public void A_busy_or_failing_receiver_waits_its_turn_and_is_given_up_at_the_ceiling(int status)
    {
        var first = WebhookRetry.Judge(status, WebhookFailure.None, 1);
        first.ShouldBe(new WebhookAttemptOutcome(WebhookAttemptEnd.Again, $"pipeline_webhook.http_{status}", TimeSpan.FromMinutes(1), false));
        WebhookRetry.Judge(status, WebhookFailure.None, 6).Delay.ShouldBe(TimeSpan.FromHours(12));
        WebhookRetry.Judge(status, WebhookFailure.None, 7)
            .ShouldBe(new WebhookAttemptOutcome(WebhookAttemptEnd.Dead, $"pipeline_webhook.http_{status}", null, false));
    }

    [Fact]
    public void A_429_takes_the_ladders_wait_whatever_its_retry_after_said()
    {
        // The judgement has no input for the header at all: the ladder is the only clock.
        WebhookRetry.Judge(429, WebhookFailure.None, 2).Delay.ShouldBe(TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData(WebhookFailure.Timeout, "pipeline_webhook.timeout")]
    [InlineData(WebhookFailure.Connect, "pipeline_webhook.connect")]
    [InlineData(WebhookFailure.Dns, "pipeline_webhook.dns")]
    public void A_failure_to_reach_the_receiver_waits_its_turn(WebhookFailure failure, string code)
    {
        WebhookRetry.Judge(null, failure, 3).ShouldBe(new WebhookAttemptOutcome(WebhookAttemptEnd.Again, code, TimeSpan.FromMinutes(30), false));
        WebhookRetry.Judge(null, failure, 7).End.ShouldBe(WebhookAttemptEnd.Dead);
    }

    [Theory]
    [InlineData(301, "pipeline_webhook.redirect")]
    [InlineData(302, "pipeline_webhook.redirect")]
    [InlineData(308, "pipeline_webhook.redirect")]
    [InlineData(400, "pipeline_webhook.http_400")]
    [InlineData(401, "pipeline_webhook.http_401")]
    [InlineData(404, "pipeline_webhook.http_404")]
    [InlineData(422, "pipeline_webhook.http_422")]
    public void A_redirect_or_an_answer_that_the_message_is_wrong_is_given_up_at_once(int status, string code) =>
        WebhookRetry.Judge(status, WebhookFailure.None, 1).ShouldBe(new WebhookAttemptOutcome(WebhookAttemptEnd.Dead, code, null, false));

    [Fact]
    public void A_410_is_given_up_and_pauses_the_address()
    {
        WebhookRetry.Judge(410, WebhookFailure.None, 1)
            .ShouldBe(new WebhookAttemptOutcome(WebhookAttemptEnd.Dead, DataOutCodes.Webhook.Http(410), null, true));
    }

    [Theory]
    [InlineData(WebhookFailure.AddressInternal, "pipeline_webhook.address_internal")]
    [InlineData(WebhookFailure.Tls, "pipeline_webhook.tls")]
    public void An_address_inside_or_a_failed_secure_connection_is_given_up_at_once(WebhookFailure failure, string code) =>
        WebhookRetry.Judge(null, failure, 1).ShouldBe(new WebhookAttemptOutcome(WebhookAttemptEnd.Dead, code, null, false));

    [Theory]
    [InlineData(200)]
    [InlineData(202)]
    [InlineData(204)]
    public void Any_2xx_is_delivered(int status) =>
        WebhookRetry.Judge(status, WebhookFailure.None, 7).ShouldBe(new WebhookAttemptOutcome(WebhookAttemptEnd.Delivered, null, null, false));
}

// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Shouldly;
using SilexGis.Domain.Pipelines.Events;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// The signature a message carries: a vector pinned from outside this code, whose key is the
/// secret's characters with their marker; a second <c>v1</c> while a previous secret signs, and
/// none once its time has passed; and a receiver's check, written as the guide writes it, that
/// fails on a body changed by one byte. Every secret here is invented.
/// </summary>
public sealed class WebhookSignatureTests
{
    private const string Secret = "sgwh_invented-secret-for-the-pinned-vector";
    private const string Previous = "sgwh_the-previous-invented-secret";
    private const string Body = """{"id":"0195f0aa-0000-7000-8000-000000000001","type":"ping","version":1}""";
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeSeconds(1766400000);

    [Fact]
    public void The_pinned_vector_is_keyed_by_the_secret_as_it_was_shown_marker_included()
    {
        // Computed with an HMAC-SHA-256 of another language over the key's UTF-8 characters.
        WebhookSignature.Sign(Secret, 1766400000, Body)
            .ShouldBe("72bc70ece83bead13d108c9fc0593b8aa62da50245db9329ae14ef9dda497307");
        WebhookSignature.Value(Body, At, Secret, null, null)
            .ShouldBe("t=1766400000,v1=72bc70ece83bead13d108c9fc0593b8aa62da50245db9329ae14ef9dda497307");
    }

    [Fact]
    public void A_previous_secret_signs_as_well_until_its_time_and_nothing_after_it()
    {
        WebhookSignature.Value(Body, At, Secret, Previous, At.AddHours(1)).ShouldBe(
            "t=1766400000,v1=72bc70ece83bead13d108c9fc0593b8aa62da50245db9329ae14ef9dda497307"
            + ",v1=94baf89e85e0622029edf15647018586130a9c2ba27b6f1641c3d73cc3fe36cc");

        // Past its time it signs nothing, whether or not the prune has cleared it yet.
        WebhookSignature.Value(Body, At, Secret, Previous, At).ShouldNotContain("94baf89e");
        WebhookSignature.Value(Body, At, Secret, Previous, At.AddSeconds(-1)).ShouldNotContain("94baf89e");
        WebhookSignature.Value(Body, At, Secret, null, At.AddHours(1)).Split(',').Length.ShouldBe(2);
    }

    [Fact]
    public void A_receivers_check_accepts_the_message_and_refuses_one_changed_by_one_byte()
    {
        var header = WebhookSignature.Value(Body, At, Secret, Previous, At.AddHours(1));
        GuideCheck(header, Body, Secret, At).ShouldBeTrue();
        GuideCheck(header, Body, Previous, At).ShouldBeTrue();
        GuideCheck(header, Body.Replace("ping", "pinG", StringComparison.Ordinal), Secret, At).ShouldBeFalse();
        GuideCheck(header, Body, "sgwh_another-invented-secret", At).ShouldBeFalse();

        // Five minutes either side of the receiver's clock.
        GuideCheck(header, Body, Secret, At.AddMinutes(5)).ShouldBeTrue();
        GuideCheck(header, Body, Secret, At.AddMinutes(6)).ShouldBeFalse();
    }

    /// <summary>The check as a receiver writes it from the guide: any <c>v1</c> that matches, in constant time, and a fresh <c>t</c>.</summary>
    private static bool GuideCheck(string header, string body, string secret, DateTimeOffset now)
    {
        var parts = header.Split(',').Select(p => p.Split('=', 2)).ToList();
        var t = parts.Single(p => p[0] == "t")[1];
        if (Math.Abs(now.ToUnixTimeSeconds() - long.Parse(t, CultureInfo.InvariantCulture)) > 300)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(t + "." + body));
        return parts.Where(p => p[0] == "v1")
            .Any(p => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(p[1]), expected));
    }
}

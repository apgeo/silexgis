// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Shouldly;
using SilexGis.Domain.Messaging;

namespace SilexGis.Domain.Tests;

/// <summary>
/// Shortening the one value of a text message that may give way, so the message stays within the
/// parts it is meant to cost.
/// </summary>
public class TextMessageFitTests
{
    private const string Url = "https://silexgis.example.org/trip-logs/8f3a1c2e-4b5d-6a7f-8091-a2b3c4d5e6f7";
    private const string Return = "2026-08-27 21:30 UTC";

    private static string Alarm(string locale, string title, string url = Url)
    {
        var definition = MessageTemplateCatalog.Find(MessageTemplateCatalog.NotifyTripCalloutOverdueSms).ShouldNotBeNull();
        definition.ShortenedPlaceholder.ShouldBe("tripTitle");
        return MessageTemplateRenderer.Render(
            MessageTemplateCatalog.Default(definition, locale).Body,
            new Dictionary<string, string> { ["tripTitle"] = title, ["expectedReturn"] = Return, ["url"] = url });
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ro")]
    public void A_title_that_fits_is_left_as_it_is(string locale) =>
        TextMessageFit.Shorten("Peștera Ursilor", t => Alarm(locale, t)).ShouldBe("Peștera Ursilor");

    /// <summary>
    /// Every length a title may have, in both languages and with and without a letter outside the
    /// narrow alphabet, because the cost turns on single characters.
    /// </summary>
    [Theory]
    [InlineData("en", "Avenul din Poiana ")]
    [InlineData("en", "Peștera Înaltă ")]
    [InlineData("ro", "Avenul din Poiana ")]
    [InlineData("ro", "Peștera Înaltă ")]
    [InlineData("en", "[a|b] {c} ")]
    [InlineData("ro", "Grota 🦇 mare ")]
    [InlineData("en", "e\u0301e\u0301 ")]
    public void However_long_the_title_the_message_stays_within_three_parts_and_keeps_the_rest(string locale, string piece)
    {
        var longest = string.Concat(Enumerable.Repeat(piece, 255));
        for (var length = 1; length <= 255; length++)
        {
            var title = longest[..length];
            var kept = TextMessageFit.Shorten(title, t => Alarm(locale, t));
            var message = Alarm(locale, kept);

            TextMessageSegments.Count(message).ShouldBeLessThanOrEqualTo(3, $"{length}: {message}");
            message.ShouldContain(Return);
            message.ShouldEndWith(Url);
            if (kept != title)
            {
                var ellipsis = kept.EndsWith('…') ? 1 : 3;
                title.ShouldStartWith(kept[..^ellipsis]);
                TextMessageSegments.Count(Alarm(locale, title)).ShouldBeGreaterThan(3, "nothing is cut that fitted");
            }
        }
    }

    [Fact]
    public void The_mark_of_a_cut_never_changes_how_the_message_is_carried()
    {
        var narrow = TextMessageFit.Shorten(new string('a', 400), t => Alarm("en", t));
        narrow.ShouldEndWith("a...");
        TextMessageSegments.IsNarrow(Alarm("en", narrow)).ShouldBeTrue();

        var wide = TextMessageFit.Shorten(new string('ă', 255), t => Alarm("en", t));
        wide.ShouldEndWith("ă…");
        wide.Length.ShouldBeGreaterThan(40, "as much of the title as there is room for");

        // The only letter that halves the room is in the part that goes: what is left is carried
        // at full capacity, and the mark keeps it there.
        var mixed = TextMessageFit.Shorten(new string('a', 200) + new string('ă', 55), t => Alarm("en", t));
        mixed.ShouldBe(new string('a', 200) + "...");
    }

    [Fact]
    public void A_letter_is_never_parted_from_its_mark_nor_a_pair_broken()
    {
        foreach (var piece in new[] { "a\u0306", "🦇", "👩‍🚒" })
        {
            var title = string.Concat(Enumerable.Repeat(piece, 90));
            var kept = TextMessageFit.Shorten(title, t => Alarm("ro", t));
            kept.ShouldEndWith("…");
            var head = kept[..^1];
            (head.Length % piece.Length).ShouldBe(0, $"{piece} was cut through");
            new StringInfo(head).LengthInTextElements.ShouldBe(head.Length / piece.Length);
        }
    }

    [Fact]
    public void A_message_full_without_its_title_still_says_which_party_it_is_about()
    {
        var url = "https://" + new string('x', 200) + ".example.org/trip-logs/1";
        var kept = TextMessageFit.Shorten(new string('ă', 255), t => Alarm("ro", t, url));

        kept.ShouldBe(new string('ă', TextMessageFit.LeastKept) + "…");
    }
}

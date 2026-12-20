// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A queued notice written out as its reader would get it, in every language the product ships:
/// the values its producer recorded, and the three a message is given on its way out.
/// </summary>
internal static class NoticeText
{
    /// <summary>The values a message is given when it leaves, made up so a test can tell them apart from the producer's.</summary>
    public static readonly IReadOnlyDictionary<string, string> Delivery = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["appName"] = "Invented Application",
        ["displayName"] = "Invented Reader",
        ["unsubscribeUrl"] = "https://invented.example/unsubscribe",
    };

    /// <summary>
    /// The notice's subject and body in each shipped language, after checking that its producer
    /// recorded only placeholders its template declares.
    /// </summary>
    public static IReadOnlyList<(string Locale, string Text)> Rendered(Notification notice)
    {
        var definition = MessageTemplateCatalog.Find(notice.TemplateKey).ShouldNotBeNull();
        var recorded = JsonSerializer.Deserialize<Dictionary<string, string>>(notice.Placeholders)!;
        recorded.Keys.Except(definition.Placeholders, StringComparer.Ordinal).ShouldBeEmpty(
            $"{notice.TemplateKey} recorded a value its template does not declare");

        var values = new Dictionary<string, string>(recorded, StringComparer.Ordinal);
        foreach (var (key, value) in Delivery)
        {
            values[key] = value;
        }

        return [.. MessageTemplateCatalog.Locales.Select(locale =>
        {
            var text = MessageTemplateCatalog.Default(definition, locale);
            var whole = MessageTemplateRenderer.Render(text.Subject ?? string.Empty, values)
                + "\n" + MessageTemplateRenderer.Render(text.Body, values);
            MessageTemplateRenderer.PlaceholdersIn(whole).ShouldBeEmpty($"{notice.TemplateKey} in {locale} left a placeholder unfilled");
            return (locale, whole);
        })];
    }

    /// <summary>The values the producer recorded.</summary>
    public static IReadOnlyDictionary<string, string> Recorded(Notification notice) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(notice.Placeholders)!;
}

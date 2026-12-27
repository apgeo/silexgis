// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// Everything a cave's timeline can name - the kind of row that changed and each field of it - has
/// words in every language the browser speaks.
/// </summary>
/// <remarks>
/// The save records fields under the names the entities give them, and the page words a name through
/// the translation files, falling back to the name itself split into English words. The fallback is
/// right, a page that threw would hide the change, but it is silent: a column added to an entity
/// reads as English in the middle of a Romanian page. What can be named is known only here, by the
/// model the save reads, so this is where the two are compared.
/// </remarks>
public class HistoryFieldNameTests
{
    private static readonly Lazy<IModel> Model = new(() =>
    {
        using var context = new DesignTimeDbContextFactory().CreateDbContext([]);
        return context.Model;
    });

    [Theory]
    [InlineData("en")]
    [InlineData("ro")]
    public void Every_field_a_features_timeline_can_name_has_words_in_this_language(string locale)
    {
        var words = Words(locale, "field");

        // The list is really read off the model: a feature's own, a survey's, a published build's.
        var fields = Rows().SelectMany(r => Fields(r.Type, r.Name).Select(f => (Field: f, Row: r.Name))).ToList();
        fields.ShouldContain(f => f.Row == "Feature:Cave" && f.Field == nameof(Cave.LocationNotes));
        fields.ShouldContain(f => f.Row == nameof(SurveyModel) && f.Field == nameof(SurveyModel.MergedStationCount));
        fields.ShouldContain(f => f.Row == nameof(PipelineStage) && f.Field == nameof(PipelineStage.PipelineReleaseId));

        fields.Where(f => !words.Contains(JsonNamingPolicy.CamelCase.ConvertName(f.Field)))
            .GroupBy(f => f.Field, f => f.Row)
            .Select(g => $"{g.Key} ({string.Join(", ", g)})")
            .Order(StringComparer.Ordinal)
            .ShouldBeEmpty($"these would be shown as the server names them; add history.field.* to {locale}.json");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ro")]
    public void Every_kind_of_row_in_a_features_timeline_has_words_in_this_language(string locale)
    {
        var words = Words(locale, "entity");
        Rows().Select(r => LookedUpAs(r.Name))
            .Where(name => !words.Contains(name))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ShouldBeEmpty($"these would be shown as the server names them; add history.entity.* to {locale}.json");
    }

    /// <summary>The page's own lookup: a feature by its kind, a plain one as a surface feature, any other by its name.</summary>
    private static string LookedUpAs(string name) =>
        name == FeatureAudit.TypeName(FeatureKind.Generic) ? "SurfaceFeature"
        : FeatureAudit.IsFeatureType(name) ? name[(FeatureAudit.RootName.Length + 1)..]
        : name;

    /// <summary>The types whose rows a feature's timeline can hold, each under the name its rows carry.</summary>
    private static IEnumerable<(IEntityType Type, string Name)> Rows() => Model.Value.GetEntityTypes()
        .Where(t => typeof(IAuditable).IsAssignableFrom(t.ClrType) && !t.ClrType.IsAbstract)
        .SelectMany(t =>
            t.ClrType == typeof(Feature) ? Enum.GetValues<FeatureKind>().Select(k => (t, FeatureAudit.TypeName(k)))
            : t.ClrType == typeof(Cave) ? [(t, FeatureAudit.TypeName(FeatureKind.Cave))]
            : t.ClrType == typeof(CaveEntrance) ? [(t, FeatureAudit.TypeName(FeatureKind.CaveEntrance))]
            : t.ClrType == typeof(Centerline) ? [(t, FeatureAudit.TypeName(FeatureKind.Centerline))]
            : CanBelongToAFeature(t.ClrType) ? [(t, t.ClrType.Name)]
            : Array.Empty<(IEntityType, string)>());

    /// <summary>Whether a row of this type can say that its timeline is a feature's: asked of one that points at a feature.</summary>
    private static bool CanBelongToAFeature(Type type)
    {
        if (!typeof(IAuditChild).IsAssignableFrom(type))
        {
            return false;
        }

        var row = Activator.CreateInstance(type)!;
        type.GetProperty("FeatureId")?.SetValue(row, Guid.NewGuid());
        return ((IAuditChild)row).RootEntityType == FeatureAudit.RootName;
    }

    /// <summary>The properties the save records of a type, but for those no timeline shows.</summary>
    private static IEnumerable<string> Fields(IEntityType type, string name) => type.GetProperties()
        .Where(p => !p.IsPrimaryKey() && !p.IsShadowProperty())
        .Select(p => p.Name)
        .Except(HistoryProtection.NoiseFor(name));

    private static HashSet<string> Words(string locale, string list)
    {
        var path = Path.Combine(TripSoftDeleteGuardTests.WorkingTree(), "client", "src", "i18n", "locales", $"{locale}.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return [.. document.RootElement.GetProperty("history").GetProperty(list).EnumerateObject()
            .Where(p => !string.IsNullOrWhiteSpace(p.Value.GetString()))
            .Select(p => p.Name)];
    }
}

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
/// Everything a timeline the browser shows can name - the kind of row that changed and each field of it - has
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

    /// <summary>
    /// The things whose timelines the pages show, by the name their rows are kept under, in each
    /// language: a page of another thing that gains one belongs here.
    /// </summary>
    public static TheoryData<string, string> Timelines()
    {
        var data = new TheoryData<string, string>();
        foreach (var locale in (string[])["en", "ro"])
        {
            foreach (var root in (string[])[FeatureAudit.RootName, nameof(TripLog), nameof(Expedition), nameof(Event)])
            {
                data.Add(locale, root);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Timelines))]
    public void Every_field_a_timeline_can_name_has_words_in_this_language(string locale, string root)
    {
        var words = Words(locale, "field");
        var fields = Rows(root).SelectMany(r => Fields(r.Type, r.Name).Select(f => (Field: f, Row: r.Name))).ToList();

        // The list is really read off the model: a thing's own fields, and those of what hangs on it.
        (string Row, string Field)[] known = root switch
        {
            nameof(TripLog) => [(root, nameof(TripLog.TripDate)), (nameof(TripInvitation), nameof(TripInvitation.CaverId))],
            nameof(Expedition) => [(root, nameof(Expedition.Name)), (nameof(ExpeditionTrip), nameof(ExpeditionTrip.TripLogId))],
            nameof(Event) => [(root, nameof(Event.Title)), (nameof(TripInvitation), nameof(TripInvitation.CaverId))],
            _ =>
            [
                ("Feature:Cave", nameof(Cave.LocationNotes)),
                (nameof(SurveyModel), nameof(SurveyModel.MergedStationCount)),
                (nameof(PipelineStage), nameof(PipelineStage.PipelineReleaseId)),
            ],
        };
        known.Except(fields.Select(f => (f.Row, f.Field))).ShouldBeEmpty("a timeline holds these, and the list has lost them");

        fields.Where(f => !words.Contains(JsonNamingPolicy.CamelCase.ConvertName(f.Field)))
            .GroupBy(f => f.Field, f => f.Row)
            .Select(g => $"{g.Key} ({string.Join(", ", g)})")
            .Order(StringComparer.Ordinal)
            .ShouldBeEmpty($"these would be shown as the server names them; add history.field.* to {locale}.json");
    }

    [Theory]
    [MemberData(nameof(Timelines))]
    public void Every_kind_of_row_in_a_timeline_has_words_in_this_language(string locale, string root)
    {
        var words = Words(locale, "entity");
        Rows(root).Select(r => LookedUpAs(r.Name))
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

    /// <summary>The types whose rows a timeline can hold, each under the name its rows carry.</summary>
    private static IEnumerable<(IEntityType Type, string Name)> Rows(string root) =>
        root == FeatureAudit.RootName ? FeatureRows() : Model.Value.GetEntityTypes()
            .Where(t => typeof(IAuditable).IsAssignableFrom(t.ClrType) && !t.ClrType.IsAbstract)
            .Where(t => t.ClrType.Name == root || CanBelongTo(root, t.ClrType))
            .Select(t => (t, t.ClrType.Name));

    private static IEnumerable<(IEntityType Type, string Name)> FeatureRows() => Model.Value.GetEntityTypes()
        .Where(t => typeof(IAuditable).IsAssignableFrom(t.ClrType) && !t.ClrType.IsAbstract)
        .SelectMany(t =>
            t.ClrType == typeof(Feature) ? Enum.GetValues<FeatureKind>().Select(k => (t, FeatureAudit.TypeName(k)))
            : t.ClrType == typeof(Cave) ? [(t, FeatureAudit.TypeName(FeatureKind.Cave))]
            : t.ClrType == typeof(CaveEntrance) ? [(t, FeatureAudit.TypeName(FeatureKind.CaveEntrance))]
            : t.ClrType == typeof(Centerline) ? [(t, FeatureAudit.TypeName(FeatureKind.Centerline))]
            : CanBelongTo(FeatureAudit.RootName, t.ClrType) ? [(t, t.ClrType.Name)]
            : Array.Empty<(IEntityType, string)>());

    /// <summary>
    /// Whether a row of this type can say that its timeline is one of these: asked of one that
    /// points at such a thing, by a key of its own or by the pair that names any of several.
    /// </summary>
    private static bool CanBelongTo(string root, Type type)
    {
        // Kept from every timeline by the route: who was given which right is on the audit page.
        if (!typeof(IAuditChild).IsAssignableFrom(type) || type == typeof(AccessEntry))
        {
            return false;
        }

        var row = Activator.CreateInstance(type)!;
        if (type.GetProperty(root + "Id") is { } key)
        {
            key.SetValue(row, Guid.NewGuid());
        }
        else if (type.GetProperty("EntityType") is { } pair
            && (Nullable.GetUnderlyingType(pair.PropertyType) ?? pair.PropertyType) == typeof(AttachedEntityType))
        {
            // A pair no such thing has a name in cannot point at one.
            if (!Enum.TryParse<AttachedEntityType>(root, out var named))
            {
                return false;
            }

            pair.SetValue(row, named);
            type.GetProperty("EntityId")!.SetValue(row, Guid.NewGuid());
        }

        return ((IAuditChild)row).RootEntityType == root;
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

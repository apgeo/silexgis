// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// Every property by which a timeline can name a feature is one the timeline asks about before it is
/// told: whether the caller may read that feature. The rule knows its properties by name, so a
/// column added to an audited kind under another name would be told to everybody, and nothing about
/// the page would look wrong. The model the save reads knows every such column; the two are compared.
/// </summary>
public class HistoryFeatureReferenceTests
{
    /// <summary>What a timeline can be opened for. A row about anything else, or hanging on it, is on none.</summary>
    private static readonly HashSet<string> Served =
    [
        nameof(Feature), nameof(TripLog), nameof(CavingGroup), nameof(Geofile), nameof(GeoreferencedMap),
        nameof(MapView), nameof(Expedition), nameof(Event), nameof(StoredFile),
    ];

    private static readonly Type[] Features = [typeof(Feature), typeof(Cave), typeof(CaveEntrance), typeof(Centerline)];

    [Fact]
    public void Every_feature_a_timeline_can_name_is_asked_about_first()
    {
        using var context = new DesignTimeDbContextFactory().CreateDbContext([]);
        var named = context.Model.GetEntityTypes()
            .Where(t => typeof(IAuditable).IsAssignableFrom(t.ClrType) && !t.ClrType.IsAbstract && OnATimeline(t.ClrType))
            .SelectMany(t => t.GetProperties()
                .Where(p => !p.IsShadowProperty() && NamesAFeature(p) && !(p.IsPrimaryKey() && Features.Contains(t.ClrType)))
                .Select(p => (Row: t.ClrType.Name, Property: p.Name)))
            .Where(x => !HistoryProtection.NoiseFor(x.Row).Contains(x.Property))
            .ToList();

        // Really read off the model: by its reference to a feature, and by its name where it has none.
        named.ShouldContain((nameof(CaveEntrance), nameof(CaveEntrance.CaveFeatureId)));
        named.ShouldContain((nameof(Geofile), nameof(Geofile.CaveFeatureId)));
        named.ShouldContain((nameof(GeoreferencedMap), nameof(GeoreferencedMap.CaveFeatureId)));
        named.ShouldContain((nameof(Attachment), nameof(Attachment.FeatureId)));

        named.Where(x => !HistoryProtection.FeatureReferences.Contains(x.Property))
            .Select(x => $"{x.Row}.{x.Property}")
            .Order(StringComparer.Ordinal)
            .ShouldBeEmpty("these would name a feature to somebody who may not read it; add them to the history rule's references");
    }

    private static bool NamesAFeature(IProperty property) =>
        property.GetContainingForeignKeys().Any(k => Features.Contains(k.PrincipalEntityType.ClrType))
        || (property.Name.EndsWith("FeatureId", StringComparison.Ordinal) || property.Name.EndsWith("FeatureIds", StringComparison.Ordinal));

    private static bool OnATimeline(Type type)
    {
        if (Features.Contains(type) || Served.Contains(type.Name))
        {
            return true;
        }

        if (!typeof(IAuditChild).IsAssignableFrom(type))
        {
            return false;
        }

        // One that can hang on more than one kind of thing says which only once it is filled in: it
        // is taken to reach a timeline.
        try
        {
            return ((IAuditChild)Activator.CreateInstance(type)!).RootEntityType is { } root && Served.Contains(root);
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }
}

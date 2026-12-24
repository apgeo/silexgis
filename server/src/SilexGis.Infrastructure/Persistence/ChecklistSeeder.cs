// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Trips;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// Seeds the one checklist the product ships, owned by the installation's administrator and
/// published to every account, and names it on the trip purposes the product ships.
/// </summary>
/// <remarks>
/// An ordinary list and not a special row: a published default is that same shape with a wide
/// audience. Guarded on the list as a whole and not on its lines, deliberately unlike the demo
/// dataset: the list is the administrator's to adapt, and a seeder that put a deleted line back
/// would overrule an edit it cannot tell from a loss. Deleting the whole list is the way to get the
/// shipped one back on the next start. The list is recognised by its seeded mark rather than by its
/// title, so renaming it does not make a second one appear, and a list of somebody's own with the
/// same title does not keep the shipped one away.
/// <para>
/// Each shipped purpose is offered the list once, and the offer is recorded. It is taken only by a
/// purpose nobody has saved since it was seeded and that names no list; any other purpose is
/// somebody's own arrangement, "no list" included, and is left as it is. Afterwards the choice is
/// the administrator's alone: a purpose set to no list, or left without one because the list was
/// deleted, is not given one again on a later start.
/// </para>
/// </remarks>
public static class ChecklistSeeder
{
    public static async Task SeedAsync(SilexGisDbContext db, Guid adminUserId, CancellationToken ct = default)
    {
        var seeded = await db.Checklists.IgnoreQueryFilters()
            .Where(c => c.IsSeeded)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(ct);
        await OfferToShippedPurposesAsync(db, seeded ?? AddShippedList(db, adminUserId), ct);
        await db.SaveChangesAsync(ct);
    }

    private static Guid AddShippedList(SilexGisDbContext db, Guid adminUserId)
    {
        var list = new Checklist
        {
            Title = ChecklistSeeds.DefaultTitle,
            Description = ChecklistSeeds.DefaultDescription,
            OwnerUserId = adminUserId,
            Visibility = Visibility.Authenticated,
            IsSeeded = true,
        };
        db.Checklists.Add(list);

        var order = 0;
        foreach (var text in ChecklistSeeds.DefaultItems)
        {
            db.ChecklistItems.Add(new ChecklistItem { ChecklistId = list.Id, Text = text, SortOrder = order++ });
        }

        return list.Id;
    }

    private static async Task OfferToShippedPurposesAsync(
        SilexGisDbContext db, Guid checklistId, CancellationToken ct)
    {
        var record = await db.AppSettings.FirstOrDefaultAsync(
            s => s.Key == AppSettingSections.ChecklistOfferedTripTypes, ct);
        var offered = record is null ? [] : JsonSerializer.Deserialize<string[]>(record.Value) ?? [];
        var codes = TripTypeSeeds.All.Select(s => s.Code).Except(offered).ToList();
        if (codes.Count == 0)
        {
            return;
        }

        // A row carries one moment in both stamps until it is first saved, and every save moves the
        // second. That is what tells "nobody has looked at this" from "somebody chose no list".
        var purposes = await db.TripTypes.Where(t => codes.Contains(t.Code)).ToListAsync(ct);
        foreach (var purpose in purposes.Where(t => t.DefaultChecklistId is null && t.UpdatedAt == t.CreatedAt))
        {
            purpose.DefaultChecklistId = checklistId;
        }

        var value = JsonSerializer.Serialize(offered.Concat(purposes.Select(t => t.Code)).ToArray());
        if (record is null)
        {
            db.AppSettings.Add(new AppSetting { Key = AppSettingSections.ChecklistOfferedTripTypes, Value = value });
        }
        else
        {
            record.Value = value;
        }
    }
}

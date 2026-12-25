// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Trips;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// Seeds the one checklist the product ships, owned by the installation's administrator and
/// published to every account, and on a fresh installation names it on the shipped trip purposes.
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
/// The shipped purposes are pointed at the list only when a fresh installation is given it for the
/// first time, and only those that name no list and that nobody has saved. An installation already in
/// use is left as it is: its past trips take their list from their purpose, so naming one there would
/// show every one of them as a trip with nothing settled. A deleted list is put back without being
/// named anywhere, which takes a record, because a deleted list leaves no row to recognise.
/// </para>
/// </remarks>
public static class ChecklistSeeder
{
    public static async Task SeedAsync(SilexGisDbContext db, Guid adminUserId, CancellationToken ct = default)
    {
        if (await db.Checklists.IgnoreQueryFilters().AnyAsync(c => c.IsSeeded, ct))
        {
            return;
        }

        var listId = AddShippedList(db, adminUserId);
        if (!await db.AppSettings.AnyAsync(s => s.Key == AppSettingSections.ShippedChecklistGiven, ct))
        {
            await NameOnShippedPurposesAsync(db, listId, ct);
            db.AppSettings.Add(new AppSetting { Key = AppSettingSections.ShippedChecklistGiven, Value = "true" });
        }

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

    private static async Task NameOnShippedPurposesAsync(
        SilexGisDbContext db, Guid checklistId, CancellationToken ct)
    {
        // A row carries one moment in both stamps until it is first saved, and every save moves the
        // second. That is what tells "nobody has looked at this" from "somebody chose no list".
        var codes = TripTypeSeeds.All.Select(s => s.Code).ToList();
        var purposes = await db.TripTypes
            .Where(t => codes.Contains(t.Code) && t.DefaultChecklistId == null && t.UpdatedAt == t.CreatedAt)
            .ToListAsync(ct);
        foreach (var purpose in purposes)
        {
            purpose.DefaultChecklistId = checklistId;
        }
    }
}

# History and audit

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/history-and-audit.md)

[← Feature reference](README.md) · Related:
[Permissions](../admin/permissions.md)

---

Three separate mechanisms, for three separate questions.

| Question | Mechanism |
|---|---|
| *What changed on this record, and can I put it back?* | **History**, on the record itself |
| *What has been happening across the installation?* | **The audit trail** |
| *Who has taken a copy of this document?* | **Access history** |

---

## History (per record)

Every cave, entrance, feature, trip, centerline, survey model, attachment, tag, participant,
camp, invitation and event carries a **History** section.

It shows, per change: **when**, **who** (or *System*), the **action** (Created · Updated ·
Deleted), **where the change came from**, and the fields that changed with their before and
after values.

### Where a change came from

Each entry carries a label naming its source: *Edited in the browser*, *File import*, *Phone
upload*, *Phone archive import*, *Restored from history*, *Undo*, *Review decision*, *Background
job*, *Trip converted from a recording* or *Position taken from the survey*. History written before sources were recorded carries
no label.

Several records written by one action — one phone upload, one restore — are shown as **one
entry** with the number of changes in it, and each change listed beneath. An entry that belongs
to an import has a **View this import** link, which opens that import in Geodata → Imports.

### Restoring

Two actions:

- **Restore this value** — put one field back,
- **Restore all values from before this change** — put the whole record back to its prior
  state.

A cave's, entrance's or feature's value is put back **by the server**, as an ordinary edit: the
same checks apply as to any edit you make by hand, and the restore is recorded in the history
as *Restored from history*. If some of the values you asked for could not be put back, the entry
says which and why: the value is hidden from you because the location is protected; you may edit
the feature but not its position, altitude or quality; the earlier shape was not kept because the
change was recorded before large shapes were saved in full; or history cannot put that kind of
value back at all. The others are still restored.

A trip's and a camp's values are put back through an ordinary save of the record, so they need the
same right as editing it, and are refused if somebody changed it while you were reading. A trip
offers its earlier values on its page's **History** tab, and so does a camp.

This is what makes it safe for several people to maintain the same records. A wrong bulk edit
is a nuisance, not a disaster.

### Protected values in history

A value that is part of a protected location reads **"Value hidden (protected location)"**
rather than being exposed.

That matters more than it sounds: a change history is exactly the sort of side door through
which a withheld coordinate escapes, and it is closed.

### Things you may not open

A change can name something other than the record it is on: the cave a map sheet used to belong to,
the cave an entrance opens into, a report attached to a trip. If you may not open that cave or that
document, the history says **"Not shown to you"** in its place; the rest of the change stays readable.

### Invitations in history

The history of a trip or an event tells you about its invitations what its list tells you, and no
more. Somebody the list only counts is not named here either, nor is who wrote the entry; and of
the people you may see, you read the answer that stands now, not the ones it replaced. Whoever may
correct the trip or the event sees every change.

### What was sent to another computer

Where the installation has [build workers](../admin/build-workers.md), a cave's history also says when its
survey files went to one: *Sent to a build worker*, with the machine and the person who answered for it.
Only somebody who may change the cave and see its exact position is shown the entry.

### Large shapes are summarised

A small shape — an entrance's point, a feature's outline — is recorded in full, so a moved point
can be read and put back. A large one is shown in the history as a summary: **"Geometry of n
points (too large to record in full)"**. The summary carries no coordinate, so it cannot place a
protected cave. For a feature edited since full copies began to be kept, the server holds the
whole earlier shape beside the summary, so it can still be put back; for older history, and for
a survey's line work, which is rebuilt from its file, it cannot, and the restore says so.

### Fields with readable names

The history names fields in words, not columns: Name, Description, Location, Altitude,
Position quality, Closest address, Land registry number, Location notes, Linked cave,
Visibility, Caption, and so on.

---

## The audit trail

**Administration → Audit.** A view over the whole installation, for whoever holds the right
over the audit domain.

| Column | |
|---|---|
| **When** | |
| **User** | |
| **Action** | |
| **Entity** | Filterable by type — e.g. `Cave` |
| **Entity id** | |

This is the *what happened here* view rather than the *what happened to this record* view.

---

## Access history — who has read a document

Two surfaces, with deliberately different rules.

**Your own reading history** — documents you have taken a copy of, newest first. Needs no
permission beyond being you.

**Who has read this document** — for a document's **owner**, or somebody with the right over
the audit trail.

> **Being allowed to read a document does not make its readership yours to see.** A club
> member could otherwise learn which other members had been looking at a particular survey,
> which is a fact about *them* and one they never agreed to publish.

The document's owner is included because they are answerable for what they put in and may
reasonably ask who took a copy.

**Nobody can fetch somebody else's reading history by naming them.** The per-document view is
the only way one person's reading is visible to another, and it is bounded to a document they
already administer.

A document you may not read answers *"not found"* rather than *"forbidden"* — because a
history that answered differently for a document that exists would disclose its existence.

---

## Map-format exports

Every export of caves, of surface features, of the listed geodata files or of one geodata file —
GeoJSON, GPX, KML, CSV or zipped shapefile — is recorded in the audit trail before the file is
handed over: who exported, which layer, in which format, how many rows, and whether a filter
narrowed it. **The rows whose positions were moved or withheld for protection are named by their
ids**; the others are only counted, so a large file does not put its whole list into the record.
No position is ever recorded. An export that is refused records nothing.

The cave and feature exports carry an **id** column first, so a row in a file can be traced
back to the record it came from.

---

## What is recorded about actions taken on behalf of others

Where somebody acts for somebody else — an administrator putting a given-up notification back
by hand, an organiser answering an invitation for a person who phoned in — **the act is
recorded against the person who made it**, not against the person it was made for.

---

Related: [Permissions](../admin/permissions.md) ·
[Location protection](../admin/location-protection.md)

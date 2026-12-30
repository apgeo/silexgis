# Permissions explained

🇬🇧 **English** · 🇷🇴 [Română](../ro/admin/permissions.md)

[← Administration](README.md) · Related:
[Location protection](location-protection.md) ·
[Core concepts](../core-concepts.md#2-visibility-permissions-and-location-protection-are-three-different-things)

---

SilexGIS has **editable permission groups instead of fixed roles**. There is no "Editor" or
"Moderator" built into the software; there are named rulesets somebody wrote, and you are a
member of some of them.

---

## The three things that decide access

Access to a record is decided by three independent mechanisms that compose:

### 1. Ownership

You own what you created. Ownership grants access by itself.

### 2. Visibility

A property of the record, set by whoever made it:

| Value | Admits |
|---|---|
| **Private** | Only the owner and anybody explicitly granted |
| **Caving group** | Members of the group it is bound to |
| **Authenticated users** | Anybody with an account here |
| **Public** | Anybody with an account here, exactly as above. The one difference: a cave or surface feature may then also be drawn on a [map view shared by link](../features/saved-views-and-windows.md). Public does not open anything to visitors by itself |

### 3. Rules

*Allow* or *deny*, per action, per domain, at a scope. Rules live in **permission groups**, or
directly on one object.

Above all three sits **Full Administrators** — membership decides before any rule is
consulted.

---

## Anatomy of a rule

A rule says: **[subject] is [allowed / denied] [these actions] on [this domain] within [this
scope]**.

### Subject

A **user** or a **caving group**. (Inside a permission group, the members are the subject.)

### Actions

| Action | |
|---|---|
| **Read** | |
| **Write** | |
| **Create** | |
| **Delete** | |
| **Share** | Mint share links |
| **Run** | Execute — e.g. starting a job |
| **Manage permissions** | Write rules on this thing |
| **Exact location** | See withheld coordinates — see [Location protection](location-protection.md) |

### Domains

Features · Trip logs · Geodata files · Georeferenced maps · Saved map views · File store ·
Documents · Expeditions · Map layers · Tags · Taxonomies · Cavers ·
Caving groups · User accounts · Permission groups · Feature sets · Installation settings ·
Message texts · Audit log · Jobs · Terrain · Checklists · Calendar events

### Scopes

This is the part that makes the system practical rather than tedious.

| Scope | Reaches |
|---|---|
| **Everything** | The whole domain |
| **Own objects** | What the subject created |
| **A caving group's content** | Everything bound to that group |
| **A feature and everything inside** | A subtree of the feature hierarchy |
| **A feature set** | A named set of features — see below |
| **A cabinet and everything filed below it** | A branch of the filing tree |
| **One object** | A single record |

Rules also have a **level** — *global*, *collection* or *object* — which is what the conflict
resolution below is stated in terms of.

**What *Create* at a caving group's scope gives a member.** A new caving group starts with a
permission group that lets its members read, correct and create **the group's own content**.
That is a right over records bound to the group, not a right over the whole domain — so such a
member may create a trip *that belongs to the group*, and nothing unbound. For **trips** the
application offers them its create controls and binds the trip for them
([how that looks](../features/trips.md#when-your-right-to-record-trips-is-your-clubs)). For
caves, features, camps, geodata and documents the create controls are still drawn only for
somebody who holds *Create* over the whole domain; a member without it sees no button there yet,
whatever the group's rules say. Take *Create* out of the group's rule, or deny it, and the trip
controls go too: the offer follows the rule.

---

## How conflicts resolve

Two rules, stated on every screen that lets you write one:

> **A deny outweighs every allow at the same level, and a rule on the object itself outweighs
> anything inherited.**

So an object-level allow beats a global deny; a global deny beats a global allow.

**A deny of *Read* refuses everything else on the same thing.** Somebody you deny *Read* on a cave,
a document or a layer cannot change, delete or share it either, whatever their role allows, and even
if they own it — nor change or remove a link that names it. It is the deny that does this, not the
lack of a permission: a role that may add things without seeing them keeps working, and denying
*Write* alone leaves the thing readable.

**A deny on a cave covers what belongs to the cave.** Deny someone a cave and, for the same actions,
they are also refused its entrances, its leads and the places filed inside it, the layers and map
sheets tied to it, and the documents that belong to it alone: files attached to the cave or its
entrances, its photos, its survey sources and drawings, its 3D model and point-cloud files, and
what a pipeline published into it. For them these are not found, and they appear in no list,
search, count, map or export. A rule written on one of those things itself still decides it — allow
one entrance or one document and that one stays open; and a rule that keeps somebody off one entrance does so
although they may edit the cave. A document also linked to something they may
see, such as a trip, stays visible, without naming the cave. Trips and camps that went to the cave
stay visible too, with the cave left out of them — but a report filed on such a trip or camp, the
write-up the application made or one a club filed in its place, is withheld from them, because it
describes the cave; that holds even when the trip also went to a cave they may see, and for an
earlier write-up that a newer one replaced. (One replaced before the application kept that link, and
whose trip or camp it could not prove, is decided like any other document in the library.) Full
administrators are above every deny. A link to a file or a point cloud that was already open keeps
working until it expires, within four hours.

Two pages do not follow such a deny: the upload review queue and the audit log show a denied cave's
parts to whoever may open those pages.

To publish a trip as a public follow page, a person needs, beside the right to share the trip's
cave, the right to see every cave the page would show; somebody denied one of them is refused. A
public link to an area leaves out whatever its maker may not see, now and later — see
[Sharing](../features/sharing-and-public-pages.md#share-links). A deny on an area or a feature set
does not reach a cave's documents; only a deny on the cave itself does, and only with the scope *This
object only*: with *This object and everything inside* it covers the entrances and places but not the
documents.

**A deny that reaches a cave without naming it** — written on a feature set, on a caving group's
content or on a kind of feature — does not decide what is inside the cave, but the cave no longer
opens anything to that person: an entrance they could see only because the cave was open to them is
closed together with it. The same holds for a deny on an area alone, for the caves they could see only
because the area was open. What they may see for a reason of
its own stays open: an entrance with its own audience, one a rule names, or everything, for somebody
whose role lets them read every feature. To close a cave and all its parts for such a person, write the
deny on the cave itself.

**Check what it costs before saving.** A permission group containing a deny will not let you
save it without opening the preview first — see below.

---

## Permission groups

**Administration → Permission groups.**

A group has a **name**, a **description**, **members**, and **rules**. Three tabs: Rules,
Members, Preview.

> *"A rule lives here or directly on an object — never in a caving group."* Caving groups are
> about who is in a club; permission groups are about what people may do.

### Built-in and protected groups

Some groups ship with the product and are marked **Built-in** or **Protected**. In particular
**Full Administrators holds no rules**: membership itself is the grant, decided before any
rule.

The application refuses two things outright:

- anything that would **leave no active Full Administrator able to sign in**,
- a rule that would **hand out rights you do not hold yourself**.

### Handing out the right to review uploads

The **Upload review** right shows its holder every upload waiting for review **in full**: the exact
positions of protected caves, and pictures of caves they could not otherwise open. A group's
**Rules** tab says so as soon as a rule gives the right, and its **Members** tab says so for a group
that gives it — Full Administrators included. Give it only to people trusted with all caves.
Outside the review pages the holder still sees only what their other rights allow. See
[Reviewing uploads](../features/upload-review.md).

### The preview

**Pick a user or caving group to see the rights they would hold.** Expand a row to see which
rule decided each action.

A ruleset containing a **deny** requires you to open the preview before saving. That is the
one piece of friction in the whole permission system, and it exists because a deny is the
thing that quietly breaks somebody's access three months later.

### Deleting a group

*"Members only lose what it granted."* Deleting a permission group does not delete anything
else.

---

## Per-object grants

Every object has a **Permissions** tab (where you may manage permissions on it).

Add a rule naming a **user** or a **caving group**, an effect, actions, and a scope of
**this object only** or **this object and everything inside**.

**A rule goes with what it names.** Deleting a record, a caving group, a feature set, a cabinet
or an account removes the rules that name it, and each removal is in the audit trail — so a
deleted thing never lingers as a grant on somebody's list of rights. A record that is only
*moved to the bin* — a trip, a document or a cave that can still be restored — keeps its rules, and
restoring it gives back the same access. A caving group with a deny written on it, and a feature
set or cabinet a rule still reaches through, are refused deletion as before.

### Opened about somebody

The message saying that somebody asked onto a trip cannot open a cave links to that cave's
**Permissions**, opened about that person. The dialog then holds one row you did not add —
**Read** on this object for them, marked *proposed* — and a line above the table saying why it
is there.

It is a draft. **Nothing is granted until you press OK**, and what is saved is an ordinary
rule: bounded, like any other, by what you hold yourself, and in force until somebody removes
it. Remove the row to grant nothing. A link naming somebody the application cannot find opens
the ordinary dialog and says nothing about them.

See [An invitation grants nothing](../features/trips.md#an-invitation-grants-nothing).

### Rules written by a camp

On a trip belonging to a camp, some rules show as **From a camp**. They were written by the
camp and are changed there, not here.

They are shown on the trip anyway, so **the whole list of who may read this trip is in one
place**.

---

## Feature sets

**Configuration → Feature sets.** A named set of features that access rules can be scoped to —
*"the way to say «these particular caves»"* without writing one rule per cave.

- Add and remove features by searching them.
- **Changing a set's features moves access**, because rules point at the set. Every change is
  recorded.
- A set that rules still point at cannot be deleted until those rules are removed.

Cabinets do the equivalent job for documents — see
[Documents and cabinets](../features/documents-and-cabinets.md#cabinets).

---

## "Why can this person see that?"

Every object carries **Your access here, and why**.

For each action it says **Allowed** or **Denied**, and names the reason:

| Source | |
|---|---|
| *Full administration: membership decides before any rule is consulted.* | |
| *Granted by ownership of the object.* | |
| *Granted by the object's visibility.* | |
| *Decided at the [object / collection / global] level by "[rule name]".* | |
| *Decided at the … level by a rule you cannot see.* | You are told a rule decided it, not what the rule says |
| *Decided by a rule written directly on this object.* | |
| *No rule grants this.* | |

This is the tool for every "but why can't Maria open that?" conversation. Start here.

To see **which permission groups an account belongs to** — named directly, or reached through
one of its caving groups — open its row under [Administration → Accounts](accounts.md#the-register).
That list comes from the same reading of memberships the rights themselves are decided by, so
it cannot disagree with them.

---

## What permissions do not do

- **They do not override [location protection](location-protection.md).** Seeing an exact
  position is its own action (*Exact location*), granted separately.
- **They do not travel through an invitation.** Being asked onto a trip grants nothing.
- **They do not reach somebody with no account.** A caver in the roster who cannot sign in
  cannot be granted anything.

---

Related: [Location protection](location-protection.md) ·
[People and clubs](../features/people-and-clubs.md) ·
[History and audit](../features/history-and-audit.md)

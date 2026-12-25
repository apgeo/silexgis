# Administration

🇬🇧 **English** · 🇷🇴 [Română](../ro/admin/README.md)

[← Back to the guide](../README.md)

---

Pages for whoever holds administrative rights on the installation. These are still *user*
documentation — how to operate the application, not how to install it.

For installing, upgrading, backing up and TLS, see [INSTALL.md](../../INSTALL.md) and
[DEPLOY-SERVER.md](../../DEPLOY-SERVER.md).

| Page | Covers |
|---|---|
| [Accounts](accounts.md) | Who can sign in: inviting somebody, locking an account, resetting a lost second factor, deleting an account |
| [Permissions explained](permissions.md) | Permission groups, rules, scopes, per-object grants, "why can this person see that?" |
| [Location protection](location-protection.md) | The protection mechanism end to end, and every path it covers |
| [Vocabularies your club owns](vocabularies.md) | Document kinds, feature kinds, trip purposes, trip roles, camp roles, report layouts, link relations, detection rules, message texts, feature sets |
| [Installation settings and message delivery](messaging.md) | Email, SMS, message texts, sign-in policy, watching the mail go out |
| [Building terrain](terrain-builds.md) | Turning elevation data into the ground the 3D scene draws |
| [Storage](storage.md) | The caps on what the installation stores, the warnings as it fills, what fills it, and deleting what is no longer needed |
| [Render nodes](render-nodes.md) | Machines with Blender that render flybys for the server: issuing and withdrawing their tokens |
| [Build workers](build-workers.md) | Other computers that compile linked repositories for the server: when one is worth having, setting it up, what it is sent, a new token, withdrawing it |
| [Test data](test-data.md) | Filling the installation with invented, realistic data to try or test it with, and taking it away again |
| [Maintenance sweeps](maintenance.md) | Backfilling text, document pages and photo positions for files that arrived before those worked; where errors seen in members' browsers are recorded |
| [Published trips](../features/live-tracking.md#everything-published-for-full-administrators) | Every follow link the installation has handed out and what each opens; replacing a link, unpublishing a trip or everything, and the "protected cave nearby?" warning |
| [Outside addresses and public shares](outside-addresses-and-public-shares.md) | The addresses linked repositories tell after a build or a publication — their secret, checking a message's signature, retries and pauses; opening, watching and withdrawing public shares of build files |

---

## "Administrator" is not a rank

There is no single admin role. **Each administration page follows its own domain**, and a
person's rights happen to include some of them and not others.

That means your rail may show *Audit* but not *Installation settings*, or *Terrain* but not *Permission
groups*. That is working correctly.

The one genuine exception is **Full Administrators**: membership itself is the grant, decided
before any rule is consulted. That group holds no rules, and the application refuses any
change that would leave no active Full Administrator able to sign in.

## The rights each administration page needs

| Page | Needs |
|---|---|
| Audit | Read on the **audit** domain |
| [Accounts](accounts.md#who-can-open-the-page) | Read on **users** to see the register. Inviting needs **Create**; sending an invitation again, locking, unlocking and resetting a second factor need **Write**; deleting needs **Delete** |
| Permission groups | Rights over the **permissionGroups** domain |
| Installation settings, Message delivery | Rights over **settings** |
| Message texts | Rights over **messageTemplates** |
| Terrain | Read on **terrain** (starting a build is a separate right) |
| Feature sets | Rights over **featureSets** |
| Document kinds, feature kinds, trip purposes, trip roles, camp roles, report layouts | **Write** on taxonomies — because authoring a kind's schema decides what every record of that kind may say |
| Link relations | Full Administrators |
| [Published trips](../features/live-tracking.md#everything-published-for-full-administrators) | Full Administrators — it lists every trip's links whatever the trip's own access rules say, and can take all of them back |
| Detection rules | Anybody who can create features. Only *promoting* a set to what a group or the installation inherits is an administrator's act |
| [Storage](storage.md) | Full Administrators |
| [Build workers](build-workers.md#who-may-do-what) | **Read** on **settings** to see them; **Write** to issue one you answer for, and to switch off or withdraw any; Full Administrators for protected caves and for a machine somebody else answers for |
| [Processing profiles](../features/point-clouds.md#processing-profiles) of a caving group or the installation | Rights over the **Scans · Processing profiles** domain (Create, Write, Delete to manage them; Read to see every group's). Personal profiles need no right |
| [Maintenance sweeps](maintenance.md) | **Read** on the **jobs** domain to see them on **Administration → Maintenance**; **Run** to start one |
| [Outside addresses](outside-addresses-and-public-shares.md#outside-addresses) | **Read** on **settings** to see them and what was sent; **Write** to add, change or delete one and to see its whole address; **Run** to send a test |
| [Public shares](outside-addresses-and-public-shares.md#public-shares) of build files | Full Administrators — opening one is the second look before anything of a repository is public |

## Accounts

**Administration → Accounts** is the register of everyone who can sign in: inviting somebody,
sending an invitation again, locking and unlocking, resetting a lost second factor, and deleting
an account — whose person stays on the roster and on the trips they were on. It has a page of
its own: **[Accounts](accounts.md)**.

---

## Things worth setting up early

1. **Permission groups** — before there is data to get wrong.
2. **Caving groups** and the caver roster — most other things reference them.
3. **Document kinds** and **trip purposes** — because they decide what every document and
   report of that kind is asked for, and changing them later is easier than un-filing a
   thousand documents.
4. **Installation settings** — or accept that links and codes go to the server log instead of being sent.
5. **Your club's rule on when a location is protected** — a policy decision, not a setting.

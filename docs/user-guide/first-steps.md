# First steps

🇬🇧 **English** · 🇷🇴 [Română](ro/first-steps.md)

[← Back to the guide](README.md) · Previous: [What SilexGIS is](concept.md) · Next: [Core concepts](core-concepts.md)

---

## Getting an account

You do not sign yourself up. Somebody who runs the installation **invites** you, or opens
registration deliberately and tells you. An invitation arrives as an email with a link to
**choose your password** — or, if the installation sends no mail, as that same link handed to you
directly. It works once and for a day; if it has run out, ask for the invitation to be sent
again. If you have been given an address and nothing else, ask them.

Once you have an account you sign in with your **email address** and password. Your username
is how you are *listed*, not how you sign in — changing it later changes nothing about
signing in.

Some installations also offer **Google, GitHub or another external provider**. If yours does,
the buttons are on the sign-in page. An external login federates into a normal local account;
it does not create a second kind of user.

If two-factor authentication is switched on for your account, you are asked for a code after
your password — from an authenticator app, or emailed, or texted — and after signing in through
an external provider too. See [Your account and settings](features/account-and-settings.md).

**Sign out** is in the account menu at the top right. It ends your sign-in on the server, so
the next person at that browser is asked to sign in.

## What you see first

By default the application opens on the **map**. You can change that to the **dashboard** in
Settings → Accessibility → *Open the app on*; the choice stays on the device you set it on,
because a phone and a workstation reasonably want different answers.

The screen has three parts:

1. **The top bar** — search, the notification bell, your account menu, the language switch.
2. **The navigation rail** down the left — grouped destinations (below).
3. **The work area** — whatever page you are on.

## The navigation rail

The rail shows only what your rights let you reach, so yours may be shorter than a
colleague's. Nothing is hidden to be coy — a group with no pages you may open is not drawn
at all, rather than opening onto nothing.

**At the top level** (the three ways of looking at everything, plus one):

| | |
|---|---|
| **Map** | The map workspace — see [Map workspace](features/map-workspace.md) |
| **3D view** | The globe with terrain and surveys — see [3D view](features/3d-view.md) |
| **Dashboard** | Counts, recent activity, your next trips, saved views |
| **Work areas** | The ground your club actually works — see [Work areas](features/work-areas.md) |

**Cadastre** — [Caves](features/caves-and-entrances.md) ·
[Features](features/surface-features.md) · [Geodata](features/geodata.md) ·
[Cave catalogue](features/cave-catalogue.md) (for whoever may create features)

**Statistics** — [Distributions · Correlations · Regions · Categories · Compare caves](features/measurements-and-statistics.md#the-whole-registry-explored)

**Library** — [Photographs](features/photographs.md) ·
[Albums](features/photographs.md#albums) ·
[Cabinets](features/documents-and-cabinets.md) · [Uploads](features/uploads.md) · *Photo
library*, where the installation runs one beside it

**Activity** — [Calendar](features/events-and-calendar.md) ·
[Events](features/events-and-calendar.md) · [Trip logs](features/trips.md) ·
[Import trips](features/trips.md#importing-a-club-spreadsheet) ·
[Import a recording](features/mobile-sync.md#importing-a-trip-recorded-on-a-phone) ·
[Checklists](features/checklists-and-callout.md) · [Camps](features/camps.md) — the two imports
for whoever may record trips

**People** — [Caving groups](features/people-and-clubs.md) ·
[Cavers](features/people-and-clubs.md#the-caver-roster)

**Tools** — [Coordinate converter](features/coordinates.md#the-coordinate-converter)

**Administration** — [Audit](features/history-and-audit.md) ·
[Accounts](admin/accounts.md) ·
[Permission groups](admin/permissions.md) · [Installation settings](admin/messaging.md) ·
[Message delivery](admin/messaging.md#watching-the-mail-go-out) ·
[Terrain](admin/terrain-builds.md) ·
[Published trips](features/live-tracking.md#everything-published-for-full-administrators)

**Configuration** — [Feature sets](admin/permissions.md#feature-sets) ·
[Document kinds, feature kinds, trip purposes, trip roles, camp roles, report layouts, link
relations, detection rules, message texts](admin/vocabularies.md)

## Your first hour: a suggested order

1. **Set your language.** Top bar, or Settings → Accessibility. English and Romanian ship with
   the application, and the choice follows your account — so the emails it sends you arrive in
   it too, not just the screens.
2. **Fill in your profile.** Settings → Profile. A **display name** in particular: without
   one you appear beside everything you add under a generated name. Each field carries its
   own small audience icon — only you, your caving groups, or everybody signed in.
3. **Check your notifications.** Settings → Notifications is a grid: kinds of event down the
   side, ways of reaching you across the top. It is worth five minutes now rather than
   twenty emails later. See [Notifications](features/notifications.md).
4. **Open the map and look around.** Turn layers on and off. Click something. Get a feel for
   the layer tree and the details panel.
5. **Find one cave you know well** and read its page top to bottom. That page is the densest
   thing in the application and everything else makes more sense afterwards.

## Two habits worth forming early

**Read the small print on the screen.** This application says things out loud that most
software leaves you to guess: *"Counted over the trips you may read"*, *"Approximate
location — exact coordinates are protected"*, *"This is a draft. Nobody has been notified"*.
Those lines are not decoration. They are usually the answer to the question you were about
to ask.

**Assume other people see something different.** Two members can look at the same cave, the
same trip, the same total, and honestly see different numbers, because what each of them may
read differs. This is not a bug and the application will usually tell you when it is
happening.

## Getting around quickly

- **Search** in the top bar covers caves, features, trips, camps, saved views, places
  (via an external geocoder) *and the text inside documents*. See
  [Search and filters](features/search-and-filters.md).
- **Right-click the map** for a context menu: add a feature, new cave here, new entrance
  here, copy coordinates.
- **Pop a panel out** into its own window if you have two monitors — the registry, the
  selection panel, the 3D scene and the survey viewer all do this, and they stay in sync.
  See [Saved views, panels and multi-window](features/saved-views-and-windows.md).
- **Use the keyboard.** The first press of Tab offers **Skip to main content** (and, on the map
  page, **Skip to map**); a row of the cave, feature and in-view lists opens with Enter; and
  **?** lists every keyboard shortcut for the screen you are on.

---

Next: [Core concepts](core-concepts.md)

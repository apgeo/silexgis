# Test data

🇬🇧 **English** · 🇷🇴 [Română](../ro/admin/test-data.md)

[← Administration](README.md) · Installing: [INSTALL.md — Generating test data](../../INSTALL.md#generating-test-data)

---

**Administration → Test data** fills the installation with invented, realistic data — and takes it
away again. It is for trying the application, showing it, and testing it with the volume and
variety of a real register, without anybody's real caves, people or coordinates. Only **full
administrators** see the page, and only while the deployment offers it and the switch on the
settings page (tab *Test data*) is on.

## What a run writes

A run invents a whole register, in this order:

- **Places** — real karst massifs (Romanian ones, or British ones for an English run), with
  invented caves, entrances and karst areas inside them. Where the installation has a terrain
  build over a massif, the entrances stand on its real ground and every passage stays under it;
  elsewhere the ground is an invented surface. A few caves are protected, some are visible to one
  club only.
- **People** — clubs and organisations, the cavers on their rosters, and accounts for some of them,
  one of every kind. Their e-mail addresses and telephone numbers are reserved ones that reach
  nobody.
- **Underground** — a survey grown for each cave, read exactly as an uploaded survey is; the cave's
  length, depth and the rest are that survey's.
- **Activity** — thirty years of trips, summer camps, club meetings and trainings, links between
  them, saved map views and filters.
- **Documents and media** — photographs (drawn, never real) placed by their camera record, notes,
  articles, permits, trip reports, a club cabinet, camp albums.
- **Geodata and devices** — GPS files of every kind, one of them waiting for a reviewer; geological
  maps of the massifs and sheets waiting to be placed; cave plans; imports opened and not finished;
  TopoDroid surveys and point clouds uploaded for processing; trips recorded on a phone; an
  account's export of its own data.

Every object carries the tag **testgenerated** and every description ends with a line saying it is
test data. The same profile and seed always give the same data on the same installation (the
terrain, when there is one, is part of what decides where the caves lie).

**Language.** A run writes in Romanian or in English: names of caves, places, people and clubs,
every text and every label. English runs use British karst (the Yorkshire Dales, Mendip, South
Wales and others) unless the profile names other regions; any language can be placed in any
region. The few deliberately awkward rows (very long names, every diacritic) stay Romanian in both.

**Busy spots.** On top of the ordinary spread, a run overloads a few things on purpose, so the long
lists, the paging and the relations graph have something to cope with:

- one **caver** on far more trips than anybody else (400 in the default profile) — a club member
  with an account, so you can sign in as them;
- one **tag**, *to revisit* (*de revăzut* in a Romanian run), on caves, trips and documents (100);
- one **cave** — the one most trips went to — linked to trips, documents, cavers and nearby caves
  (150), more than a single link can hold;
- a web of ordinary relations between every kind of thing the run made (1,200).

The numbers are the `hotspots` section of the profile (`busyCaverTrips`, `busyTagItems`,
`busyCaveLinks`, `resourceLinks`); 0 leaves one out, and the Small and Large profiles scale them.

## Starting a run

1. Choose a profile — **Small** (25 caves, a minute or two), **Default** (500 caves) or **Large**
   (5,000) — and a language, and change the few fields shown, or the whole profile as text below
   them.
2. To sign in as the generated accounts later, give them a password; it is kept only as a hash.
3. Press **Generate**. If the installation already holds anything that no run made — a cave, a trip,
   a club, a caver on the list, an event, a document, a map, a survey, a saved view — you are told how
   much of each and asked first: the generated data will sit beside it.

The run's row shows its progress and what it is doing now. Opened, it lists its notes — what it left
out and why, for instance no terrain where the installation cannot build any — and, table by table,
how many rows it wrote and which columns it left empty.

## Removing a run

**Remove** deletes everything the run wrote, its stored files and what background work made of
them. Data the run did not create is never touched, and a generated object somebody has since used —
a cave with a file of their own attached, an account that signed in and made something — is kept,
with a note saying how many.

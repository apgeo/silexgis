# Maintenance sweeps

🇬🇧 **English** · 🇷🇴 [Română](../ro/admin/maintenance.md)

[← Administration](README.md) · Related: [Uploads](../features/uploads.md) ·
[Documents and cabinets](../features/documents-and-cabinets.md)

---

Some work is done **when a file arrives**: its text is read, an office document is laid out for
reading, a photograph's position is taken off its camera data.

Which leaves a question every growing archive eventually asks: *what about everything that
arrived before that worked?*

Five **backfill sweeps** answer it, and a sixth where the installation runs the optional karstnet
worker. Each one walks the installation's existing rows and does
the work that was not done at the time.

---

> **Where to run them:** **Administration → Maintenance**. The page lists every sweep with what
> it does, how its last run went, and — for the survey-dates sweep — how many surveys it has left.
> Anyone with the *Read* right on the Jobs domain sees the page; the **Run** button is there only
> for an account with the *Run* right, the one the server asks for. While a sweep is queued or
> running its button waits, and a second start of the same sweep is refused and the page follows
> the run already under way. A sweep is not confirmed before it starts: it destroys nothing and
> redoes nothing already done.

---

## The sweeps

### Text extraction

Reads the text of stored files that **nothing has read**, or that **a newer reader should read
again**.

**Run it when:**

- documents uploaded before you noticed text search existed are not turning up in searches,
- a batch of files shows *"Nothing here can read this format's text yet"* and the installation
  has since been upgraded,
- you bulk-imported an archive from a server directory and want it searchable.

Afterwards, each document's **Text** state should move to *The text has been read*. Files that
genuinely hold no text — scans, image-only PDFs — will still say so, correctly. **Nothing
recognises text in a photograph**, and a sweep does not change that.

### Document conversion

Makes **a readable copy of every office document that has none yet** — the pages the browser
shows for Word, Excel, PowerPoint and OpenDocument files.

**Run it when:**

- you installed the optional converter service *after* uploading an archive,
- documents show *"This document is being prepared for reading here"* forever, or
  *"This installation cannot lay out office documents"* and that has since been fixed.

This is the single most likely sweep a club needs, because the converter is optional and gets
added later.

### Photo geo-backfill

Puts the **position a camera recorded** onto photographs already stored without one.

**Run it when:**

- geotagged photographs are not appearing on the map's *Geotagged photos* layer,
- you imported a large photo archive before this worked.

It reads what is in the files. It does not invent positions, and it does not write anything
back into your image files.

### Survey reading

Reads **every line-plot survey model** (`.lox` / `.3d`) of the installation again, from the file
that is already stored.

**Run it when:**

- you have upgraded to a version that reads surveys differently (the installation guide's
  "Upgrading across …" sections say so where it applies) — a
  station named another way, a figure newly recorded, walls newly built from a plot,
- survey models uploaded before such an upgrade behave differently from ones uploaded after it.

**Started** like the other sweeps, from the Maintenance page, by an account holding the
job-execution right.

It replaces what each earlier reading produced; nothing is uploaded and no model changes its
identity, so trips tracked on a model stay on it. It takes **all** of them, not only the ones an
earlier version read — that narrower sweep is the survey-dates one below — so expect it to take as
long as reading every survey once. Models that could not be read are tried again too; wall meshes (`.stl`)
are left alone, and so is the Survex model (`.3d`) a survey upload keeps beside the Therion model
(`.lox`) of the same compile — the `.lox` is the survey read, and it takes its legs' days from that
`.3d`, as the upload itself does. For one model, **Read again** on its row in the cave's list does the same thing —
see [Surveys and models](../features/surveys-and-models.md).

**Nothing is out of use while it runs.** A survey that has been read stays **Ready** while it
waits its turn and while it is read: its cave keeps its figures and a watch following a party on
it keeps its drawing, from the earlier reading, until the new one replaces it in one step. If a
survey cannot be read this time, it keeps the reading it had.

### Survey dates

Reads again **every line-plot survey an earlier version of SilexGIS read** — the ones whose row in
the cave's list says **Read by an earlier version** — so that each Survex (`.3d`) leg gains the day
the file says it was surveyed: what a Blender bundle's reveal *by survey date* shows the caves by
(see [Flybys](../features/flybys.md)).

**Run it** after upgrading to the version that keeps those days, and after any later upgrade whose
installation notes say surveys are read differently — such as the one that tells phones exactly
where a survey file sits. Surveys uploaded from then on are read by the present version as they
arrive.

**How it knows which.** Every survey model records which version of the reader produced its
stations and legs. The update that began recording it marked every survey read until then as read
by an earlier version, because which one is not known; a reading since writes the present version.
So the sweep takes exactly the surveys an earlier version read, and a survey it has read is not
taken again — a Survex file that dates none of its legs included, which is read once and then left
alone. Therion `.lox` surveys an earlier version read are taken too: one a survey upload compiled
gains its days from the `.3d` the same compile wrote; one uploaded by hand gains none, since the
format has no dates, but it is then read by the present version and stops being counted. A survey
never read (still waiting, or a Survex model kept beside the Therion model of the same upload,
which no sweep reads) and one that could not be read are not taken; the survey-reading sweep is the
one that tries a survey that could not be read again. Nothing is out of use while it runs, as above.

**How many are left.** The Maintenance page shows it on the sweep's card. Behind it,
`GET /api/v1/jobs/survey-leg-dates-backfill/due`, for an account with the
*Read* right on the Jobs domain, answers with the version of the reader the installation runs
(`readerVersion`), how many surveys an earlier version read (`readByOlderReader`) and how many of
those already have a reading queued or running (`readingQueued`). It gives counts only, never which
caves. When `readByOlderReader` is 0 there is nothing for the sweep to do.

**Nothing starts it by itself**, as nothing starts any sweep: each is a step an administrator takes
after an upgrade, at a time of their choosing, and the count above says whether it is due.

### Network figures checked by karstnet

Listed only where the installation runs the optional karstnet worker (see the
[installation guide](../../INSTALL.md#karstnet-worker-optional)). karstnet is the published reference
program for the figures of a cave's **Passage network** card. Every survey read is checked by it
afterwards, by itself; the sweep queues the check of **every survey not checked yet** by the karstnet
version the worker runs.

**Run it** once after switching the worker on, after an upgrade that brings a newer karstnet, and to
try again the surveys it could not measure.

The card also shows how the checks stand: whether the worker is running, how many surveys karstnet
confirms, how many it does not, how many it could not measure, and how many are not checked yet. Each
survey that differs is listed with the figures of both programs, for the caves whose exact
location you may see; the others are only counted. **A difference means that one of the two programs
is wrong about that survey.** The cave page keeps showing SilexGIS's own figure and says nothing of the difference to its
readers, so please report it to the developers of SilexGIS.

---

## What they have in common

- **Each takes no input of its own.** The work is a property of the installation's own rows, so
  the only thing that varies is which sweep you run.
- **They are queued as background jobs**, like an import or a raster conversion. They do not
  block anybody: a sweep is taken only when no other work is waiting, so an import somebody has
  just confirmed is not left standing behind a pass over every stored file.
- **A passing failure is tried again by itself.** A sweep cut short by something around it — the
  database restarting, a timeout, a network error — goes back in the queue and is taken again
  30 seconds later, then 2 minutes later: three attempts in all. A failure that would happen
  again the same way is not retried.
- **They need the *Run* right on the Jobs domain** — see
  [Permissions](permissions.md#actions).
- **They are safe to run more than once.** A sweep does work that has not been done; it does
  not redo work that has. The survey-reading sweep is the exception in cost only: it takes every
  survey, not only those an older version read, so each run reads them all again — to the same
  result; the survey-dates sweep takes only the surveys an earlier version read, so a second run
  after the first one's readings have finished finds nothing to do.
  Run twice in a row, neither queues anything for a survey whose reading is still waiting.

## Watching one

Each sweep's card on the Maintenance page shows its latest run — queued, running, finished or
failed, and why — and follows it while it is under way. Behind it, a queued job has a status you
can read — the requester can see their own, and anybody with **Read** on the Jobs domain can see
any of them.

Members who asked to be told when **their uploads finish processing** will get the
notification as the work lands. See [Notifications](../features/notifications.md).

---

## Not a sweep: things that fix themselves

For contrast, these need no maintenance:

| | |
|---|---|
| **A document's language** | Detected when its text is read, and correctable by hand on the document at any time — which re-indexes it on the spot |
| **Computed cave statistics** | Never stored. Worked out from the survey each time, so uploading a better survey corrects them |
| **First visits and hours underground** | Never stored. Typing up an older trip from the archive *corrects* the figures rather than leaving a stale flag |
| **Camp leads** | A reading of what the trips already say, so recording a lead once records it everywhere |

That is a deliberate pattern: **where a figure can be derived, it is derived.** The sweeps
exist only for work that genuinely has to be done once and stored — reading a file, converting
a file, or lifting a coordinate out of one.

---

## Errors seen in people's browsers

When something goes wrong in a signed-in person's browser — an error the page did not handle —
the browser sends a short report to the installation itself, which writes it into the
server's log as a warning beginning **Browser error**. Every occurrence of the same fault carries
the same fingerprint, so a fault seen by twenty people reads as one fault twenty times.

| | |
|---|---|
| **Who reports** | Signed-in accounts only. A browser nobody has signed in on — a visitor reading a published page, say — reports nothing |
| **Where it goes** | The installation's own log, and nowhere else — no outside service, no account to set up |
| **How much** | At most 30 reports a minute per account and 50 errors at a time, so a page caught in a loop is stopped rather than filling the log |
| **What it leaves out** | The page address is written without its query, so a share token or a typed search never reaches the log |

There is nothing to switch on and no page in the interface: whoever runs the server reads the
log. How to read it is in [INSTALL.md](../../INSTALL.md#errors-peoples-browsers-see). When a
member says *"it went wrong"*, the time they give is enough to find the matching line.

---

Related: [Uploads](../features/uploads.md) ·
[Documents and cabinets](../features/documents-and-cabinets.md) ·
[Photographs](../features/photographs.md)

# The pipeline file of a linked repository

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/pipeline-file.md)

[← Feature reference](README.md) · Related:
[Building a survey from a git repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental) ·
[Surveys, centerlines and 3D models](surveys-and-models.md)

---

A repository linked to a cave (see
[Building a survey from a git repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental))
is built with the settings on the cave's **Repositories** card: the Therion configuration, the drawing scale.
A club that would rather keep those settings with its survey can commit a file named
**`silexgis.pipeline.yaml`** at the root of the repository. The file is optional. When a commit has it, the
build is made from the file and not from the card, and the card says so:

> The build is described by silexgis.pipeline.yaml in the repository.

The card's own settings are then marked *"Not used while the repository has silexgis.pipeline.yaml; it applies
again if the file is removed."* The file wins whole: nothing of the card is mixed into it.

The file is read from the very commit that is built, after it has been fetched. A mistake in it fails that
build, and the build shows what is wrong, line by line (see [When the file is refused](#when-the-file-is-refused)).

---

## Two examples

The shortest useful file names only the Therion configuration and leaves everything else to the defaults:

```yaml
version: 1
kind: therion-project
inputs: { thconfig: therion/example.thconfig }
```

A file that says what to build, at what scale, and which outputs to make:

```yaml
# yaml-language-server: $schema=therion-1.json
version: 1
kind: therion-project
targets:
  - id: main
    thconfig: therion/example.thconfig
    scale: 250
    outputs:
      - lox
      - id: plan
        export: { type: map, format: pdf, projection: plan }
```

The first line of the second example is a comment, and SilexGIS ignores it. It lets an editor that understands
YAML schemas (Visual Studio Code with a YAML extension, for one) check the file as you type, if a copy of the
file's description, `therion-1.json`, sits beside it. The installation hands that description only to
signed-in accounts: signed in, open `/api/v1/pipelines/schema/therion-1.json` on your installation's address
and save what it shows next to the file.

---

## Every key

The descriptions below are the ones the file's own schema gives. A key that is not listed here is refused, with
its line and column: a misspelt key is never silently ignored.

### At the top of the file

| Key | Required | Value | What it means |
|---|---|---|---|
| `version` | yes | `1` | The version of this file's format. |
| `kind` | yes | `therion-project` | The kind of project the file describes. Only Therion projects are built. |
| `extends` | no | `owner/name@version`, such as `silexgis/default@1` | A template kept in SilexGIS. Left out, with no `targets`: `silexgis/default@1`. |
| `inputs` | no | a mapping of up to 32 names to values | Values for the template's inputs. Which are allowed is the template's to say. |
| `targets` | no | a list of 1 to 16 targets | What to build: each target one Therion configuration. A server may build fewer than sixteen from one repository. Given here, it replaces the template's. |
| `checks` | no | a list of up to 16 checks (see [Checks](#checks)) | What each build is checked for. A failed check keeps the build from being published by itself. Given here, it replaces the template's. |
| `steps` | no | a list of up to 8 steps (see [Extra steps](#extra-steps)) | Steps added after the compiles, each making one file. A step that fails fails the build. Given here, it replaces the template's. |
| `stages` | no | a list of up to 8 stages (see [Stages](#stages)) | Named places a person can move a release to between its build and what the cave shows. Given here, it replaces the template's. |
| `after-build` | no | a list of up to 8 steps (see [After a build, after a publication](#after-a-build-after-a-publication)) | Outside addresses told after every build of the repository's own branch, succeeded, failed or stopped. Given here, it replaces the template's. |
| `after-publish` | no | the same | Outside addresses told after every publication of a release. Given here, it replaces the template's. |
| `scans` | no | a list of up to 8 scans (see [Compare each release with a laser scan](#compare-each-release-with-a-laser-scan)) | Laser scans of the cave each release is measured against. Given here, it replaces the template's. |

### A target

| Key | Required | Value | What it means |
|---|---|---|---|
| `id` | yes | a name (see [Names](#names)) | A stable name for the target. |
| `thconfig` | yes | a path, 1–260 characters | The Therion configuration file, relative to the repository's root. |
| `scale` | no | a whole number from 50 to 100000 | Map scale, 1 : n. Left out: the scale of the layout that the configuration's own first map in PDF, SVG or XHTML uses, or else the installation's default. |
| `outputs` | no | a list of 1 to 32 outputs | What Therion is asked to export. Left out: the installation's default outputs. |
| `everyCommit` | no | `true` or `false` | `true`: every new commit is compiled and makes a new version, even one that changes nothing the survey reads. Left out or `false`: such a commit makes no new version, unless the installation compiles every commit. |
| `ownExports` | no | `true` or `false` | Keep the export commands of the Therion configuration itself. Left out: they are switched off and only SilexGIS's are run. Kept, they run after SilexGIS's own, so one that fails does not cost the model; the missing folders they write into are made, inside the project only. |
| `caveRecord` | no | a mapping of `length` and `depth`, each `keep` or `update` | Whether publishing writes the survey's length and depth into the cave's record. They are those of the underground passages of the target's 3D model: surface legs and splay shots count in neither. A target without a model has no figures to write. Left out: keep. |

### An output

An output is written in one of three ways.

**By its short name** — the name is also the output's id:

| Short name | What it is |
|---|---|
| `lox` | Therion 3D model (.lox) |
| `3d` | Survex 3D model (.3d) |
| `plan-pdf` | Plan map (PDF) |
| `extended-pdf` | Extended elevation (PDF) |
| `plan-svg` | Plan map (SVG) |
| `extended-svg` | Extended elevation (SVG) |
| `kml` | Google Earth (KML) |
| `dxf` | CAD drawing (DXF) |
| `sql` | Survey data (SQL) |
| `csv` | Survey data (CSV) |
| `survey-list-html` | List of surveys (HTML) |
| `continuation-list-html` | List of continuations (HTML). SilexGIS reads the ways on drawn on the maps from it when the target may read leads — see [Survey data](repository-data-and-sharing.md#entrances-and-leads) |
| `shp` | GIS shapefile (SHP) |

**As an export with an id of its own:**

| Key | Required | Value | What it means |
|---|---|---|---|
| `id` | yes | a name | A stable name for the output. Renaming it makes a new output. |
| `export` | yes | a mapping of `type`, `format` and, for maps, `projection` | Which export, from the combinations below. |
| `publish` | no | a mapping (see [Publishing an output](#publishing-an-output)) | What publishing the output does. |

| `type` | `format` | `projection` | Is the same export as |
|---|---|---|---|
| `model` | `loch` / `survex` / `kml` / `dxf` / `esri` | — | `lox` / `3d` / `kml` / `dxf` / `shp` |
| `map` | `pdf` | `plan` / `extended` | `plan-pdf` / `extended-pdf` |
| `map` | `svg` | `plan` / `extended` | `plan-svg` / `extended-svg` |
| `database` | `sql` / `csv` | — | `sql` / `csv` |
| `survey-list` | `html` | — | `survey-list-html` |
| `continuation-list` | `html` | — | `continuation-list-html` |

Any other combination — a map without a projection, a model with one, a map as a shapefile — is refused. The
file can only ask for exports SilexGIS knows; it cannot write a Therion `export` command of its own. The
repository's own `export` lines are left out of a build, as they are without the file — unless the target keeps
them with `ownExports: true`.

**As a file of the project's own**, which the configuration's own `export` lines write:

| Key | Required | Value | What it means |
|---|---|---|---|
| `id` | yes | a name | A stable name for the output. Renaming it makes a new output. |
| `from-thconfig` | yes | a path ending in `.pdf`, `.svg`, `.lox`, `.3d`, `.kml`, `.shp`, `.csv`, `.sql` or `.html` | A file the configuration's own exports write, relative to the repository's root. Therion writes a relative output path beside the configuration that names it. Needs `ownExports: true` on the target. |
| `publish` | no | a mapping (see below) | What publishing the output does. |

### Publishing an output

`publish` says what a publication makes of the output. Left out: a model goes to the cave's survey model, a
drawing becomes a document, anything else is a download only.

| Key | Required | Value | What it means |
|---|---|---|---|
| `to` | yes | `none`, `survey-model`, `document`, `vector-layer` or `data` | `none`: a download only. `survey-model`: a model only. `vector-layer`: a KML or a shapefile only — see [A map as a layer](#a-map-as-a-layer). `data`: the SQL export only — read for [survey data](repository-data-and-sharing.md#survey-data), at most one output of a target. |
| `title` | no | text, 1–200 characters | The name of what is made. Left out: the repository's name and the output's. |
| `current` | no | `true` or `false` | `survey-model` only: ask for the cave's current mark. |
| `overlay` | no | `{ kind: map-sheet, placement: manual }` | `document` only, a plan in PDF: also lay it on the map as a sheet, placed by its own georeferencing or by hand once. |
| `bind` | no | a mapping of `persons`, `sessions`, `entrances`, `leads`, each `off` or `review` | `data` only: what is read from the survey for people to bind. Left out: all four, `review`. |

### A map as a layer

A map exported in Therion's esri format can become a layer of the map, with the passages, walls and lines you drew.
Write the export in the configuration, and take the same file as the source of a layer:

```
export map -fmt esri -o gis/plan.shp
```

```yaml
targets:
  - id: main
    thconfig: cave/thconfig
    ownExports: true
    outputs:
      - lox
      - id: plan-layer
        from-thconfig: cave/gis/plan.shp
        publish: { to: vector-layer }
```

Therion makes a folder of shapefiles, which SilexGIS takes as one zip. The path starts at the top of the repository, while
`-o` starts at the configuration's folder; write the export beneath that folder, because a path that climbs out of it with
`../` is not found again. The configuration needs a coordinate system (`cs`): without one Therion writes no `.prj` file, and
the layer is not made.

**Who sees the layer.** It starts with the audience of the cave it is made for. If the location of any cave of the
repository is [protected](../admin/location-protection.md), the layer is seen only by people allowed to see exactly where
every cave of the repository is, because one export can draw all of them; for everybody else it does not exist, whatever
audience you give it. A cave that is not protected, but that fewer people may read than the cave the layer is made for,
counts in the same way: the layer is seen only by people who may read every cave of the repository. The page says so before
you publish. The rule is asked each time the layer is read, so it follows a cave you protect, or add to the repository,
later. The file behind the layer follows the same rule, also for the person who published it first.

A layer keeps the caves of every version published into it, and every cave that was added to the repository while the layer
was there. So a cave that has left the repository still counts, and giving the layer a wider audience does not change that.
To let more people see it, delete the layer and publish a release **built after the cave left**: an older release still
counts that cave. If SilexGIS keeps the repository itself, a full administrator first takes the cave out of the set the
repository is held to.

### Who sees a published plan or map sheet

A document or a map sheet a repository publishes starts with the audience of the cave it is made for, and a document is
listed on that cave's page (the plan of a cave that is protected itself is not: people allowed to see where the cave is get
it from the repository's card). One drawing can show every cave of the repository, so if the location of any of them is
[protected](../admin/location-protection.md), the document and the sheet are seen only by people allowed to see exactly where
every protected cave of the repository is. For everybody else they do not exist — on the cave's page, in a list, on the map,
in a search or on a phone — also for the person who published them first. Nor are they shown to people without an account: a
published trip's page, a shared album and the public gallery leave them out. The page says so before you publish, and again
in what the publication did. The rule is asked each time, so it follows a cave you protect, or add to the repository, later;
when no cave of the repository is protected, nothing changes for anybody. Unlike for a layer, a cave that is not protected
closes nothing, even if fewer people may read it.

They keep the caves of every version published into them, as a layer does, and the way to let more people see them after a
protected cave has left the repository is the same: delete the document or the sheet and publish a release **built after the
cave left** — in a repository SilexGIS keeps itself, after a full administrator has taken the cave out of its set. Giving the
document a wider audience does not open it. A document you **save** out of a build yourself is yours, and you decide who
reads it; the pages for people without an account leave it out all the same while it may show a protected cave.

The survey version a publication adds to the cave holds the compiler's log and the compiled configuration, which can name
the stations and the fixed points of every cave of the repository. If another cave of the repository is protected, they are
not added to the version; you find the log with the build.

### The template `silexgis/default@1`

The template SilexGIS ships. It builds one Therion configuration, as the card's settings do, with
SilexGIS's own exports. It takes four inputs:

| Input | Required | Value | What it means |
|---|---|---|---|
| `thconfig` | yes | a path, 1–260 characters | The Therion configuration file, relative to the repository's root. |
| `scale` | no | a whole number from 50 to 100000 | Map scale, 1 : n. Left out: the scale of the layout that the configuration's own first map in PDF, SVG or XHTML uses, or else the installation's default. |
| `outputs` | no | a list of 1 to 32 different short names | Left out: the installation's default outputs. |
| `everyCommit` | no | `true` or `false` | Passed to the target's `everyCommit`. Left out: `false`. |

Which template is used: the one `extends` names; with no `extends` and no `targets`, `silexgis/default@1`; with
`targets` and no `extends`, none — the targets are built as written, and `inputs` are then refused because
nothing takes them. When a template is used and the file also gives `targets`, the file's targets replace the
template's whole; nothing is merged.

### Templates of your installation (`local/…`)

Besides the shipped templates, an installation can have templates of its own, made on its
[Pipeline templates](pipeline-templates.md) page and named `local/<name>@<version>`:

```yaml
version: 1
kind: therion-project
extends: local/survey-plan@2
inputs: { thconfig: therion/example.thconfig, scale: 500 }
```

Which inputs it takes, and what it builds, are on that page: open the version and read its form. Only a
published or retired version can be named; a draft builds nothing. A retired version still builds, with the
warning that it is no longer offered.

**A `local/…` template ties the file to its installation.** Another installation has no such template, or has a
different one under the same name, and refuses the file there. The check (**Check** in the repository's
settings, and the [checker](pipeline-file-ci.md)) warns `pipeline.template_local` for this reason. A file meant
to be built on more than one installation names a shipped template, or gives its own `targets`.

### Checks

`checks` says what a build is held to:

```yaml
checks:
  - uses: quality.therion-log
    with:
      fail-on: { errors: 0, loop-closure: 5 }
      warn-on: { loop-closure: 2 }
  - uses: quality.survey-model
    with: { warn-on: { zero-length: 0, longest-leg: 60 } }
```

| Key | Required | Value | What it means |
|---|---|---|---|
| `uses` | yes | `quality.therion-log` or `quality.survey-model` | What is looked at: what Therion's own log says of the build, or the legs of the 3D model the build made. |
| `target` | no | the id of a target | The target whose build is checked. Left out: every target. |
| `with.fail-on` | one of the two | the figures below | The check fails when there is more than this. |
| `with.warn-on` | one of the two | the same | The check warns when there is more than this. |

Each figure is **the most that is allowed**:

| Check | Figure | What is counted |
|---|---|---|
| `quality.therion-log` | `errors` | Errors in the log |
| | `warnings` | Warnings in the log |
| | `loop-closure` | The error of any one loop, in percent of its length |
| | `separate-parts` | Parts of the survey that nothing joins; `1` for a survey that hangs together |
| `quality.survey-model` | `zero-length` | Legs of no length |
| | `longest-leg` | The longest leg, in metres |
| | `no-dimensions` | Legs without passage dimensions at either end |

**A failed check does not fail the build.** The build and its files are kept, but the build is not published by
itself. A person who may publish it still can: the build, the release and the **Publish** dialog say in words
what was found, such as *Worst loop closed with an error of 7.4 % (at most 5 % allowed)*. A check that could not
be made — the model it reads was not built, say — is shown as *Not made* and holds the build back like a failed one
when it has a `fail-on`.

### Stages

A stage is a name your club gives to a point between a build and the cave, such as *For review*:

```yaml
stages:
  - id: review
    title: For review
    who: build
  - id: live
    needs: [review]
    checks: passed
```

| Key | Required | Value | What it means |
|---|---|---|---|
| `id` | yes | a [name](#names) | A stable name for the stage. `live` stands for publishing itself and takes only `needs` and `checks`; `preview` cannot be used, because it always means the newest release. |
| `title` | no | text, 1–80 characters | What people call it. Left out: its id. |
| `who` | no | `publish` or `build` | Who may move a release here: those who may publish it, or those who may start builds. Left out: `publish`. |
| `checks` | no | `passed` or `any` | Whether a release a check holds back may come here. Left out: `passed`; for `live`, `any`. |
| `needs` | no | a list of stage ids | The stages the release must have been in. |

On the cave page, open the repository's **Releases…**, press **Stages** beside a release and then **Move here**.

> Moving a release to a stage changes nothing on the cave. Only publishing does.

A move is kept in the repository's history, and it gives nobody a right they did not have. With a `live` stage as
above, a release can be published only after it has been in *For review* and with every check passed; a release
that was published before can always be published again. Automatic publishing waits for the same conditions and
is tried again when a release is moved.

The files of the release that is on a stage are at the address of the newest published file with the stage's name
added: `…/latest/plan?stage=review`. It asks for the same rights as any other file of the repository.

### Extra steps

`steps` adds up to eight files to a build, made from what the build compiled:

```yaml
steps:
  - id: loops
    uses: survey.loops
  - id: maps
    uses: files.bundle
    with: { outputs: [plan, extended], steps: [loops] }
```

| Step | What it makes | What `with` takes |
|---|---|---|
| `files.bundle` | One ZIP of the target's outputs | `outputs`: the ids of the outputs to put in it (left out, every one); `steps`: earlier steps whose files go in it too |
| `survey.loops` | A CSV table of the survey's closed loops and their errors, from Therion's log | nothing |
| `run.shell` | One ZIP of what your own commands wrote | `image`, `script`, `seconds`, `outputs`, `steps` — see [Commands](#commands) |

Every step also has an `id`, a `target` (needed when the file has more than one) and, if you wish, `needs`: the
steps it runs after. The file of a step is kept under the step's `id` beside the build's other files, to be
downloaded by the people who may download those. It is never written into the cave and never handed out by a
[public share](repository-data-and-sharing.md#public-sharing). **A step that fails fails the build.** Extra steps are left
out of a trial at another scale.

### Commands

`run.shell` runs commands of your own: a converter, a report. It works only where the server's operator offers an image to
run them in, and a full administrator has allowed it for this one repository.

```yaml
steps:
  - id: report
    uses: run.shell
    with:
      image: tools
      outputs: [plan]
      script: |
        ls -l "$SILEXGIS_IN" > "$SILEXGIS_OUT/list.txt"
```

| Key in `with` | Required | Value | What it means |
|---|---|---|---|
| `image` | yes | a name | The name the server's operator gave the image. |
| `script` | yes | text, up to 8,000 characters | The commands, for `/bin/sh`, which stops at the first that fails. They read `$SILEXGIS_IN` and write `$SILEXGIS_OUT`. |
| `seconds` | no | 1 to 3600 | How long they may take. The server may allow less. |
| `outputs` | no | a list of output ids | The outputs they are given. Left out: every one. |
| `steps` | no | a list of step ids | The steps whose files they are given. |

Everything the commands leave in `$SILEXGIS_OUT` is kept as one ZIP. They have to leave at least one ordinary file
there. They have **no network and no password**, see only the files the build made, and what they print is in the step's log.

**Allowing them.** A full administrator presses **Commands…** on the repository, ticks *I trust the people who can
change this repository with that* and presses **Allow commands**. From then on, whoever can change the
repository's files decides what runs on the server. The repository's card shows *Commands allowed*. Changing the
repository's address or its branch takes the permission back; **Stop allowing commands** does it by hand.

**Starting them.** Only a build that somebody starts by hand runs commands. A build that a new commit starts by itself
fails and says so; press **Build now**.

What the operator sets up, and what holds the commands and what does not, is in the
[installation guide](../../INSTALL.md#commands-of-a-repositorys-pipeline-file-optional).

### After a build, after a publication

`after-build` and `after-publish` each list up to eight steps, and `webhook` is the only step there is:

```yaml
after-publish:
  - uses: webhook
    with: { endpoint: example-club-site }
```

| Key | Required | Value | What it means |
|---|---|---|---|
| `uses` | yes | `webhook` | Tell an outside address. |
| `with.endpoint` | yes | a [name](#names) | The id of an outside address defined in SilexGIS by an administrator. The address and its secret are never in this file. |

An id that names no address of the installation is not an error, so a file written for one installation still
builds on another; the repository's settings show it as not available. An address the file names sends nothing
until somebody who may change the repository allows it, once for each of the two lists. Neither list compiles
anything again or makes a new release. All of it is in
[Telling other systems](repository-data-and-sharing.md#telling-other-systems).

### Compare each release with a laser scan

If the cave has a laser scan, each release can say how far its survey is from the scanned rock.

1. On the cave's page, open the scan's card and choose **Copy the scan's id**.
2. Add the scan to the pipeline file, or choose **Scans → Add a scan** on the repository's card:
   ```yaml
   scans:
     - id: main-passage
       scan: 00000000-0000-0000-0000-000000000000
       target: cave
       warn-over: 1.5
   ```
   `warn-over` is in metres, from 0.05 to 5, and may be left out. With it, a warning is shown when one station in ten or more is
   further than this from scanned rock. More than 5 is refused: rock further than 5 m from a station does not count, so no figure
   is ever over it. Where there is no figure — the scan and the survey lie apart, too few stations have rock near them, or nobody
   measured yet — **Publish** says so.
3. Build. Open **Releases → Scans** on the new release. The first time, choose **Prepare the scan** and wait some minutes; the
   releases after it are measured by themselves.

The figures are of the stations that have scanned rock within 5 m of them, and every page says how many of how many those are.
Stations the scan was placed on are left out, since they are close to it by themselves; a station counts as one of them when it has
the same name and lies within a metre of where it was then. The page says how many the scan was placed on and how many of them were
found here: fewer found means that the others have another name in this survey, or are elsewhere, and are counted. A scan is not the
truth either: a difference can come from the survey, from the scan or from how it was placed. It never stops a build or a
publication.

New releases are measured after everything somebody waits for, and when a newer release comes first, the older one is left
unmeasured. Open **Scans** on that release and choose **Measure** to have it done now. **Compare** puts the figures of two releases
side by side only when both are of the scan as it is now; otherwise measure the one it names again.

*No such scan was found among this repository's caves* means that the id is wrong, that the scan is of a cave this repository does
not feed, or that you may not see it. Naming a scan in the file gives nobody a right to see it.

### Names

The `id` of a target, an output, a step or a stage starts with a lower-case letter and holds lower-case letters, digits and single
hyphens, ending in a letter or a digit, at most 40 characters: `main`, `plan-2` and `cave-a` are names;
`1`, `2024-main`, `a--b`, `Main` and `main-` are not. The short names of outputs (`3d` among them) are the one
exception, because they are their own ids.

### Text stays text

Where the file expects text — a path, an id — whatever is written there is taken as text, even if it looks like
a number or a yes/no: `thconfig: 2024` is the path `2024`, and `id: true` is the id `true`. It never works the
other way round: `scale: "500"`, in quotes, is text and is refused where a number is expected.

---

## When the file is refused

A refused file fails the build right after its fetch: nothing is compiled, and no survey version is made. The
build's row on the card lists **What is wrong in the pipeline file**, each problem with its line and column, up
to fifty of them. Correct the file and commit again; the next build (or **Build now**) reads the new commit.
**Run again** is not offered for a build whose file was refused — it would read the same file.

What is refused, and why:

| The card says | Why it is refused |
|---|---|
| The pipeline file in the commit is a link or a folder, not a file. | Only an ordinary file is read; a link could point anywhere. |
| The pipeline file is larger than a pipeline file may be. | Over 256 KB, more than 5,000 values, or a list of more than 64 items. The file is small by nature; the limits keep reading it quick whatever is committed. |
| The pipeline file is not UTF-8 text, or holds a character that is not accepted. | Control characters, the invisible line and paragraph separators, and a byte-order mark anywhere but at the start. Some programs read those as line breaks and others do not, so a key could hide inside what a diff shows as one line. |
| The pipeline file is not valid YAML. | The line and column are where the YAML reader gave up. |
| The pipeline file holds more than one YAML document. | One file, one description. |
| The pipeline file has a YAML directive (a line starting with %), which is not accepted. | Directives change how the rest is read. |
| The pipeline file is not a mapping of keys to values. | An empty file, or one of comments only, says nothing. |
| The pipeline file uses a YAML anchor (&), which is not accepted. | Anchors, aliases, tags and merge keys let a short file expand into a huge one, or mean something other than it shows. Nothing in this file needs them. |
| The pipeline file uses a YAML alias (*), which is not accepted. | As above. |
| The pipeline file uses a YAML tag (!), which is not accepted. | As above. |
| The pipeline file uses the YAML merge key (<<), which is not accepted. | As above — quoted or not. |
| The pipeline file gives the same key twice in one mapping. | Programs disagree on which of the two wins. |
| The pipeline file has a key that is not plain text, or is longer than 100 characters. | Keys are short names. |
| The pipeline file nests deeper than a pipeline file may. | More than 16 levels; the format itself needs six. |
| The pipeline file holds a value longer than a value may be. | Over 16 KB in one value. |
| The pipeline file holds a number outside the range a pipeline file accepts. | Too large to be kept exactly, or `.inf` / `.nan`. |
| The pipeline file does not match the pipeline file's format. | A wrong type, an unknown or missing key, a value out of range, a name that is not a [name](#names). The problem says which. |
| The pipeline file is of a version this server does not read. | Only version 1 is read. |
| The pipeline file describes a kind of project this server does not build. | Only `therion-project`. |
| The pipeline file uses something that is not in this version of SilexGIS. | A key planned for later — `publish`, `from-thconfig`, `needs` on a target; `needs` on an output; `visibility` in `publish`; `encoding` in an `export` — and, with sentences of their own: the check `quality.survey-report`; a step other than `webhook` after a build or a publication (*"Watchers are always told; remove this step."* for `notify.watchers`); `bind` with `on` or `propose` (*"Binding without review is not in this version of SilexGIS."*); `bind` with `surveys` (*"Binding surveys is not in this version of SilexGIS."*). |
| The pipeline file publishes an output as something it cannot be. | `survey-model` on anything but a model, `vector-layer` on anything but a KML or a shapefile, `data` on anything but an SQL export; `current`, `overlay` or `bind` with another `to`. |
| The pipeline file takes a file its configuration's own exports write, but does not keep those exports (ownExports: true). | A `from-thconfig` output in a target without `ownExports: true`. |
| The pipeline file asks two outputs of one target to be read as its survey's data. | Only one output of a target can be read as data. |
| The pipeline file names one outside address twice after a build, or twice after a publication. | One address's id twice in `after-build`, or twice in `after-publish`. |
| The pipeline file names a target it does not have. | The `target` of a check or of a step names no target of the file. |
| The pipeline file asks for a check this server does not have. | `uses` names neither of the two [checks](#checks). |
| The pipeline file asks for the same check of the same target twice. | One entry holds both `fail-on` and `warn-on`. |
| The pipeline file asks for a step this server does not have. | `uses` names none of the three [steps](#extra-steps). |
| The pipeline file asks for more steps than one file may have. | More than eight in `steps`. |
| The pipeline file has several targets, so each step must say which one it belongs to. | A step without `target` in a file with two targets or more. |
| A step in the pipeline file asks for an output its target does not make. | An id in `outputs` that is no output of the step's target. |
| The pipeline file says that something needs a step or a stage that the file does not have. | An unknown id in `needs`, or in the `steps` of a step. |
| The steps or stages in the pipeline file need one another in a circle, so none of them can be first. | `a` needs `b` and `b` needs `a`. |
| The pipeline file gives a stage a name, or asks something of it, that SilexGIS keeps for itself. | A stage called `preview`, or `live` with a `title` or a `who`. |
| The pipeline file names a path that is absolute, leaves the repository, or holds a character that is not accepted. | A path must stay inside the repository. Invisible and direction-changing characters are refused too, so two paths that print alike are never two different files. |
| The pipeline file gives the same id to two things. | Two targets, two outputs of one target, two steps or two stages with one id, or a step with the id of an output of its target. |
| The pipeline file asks for an output this server does not make. | An `export` combination not in the table above. |
| The pipeline file asks for the same output twice. | Therion would write the same file twice. |
| The pipeline file gives inputs but extends no template to give them to. | `inputs` beside `targets` with no `extends`. |
| The pipeline file extends a template this server does not have. | The name is neither a shipped template nor a published or retired [`local/…` template](#templates-of-your-installation-local) of this installation. A draft is never found. |
| The pipeline file gives its template inputs the template does not accept. | An unknown input, a missing `thconfig`, or a value of the wrong kind. |

Whether the Therion configuration the file names exists in the commit, and whether it asks for something a build
does not allow (Therion's `system` command, a file outside the repository), is found later, when the build
compiles — exactly as without the file.

A file that is in order can still ask for [commands](#commands) this server will not run. The build then fails and says why:

| The build says | What to do |
|---|---|
| The pipeline file runs commands in an image this server does not offer. | Name an image the server offers; **Commands…** lists them. |
| The pipeline file runs commands, and an administrator has not allowed this repository to. | Ask a full administrator. |
| The pipeline file runs commands, so somebody who may start this repository's builds has to start the build by hand. A new commit alone does not. | Press **Build now**. |
| The service that runs commands could not be reached. Try again later, or ask the administrator. | As it says. |
| The commands ended with an error. The step's log has what they printed. | Read the log and correct the script. |
| What the commands left was not used. They have to leave at least one ordinary file in $SILEXGIS_OUT: no links, plain file names, and no more than a step may write. | Correct the script. |

---

## Checking the file before you commit

Two ways, both with the rules a build uses:

- In a repository's settings, **What is built** → **Text**: paste the file and press **Check**; it says what is
  wrong, line by line, without a build. The box is an editor: it colours the text, offers the names you can use
  (Ctrl+Space), marks what is wrong as you write and jumps to the next problem with F8. Tab leaves the text. Tick
  **Plain text box** if you prefer a simple box; your browser remembers it.
- In the club's own CI, the `silexgis-pipeline-lint` checker does the same on every push — see
  [Checking a pipeline file in your own CI](pipeline-file-ci.md), with ready jobs for GitHub, GitLab and
  Forgejo.

---

## What the file never does

- It never gives itself the right to run anything. It chooses among what SilexGIS builds; [commands](#commands) of
  its own run only where the operator offers an image, a full administrator has allowed them for this repository, and
  a person started the build.
- It never gives anybody a right: who may build, publish or move a release to a stage is decided in SilexGIS.
- It never asks for a Therion `export` of its own, only for the exports listed above — a target that keeps its
  configuration's own exports takes their files as they are written.
- It never mixes with the card's settings: with the file, the card's configuration and scale are not used.
- It never holds an outside address or a secret: `after-build` and `after-publish` name, by its id, an address
  an administrator defined.

---

[← Feature reference](README.md) · [Building a survey from a git repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental) ·
[Pipeline templates](pipeline-templates.md) · [Checking a pipeline file in your own CI](pipeline-file-ci.md)

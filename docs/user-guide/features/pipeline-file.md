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
| `after-build` | no | a list of up to 8 steps (see [After a build, after a publication](#after-a-build-after-a-publication)) | Outside addresses told after every build of the repository's own branch, succeeded, failed or stopped. Given here, it replaces the template's. |
| `after-publish` | no | the same | Outside addresses told after every publication of a release. Given here, it replaces the template's. |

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
| `continuation-list-html` | List of continuations (HTML) |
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
| `from-thconfig` | yes | a path ending in `.pdf`, `.svg`, `.lox`, `.3d`, `.kml`, `.csv`, `.sql` or `.html` | A file the configuration's own exports write, relative to the repository's root. Therion writes a relative output path beside the configuration that names it. Needs `ownExports: true` on the target. |
| `publish` | no | a mapping (see below) | What publishing the output does. |

### Publishing an output

`publish` says what a publication makes of the output. Left out: a model goes to the cave's survey model, a
drawing becomes a document, anything else is a download only.

| Key | Required | Value | What it means |
|---|---|---|---|
| `to` | yes | `none`, `survey-model`, `document`, `vector-layer` or `data` | `none`: a download only. `survey-model`: a model only. `vector-layer`: the KML only. `data`: the SQL export only — read for [survey data](repository-data-and-sharing.md#survey-data), at most one output of a target. |
| `title` | no | text, 1–200 characters | The name of what is made. Left out: the repository's name and the output's. |
| `current` | no | `true` or `false` | `survey-model` only: ask for the cave's current mark. |
| `overlay` | no | `{ kind: map-sheet, placement: manual }` | `document` only, a plan in PDF: also lay it on the map as a sheet, placed by its own georeferencing or by hand once. |
| `bind` | no | a mapping of `persons`, `sessions`, `entrances`, `leads`, each `off` or `review` | `data` only: what is read from the survey for people to bind. Left out: all four, `review`. |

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

### Names

A target's or an output's `id` starts with a lower-case letter and holds lower-case letters, digits and single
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
| The pipeline file uses something that is not in this version of SilexGIS. | A key planned for later — `checks`, `stages`, `steps` at the top; `publish`, `from-thconfig`, `needs` on a target; `needs` on an output; `visibility` in `publish`; `encoding` in an `export` — and, with sentences of their own: a step other than `webhook` (*"Watchers are always told; remove this step."* for `notify.watchers`); `bind` with `on` or `propose` (*"Binding without review is not in this version of SilexGIS."*); `bind` with `surveys` (*"Binding surveys is not in this version of SilexGIS."*). |
| The pipeline file publishes an output as something it cannot be. | `survey-model` on anything but a model, `vector-layer` on anything but a KML, `data` on anything but an SQL export; `current`, `overlay` or `bind` with another `to`. |
| The pipeline file takes a file its configuration's own exports write, but does not keep those exports (ownExports: true). | A `from-thconfig` output in a target without `ownExports: true`. |
| The pipeline file asks two outputs of one target to be read as its survey's data. | Only one output of a target can be read as data. |
| The pipeline file names one outside address twice after a build, or twice after a publication. | One address's id twice in `after-build`, or twice in `after-publish`. |
| The pipeline file names a path that is absolute, leaves the repository, or holds a character that is not accepted. | A path must stay inside the repository. Invisible and direction-changing characters are refused too, so two paths that print alike are never two different files. |
| The pipeline file gives the same id to two things. | Two targets, or two outputs of one target, with one id. |
| The pipeline file asks for an output this server does not make. | An `export` combination not in the table above. |
| The pipeline file asks for the same output twice. | Therion would write the same file twice. |
| The pipeline file gives inputs but extends no template to give them to. | `inputs` beside `targets` with no `extends`. |
| The pipeline file extends a template this server does not have. | The name is neither a shipped template nor a published or retired [`local/…` template](#templates-of-your-installation-local) of this installation. A draft is never found. |
| The pipeline file gives its template inputs the template does not accept. | An unknown input, a missing `thconfig`, or a value of the wrong kind. |

Whether the Therion configuration the file names exists in the commit, and whether it asks for something a build
does not allow (Therion's `system` command, a file outside the repository), is found later, when the build
compiles — exactly as without the file.

---

## Checking the file before you commit

Two ways, both with the rules a build uses:

- In a repository's settings, **What is built** → **Text**: paste the file and press **Check**; it says what is
  wrong, line by line, without a build.
- In the club's own CI, the `silexgis-pipeline-lint` checker does the same on every push — see
  [Checking a pipeline file in your own CI](pipeline-file-ci.md), with ready jobs for GitHub, GitLab and
  Forgejo.

---

## What the file never does

- It never runs anything: no commands, no scripts, no hooks. It only chooses among what SilexGIS builds.
- It never asks for a Therion `export` of its own, only for the exports listed above — a target that keeps its
  configuration's own exports takes their files as they are written.
- It never mixes with the card's settings: with the file, the card's configuration and scale are not used.
- It never holds an outside address or a secret: `after-build` and `after-publish` name, by its id, an address
  an administrator defined.

---

[← Feature reference](README.md) · [Building a survey from a git repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental) ·
[Pipeline templates](pipeline-templates.md) · [Checking a pipeline file in your own CI](pipeline-file-ci.md)

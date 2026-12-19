# Pipeline templates

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/pipeline-templates.md)

[← Feature reference](README.md) · Related:
[The pipeline file of a linked repository](pipeline-file.md) ·
[Building a survey from a git repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental) ·
[Checking a pipeline file in your own CI](pipeline-file-ci.md)

---

A template says what a linked repository builds: a small form of **inputs** (the Therion configuration, the
scale, the outputs…) and the **settings** those inputs fill. A repository's settings, or its
`silexgis.pipeline.yaml`, name a template and give values for its inputs; everything else comes from the
template.

Two kinds exist side by side:

- **Shipped** templates, named `silexgis/<name>@<version>` — `silexgis/default@1` is the one this version
  has. They are part of SilexGIS, the same on every installation, and are never changed: a new release adds a
  new version instead.
- **Your installation's own**, named `local/<name>@<version>`. They are made on the *Pipeline templates* page,
  and exist only on the installation where they were made (see
  [A `local/…` template ties a file to its installation](pipeline-file.md#templates-of-your-installation-local)).

---

## Where to find it

**Settings → Pipeline templates.** Every signed-in account may open the page and read every published or
retired template: a template holds a form and a skeleton of settings, never a survey. Where the installation
does not build repositories, the page says so and lists nothing.

> Everybody signed in can read a template — put no cave's name, no person's name and no private path in it.

The edit screen repeats that line. Nothing checks it for you: a title, a description, a default path or the
example is read by every account exactly as it was typed.

## Reading a template

The table lists each version: its title, its reference (`local/survey-plan@2`), its state (**Draft**,
**Published**, **Retired**), and **Shipped** for SilexGIS's own. **Open** shows:

- the form its inputs give, filled with the template's example, read-only;
- **Settings it gives**, as JSON, with `{"$input": "name"}` where an input's value goes;
- **Download** — the template as a `.json` file. That file is what the checker reads with `--templates`
  (see [Checking a pipeline file in your own CI](pipeline-file-ci.md)).

## Making and changing templates

The buttons appear only to accounts given the rights over templates (by default, the Administrators group;
an administrator can grant them to others through a permission group's rules for *Pipeline templates*).

| Action | Right | What it does |
|---|---|---|
| **Copy** | Create | Makes `local/<a name you choose>@1`, a draft, from any published or shipped version. The copy remembers where it came from. |
| **New version** | Write | Makes the next version of a name as a draft, copied from its newest version. A name has at most one draft at a time. |
| **Edit** (a draft) | Write | Title, description, and three JSON boxes: **Inputs** (a JSON Schema the form is drawn from), **Settings**, **Example**. The form is previewed as you type. |
| **Try it** | Write | Resolves a repository's settings against the draft, with inputs you type, and shows the target it would build. Nothing is stored. |
| **Publish** | Write | Offers the draft to repositories. **A published version is never changed or deleted again.** |
| **Retire** / **Bring back** | Write | A retired version still builds where it is used, and is no longer offered to other repositories. |
| **Delete** | Delete | A draft only. |

A draft is checked every time it is saved, and is saved only when the check finds nothing: the inputs are a
form SilexGIS can draw (text, a whole number, a number, yes/no, a choice of several — each with a title), each
default fits its input, every `$input` names a declared input, the example fits the form, and the settings
filled with the example — and again with only its required inputs — are settings a build accepts. So
publishing never fails for what the draft holds; it only changes its state.

An installation holds at most 200 template names; a template is at most 64 KB and has at most 32 inputs.

### Used by

Accounts that may change templates also see **Used by**: how many repositories take their settings from that
version. The number counts only the repositories **you** could open. When others you cannot see use it too, the
column says so — "2 and others" — without saying how many or which.

A repository *uses* a template only when it takes its targets from it. A file that names a template and gives
its own `targets` takes nothing from it and is not counted.

## What a repository shows about its template

On the cave's **Repositories** card a repository built from a template may carry a tag:

- **Newer template** — a newer version of that name is published. Nothing moves a repository to it by itself:
  open its settings to move, with the inputs carried over where their names match.
- **Template retired** — it still builds; it is no longer offered to other repositories.
- **Template missing** — the template is not on this installation; builds fail until the settings name one that
  is.

---

[← Feature reference](README.md) · [The pipeline file](pipeline-file.md) ·
[Checking a pipeline file in your own CI](pipeline-file-ci.md)

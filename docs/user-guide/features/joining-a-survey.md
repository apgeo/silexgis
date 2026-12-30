# Joining a survey to a repository's project

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/joining-a-survey.md)

[← Feature reference](README.md) · Related:
[Building a survey from a git repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental) ·
[Uploading surveys from TopoDroid](topodroid-uploads.md) ·
[The pipeline file](pipeline-file.md)

---

A new piece of survey arrives from a phone, and the cave already has its Therion project in a
[linked repository](topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental). To bring the two
together, somebody has to copy the file in, write the line that reads it, find the station both have, build, and look.
**Joining** does that work with you:

1. you say which station of the new survey is which station of the project;
2. SilexGIS works out the lines to write, checks that Therion will find what they name, and shows them;
3. the server builds the project once with the survey in it — a **trial** — and puts the figures beside each other;
4. you download the changed files and put them into the repository yourself.

> SilexGIS prepares the lines that bring the survey into the project and tries them. It writes nothing to the repository.

## Where to begin

- On the survey's page (the [status page of the upload](topodroid-uploads.md#the-status-page-of-an-upload)), press
  **Join to a project…**. It is there when the survey was sent with its Therion file and the cave has a linked
  repository you may join it to.
- Or on the cave page, on the repository's row of the **Repositories** card, press **Join a survey…** and choose the
  survey.

SilexGIS then reads the newest commit of the repository and the survey. That can take a minute or two; you can leave
the page and come back. **A join waits for you**: it is kept for some days after its last change (seven, unless the
installation says otherwise; *Kept until* shows the date), and then removed with its trial builds. It is yours alone:
nobody else sees it.

Commits that arrive later are not read by themselves. The page says *The branch has new commits since this was
prepared*, and **Prepare again on the newest commit** reads them, at most once a minute.

## Choosing the station

Fill in two fields: **Station of the new survey** and **Same point in the project**. Type a part of the name and take a
row of the list; each row says in which survey and file the station is. SilexGIS suggests stations of the *same name*
and those at the *end of a passage*.

Or choose it in the 3D model. Open **New survey** or **Project** under *The surveys in 3D*, press a station, and then
**Use this station**. A shot has two ends, so pressing one asks which. On a phone the model covers the whole screen, and
the stations near the one you touched are offered under it. The model of the project is that of its last build: *A
station that is only in the model cannot be used* when the model is of an older commit. Everything can be done without
3D, from the list alone.

Each change is saved and checked at once. **What the check found** says what stands in the way (*The files cannot be
made yet*) and what is only worth knowing.

### More options

**More options** opens everything a join can hold:

| Option | What it does |
|---|---|
| **Ties** | Up to twenty ties, each of stations that are one and the same point (up to ten in one tie) |
| **Fixed point** | A station of the new survey whose coordinates you know. Alone it places the survey, but does not join it to the project's stations |
| **Where the new survey is read from** | The survey of the project that gets the line reading the new one. Left alone, SilexGIS chooses. A project with several main surveys needs you to choose |
| **How it stands there** | Beside the others, or inside a survey of its own name, so that its names cannot clash |
| **Folder of the new files** | Inside the repository |
| **The survey's own fixed points** | Turn them into comments, take them out, or keep them — see [below](#a-fixed-point-tells-where-the-cave-is) |
| **Declination** | Replaces what the survey says and turns the whole of it |
| **Maps** | Which map of the project takes in a map of the new survey |
| **Bring its drawings too** | The sketches that were sent with it |
| **A comment over the new lines** | One line, for whoever reads the files later |

## What will change

**What will change** lists the files, new and changed, with the number of lines added and removed. **Show the lines**
shows them.

## Trying it

**Try the join** builds the project once with the survey in it. The trial makes no version of the survey and no release,
and tells no outside address; people who see the repository's builds see it there, marked as a trial. It waits while
another build of the repository is under way. You are told when it ends.

**Before and after** then puts three columns beside each other — the project before, the new survey, and the two
joined: length of the passages, depth, loops, average loop error, separate pieces, and the worst loops. For the first
column the commit must have been built; if it was not, press **Build this commit first**. With **Show the joined survey
in 3D** you see the result.

**Some mistakes no figure can show, and the page says so above the figures:**

- **One tie makes no loop**, so Therion cannot tell whether the station is the right one. Look at the model, or tie a
  second station.
- Several ties that made no new loop prove nothing either.
- Without a build to compare with it is not known whether there are new loops. Build the project first.

An installation without a sandboxed compiler cannot try a join; you can still download the files.

## Taking the files

**Download the changed files** gives a zip with the changed files, a patch, and a note on how to use them. Put them into
the repository yourself, or send them to whoever looks after it. The note says whether the join was tried and how that
ended. You may download without trying.

### A fixed point tells where the cave is

A survey sent with its own fixed point (its GPS position) would be held twice once it is tied to the project, so SilexGIS
turns that point into a comment. **A comment can still be read by everybody who reads the repository.** Choose **Take
them out** when they must not learn where the cave is; for a cave whose location is protected SilexGIS does this by itself
unless you say otherwise. When files give the exact position of a cave, the check says so.

## Who may join

You need the right to **change** and to **build** the repository, and to see the **exact position** of every cave the
repository is linked to and of the survey's own cave. A survey can be joined only to a repository that is linked to its
cave. If you lose one of these rights, the join closes as if it had never been.

## When something goes wrong

| The page says | What to do |
|---|---|
| SilexGIS stopped while it was reading this survey… | Often an ordinary restart. Press **Prepare again** |
| SilexGIS stopped twice in a row while it was reading this survey, so it does not read it any more | Change something in what you ask for and it is read once more, or **Remove** the join and have the survey looked at |
| The repository's address or branch was changed since this was prepared | **Prepare again** |
| The project or the survey has blocks inside blocks deeper than SilexGIS reads | Surveys nested more than 64 deep are not read |
| Not enough free memory to read so much | Try again later, or tell whoever looks after the installation. A very large project needs about 1.4 GB of free memory |
| A file is in an encoding that Therion does not read | Save the file as UTF-8 |
| The survey or one of its drawings reads a file outside itself… or ends in a backslash | Put that line right and send the survey again. After a backslash at the end of a file, Therion would go on with the next file as if it were the same line |
| The upload holds several Therion surveys | Send the one to be joined by itself |
| Too many joins are open already | Remove one you no longer need. The installation sets how many one person, and one repository, may have |

**Remove** takes away the join and its trial builds. The survey and the repository stay as they are.

---

[← Feature reference](README.md) · [Uploading surveys from TopoDroid](topodroid-uploads.md) ·
[Survey data, other systems and public shares](repository-data-and-sharing.md) · [The pipeline file](pipeline-file.md)

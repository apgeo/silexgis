# Build workers

🇬🇧 **English** · 🇷🇴 [Română](../ro/admin/build-workers.md)

[← Administration](README.md) · Related:
[Building a survey from a git repository](../features/topodroid-uploads.md#building-a-survey-from-a-git-repository-experimental) ·
[Location protection](location-protection.md)

---

When a cave is linked to a git repository, every new version of its survey is compiled with Therion.
Normally the server does that itself. A **build worker** is another computer that does it in the
server's place: it takes a compile, does the work and sends back the models and drawings.

**The server never connects to that computer.** The computer calls the server, over the ordinary web
address, with a secret text you give it once: its **token**. So it can stand at somebody's home, behind
an ordinary router, and nothing has to be opened for it.

Only the compile moves. Fetching the repository, reading the results and making them versions of the
survey stay on the server, and so do the surveys sent from a phone with TopoDroid.

The page is **Administration → Build workers**, for whoever may read the installation's settings.

## When it is worth having

| Your situation | A build worker… |
|---|---|
| The server is small and has no Therion | lets you build surveys at all |
| The server compiles, but the queue is often long, or everything slows down while it compiles | takes that load off it |
| The server compiles and you never wait | brings you nothing: leave it off |

It has a cost. One more computer has to be looked after and brought up to date with the server, and that
computer **is sent the survey files** — read the next part before you decide.

## What it is sent, and what it is not

| It is sent | It is never sent |
|---|---|
| The whole repository as it was at the commit being built: the survey, the fixed points, the drawings, the surveyors' names, and anything else somebody put in it | The repository's address, or the token that opens it |
| So it knows **exactly where the cave is** | Anything from the cave's page in SilexGIS: its notes, documents, photographs, trips |
| | A build it was not given, or word that one is waiting which it may not have |
| | An account: its token opens no page and no other data |

> What a machine has received cannot be taken back, and a download that has begun runs to its end. Give a
> token only to a machine whose owner may have those files.

Three things decide what a machine receives.

**Who answers for it.** Each machine has a person of this installation beside it. It is sent a build only
if that person could download the same files themselves. The server asks this again before every download:
if the person loses the right, or their account is locked or deleted, the machine is sent nothing more.

**Protected caves.** A machine is not sent builds of caves whose [location is
protected](location-protection.md), even when the person who answers for it may see them. A full
administrator can switch **Protected caves** on for one machine. Do it only for a computer you would trust
with the positions themselves.

**The statement about the set-up.** SilexGIS comes with a ready-made set-up for this computer. It keeps
Therion closed off while it compiles, so that a badly meant survey can neither read the token nor reach the
network. The server cannot look at the computer to see whether that set-up is really used, so somebody has
to say so: **Runs the shipped set-up**. Say it only if you set the computer up yourself or trust whoever
did. Your name and the date stay on the page. Until it is said, the machine is given nothing.

**Every download is recorded**, under each cave of the build. Whoever may change the cave and see its exact
position reads it in the cave's **History** as *Sent to a build worker*, with the machine and the person who
answered for it: one line for each build and machine. The audit trail has every single download.

## Who may do what

| To… | You need |
|---|---|
| see the page | **Read** on the installation settings |
| issue a machine you answer for yourself, change it, give it a new token | **Write** on the installation settings |
| switch **any** machine off, or withdraw it | **Write** on the installation settings |
| name somebody else to answer for a machine; switch **Protected caves** on; change, or give a new token to, a machine that somebody else answers for or that may have protected caves | to be a **full administrator** |

Switching a machine off is open to more people than switching it on again. That is on purpose: whoever sees
something wrong can stop it at once.

## Setting one up

### 1. Switch build workers on

They are off when SilexGIS is installed, and the page says so at the top. Whoever runs the server adds this
line to its settings and restarts it:

```
SILEXGIS__Pipeline__Workers__Enabled=true
```

You can prepare machines on the page before that. If the server has a compiler of its own, it goes on using
it first. To have the machines asked first, set `SILEXGIS__Pipeline__Workers__Prefer=workers` as well.

### 2. Prepare the computer

It needs a Linux of the last few years (kernel 5.13 or later), [Docker](https://docs.docker.com/engine/install/)
with its Compose plugin, git, about 4 GB of free disk for the program, and memory for Therion, which may take
up to 8 GB on a large survey. It has to be able to open your SilexGIS address.

Put a copy of SilexGIS on it, **of the same version as the server** — ask whoever runs the server which
one that is:

```bash
git clone --recurse-submodules https://github.com/apgeo/silexgis.git
cd silexgis
```

Run every command below in that folder.

### 3. Issue the machine

Press **Issue a build worker…** and fill in:

| Field | |
|---|---|
| **Machine** | A name you will recognise. Everybody who may open a build sees it, so do not put anything private in it |
| **What it may do** | *Compiling with Therion*; there is nothing else yet |
| **Who answers for it** | You. Only a full administrator can choose somebody else |
| **Runs the shipped set-up** | Leave it off until step 5, unless the computer is ready |
| **Note** | What you know of the computer and who looks after it |
| **Protected caves** | Leave it off unless you need it |
| **Started on demand** | Only for a computer that something starts when there is work |
| **Builds it may hold at once** | 1 is right for an ordinary computer |

Press **Issue the token**.

### 4. Put the token on the computer

The token is shown **once**. The same window shows the commands, with your server's address already in them.
Copy them from there; they are printed here so that you know what to expect.

Write the token into its file. Start the command, paste the token, press Enter, then Ctrl+D:

```bash
sudo sh -c 'umask 077 && cat > deploy/worker-token && chown 1654:1654 deploy/worker-token'
```

Write the settings:

```bash
cat > deploy/.env.worker <<END
SILEXGIS__Worker__Server=https://caves.example.org
SILEXGIS__SurveyCompiler__Mode=service
SILEXGIS__SurveyCompiler__ServiceSecret=$(openssl rand -hex 32)
END
```

Start it. The first time this takes a good while, because the program is built on the spot:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker up -d --build
```

Ask it whether all is well:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker exec worker silexgis-worker check
```

The answer ends with *Ready: yes* or *Ready: no*. At this point it says no, and why: *no administrator has
said that this machine runs the shipped set-up*. That is the next step. If you lose the token before you
have saved it, press **New token…** and start this step again.

### 5. Say that the set-up is the shipped one

On the page, the machine's row now reads **Calling in**. Press **Change…**, switch **Runs the shipped
set-up** on and confirm. The *Why it is not offered builds* column then shows a dash: nothing stands in the
way.

### 6. Try a build

Open a cave with a linked repository, one whose location is not protected, and press **Build now**. Open the
repository's row and look at the steps. Under **Compile** it says **On** and the name of the machine.

If it does not, the server compiled the survey itself, because it has a compiler and uses it first (step 1).
If the step reads **Reused**, nothing had changed since the last build, and nothing had to be compiled.

## Reading the page

| State | Means |
|---|---|
| **Calling in** | The machine called in the last minute and a half |
| **Not calling** | It is switched off, has no network, or its program has stopped |
| **Started on demand** | It is quiet because there is no work, and that is expected |
| **Switched off** | Somebody switched it off here; it is offered nothing |
| **Withdrawn** | Its token no longer works, for good. **What it may be sent** then says *Nothing: it was withdrawn* |

**Why it is not offered builds** gives each reason in a sentence, and how many builds the machine was passed
over for when it last asked. A dash means that nothing on this page stands in the way; the state says whether
the machine is there at all.

**Administration → Builds and queue** shows the same machines in short: whether each is there and how many
builds it holds. It also says how many build steps this server runs at once and, besides those, how many may
wait for build workers or run on them at once: a step that waits for a machine keeps nothing on the server busy.

### Charts of the builds

The **Charts** tab of the same page draws how builds went over 7, 30 or 90 days or a year: how they ended, how long they
waited and ran, and the processor time, memory and space they took. **Where it ran** narrows it to one place where steps
run: this server, its compiler, the compile service, or one build worker. **Show as a table** gives the same figures as
text. A build counts on the day it ended.

The charts count only the builds that are still kept: when old builds are removed their figures go with them, and the
page says how far back it can see. The same charts for one repository are on its row of the cave's **Repositories** card,
under **Builds over time**, for whoever may see its builds.

## What a build says

| The build says | What it means, and what to do |
|---|---|
| *Waiting for a worker.* | The compile is waiting for a machine to take it. With no machine there, SilexGIS gives up after about a quarter of an hour; while all are busy it waits longer, about half an hour at most. Other builds go on meanwhile. Where the server can compile too, it does so itself after half a minute |
| *A worker is fetching the commit.* · *The worker is sending the outputs.* | A machine has it |
| *No worker took the step in time.* | No machine was there, or all were busy. SilexGIS tried three times before giving up. Start the machine, then press **Run again** on the build |
| *The worker that ran the step stopped answering.* | The machine was switched off or lost its network in the middle, and trying again did not help. Look at the machine, then **Run again** |
| *No worker of this installation may receive this repository…* | The cave is protected and no machine may have protected caves, or the person who answers for the machine may not see the repository |
| *Archived, not compiled: no build worker of this installation may receive this repository, and this server has no survey compiler.* | The same, found out before the compile was tried. Put it right, then press **Build now** |
| *Archived, not compiled: this server has no survey compiler.* | No machine **can** do it, although the server relies on them: the machine's program is too old, or nobody has said yet that it runs the shipped set-up. The page says which. Put it right, then press **Build now** — SilexGIS does not come back to this commit by itself |
| *The build workers that could run this step were withdrawn or switched off, or may not take it as they are set up now…* | A machine was there when the build began, and none may take the step any more. The page says why for each machine. Switch one on, change its settings or issue another, then press **Run again** |
| *The worker could not run the step.* | The machine refused, or its program failed. The step's **Log** has its words |

On a server with a compiler of its own you rarely meet any of these: when no machine can take a build, the
server compiles it itself.

## Keeping it up to date

**Update the server first, then each machine, to the same version.** In the machine's `silexgis` folder:

```bash
git pull
git submodule update --init --recursive
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker up -d --build
```

`git pull` brings the newest version. If your server runs an older one, take that one instead.

Between the two updates the machine may be too old for the server. Its row then says *It has not said that it
can run the steps of this server's version*, and it is given nothing until you update it. The machine column
shows the version it runs.

## A new token, switching off, withdrawing

**New token…** — when the token may have been seen by somebody else, or was lost. The old one stops at once,
and the machine does no more work until it has the new one. The window shows how: write the token into its
file as in step 4, restart the program, and ask it whether all is well. This is the restart:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker restart worker
```

A build it was doing is tried again. SilexGIS also offers a new token by itself after you let a machine have
more than before — protected caves, or what another person may open — because whoever holds the old token
gets that too.

**Switch off** — for a while. The machine is offered no more builds; one it is doing now goes on. **Switch
on** undoes it.

**Withdraw…** — for good. The token stops for ever, and a build the machine was doing is tried again. To use
the same computer later, issue it again.

**Stop reusing its results.** SilexGIS does not compile the same files twice: it takes the earlier result, even
one a machine made. If you no longer trust what a machine built, tick *Also stop reusing what this machine
built* when you withdraw it. If you only think of it later, press **Stop reusing its results…** on the
withdrawn machine's row. Later builds that would have taken its results are then compiled again. Survey
versions already made from them are not removed; look at those yourself. This cannot be undone.

**When the computer goes to somebody else**, withdraw it here and then clear it. This removes the program's
containers and every survey file still on it; the second command removes the token:

```bash
docker compose -f deploy/docker-compose.worker.yml --env-file deploy/.env.worker down -v
sudo rm deploy/worker-token
```

## What a build worker never does

- It never starts anything on the server, and never reaches the server's own network.
- It never learns that a build is waiting which it may not have.
- It never keeps the files of a build that ended in the ordinary way: they are deleted when it ends. After a
  power cut they stay until the program is started again.
- It never publishes anything. What it sends back goes through the same checks as a compile on the server.

Larger surveys than usual, machines that are started only when there is work, a computer without Docker, and
every setting are in [INSTALL.md](../../INSTALL.md#build-workers-on-other-machines-optional).

---

[← Administration](README.md) · [Render nodes](render-nodes.md) · [Location protection](location-protection.md)

# Outside addresses and public shares

🇬🇧 **English** · 🇷🇴 [Română](../ro/admin/outside-addresses-and-public-shares.md)

[← Administration](README.md) · Related:
[Survey data, other systems and public shares of a linked repository](../features/repository-data-and-sharing.md) ·
[Location protection](location-protection.md)

---

A repository linked to a cave can tell a club's website when it was built or published, and can put its
published plans and models on a public page. Both reach outside the installation, so both are decided here,
on **Administration → Builds and queue**, in two tabs:

| Tab | Who opens it | Below |
|---|---|---|
| **Outside addresses** | Whoever may read the installation settings | [Outside addresses](#outside-addresses) |
| **Public shares** | Full Administrators only | [Public shares](#public-shares) |

The page is in the rail for whoever may read the jobs domain. Somebody who reads the installation settings and
not the jobs opens it at its address, `/admin/pipelines?tab=webhooks`.

What a repository's people see and do — naming an address, making a share — is on
[the repository's page](../features/repository-data-and-sharing.md).

---

## Outside addresses

> SilexGIS sends a short signed message to these addresses when a repository is built or published. A message
> never contains a position, a cave's name or a person, and nothing is sent about a repository of a cave whose
> location is protected.

An outside address is **a club's website, or a relay** in front of something else: a receiver that rebuilds a
page when a new plan is published, or posts a line into the club's chat. Only an administrator defines one; a
repository names it by its id, and the address and its secret are never in a repository.

### Who may do what

| To… | You need, on **settings** |
|---|---|
| see the list, each address's health and what was sent to it | **Read** |
| see the whole address (a reader sees only its host, and whether it has a path and a query) | **Write** |
| add, change, switch off, resume or delete an address; make a new secret | **Write** |
| **Send a test** | **Run** |

None of it asks for a Full Administrator: no address can be told anything about a repository of a protected
cave, so no address is trusted with more than another.

### Defining one

**Add…** asks for:

| Field | |
|---|---|
| **Id** | The id a repository's file names it by: lower-case letters, digits and single hyphens, starting with a letter, at most 40 characters — `example-club-site`. Changing it later leaves repositories that name the old id *Not available on this server* |
| **Name** | What the page and the repositories' settings show |
| **Address** | An `https` address, on any port, of at most 2,000 characters, with no user name or password and no `#`. Its path and query are shown only to people who may change it: many receivers carry their own secret there |
| **Tell it about** | *A build that ended*, *A publication*, or both |
| **For** | *The repositories of one club* — only repositories bound to that club may name it — or *Every repository of this installation*. A repository bound to no club is taken only by an installation-wide address |
| **Switched on** | Off, it is sent nothing and offered to nobody |

An address is refused when it points **inside the server's own network** — a private, loopback, link-local or
shared range, or an IPv6 form that carries one — and when it is **the installation's own public address**: a
message to itself would only tell somebody which of its ports answer. The host is looked up when the address is
saved, and again before every message, which is then sent to exactly the addresses that lookup gave: a name
that later starts pointing inside is refused at the next send. A redirect is never followed.

> **One resolver can make every address look internal.** Some proxying resolvers answer every name with an
> address in `198.18.0.0/15`, a range kept for network testing, which SilexGIS counts as internal. Behind such a
> resolver every address is refused when saved, and every delivery ends *The address points inside this
> server's network*. That fails closed — nothing goes anywhere it should not — and the cure is the server's
> resolver, not a setting here.

Nothing is sent at all where the operator has switched delivery off (`SILEXGIS__Pipeline__WebhookPollSeconds`
at zero, see the [configuration reference](../../INSTALL.md#configuration-reference)); no event is even recorded
then. The messages are outbound `https` requests from the server: an installation whose outbound traffic is
closed sends none.

### The secret

Every address has a **signing secret**, made by the server. It is shown **once** — when the address is added,
and when a new one is made:

> Copy the secret now. It will not be shown again.

It starts with `sgwh_`, so that one found in a log or a paste is recognisable. Give it to whoever runs the
receiving end; it is the key their check uses, exactly as shown.

**New secret…** makes another:

> The old secret keeps signing for 24 hours, so you can change it at the other end without losing a message.

For those 24 hours each message carries two signatures, one under each secret, and the receiver accepts either.
Tick **Stop the old secret at once (use this if it leaked)** to clear the old one in the same act.

**Changing the address's host, port or scheme makes a new secret** in the same act, shows it, and stops the old
one at once: a secret agreed with one server is not carried to another.

The secret is kept encrypted with the installation's data-protection keys. A restore without those keys loses
every secret: the address pauses with *The secret can no longer be read: make a new one*, and cannot be resumed
until one is made. See [Backups](../../INSTALL.md#backups).

### The request

```
POST <the address>
Content-Type: application/json; charset=utf-8
User-Agent: SilexGIS-Webhook/1
X-SilexGIS-Event: release.published
X-SilexGIS-Event-Id: <the event's id>
X-SilexGIS-Delivery: <the delivery's id>
X-SilexGIS-Signature: t=1766400000,v1=72bc70ec…[,v1=…]
```

### Verifying a signature

A receiver must check every message before it acts on it. The signature header holds `t`, the time of that
attempt in Unix seconds, and one `v1` — two while an old secret still signs:

- **What is signed** is the text `<t>.<body>`: the value of `t`, a full stop, and the request's body **exactly
  as it arrived** — the bytes, not the JSON parsed and written out again.
- **The key** is the secret's characters exactly as they were shown, `sgwh_` included, as UTF-8.
- `v1` is HMAC-SHA-256 of that text under that key, in lower-case hexadecimal.
- **Accept** the message when any `v1` matches **and** `t` is within **five minutes** of your own clock; refuse
  it otherwise. Compare **in constant time** — an ordinary string comparison tells an attacker, by how long it
  takes, how much of a guess was right.

In Node.js (18 or later):

```js
import { createHmac, timingSafeEqual } from 'node:crypto';

// header: the X-SilexGIS-Signature value. body: the request's body exactly as it arrived (a Buffer).
export function verify(secret, header, body, now = Date.now() / 1000) {
  const parts = header.split(',').map((part) => part.split('='));
  const stamps = parts.filter(([key]) => key === 't').map(([, value]) => value);
  if (stamps.length !== 1 || !/^\d{1,12}$/.test(stamps[0])) return false;
  if (Math.abs(now - Number(stamps[0])) > 300) return false; // five minutes either way
  const expected = createHmac('sha256', secret).update(`${stamps[0]}.`).update(body).digest();
  return parts.some(([key, value]) => key === 'v1' && /^[0-9a-f]{64}$/.test(value ?? '')
    && timingSafeEqual(Buffer.from(value, 'hex'), expected));
}
```

In Python (3.10 or later):

```python
import hashlib, hmac, re, time

def verify(secret: str, header: str, body: bytes, now: float | None = None) -> bool:
    """header: the X-SilexGIS-Signature value. body: the request's body exactly as it arrived."""
    parts = [part.split("=", 1) for part in header.split(",")]
    stamps = [p[1] for p in parts if len(p) == 2 and p[0] == "t"]
    if len(stamps) != 1 or not re.fullmatch(r"[0-9]{1,12}", stamps[0]):
        return False
    if abs((time.time() if now is None else now) - int(stamps[0])) > 300:  # five minutes either way
        return False
    expected = hmac.new(secret.encode("utf-8"), stamps[0].encode() + b"." + body, hashlib.sha256).hexdigest()
    return any(len(p) == 2 and p[0] == "v1" and re.fullmatch(r"[0-9a-f]{64}", p[1]) is not None
               and hmac.compare_digest(p[1], expected) for p in parts)
```

**Check your own receiver against this invented example** before you trust it with a real secret. With the
secret `sgwh_invented-secret-for-the-pinned-vector`, `t` = `1766400000` and the body

```
{"id":"0195f0aa-0000-7000-8000-000000000001","type":"ping","version":1}
```

`v1` is `72bc70ece83bead13d108c9fc0593b8aa62da50245db9329ae14ef9dda497307` — the same value the server's own
tests pin. Your check must accept it at that time, and refuse it with one byte of the body changed, with another
secret, or six minutes later.

### A message may come twice, or out of order

- **Twice.** A message whose answer was lost — a time-out after the receiver had already acted, say — is sent
  again. Its body is the same, byte for byte, and so is its `id`. **De-duplicate on the body's `id`**, which is
  signed; the `X-SilexGIS-Delivery` header is the same at every attempt too, but it is outside the signed text.
  Keep the ids you have handled for a day or two.
- **Out of order.** Two messages of one repository may arrive in either order. Order by what they carry: the
  event's `createdAt`, the publication's `number`, the release's `number`.

A small receiver in Node.js that checks, answers at once, and acts once, for one repository only:

```js
import { createServer } from 'node:http';
import { verify } from './verify.mjs';

const SECRET = process.env.SILEXGIS_WEBHOOK_SECRET; // as the page showed it, sgwh_ included
const PROJECT = process.env.SILEXGIS_PROJECT_ID;    // the one repository this site follows
const seen = new Set();                             // ids already handled; keep them a day or two

createServer((req, res) => {
  const chunks = [];
  req.on('data', (chunk) => chunks.push(chunk)).on('end', () => {
    const body = Buffer.concat(chunks);
    if (!verify(SECRET, String(req.headers['x-silexgis-signature'] ?? ''), body)) return res.writeHead(401).end();
    let message;
    try { message = JSON.parse(body.toString('utf8')); } catch { return res.writeHead(400).end(); }
    res.writeHead(204).end();                       // answer at once; do the work afterwards
    if (seen.has(message.id) || message.project?.id !== PROJECT) return;
    seen.add(message.id);
    if (message.type === 'release.published') console.log('rebuild the page for release', message.release.number);
  });
}).listen(Number(process.env.PORT ?? 8080), '127.0.0.1');
```

It listens on the machine itself; put it behind the site's own `https` server, with a limit on the size of a
body. A refusal of a bad signature with a 4xx is final for that message (see
[Answers and retries](#answers-and-retries)), which is right: sending it again would not make it right.

### What a message says

JSON, UTF-8, with no indentation. Every message has:

| Member | |
|---|---|
| `id` | The event's id — the same at every attempt. What a receiver de-duplicates on |
| `type` | `release.published`, `run.finished` or `ping` |
| `version` | `1`. Members are only ever added, never renamed or removed: **ignore what you do not know** |
| `createdAt` | When it happened, in UTC, `2026-12-20T10:15:00Z` |
| `installation` | The installation's public address |

and, by event:

| Event | Members |
|---|---|
| `release.published` — after every publication, a rollback included | `project`: `id`, `name` · `publication`: `number`, `kind` (`publish` or `rollback`), `mode` (`manual` or `automatic`), `targets`, `publishedAt` · `release`: `number`, `previousNumber`, `sourceRef` (the branch), `commit` · `outputs`: for each published file, `target`, `id`, `fileName`, `sizeBytes`, `sha256`, `changed` |
| `run.finished` — after every build of the repository's own branch | `project`: `id`, `name` · `run`: `id`, `status` (`succeeded`, `failed` or `cancelled`), `trigger` (`poll`, `manual` or `retry`), `sourceRef`, `commit`, `startedAt`, `finishedAt`, `errorCode`, `releaseNumber`, `releaseUnchanged` |
| `ping` — **Send a test** | nothing more |

An example, invented:

```json
{"id":"0195f0aa-0000-7000-8000-00000000000c","type":"release.published","version":1,"createdAt":"2026-12-20T10:15:00Z","installation":"https://silexgis.example.org","project":{"id":"0193f0aa-0000-7000-8000-00000000000a","name":"Peștera Exemplu survey"},"publication":{"number":7,"kind":"publish","mode":"manual","targets":["main"],"publishedAt":"2026-12-20T10:15:00Z"},"release":{"number":12,"previousNumber":11,"sourceRef":"main","commit":"4f0c2b7e9a1d3c5b8e6f0a2d4c6b8e0f1a3c5e7d"},"outputs":[{"target":"main","id":"plan-pdf","fileName":"plan.pdf","sizeBytes":812345,"sha256":"9b1c…","changed":true}]}
```

A publication that changed nothing is still told: its files are listed with `changed: false`. A file the
publication withheld is not listed. **There is no member for a cave, a position or a person**, and never will
be in version 1.

**What a receiver must do with it:**

- **Filter on `project.id`.** An address may be named by more than one repository — an installation-wide
  address by any repository of the installation whose settings name it. Act only on the repositories you mean
  to, by their id, which never changes; a repository's name can.
- **Treat every string of a message as untrusted text.** The repository's name, the branch, the file names and
  the targets' ids are written by people, some of them by whoever can push to the repository. Never put them
  into a page without escaping them, into a shell command, or into a file path.

### Answers and retries

Only the status of the answer is kept; its body is never read.

| The address answers | The delivery |
|---|---|
| any 2xx | is **delivered** |
| 408, 425, 429, a 5xx; no answer in time; a refused or broken connection; a name that does not resolve | is tried again after 1 minute, 5 minutes, 30 minutes, 2 hours, 6 hours and 12 hours — seven attempts, a little under a day — and then **given up** |
| a 3xx | is given up at once: a redirect is never followed |
| 410 | is given up, and **the address is paused** |
| any other 4xx | is given up at once: the receiver says the message is wrong, and sending the same bytes again cannot make it right |
| an address inside the server's network, or a secure connection that fails | is given up at once |

**A `Retry-After` is not honoured**: the ladder above is the only clock. One attempt may take as long as the
operator allows (ten seconds unless the configuration says otherwise). There is **no sending again by hand**: a
delivery given up stays so, because sending it again later would tell an old event under today's names.

**What pauses an address**: twenty deliveries given up in a row, a 410, or a secret that can no longer be read.
A paused address shows *Paused:* and why. Its new events are recorded as *Withheld* — *The address was
paused* — so that after **Resume** you can see which publications it was not told of; deliveries already
waiting keep their turn. The account that last changed the address is told once when it pauses.

**Deliveries** lists, per address, what was sent and how it ended: when, the event, the repository, the status
(*Waiting*, *Delivered*, *Given up*, *Withheld*), the attempts and the next one. The repository is named only to
somebody who may see it — otherwise *A repository you cannot see* — and the reason a delivery was withheld
because a cave's location is protected is given only to the same people; everybody else reads *Not sent*.

**Send a test** puts a `ping` on its way (*A test message is on its way.*). It can be pressed at most once every
few seconds for one address.

### A chat service needs a relay

A chat service's incoming address — a channel's webhook — wants a body of its own shape and will not post this
message. Put a relay in between: a small receiver like the one above that checks the signature, filters on
`project.id`, and then posts its own line — *Peștera Exemplu survey: release 12 published* — to the chat
service's address. The chat service's address then lives on the relay, not in SilexGIS.

---

## Public shares

A **public share** is a page of one repository's published files that anybody with its address can open
without an account. What it is, who makes one and what closes one by itself is on
[the repository's page](../features/repository-data-and-sharing.md#public-sharing). This tab is the full
administrators' side of it.

### The operator's switch

> Public sharing is switched off in the server's configuration. Only the server's operator can change this.

**Sharing is off on every installation until its operator sets `SILEXGIS__Pipeline__PublicSharing=true`**,
because a disclosure cannot be undone. Nobody inside the application can switch it on. While it is off, every
share's address leads nowhere, no share can be made, changed or opened, and the repositories' cards show
nothing of sharing; withdrawing still works. Switched on again, what was never withdrawn opens again.

The operator also sets how much one visitor may take — requests a minute to a page and to its files, **at most
two public files at once from one address**, eight at once for the whole installation, and a time limit after
which one answer is cut off (thirty minutes unless the operator sets another) — and how large the zip of a whole share may be, and, if wanted, the longest a share may stay open. See the
[configuration reference](../../INSTALL.md#configuration-reference).

### Before opening a share

**Waiting to be opened** lists each share that waits: its repository (named only where you may see it), the
caves it was confirmed for, its files, when it was made and when it ends.

> Look at the files first. SilexGIS checks only the caves this repository is linked to; it cannot see what else
> the drawings show.

This is the one look a share gets. Before you press **Open to the public…**:

1. **Download every file** from the list — the links download them as you are signed in — and open each one:
   the plan, the elevation, the model.
2. **Look for any other cave.** A Therion project often holds more than the cave it is linked to: a
   neighbouring cave, a system the survey joins, an old survey kept in the same folder. Every passage the files
   draw becomes public, over a coordinate grid. A cave whose location is protected must not be among them, unless
   the share is marked **Protected cave**: then somebody confirmed that cave by name, and the list says who, when and
   for which caves. Check that this is meant. SilexGIS cannot tell you whether the drawings show any other cave.
3. **Read the names.** The files name the people who surveyed the cave; the share's page and the drawings will
   show them to anybody.
4. **Read the title and the text** the share's page will show, and its end date.

### Opening

**Open to the public…** asks once more, and opens the share. Opening checks that the share is still the one the
list showed you: **if it changed meanwhile** — its title, text, end date or files, or a newer publication that
replaced one of them — the list reloads and asks again, so that you open only what you looked at. A share that
would not open for another reason — a cave since protected, the repository now publishing by itself — is not
opened, and the refusal says why.

### After opening: the marks

An open share that follows the newest publication keeps serving each output's **newest published** file, with nobody
looking again. A share that keeps one version is never marked for a later publication. To keep the first kind seen:

- **Each publication that changes a file of an open share** is recorded, the full administrators are told — those
  who may be told of that cave's repository — and the share is marked **"published since it was opened"**, with
  the date.
- **A change of the share's title, text, end date or a file's name on its page after opening** marks it
  **"changed since it was opened"**.

The marks show on this tab and on the repository's sharing panel, and a marked share is listed again under
**Waiting to be opened**, still open. **A mark does not close the share.** It asks for a second look: download
the files again, and press **I have looked again…** — that records the files as they are now and clears the
marks; as with an opening, a share that changed meanwhile reloads the list and asks again. If what you find
should not be public, withdraw it.

Adding a file to a share, or confirming it again for other caves, does more than mark it: the share goes back
to **Waiting to be opened**. So does confirming a protected cave that was not confirmed before.

Beside a share, the list can also show *Made over as well:* with the name of a cave the repository was linked to when
that version was published, and is not linked to any more.

### The notices full administrators get

| When | What |
|---|---|
| A share is made, or confirmed again | *Ion A. made a public share of Peștera Exemplu survey. It opens when a full administrator has looked at it.* — to the full administrators and to the repository's managers |
| A publication changes a file of an open share | A notice to the full administrators, opening the repository |

Each goes only to people who may be told of that cave's repository, and **no notice carries a share's address**.

### Withdrawing all

**Withdraw all…** withdraws every public share of the installation, behind a typed confirmation:

> Every share's address stops working at once and cannot be brought back. Type WITHDRAW to confirm.

Withdrawing one share is on the repository's panel, for whoever holds *Publish* or *Manage* on it. Neither can
take back a copy already downloaded.

### What the operator should know

- **A share's address is a credential in the address itself.** Whoever reads the web server's access log reads
  working addresses; the [installation guide](../../INSTALL.md#enabling-https) says how to keep them out of it.
- The copy of each share's address that lets it be shown again is kept encrypted with the installation's
  data-protection keys. A restore without them keeps the shares working, but their addresses can no longer be
  shown: the panel says *The address can no longer be shown. Make a new share.*

---

[← Administration](README.md) · [Survey data, other systems and public shares](../features/repository-data-and-sharing.md) ·
[Location protection](location-protection.md) · [Permissions explained](permissions.md)

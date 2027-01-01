# Sharing, QR codes and public pages

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/sharing-and-public-pages.md)

[← Feature reference](README.md) · Workflow:
[Share your work with someone](../workflows/share-your-work.md)

---

Every surface a visitor **without an account** can reach. There are nine, and that is the
complete list.

| Surface | What a visitor gets |
|---|---|
| **A share link** | One record (optionally with what it contains) |
| **A shared view** | A saved map configuration |
| **A shared album** | One album of photographs, as renderings |
| **The public gallery** | The installation's curated photographs |
| **A printed QR code** | Confirmation that the code is registered. Nothing else |
| **The unsubscribe page** | Opened from a mail client |
| **A published trip** | A party being followed underground, drawn on the cave's survey — and that cave's other parties being followed now and its finished published trips. See [Live tracking and published trips](live-tracking.md) |
| **A survey upload's public link** | One upload's page: its progress, its results and the compiler's log. See [The public link](topodroid-uploads.md#the-public-link) |
| **A public share of a linked repository** | A title, a text and up to twenty of the repository's published drawings and models to download. See [Public shares](#public-shares-of-a-linked-repository) |

An installation that publishes nothing shows a visitor **the sign-in page** and nothing more.

---

## Share links

On a cave or a feature: **Share → Create link**. A saved view has a link of its own — see
[Shared views](#shared-views).

| Choice | |
|---|---|
| **Access** | *Public* or *Requires sign-in* |
| **Include contained records** | Whether the subtree comes with it |

**The token is shown once.** *"Copy it now — this link is shown only once."* If you lose it,
revoke and mint a new one.

Existing links list their **created** date and **status** (*Active* / *Revoked*).
**Revoke** kills one immediately, and labels already handed out stop working.

A shared record renders as a **read-only view**, with the included records listed. A
sign-in-required link tells an anonymous visitor to **sign in** rather than showing them
nothing.

**A public link shows only what its maker may see.** To make one you need the right to see the
record as well as the right to share it. A contained record the maker may not see is left out, and
that is asked again each time the link is opened: deny somebody a cave, and the links they made to
the area around it stop listing it, while a link they made to the cave itself stops working. Links
made by other people go on.

> **A share never reveals a protected location.** Sharing is not a route around
> [location protection](../admin/location-protection.md), and it was designed so it could not
> become one.

---

## Shared views

A saved view's **Share link** hands the view to somebody with no account: its link to copy, and
the same link as a QR code. It differs from a share link in two ways:

- **It is not shown only once.** A view keeps the same link, shown again each time you press
  **Share link**.
- **It ends when the view is deleted.** There is no separate control for withdrawing it.

What the visitor sees is bounded hard: only records that are Public in their own right, only
inside the view's own area, **nothing at all of a protected cave or feature** — not even an
approximate position — and no caves or features at all for a view narrowed by a filter. The full
list is under [Saved views](saved-views-and-windows.md#saved-views).

---

## The public gallery and shared albums

**The public gallery** (`/gallery/public`) is a curated page anybody can reach. A photograph
appears there because somebody ticked **Show in the public gallery** on it — a *separate
decision* from who may read it inside the application.

**A shared album** is one album handed out by its own link, again shown once.

Both show **renderings only** — never the original file, never its camera metadata.
A picture that may show a cave with a [protected location](../admin/location-protection.md) — a plan a
linked repository publishes, for example — is left out of both, and of a published trip's page.

If nothing has been published: *"Nothing has been published yet."*

---

## Printed QR codes

For clubs that bolt labels to cave walls.

### Publishing

From a cave's page: **Printed codes**.

| | |
|---|---|
| **Codes resolve for anyone** | Published |
| **Codes resolve for nobody** | Not published, or withdrawn |

**Publish** / **Stop publishing**, with dates recorded for each. Withdrawing means *"labels
already in the field will answer nothing."*

A cave that carries no code of its own says so — **places inside it carry theirs**, and each
resolves through the cave's decision. Open a place to see its square.

### What a scan actually shows

> *"The code you scanned is registered with this installation, and that is all this page says:
> no cave, no place and no position. **An account changes nothing here — the answer is the
> same for everyone.**"*

If the code is not registered, or the cave is not published:
*"This code is not registered here, or the cave it belongs to is not published."*

That is the whole design. It confirms a label is genuine and known, without being a lookup
service for cave locations.

### Codes that cannot be printed

Some codes contain characters an address has to escape, and phone scanners read an address
exactly as written rather than unescaping it. The application detects this and **says the
code cannot be printed as a label** rather than letting you bolt a broken one to a rock.

### The address

**Copy address** gives you the URL the label should encode. It is a path route, not a
fragment — deliberately, because scanners discard anything after a `#`.

---

## Published trips

A trip being tracked can be published with a **follow link**, and pasted into a club's website
as a viewer the article's own links can drive. It is the one public surface that **names
people** — by default their real names, unless the installation turns that off or a caption
replaces one person's — and the one that updates itself while a party is underground. A cave
whose coordinates are protected cannot be published at all. Everything about it is in
[Live tracking and published trips](live-tracking.md) — including the page on which a full
administrator sees [every link the installation has handed
out](live-tracking.md#everything-published-for-full-administrators), replaces one, or takes
them back.

---

## Public shares of a linked repository

A repository linked to a cave can hand its published drawings and models — never its data exports —
to anybody with an address: `…/p/builds/…`, a page with a title, a text and up to twenty files, each
with **Download**, either always the newest published or one version that stays the same; a 3D model can be looked at
on the page. It exists only where the installation's operator has
switched public sharing on, and a share opens only after a full administrator has looked at its
files. **Everything a repository draws becomes public**, including any other cave its Therion
project happens to hold — SilexGIS checks the caves the repository is linked to, not what the drawings
show. Files of a cave whose location is protected are shared only when a person who may do so confirms that cave by
name. Everything about it is in [Public sharing](repository-data-and-sharing.md#public-sharing), and
the full administrators' side in
[Outside addresses and public shares](../admin/outside-addresses-and-public-shares.md#public-shares).

---

## What is never public

- **A trip report.** There is no public address for one; it is downloaded by somebody signed
  in who may read the trip.
- **An exact protected location**, through any of the above.
- **The other ends of a link** you may not see.
- **A cave name in a notification email.**

---

Workflow: [Share your work](../workflows/share-your-work.md) ·
Related: [Location protection](../admin/location-protection.md) ·
[Permissions](../admin/permissions.md)

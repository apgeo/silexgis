# Sinkhole search: closed depressions and possible entrances

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/sinkhole-search.md)

[← Feature reference](README.md) · Related: [Terrain](terrain.md) ·
[Karst analyses](karst-analyses.md) · [Cave potential](cave-potential.md) ·
[Location protection](../admin/location-protection.md)

---

A **sinkhole search** reads the elevation over one area and lists the places where the ground
closes in on itself. You then go through the list with the map beside it, and say of each place
whether it is a sinkhole. **Nothing is recorded until you accept it.**

A second kind of search looks for places shaped like a **cave entrance**. It uses the same page and
the same list, and needs much finer elevation.

Everything is under **Statistics → Sinkhole search**.

| You want to | You need |
|---|---|
| Start a search, or read one | Permission to read **terrain**, and to see the area's exact outline |
| Accept a candidate | Permission to create features, on an account whose additions are not reviewed first |
| Read somebody else's search | To be a full administrator |

The installation must also run the terrain-analysis program. Where it does not, the form says so;
the [installation guide](../../INSTALL.md#terrain-analysis-with-whiteboxtools-optional) says how to
set it up.

---

## Starting a search

1. Press **New search** and choose the **area**: any feature with an outline, such as a karst area.
2. The form says **how finely the ground there was measured**. That decides what can be found.
3. Choose what to look for, change the figures if you want to, and press **Start**.

The search runs on the server. You can leave the page; the list shows when it is **Ready**.

One account may have **3 searches waiting** and **keep 50**. Past either, the form says so: wait for
one to finish, or delete one you no longer need.

| Elevation measured every | Closed depressions | Possible entrances |
|---|---|---|
| 2 m or finer | Yes | Yes |
| 2 to 5 m | Yes | No |
| more than 5 m | Yes, with a warning: only the largest, and some that do not exist | No |
| *not stated by its source* | Yes | No |

A worldwide elevation set measured every 30 m shows only sinkholes far wider than most.
Elevation from an airborne laser survey (LiDAR) is what this page is made for.

### The figures

| Figure | What it keeps out |
|---|---|
| **Cell size** | Nothing by itself. A smaller cell shows smaller places, and a large area may only be searchable with a larger one |
| **Least depth** | Shallow hollows, most of which are errors in the elevation |
| **Least and most area** | Places too small or too large to be of interest |
| **Least roundness** | Long, thin hollows such as ditches and stretches of a valley behind a road. A circle is 1 |
| **Hollows: least steepness** (entrances) | Gentle hollows, which are sinkholes rather than openings |
| **Drops: least steepness** (entrances) | Hillsides |

**The figures you start from are this application's own round numbers.** They do not come from a
study. If the list is too long, raise the least depth first.

---

## How it finds them

**Closed depressions.** The application takes a copy of the elevation and fills every hollow up to
the level where water would run out over its rim. Where the filled ground is higher than the real
one, there is a closed depression. The difference is its **depth**.

- **A hollow inside a hollow** is listed too, and names the one it is in. Its depth is
  measured from its own rim.
- **A hollow at the edge of the elevation** may be cut off. It is marked, and its depth is shown
  as *at least*.
- **In level ground the outline is drawn slightly too wide**, by less than one cell. A 30 m sinkhole
  found with 1 m cells can come out about 4 % too large in area.
- The search reads some ground around the area as well, so a sinkhole on the area's boundary is
  found whole. A place is listed when its lowest point is inside the area.

**Possible entrances** are two things: small, steep-sided **hollows**, and **steep drops**: short
walls such as the lip of a shaft or a rock step. Each gets a **score** out of 100, made of
three parts that are always shown beside it:

| Part | What it says |
|---|---|
| **depth** | How deep the hollow or how high the drop. Full at 10 m |
| **steepness** | How steep its steepest ground. Nothing at 30°, full at 80° |
| **drainage** | How much ground drains to it. Nothing at 100 m², full at 10,000 m² |

The score is the plain average of the three. It orders the list and claims nothing more. It has **not been checked against known caves**,
and it never looks at where caves are recorded.

---

## Going through the list

The list is on the left, the map on the right, and what is known of the chosen candidate below.
Click a row or an outline, or use the keys:

| Key | Does |
|---|---|
| **↓** or **J**, **↑** or **K** | Next, previous |
| **A** | Accept, and go to the next undecided |
| **R** | Reject, and go on |
| **U** | Unsure, and go on |
| **N** | Undecided again. For an accepted candidate: undo |

You can order the list by depth, area or length (and score, for entrances), and show only one
state. **Picture of the ground** puts one of the installation's
[pictures of the ground](../admin/terrain-builds.md#derived-pictures-of-the-ground) under the
outlines. A hillshade makes a sinkhole easiest to recognise.

At most 2,000 candidates are kept for one search. When more were found, the page gives the number.
Very low figures over broken ground can give too many hollows inside each other to take apart. The
search then fails and says so: raise the least depth or the least area, or use a larger cell.

### Accepting

An accepted candidate becomes an ordinary feature at once:

| Search | Feature | With |
|---|---|---|
| Closed depressions | A **sinkhole**, with the outline that was found | Its depth and its diameter (of a circle of the same area) |
| Possible entrances | An **exploration point** at the lowest point | Its position only |

It gets the **visibility**, **caving group** and **protection** chosen in the panel above the list.
Visibility starts as *private*. From then on it is a feature like any other: you can rename it, correct
its outline, or delete it.

**A protected sinkhole is accepted without its depth and diameter.** Somebody who may read the
sinkhole, but not see where it is, could otherwise make the same search and find it by them. If you
type them in later, everybody who may read the feature sees them.

### Undoing

**N** on an accepted candidate deletes the feature made from it, and the candidate becomes undecided
again. **Undo all accepted** does this for the whole search. **What was changed in a
feature since, and anything filed inside it, goes with it.** The features also appear as one batch
under **Geodata → Imports**, and can be taken back there.

Deleting a **search** removes the list and keeps the features already made from it.

When the **area itself is deleted**, its searches read **Area deleted** to whoever asked for them and
to full administrators. They can no longer be opened, only deleted.

---

## What "Recorded" means

A candidate is marked **Recorded** when a sinkhole or a cave entrance is already recorded within
10 m of it, and you may see that feature's exact position.

**A candidate without the mark may still have something recorded there.** If a feature is there that
you may not place, the page does not mark the candidate, does not leave it out and does not change any
count. Accepting it does not tell you either. An administrator who can see both will see the two
features side by side.

---

## What a search does not claim

- **A closed depression is not always a sinkhole.** Quarries, ponds, building pits and ground dammed
  by a road embankment are closed as well. A stream passing under a bridge can look like one.
- **A place that is not listed is not proof of flat ground.** It may be shallower than the figures
  asked for, smaller than a cell, or hidden under trees where the survey did not reach the ground.
- **A cave entrance in a cliff** is often invisible from the air.
- **Depths are only as good as the elevation.** Where its source states an error, the least depth
  starts at no less than twice that error.

## Who can see what

A search, its list and the decisions in it can be read by **the member who asked for it** and by
**full administrators**. Only the member who asked can decide. To anybody else the search does not
exist, and nothing says there is one.

If you lose the right to read terrain or to see the area's exact outline, you also lose sight of the
searches made there. Searches are never exported, put on a shared link or shown to anybody
without an account.

---

Related: [Terrain](terrain.md) · [Karst analyses](karst-analyses.md) ·
[Cave potential](cave-potential.md) · [Location protection](../admin/location-protection.md)

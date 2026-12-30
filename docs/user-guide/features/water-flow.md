# Water flow and catchments

🇬🇧 **English** · 🇷🇴 [Română](../ro/features/water-flow.md)

[← Feature reference](README.md) · Related: [Terrain](terrain.md) ·
[Surface features](surface-features.md) · [Karst analyses](karst-analyses.md) ·
[Location protection](../admin/location-protection.md)

---

Where would rain that stays on the surface run? The application can work that out over an area
from the shape of the ground alone, and then draw, above any point of it, the ground whose water
ends up there: its **surface catchment**.

> **Surface water only.** On karst, water that sinks often crosses under a ridge and comes out in
> another valley. The catchment of a cave or a spring can be quite different from the one drawn
> here, and only tracing shows it. Neither does the application know anything of soil, rock,
> vegetation, or how much rain falls.

Everything on this page needs the right to **read the terrain**. The installation also needs
prepared elevation and the terrain-analysis program WhiteboxTools; without either, the page says
which one is missing. Setting them up is an administrator's work: see
[Terrain builds](../admin/terrain-builds.md) and the installation guide.

---

## Asking for a run

**Statistics → Water flow → New run.**

| Field | |
|---|---|
| **Area** | An outline you may place exactly, such as a karst area or a work area. Type part of its name |
| **Cell size** | The side of one square of the grid, 1 to 1,000 m |
| **Ground around the area** | How far past the outline to compute, up to 20 km; 1 km unless you change it |
| **Closed hollows** | Keep them, or fill them. See below |
| **Fill hollows no deeper than** | Only when hollows are kept. 0 keeps every one |

The run waits its turn behind other terrain work, and appears in the list with its state. A run
covers at most 4 million cells, the ground around it included, and at most one degree from south
to north. One that would be larger is refused at once.

One account may have **3 runs waiting** and **keep 50**. Past either, the form says so: wait for one to
finish, or delete one you no longer need.

**Choosing the cell.** A cell finer than the elevation itself adds nothing: the shape between two
measured heights is only guessed. The list warns when that is so.

**Choosing the ground around.** Water comes in from outside the outline. If the area does not reach
the watershed, a river entering it is drawn too small. The list says what share of the area takes
in water from beyond the computed ground: for that share, every figure is **the least it can be**.
Run again with more ground around it to bring the share down.

### Closed hollows: keep or fill

Programs that follow water usually fill every closed hollow first, so that all water reaches the
edge of the map. On karst that removes just what matters: a doline *is* a place where water goes
down. So the application **keeps** hollows unless you ask otherwise, and water that runs into one
ends there.

- **Fill hollows no deeper than … m** is the middle way. Elevation models are full of shallow
  false pits; a metre or two takes those out and leaves the dolines.
- **Fill them** gives the drainage as if every hollow overflowed. Use it on ground without karst,
  or to see where a flooded doline would spill.

Every run and every catchment says which of the three it was made with.

---

## The four pictures

In the map's layer panel, under **Water flow**, each finished run offers one picture at a time.
Pictures are drawn inside the area's outline only. **Show on map** in the list of runs goes there
with the drained ground switched on.

| Picture | What it shows | How to read it |
|---|---|---|
| **Drained ground** | How much ground drains through each cell | Dark lines are where surface water gathers. The scale is logarithmic: each step of colour is several times the one before |
| **Wetness index** | ln(*a* / tan *β*): ground draining through, against how steep it is | High where much water comes and little leaves. Level ground has no value, because its slope is nought |
| **Plan curvature** | How contour lines bend, per metre | **Below nought** they bow inwards and water gathers (valleys). **Above nought** they bow outwards and water spreads (spurs) |
| **Profile curvature** | How the slope changes going down it, per metre | **Below nought** it eases (concave). **Above nought** it steepens (convex) |

Some programs use the opposite signs for curvature. The key under each picture says which way it
runs here.

The colours stop at the values the key names. A cell beyond them takes the last colour, so that a
few extreme cells do not turn everything else pale.

Water leaves each cell towards its one steepest neighbour. On an even slope that draws parallel
lines, and on a wide flat floor the lines have no meaning of their own.

---

## The catchment above a place

Once a run covers a place, there are two ways to ask:

- **Right-click the map** (press and hold on a phone) and choose **Catchment above this point**.
- On the page of a **sinkhole** or of a water-flow point marked as a **sink**, press
  **Show catchment**.

The newest run you may read that covers the place is used. The outline is drawn on the map and a
card says:

- **its size**;
- **where it was taken from.** A click seldom lands exactly on the line where water runs, so the
  place is moved to the cell with the most drained ground within two cells, and the card says how
  far. For a doline mapped as an outline, it is the cell inside the outline that most ground drains
  to;
- **whether water stops there**, in a closed hollow, or runs on. Where the computed ground ends at the
  place, the card says that instead, because where the water goes next is not known;
- **whether it reaches the edge of the computed ground.** The size is then given as *at least*,
  because more ground may lie beyond;
- which run it came from, and what that run did with hollows.

If no run covers the place, the card says so and points to the Water flow page.

**Keeping it.** Nothing is stored unless you press **Save as a feature**, which opens the ordinary
form for a new feature with the outline already in it. It needs the ordinary right to create
features, and the feature is yours to name, describe and share.

---

## Who can see what

- A run is read by accounts that may **read the terrain** and may **place its area exactly**. To
  anybody else it does not exist. A run that is waiting or failed is shown only to whoever asked
  for it and to full administrators.
- Only elevation is handed to the analysis program: no cave, no feature, no position.
- **A catchment outline leads to the place it was drawn for.** So for a feature you may not place
  exactly the answer is the same as for one that does not exist. When the feature's location is
  protected and you may place it, the card warns you, and a saved outline starts with its own
  location protected and with a description that leaves out its size, which would point at the place.
  Leave it so.
- Runs, pictures and catchments are for signed-in accounts. They are never exported and never on a
  shared link. A catchment saved as a feature is a feature like any other, and follows the rules of
  one.
- Whoever asked for a run can delete it; so can a full administrator.

---

## When something is off

| What you see | Why | What to do |
|---|---|---|
| **Older ground** | The elevation has been replaced since the run | Run it again |
| **Area deleted** | The area was deleted. Only whoever asked for the run and full administrators still see it | Delete the run |
| **Files missing** | The installation was restored from a backup, which does not hold these pictures | Delete the run and ask for it again |
| *The installation holds no elevation over that area* | The prepared elevation does not reach there | An administrator can build it |
| *It took longer than this installation allows* | Too many cells for this server | Use a larger cell |
| Long straight parallel lines | An even slope or a flat floor | Nothing is wrong; do not read them as streams |
| A river stops at a road or a bridge | The elevation holds the road as a dam | Fill shallow hollows, or all of them |

Related: [Terrain](terrain.md) · [Surface features](surface-features.md) ·
[Cave potential](cave-potential.md) · [Karst analyses](karst-analyses.md)

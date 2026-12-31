# Map Authoring Guide

How to make a battle map for Threa, for people and AI assistants. Read it before drawing a map, so
maps come out the same way whoever makes them and in any genre: **fantasy, cyberpunk or sci-fi**.

It covers the files that are imported. How the map works in play is [BATTLE_MAP.md](BATTLE_MAP.md);
how the import reads a file is its "Foundry VTT scene JSON". If this guide and the code disagree, the
code is right: fix the guide.

Sections marked **Proposed** describe data the import doesn't read yet.

## What to Deliver

Two files with the same base name, chosen **together** in the import on the GM's Maps page:

| File | What |
|------|------|
| `<name>.json` | A Foundry VTT scene: grid, walls, doors, lights, darkness, regions |
| `<name>.png` (or `.webp`, `.jpg`) | The art |

Use the Foundry scene, not Universal VTT (`.dd2vtt`): it also carries walls that are seen over, locked
and secret doors, separate bright and dim radii, cones, flicker and regions. Make a `.dd2vtt` only for
another VTT.

Name files in lowercase with hyphens: place, then variant (`ruined-shrine-night`, `noodle-bar-raid`,
`cargo-deck-emergency-power`). A variant of a map is its own pair of files.

## Grid and Image

| Setting | Value |
|---------|-------|
| Grid | Square, **100 px** a square; the image is a whole number of squares |
| Scale | **1.5 m** a square: `grid: { type: 1, size: 100, distance: 1.5, units: "m" }` |
| Padding and offsets | `padding: 0`, no background offset, so a wall's pixel is the image's pixel |
| Limits | 8192 px a side (81 squares at 100 px) and 30 MB; go down to 70 px a square for a larger map |

- **Don't paint a grid.** Threa draws its own.
- For a large open place (a hangar, a landing field, a street chase) 3 m a square is fine. Say so in the
  hand-over.
- With `units: "m"`, light radii are in **meters**.
- Size the map for movement: 4 m is free, 9 m a sprint, 25 m a full-round sprint. For gunfights, leave some
  sight lines of 25 m or more and put cover every 4 to 9 m.
- Corridors and doors people fight through are at least one full square wide. Put walls on grid lines
  where the art allows, so tokens stand clear of them.

## Art

- Top-down, with no perspective and one light direction.
- **Paint the time of day into the art.** Threa shows the image at full brightness whatever the ambient light
  is; fog hides what players can't see. A night scene needs night art.
- **Don't paint the light a source casts.** Threa draws the glow. Paint the source itself (flames, a neon tube, a
  lit screen) and at most a small halo. Then a light can be switched off in play.
- If a light looks lit in the art, give it a light in the scene. If it has none, paint it dark.
- Don't hide an obstacle: a wall or outline under a tree canopy, an awning or a catwalk needs to show in the art, or
  be left out of the walls.
- No secrets in the art: no secret doors, trap marks or room labels.
- Original work only: no real brands, logos or characters, including on cyberpunk signs.

## Walls and Doors

Pick a preset by **what the thing does**, not by what it is called. The values are Foundry's.

| Preset | `move` | `sight` | `light` | Other | In Threa |
|--------|--------|---------|---------|-------|----------|
| **Solid** | 20 | 20 | 20 | | Wall |
| **See-over** | 20 | 10 | 10 | | Limited: seen and lit past one, not two |
| **Barrier** | 20 | 0 | 0 | | Window: stops movement only |
| **Frosted** | 20 | 20 | 0 | | Frosted window: light passes, sight doesn't |
| **Curtain** | 0 | 20 | 20 | | Hides what's behind it; walked through |
| **Door** | 20 | 20 | 20 | `door: 1`, `ds` 0 closed, 1 open, 2 locked | Door |
| **Secret door** | 20 | 20 | 20 | `door: 2` | Secret door |
| **One-way glass** | | | | Two walls on the same line: a Barrier, and `move: 0, sight: 20, light: 0` with `dir` 1 or 2 | Seen through from one side |

A one-way wall with `dir: 1` stops what comes from its left, looking from its first point to its second. Drawn from
the top of the map to the bottom, it is seen through from the west and not from the east.

### How to draw them

- Take the walls from the shapes the art was drawn with, not by eye afterwards.
- One line down the middle of a wall. Join corners exactly.
- End a wall at the door frame, and make the door its own wall between the frames. A gate or arch with no door is a gap.
- **Freestanding objects taller than a person** (a pillar, a server rack): a closed **See-over** outline. The
  object is seen, and what is behind it is not.
- **Objects to shoot over** (a desk, a crate, a car's hood): a closed **Barrier** outline.
- A tree is a small outline of its trunk, not its canopy.
- Leave out what a character steps over, and anything smaller than about half a square.
- A deep river, a chasm or a drop is a region, not a wall, unless nobody could cross it.

### What to use where

| Preset | Fantasy | Cyberpunk | Sci-fi |
|--------|---------|-----------|--------|
| Solid | Stone or timber wall, cliff | Building wall, shipping container, closed roller shutter | Hull, bulkhead |
| See-over | Pillar, statue, trunk, big boulder, broken wall | Vending machine, server rack, van, support column | Reactor column, cargo stack, cryo pod, large console |
| Barrier | Parapet, altar, cart, fallen column | Car, barricade, bar counter, railing, storefront glass | Viewport, clear force field, railing, low console |
| Frosted | Stained glass, paper screen | Frosted office glass, privacy glass | Opaque energy field, medbay screen |
| Curtain | Tapestry, waterfall, thick foliage | Strip curtain, solid hologram ad, beaded doorway | Hologram, decorative field |
| Door | Door, portcullis, gate | Door, elevator, keycard door (locked) | Airlock, blast door, hatch (often locked) |
| Secret door | Bookcase, moving stone | Hidden panel, smuggler's hatch | Maintenance panel, vent |
| One-way glass | Scrying mirror | Interrogation mirror, tinted window | Observation deck |

- **Elevator**: its doors are Doors; the car is a region.
- **Airlock**: two Doors with a square or more between them.
- **Force field that can be switched off**: a Door, so the GM can open it. It then stops sight and light while it is
  up. If it has to be clear, use a Barrier, which the GM removes.
- **Vent or crawlspace**: Solid along both sides and a secret door at each end.
- **Portcullis or barred door**: import it as a Door, then the GM sets Sight and Light to none.

## Light

### Darkness

Set `environment.darknessLevel`. Threa's ambient light is 1 minus it. Set `globalLight.enabled` to `false` when it is
Dim or Dark.

| `darknessLevel` | Level | Fantasy | Cyberpunk | Sci-fi |
|-----------------|-------|---------|-----------|--------|
| 0 | Bright | Day | Day, lit office or mall | Ship or station on normal power |
| 0.6 | Dim | Dusk, bright moonlight | Street at night under city glow, club | Night cycle, low power |
| 0.9 | Dark | Night, unlit cave | Blackout, sewer, abandoned block | Power out, derelict, night side of a moon |

0 to 0.25 is Bright and up to 0.75 is Dim, so a small change inside a band changes nothing in the rules.
In the Dark, a character without special senses sees only what a light reaches and 1.5 m around itself.

### Lights

`bright` and `dim` in meters. These are starting points: fit them to the room.

| Source | Bright | Dim | Color | Other |
|--------|--------|-----|-------|-------|
| Candle | 1.5 | 3 | `#ffb45a` | Flicker |
| Torch, brazier | 6 | 12 | `#ff9a3c` | Flicker |
| Campfire | 6 | 12 | `#ff9329` | Flicker |
| Magic crystal, rune | 3 | 6 | `#6fe0d0` | |
| Street light | 6 | 12 | `#ffd9a0` | |
| Neon sign | 3 | 7.5 | `#ff2fa0`, `#20e0ff` | Flicker if faulty |
| Screen, terminal, vending machine | 1.5 | 4.5 | `#7fd0ff` | Cone, `angle: 120` |
| Headlight, spotlight | 12 | 24 | `#f4f7ff` | Cone, `angle: 45` |
| Ceiling panel | 6 | 9 | `#eef4ff` | |
| Emergency light | 3 | 6 | `#ff3b30` | |
| Reactor, engine glow | 6 | 12 | `#5fb8ff` | |

- `config: { bright, dim, angle, color }`; `walls: true`, so walls stop the light; `hidden: true` starts it off.
- **Flicker**: `animation: { type: "torch" }`. Only `torch` and `flame` flicker in Threa. Other animations are ignored.
- **Cone direction**: `rotation` 0 points **down**, 90 left, 180 up, 270 right.
- Put a light a little to the side of a wall it should shine from, not on the line.
- Don't light every sign. In a lit street, a few colored lights and Dim ambient light read better than twenty.
- A light a character carries is the character's, not the map's.
- Darkness sources (`negative`) are left out. Magical darkness is a region the GM sets.

## Regions

A region is an area with a meaning: difficult ground, a hazard, a way out. The import brings its **name and
shapes** (rectangle, circle, ellipse, polygon), and the terrain Foundry marks with a Modify Movement Cost
behavior: walking above 1 is difficult ground, and a `null` cost is impassable ground, which nobody can walk
into but everyone sees and shoots across (a chasm, lava, open space). The GM then sets the rest: notice TV,
triggers, and any terrain the file doesn't mark.

- **The name is for the GM to read**: "Rubble, south breach", "Coolant leak", "Elevator to level 12". The
  import never takes meaning from a name, so renaming a region breaks nothing.
- One region for one meaning. Draw each shape simply. A bridge over difficult or impassable ground is its own
  region over it, marked clear (below): it opens a way across, so draw it from firm ground to firm ground.
- Use impassable ground, not walls, for what stops only movement.
- Players never see regions. Paint in the art what characters would see.

| Use | Fantasy | Cyberpunk | Sci-fi |
|-----|---------|-----------|--------|
| Difficult ground | Rubble, shallow water, thick brush | Trash, dense crowd, debris | Wreckage, ice, damaged gravity plating |
| Hazard or trap | Pit, spikes, fire | Live cable, tripwire, turret arc, toxic spill | Hull breach, radiation, plasma vent |
| Detection | Alarm ward | Camera view, motion sensor | Scanner field, motion tracker |
| Way out | Stairs, portal | Elevator, manhole, subway stairs | Hatch, turbolift, docking tube |

### Several levels

One pair of files for each level, with the same grid and place, so stairs and shafts line up. Give the region on
each level the other's name ("Stairs down to crypt"). The GM links them with a trigger that moves the token.

## Marking Meaning in the File

**Partly built.** The import reads Foundry's Modify Movement Cost behavior (item 1). Of `flags.threa` (item 2) it
reads a region's `terrain`, and its `effect`, `damage` and `notes`, which it shows to the GM on the "Set up regions"
screen; the other keys are still proposed. Files may carry them already: they do no harm, and a later import can read them.

1. **Use Foundry's own data where it exists.** Difficult ground is Foundry's Modify Movement Cost behavior on
   the region ([#445](https://github.com/rockfordlhotka/Threa/issues/445)). The import reads its `walk`
   cost, and only walking counts: several behaviors multiply, a cost above 1 makes the ground difficult,
   and a `null` cost makes it impassable. Don't cut dry ground out with a hole: holes are left out, so draw
   the ground around it as several shapes, or put a clear region over it.

   ```json
   { "name": "Modify Movement Cost", "type": "modifyMovementCost",
     "system": { "difficulties": { "walk": 2, "fly": 1, "swim": 1, "burrow": 1 } }, "disabled": false }
   ```
2. **For the rest, use `flags.threa`** on the scene, wall, light or region. The keys are the names Threa's own map uses:

| On | Key | Value |
|----|-----|-------|
| Scene | `version` | `1` |
| Region | `terrain` | `"clear"` (read by the import): a bridge, a way over difficult or impassable ground. Its only value: difficult and impassable are Foundry's own |
| Region | `darkness` | `true`: magical darkness |
| Region | `noticeTV` | Number: what a Search has to beat to find it |
| Region | `effect` | The **name** of an effect template to put on whoever enters: see below |
| Region | `damage` | Damage to whoever enters: see below |
| Region | `notes` | Text for the GM, shown on the "Set up regions" screen |
| Wall | `isObject` | `true`: an object's outline, which can give cover |
| Wall | `cover` | `"half"` or `"threeQuarters"` |
| Wall | `noticeTV` | Number, for a secret door |
| Wall | `door` | `"shutter"`: a shuttered window |
| Light | `name` | The GM's name for it |

```json
{ "name": "Turret arc", "flags": { "threa": { "noticeTV": 10, "notes": "Fires on anyone without a badge" } } }
```

Add a key only for something Threa's map already has. Never put meaning in a region's name ("difficult: mud").

### Naming an effect

`effect` is a suggestion for the GM, who confirms it on the map's setup page ("Set up regions", offered when an
import brought regions). Nothing takes effect without that.

```json
{ "name": "Coolant leak", "flags": { "threa": { "effect": "Poisoned", "notes": "Until the valve is shut" } } }
```

- Use the template's **name**, never its id: ids differ between databases. Case doesn't matter.
- **Prefer a built-in name.** These come with Threa and suit a trap or hazard:

| Name | What it does | Fantasy | Cyberpunk | Sci-fi |
|------|--------------|---------|-----------|--------|
| `Poisoned` | FAT and VIT damage each round, 5 rounds | Poison gas, venomous spores | Toxic spill, nerve gas | Coolant leak, bad air |
| `Stunned` | -4 AS, 1 round | Thunder rune | Live cable, stun mine | Stun field, power surge |
| `Blinded` | -6 AS, 3 rounds | Sunburst glyph | Flash mine, strobe | Arc flash, unshielded glare |
| `Weakened` | STR -2, 5 rounds | Draining curse | Sedative gas | Radiation, suppression field |

- A GM can edit or add templates (GM menu: Effect Templates), so ask for the table's own names when they matter. A
  copy of the starter spells' templates (`Terror`, `Cloud kill`, ...) may be there too, but a GM can delete those.
- **Don't invent a name** and expect it to work. If nothing fits, leave `effect` out and say what should happen in
  `notes`; the GM picks or makes a template.
- One effect a region, with or without `damage`. For an alarm, a door that shuts or a fall to another level, use
  `notes`.
- Say in the hand-over which regions name an effect or damage.

### Suggesting damage

`damage` is a suggestion too, confirmed the same way:

```json
{ "name": "Spike pit", "flags": { "threa": { "damage": { "sv": 4, "type": "Piercing", "location": "LeftLeg" } } } }
```

- `sv`: a whole number from 1 to 30. Without one the rest is ignored.
- `type`: `Bashing` (when left out), `Cutting`, `Piercing`, `Projectile` or `Energy`.
- `location`: `Torso` (when left out), `Head`, `LeftArm`, `RightArm`, `LeftLeg` or `RightLeg`.
- Case doesn't matter. The GM is asked to pick when a type or location isn't one of these.

## What the GM Sets After Importing

The import can't bring these, so list the ones that matter in the hand-over:

- **Cover on low objects.** Imported walls aren't object outlines, so a Barrier or one See-over wall gives no cover
  by itself. For automatic cover, make it an object outline and set its cover. A re-import keeps this.
- Terrain the file doesn't mark (the import reads Foundry's Modify Movement Cost and `flags.threa.terrain`),
  notice TVs and triggers on regions, including any effect the file names.
- Shuttered windows.
- Fog, smoke or rain (the scene's visibility).
- Tokens and hidden enemies.

## Checks Before Handing Over

1. The image is the size the scene says (`width` and `height`), in whole squares, with no painted grid.
2. Draw the walls over the art and look: corners meet, gaps are where the art shows them, nothing invisible blocks.
3. Every way through is open: each entrance, door and crossing, and every room can be reached.
4. Every solid wall blocks: nothing leaks at corners or door frames.
5. Each light is on its source, and nothing looks lit without one.
6. Run the file through `FoundryScene.ParseAsync` and `ApplyTo` when the code is at hand, and test movement and
   sight with `MapGeometry`. If that can't be done, say so.

The hand-over says: the two files, the size and scale, the light level, the counts the import message should show,
what the GM still has to set, and anything not tested. The import message counts Barriers as "windows".

## Example

A cyberpunk alley at night: a back door that is locked, a car to hide behind, a neon sign and a trash-strewn
stretch.

```json
{
  "name": "Noodle Bar Alley - Night",
  "width": 2400, "height": 1600, "padding": 0,
  "background": { "src": "noodle-bar-alley-night.png" },
  "grid": { "type": 1, "size": 100, "distance": 1.5, "units": "m" },
  "environment": { "darknessLevel": 0.6, "globalLight": { "enabled": false } },
  "walls": [
    { "c": [0, 500, 900, 500], "move": 20, "sight": 20, "light": 20, "dir": 0, "door": 0, "ds": 0 },
    { "c": [900, 500, 1000, 500], "move": 20, "sight": 20, "light": 20, "dir": 0, "door": 1, "ds": 2 },
    { "c": [1000, 500, 2400, 500], "move": 20, "sight": 20, "light": 20, "dir": 0, "door": 0, "ds": 0 },
    { "c": [1400, 900, 1700, 900], "move": 20, "sight": 0, "light": 0, "dir": 0, "door": 0, "ds": 0,
      "flags": { "threa": { "isObject": true, "cover": "half" } } }
  ],
  "lights": [
    { "x": 950, "y": 530, "rotation": 0, "walls": true, "hidden": false,
      "config": { "bright": 3, "dim": 7.5, "angle": 360, "color": "#ff2fa0" } }
  ],
  "regions": [
    { "name": "Trash and broken crates",
      "shapes": [ { "type": "rectangle", "x": 300, "y": 700, "width": 500, "height": 300, "rotation": 0 } ] }
  ],
  "flags": { "threa": { "version": 1 } }
}
```

The car is shown with one side to keep this short; a real one is a closed outline.

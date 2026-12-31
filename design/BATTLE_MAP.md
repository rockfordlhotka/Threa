# Battle Map

**Status: being built, one stage at a time** (see [Stages](#stages) for what is done). Points
marked **Decided** are Rocky's; those marked **Open**, and the [Rules gaps](#rules-gaps), need his
answer before the stage that depends on them.

A two-dimensional surface for a table: the GM loads a map image, places tokens for characters, NPCs
and things, and the game knows where everything is. From positions the game works out distance and
range, line of sight, cover, and movement, and feeds them into the combat that already exists. The
GM hides and reveals parts of the map; each player sees only what their character can see.

## Principles

1. **The map states facts; the rules decide what they mean.** The map answers "how far", "can A see
   B", "what is between them", "how far has A moved this round". Turning those into an AV or TV
   modifier stays in the existing rules code (`RangeModifiers`, `AttackChoices`, `DefenseChoices`).
2. **The server is the authority.** Positions, walls, visibility and triggers are computed in
   GameMechanics, in C#, once. The browser draws what it is sent. A player's browser is never sent
   anything the character can't see (hidden tokens, GM layers, secret doors, trap regions).
3. **The GM stays in charge**, as with NPC proposals and round phases: the map fills in and warns;
   the GM can override a range or cover, move any token anywhere, and confirms triggers by default.
4. **The map is optional.** A table without an active scene plays exactly as it does today.
5. **Conform to existing formats on the way in and out**, with an internal model that is a superset
   of them (see [Formats](#formats)).

## What exists today

| Area | Today | With a map |
|------|-------|-----------|
| Range | The attacker picks a `RangeCategory` (`AttackChoices.Range`, medium by default) | Filled in from the distance and the weapon's Short Range |
| Cover, posture | The defender declares `Cover`, `IsMoving`, `IsProne`, `IsCrouching` (`DefenseChoices`) | Cover and moving are filled in; prone and crouching are token states that fill them in (stage 21) |
| Attacker moving | `AttackChoices.IsMoving` (-2 AV), declared | Filled in from movement this round |
| Movement | MOVEMENT.md rules; `Movement`, `SprintResolver` are test-only, nothing on the live path charges for a sprint | Measured per round; sprint paid through `CombatService` |
| NPC hidden | `Character.VisibleToPlayers`, `NpcVisibilitySetter` | The same flag hides the token |
| Area effects | Caller lists the targets (`AreaEffectResolver`, suppression: "the GM applies that SV to the targets in the area") | A template on the map lists who is in the area |
| Locations | `SpellLocation` / `LocationEffect`: named, narrative (magic isn't wired up) | A location can be a region on the map |
| Push to pages | `InMemoryMessageBus` (Rx), pages reload on `CharacterUpdateMessage` etc. | A `MapUpdateMessage` stream per table |
| Images | `Images` table holds strings; characters carry an `ImageUrl` | Map images need real binary storage (below) |
| Client script | `theme.js` only; no JS build | One canvas module (below) |

There are no rules yet for light and darkness (COMBAT_SYSTEM.md only names Range 10 "maximum
visibility", and the Darkness and Fog Cloud spells "limit vision"). See [Rules gaps](#rules-gaps).

## Formats

There is one real interchange format for battle maps, and one data model worth mirroring.

### Universal VTT (import first, export later)

`.dd2vtt` (Dungeondraft, Dungeon Alchemist), `.uvtt` (Arkenforge), `.df2vtt` (DungeonFog): the
same format under three extensions, one JSON file holding the image and its geometry
([spec](https://arkenforge.com/universal-vtt-files/)). Imported natively by Roll20 (since July
2026), Fantasy Grounds Unity, MapTool and Let's Role (`.dd2vtt`), and by the standard modules for
Foundry (Universal Battlemap Importer) and Owlbear Rodeo. It is the format to conform to.

Reading it, as the existing importers do:

- All coordinates are in grid squares; pixels are `(point - map_origin) * pixels_per_grid`.
- Colors are 8 hex digits, alpha first (`AARRGGBB`), no `#`.
- `image` is base64 PNG or WebP (sometimes JPEG: sniff the bytes).
- Don't gate on `format` (0.2 and later are in use; the spec names no current value). Ignore
  unknown keys (tools add their own).
- A closed portal is a door; an open one is treated as a window (blocks movement, not sight or
  light: the file has no light setting for a portal). No importer uses `freestanding`.
- Every section but the image and `resolution` may be missing or empty. **Inkarnate** (Rocky's
  main map tool) added `.dd2vtt` export on 2026-11-27 (Base, Creator and Studio plans) with "your
  map image and wall data"; its announcement says nothing of doors or lights. A real export
  (Chirfa level 1, 2026-12-06) has `"format": 1`, a 40 × 40 grid at 100 px, a 4000 × 4000 WebP
  (6 MB), `ambient_light` `ffffffff`, and **empty** `line_of_sight`, `objects_line_of_sight`,
  `portals` and `lights`: walls are there only if they were drawn in Inkarnate. So for Rocky's
  maps the import gives the image and an exact grid, and Threa's own wall, door and light editor
  is the main way geometry gets made, not a fallback. An import into an existing map **merges**:
  re-importing a newer export replaces the image and the imported walls and keeps what was added
  in Threa (doors, lights, regions, layers).

| Universal VTT | Meaning | Threa |
|---------------|---------|-------|
| `resolution.map_size`, `pixels_per_grid`, `map_origin` | Size in grid squares; image scale | The map's grid; coordinates are kept in grid squares, as the file has them |
| `image` | Base64 image | A stored map image |
| `line_of_sight` | Polylines, in grid squares | Walls: block movement, sight and light |
| `objects_line_of_sight` | Outlines of objects (pillars, furniture) | Walls flagged as objects: block sight and light; GM chooses whether they also block movement or count as low cover |
| `portals` (`bounds`, `closed`, `freestanding`) | Doors and windows | Doors, with open/closed state |
| `lights` (`position`, `range`, `intensity`, `color`, `shadows`) | Light sources | Lights |
| `environment.ambient_light`, `baked_lighting` | Scene darkness; whether lights are already painted in | Ambient light; baked lighting means lights light the scene for vision but aren't drawn again |

The file has no tokens, regions, layers or hidden flags: those are added in Threa.

**Built (stage 4, the importer):** `UniversalVtt.ParseAsync` reads a file (up to 48 MB; unknown
keys ignored; a data-URL image accepted) and `UniversalVtt.ApplyTo` puts it on a map's document;
`MapImportService.ImportAsync` (game masters; their own map, or any for an administrator) uploads
the image through `MapImageService` (same checks) and saves the map in one unit of work. The GM's
Maps page imports a file as a new map (named from the box, else the file name); a map's setup page
imports one into that map. Decisions:

- The map origin is taken off every point, so the image's top-left is the grid's corner (offset 0)
  and the background is placed at (0, 0) at the image's own size over `pixels_per_grid`.
- Walls and lights from a file are marked `Imported`. Importing into a map replaces the image, the
  grid and the imported walls, doors, lights and regions; walls drawn in Threa, regions not marked
  `Imported` (a Foundry scene's are), notes, layers and the meters per square are kept. A re-imported wall with the same two ends as an imported one keeps its
  id and what the GM set on it (door kind and state, Move/Sight/Light, direction, cover): the GM's
  edits win over the file's for that wall.
- `line_of_sight` → walls (Normal for everything); `objects_line_of_sight` → object walls (Normal for
  everything, no cover: the GM changes them in the editor); a closed portal → a closed door; an
  open portal → a window (Move Normal, Sight None, Light None: the file has no light setting for a
  portal). Walls go on a Walls layer and lights on a Lights layer, made when the file has any.
- A light's one `range` becomes dim out to the range and bright out to half of it; its color loses
  the alpha (`#RRGGBB`); `shadows: false` → not blocked by walls. `intensity` is ignored.
- `ambient_light` (AARRGGBB) → ambient level = the color's luminance × its alpha (`ffffffff` is 1).
- Rocky's Inkarnate export (Chirfa level 1) imports as the image and a 40 × 40 grid at 100 px, with
  no walls; the importer says so ("draw them in Threa").

### Foundry VTT scene JSON (import second)

Foundry's scene export is the richest widely used description of walls, doors, lights and regions.
It isn't an open standard, but its concepts are what GMs and map packs assume, so the internal
model follows it where Universal VTT is silent:

- A wall restricts **movement, sight, light and sound separately** (`move`, `sight`, `light`,
  `sound`): sight, light and sound are none 0 / limited 10 / normal 20 (plus proximity 30 and
  distance 40, read as normal); movement is none or normal only. A wall can be one-way (`dir`);
  `door` is none 0 / door 1 / secret 2 and `ds` closed 0 / open 1 / locked 2. Coordinates (`c`)
  are pixels, converted with the scene's `grid.size`.
- A "limited" sight wall (Foundry's terrain wall) is seen over once: Threa's low cover.
- **Regions** (v12 on) have shapes (rectangle, circle, ellipse, polygon; more in v14), react to
  events (`tokenEnter`, `tokenExit`, `tokenTurnStart`/`End`, `tokenRoundStart`/`End`, ...) and
  carry behaviors (teleport, modify movement cost, adjust darkness, pause; apply an effect in
  v14). Threa's regions and triggers use the same vocabulary.

A scene is exported from Foundry's UI (right-click, Export Data); Dungeon Alchemist also writes
this JSON. It references its image by path (the imported level's `background.src`, else
`background.src` in v10-v13, else `img` in v9) and does not carry it, so the GM picks the `.json`
and the image file together, or one `.zip` holding the scenes and their images. Only geometry,
doors, lights, region shapes and a region's Modify Movement Cost behavior are imported; other
Foundry behaviors, tokens and module data are ignored (reported in an import summary).
Foundry v14 is current; only ONE of its `levels` is imported: the one `initialLevel` names, else
the first. What is on every level (a wall, light or region whose `levels` is empty or missing) comes
in; what is only on the other levels is left out and reported in the import summary.

**Built (Foundry import):** `FoundryScene.ParseAsync` reads a scene export (v9 to v14; trailing
commas allowed; unknown keys ignored; a property that is missing, null or of the wrong kind is left
out, never thrown) and `FoundryScene.ApplyTo` puts it on a map's document;
`MapImportService.ImportFoundryAsync` uploads the image the GM picks with the file and saves in one
unit of work. The GM's Maps page and a map's setup page import a scene chosen together with its
image file, or a zip of them.

Decisions:

- Everything in the file is scene pixels on a canvas with `padding` (default 0.25, clamped 0..0.5)
  around the scene: `padX = ceil(padding × width × (1 / size)) × size`, `sceneX = padX - shiftX`, and
  the same for the height. Foundry multiplies by the inverse of the grid size instead of dividing and
  the two differ by one square in floating point (width 4200 at size 150 and padding 0.25 pads
  1200 px, eight squares, not 1050); the import does it Foundry's way. Hex scenes are padded
  differently in newer Foundry versions and that is not confirmed. Threa's map starts on the first
  grid line inside the image, or the corner just outside it when that is at most half a square away
  (`OX = shift mod size`, made negative when past half a square); the image is placed at
  (-OX / size, -OY / size) at the scene's size in squares.
- The shift's sign is the same in every version: `shiftX`/`shiftY` (v9 and v14), else
  `background.offsetX`/`offsetY` (v10-v13), else 0.
- The image may have another resolution than the scene: the grid scales with it
  (`PixelsPerSquare = size × imageWidth / width`).
- Walls: move 0 blocks nothing; sight and light 0 is none, 10 limited, 20 and the proximity 30/40
  solid (the proximity ones are counted as "seen through from close by"); a wall that restricts
  nothing is sound-only and left out; a wall with movement but no sight is a window: it blocks
  movement but not sight, and its light restriction stays what the file says. Door
  kind and state come across; zero-length walls are left out.
- Lights: radii are in the scene's distance units (squares = value / grid distance); dim is never
  smaller than bright; a negative light or one with luminosity below 0 is a darkness source, left
  out and counted; a cone's rotation turns Foundry's down-pointing 0 into Threa's up-pointing one;
  torch and flame animations flicker; a hidden light is off. A re-import keeps on a light its id,
  name, place, cone, on/off, flicker and layer, but its radii, its color and whether walls block it
  come from the file again (as with Universal VTT).
- Regions: each shape that isn't a hole becomes one region named from the Foundry region's name
  ("Name", "Name (2)", ...); a rectangle turns about its anchor (v14) or its center, an ellipse
  with different radii is a 32-corner polygon; a shape the map refuses is left out and counted. A
  shape that crosses the map's edge is cut off there (a circle whose middle is off the map becomes a
  polygon, so every region's middle is on the map), and one that never reaches the map is left out
  and counted. A re-import replaces imported regions and keeps what the GM set on the one it
  replaces, as for walls and lights. A Modify Movement Cost behavior makes the region difficult
  terrain when its `walk` cost is above 1 (walking is what counts; several behaviors multiply), and a
  `null` cost makes it impassable. A region with `flags.threa.terrain: "clear"` is clear ground whatever its
  behaviors say; that is the key's only value, and any other is ignored and counted in the message. On a re-import the file's terrain stands, unless the GM changed it in Threa (`TerrainSetByGm`), which
  is kept and counted in the message. A hole is left out, so the ground inside it is the same as the
  region's; the message says so.
- Meters per square come from the scene's distance and units for a new map (ft ×0.3, m ×1, yd
  ×0.9, mi ×1500, km ×1000; a result outside 0.1..1000 keeps the default); an existing map keeps
  its own. Ambient light is 1 - darkness; a re-import keeps the map's, and so does an
  import into a map where the GM set one. "Lighting is painted into the
  image" is left as it is, and the import message says so when it hides the lights.
- As with Universal VTT, a wall that was imported before keeps its settings from Threa even where the
  file has changed; the import message counts those.
- Left out and reported: the Foundry behaviors the import doesn't read (another type, disabled or
  malformed), tokens, tiles, drawings, notes and sounds; a scene's global light being off is
  reported while the map's ambient light is above 0.5.

**Built (region setup, issue #448):** after an import that brought regions the map's setup page offers "Set up
regions" (`RegionSetupPanel`, under the import message, and reachable later): a row for each region with what the
file says about it, its terrain, what it does to a character (nothing, an effect template, damage, or both), when,
and whether the GM is asked first (the default). Rows can be selected and given the same settings together.

- What the file says is kept on the region (`MapRegionDto.File`): its terrain, the names of Foundry's behaviors the
  import didn't read, and `flags.threa`'s `effect`, `damage` and `notes` (MAP_AUTHORING.md). It does nothing by itself.
- A region waiting to be set up that does nothing yet opens filled in with the file's suggestion, marked as such;
  Save is the confirmation, so one press takes every suggestion shown. An effect is found by its **name**, whatever its case
  (`RegionSetupEffects`): with none or several of that name the row says so and the GM picks. A row that still needs
  a choice isn't saved and keeps waiting.
- `MapRegionSetup` (the map's owner or an administrator) saves the rows as ordinary triggers in one unit of work: when an
  effect template or a region is gone by then, nothing is saved and the message says which. A region has at most one trigger
  the screen shows; one with several, or with a message, a move, a door and so on, is left to the region editor (only
  its terrain is changed here).
- Saving a region here, or in the region editor, marks it set up (`File.SetUp`). A re-import keeps that and the
  region's triggers while the shape is the same and the file says the same about it, so the screen lists only new and changed regions
  the second time ("Show regions already set up" lists all). Closing the screen changes nothing.
- The GM's word is the last one (Rocky 2026-12-28): what a file suggests, damage included, can be changed or taken off
  on the screen before saving and in the region editor afterwards, and a re-import keeps either. When the file suggests
  something else by then, the row shows the file's new values beside what the GM set; a suggestion the GM took off
  isn't filled in again (`MapRegionFileDto.Declined`).
- A scene already at a table isn't changed: it has its own regions.

**Built (Foundry zip):** `FoundryZip` copies the picked zip to a temporary file (at most 100 MB,
counting the bytes) and reads it entry by entry as streams, never extracting to a path; a corrupt
zip or entry, an encrypted entry, a nested archive, more than 1000 entries, a scene `.json` over
the map file limit or the `.json` files over 100 MB together are refused with a message for the GM.
Directories, `__MACOSX`, `..` and hidden segments are ignored and `\` reads as `/`. Every `.json`
that parses as a scene is listed in path order with its display name (the scene's name, else the
file name without its extension) and its image: the entry the scene names (when several
share the name, the one whose folders agree most with the scene's path, then the one in its own folder), else the zip's only image unless another scene names it, else
the reason it has none (an image error, like a scene that can't be used, is
listed and only reported when that scene is picked; a scene naming
no image in a zip without one imports without one, as the loose `.json` does). `MapImportService.OpenFoundryZipAsync`
opens it (staff only) and `ImportFoundryZipAsync` imports one scene through the same path as the
two loose files, so the map is the same. One scene in the zip imports at once; several are picked
from a list (`FoundryScenePicker`), the page keeping the open zip until one is imported, the pick
is canceled or another file is picked. A zip holding a `module.json` says Foundry modules aren't
supported; one holding a Universal VTT file says to unzip it and import it on its own; one holding
no scene says so. `MapImportFiles.Choose` takes the `.zip` alone.

### Not formats

Roll20 has no export. Fantasy Grounds and MapTool have their own campaign files that nobody uses
for exchange. Maps made for those tools are reached through Universal VTT or as a plain image. A
plain image (PNG, JPEG, WebP) with a grid the GM lines up by hand is always supported.

Let's Role caps an import at 16 MB, 500 walls, 250 lights and 200 doors, a useful sign of what
real maps hold; Threa's own limits should be well above that.

## Model

### Coordinates and scale

- Positions are continuous (`double`), in **grid squares** from the map's top-left, as Universal
  VTT has them. A map has `MetersPerSquare` (default 1.5, the usual 5 ft square). Everything the
  rules see is in meters.
- The grid is a drawing and snapping aid: square, or none. Hex is left for later (neither import
  format's common maps need it).
- Tokens have an `Elevation` in meters from the start (flying, a balcony), used in distance only.
  Multi-level maps are separate scenes joined by teleport regions (stairs), not levels in one scene.

### Map (the GM's library)

A reusable map, owned by a GM: `Maps` table, one JSON document per row plus its images.

```
Map
  Id, OwnerPlayerId, Name, Version
  Grid        { Kind: Square|None, WidthSquares, HeightSquares, PixelsPerSquare, OffsetX/Y, MetersPerSquare }
  AmbientLight (0 dark .. 1 daylight), BakedLighting
  Layers[]    { Id, Name, Kind, VisibleToPlayers, Order }
  Images[]    { Id, LayerId, ImageId, X, Y, Width, Height, Rotation }      // background and overlays
  Walls[]     { Id, LayerId, A, B, Move, Sight, Light, Direction, Door, IsObject, Cover }
  Lights[]    { Id, LayerId, Position, BrightRadius, DimRadius, Color, Angle, Rotation, BlockedByWalls, On }
  Regions[]   { Id, LayerId, Name, Shape (polygon|circle|rect), Triggers[], Terrain, Notes }
  Notes[]     { Id, LayerId, Position, Text }                               // GM pins
```

- `Move`/`Sight`/`Light`: `None`, `Limited`, `Normal`. `Door`: `None`, `Door`, `Secret`.
  `Cover`: what an object wall gives a target behind it (`None`, `Half`, `ThreeQuarters`).
- Everything belongs to a layer.

### Layers

| Kind | Holds | Players |
|------|-------|---------|
| Background | The map image | Always (under fog) |
| Overlay | Extra art: a roof, a collapsed bridge, the room behind the secret door | When the layer is visible |
| Objects | Item and prop tokens | When visible |
| Tokens | Characters and NPCs | When seen |
| Walls, Lights, Regions | Geometry | Never drawn; their effect is |
| GM | Notes, pins, anything | Never sent |

The GM adds as many Overlay / Objects / GM layers as needed and names them ("Ambush", "Secret
room", "After the explosion"). **Reveal** is flipping a layer's `VisibleToPlayers`: its art, tokens,
walls, lights and regions come into (or go out of) play together. A roof layer that hides a
building, then is hidden when the party enters, is the same mechanism in reverse. Single elements
can also be hidden on their own.

**Built (stage 6): the layer list, reveal, object tokens and GM notes.**

- **What a hidden layer means** is decided in one place, `MapLayers` (`GameMechanics/Map/MapLayers.cs`).
  An **Overlay** or **Objects** layer is *in play* while it is visible to players: revealing it brings
  its art, object tokens, walls, lights and regions into play together, hiding it takes them out.
  Out of play counts for **everybody**, not only players (the geometry is one): its walls block no
  one's movement, sight, light, door reach or line of sight and cover in attacks, its lights light
  nothing, its regions don't count (their terrain; stage 9's triggers read
  `MapLayers.RegionsInPlay`), its object tokens aren't sent to players and its art is neither sent
  nor downloadable. The GM still sees it all, faded (walls at 35 %, art at 45 % in a violet frame,
  tokens as hidden ones). The structural layers (Background, Tokens, Walls, Lights, Regions) and
  **GM** layers are always in play; their `VisibleToPlayers` only says whether players are drawn their
  art (the Walls layer stays "never drawn; its effect is"). A GM layer is never shown to players (art,
  notes, objects, doors on it), but what is on it works (a trap region, an invisible wall). Something
  on no layer, or on a layer the document doesn't have, is in play (documents from before stage 6).
- Applied through the existing choke points, so later stages get it for free:
  `MapWallMapping.ToGeometry(doc)` (the walls in play: `TokenMover`/`MapMoves`, `MapQueries`,
  `SceneVisibility`), `MapLightField.For` (the lights in play), `MapMovement.DifficultRegions`,
  `DoorSetter` (a door on a hidden or GM layer is "no longer there" for players; reach ignores walls
  out of play), `SceneView` (art, doors, object tokens: `SceneView.PlayersSee(token, doc)`; the one-argument
  overload judges the token alone) and `AccessChecks.CanReadMapImageAsync` (`MapLayers.ArtShownToPlayers`).
- **The layer list** (`MapLayerChanges`, pure; `MapLayerEditor` on a library map, its owner or an
  administrator; `SceneLayerEditor` on any of a table's scenes, the table's GM; a `MapLayerChange` is
  sent, never a document; `MapUpdateKind.LayersChanged`): add Overlay, Objects and GM layers (up to 50;
  **a new layer starts hidden from players**: the GM prepares it, then reveals it), rename any, move
  any up or down the drawing order, delete only those added (with the art, walls, lights, regions and
  notes on it, and on a scene its object tokens). Only Overlay and Objects layers are revealed and
  hidden; a GM layer is refused ("never shown to players").
- **Reveal at the table**: `LayerRevealer` (the table's GM, the active scene). Region triggers (stage 9)
  call `SceneLayerReveal.SetVisibleAsync(sceneDal, sceneId, layerId, visible)` inside their unit of work
  (no authorization there: the trigger's caller has been authorized) and publish
  `SceneLayerReveal.Message(tableId, sceneId)`. A reveal saves the scene's document, so its version
  moves and vision is computed again. A trigger can only name an overlay or object layer (the region
  editor drops any other; one stored before that fails and the GM is told "That layer can't be
  revealed or hidden"), and deleting a layer clears the triggers that named it, its doors or its
  regions (`MapUpdateKind.RegionsChanged` too).
- **Pictures** on Overlay, Objects and GM layers (`AddImage`, `UpdateImage`, `RemoveImage`; up to 200
  placements): an image the GM may put on a map (`CanUseMapImageAsync`), at its own size (pixels over the
  map's pixels per square) unless sized; position, size, rotation and layer change; the background stays
  the setup page's. `SceneView.Overlays` (a player only art players are drawn; the GM every piece,
  marked) is drawn over the background and under the lights and fog (a player's unexplored art is under
  the fog, as the background is).
- **New walls on a chosen layer**: `MapWallChanges.AddLine(doc, points, kind, layerId)` and the editors'
  overloads with a layer id (a layer that takes walls: Walls, Overlay, Objects, GM; otherwise the Walls
  layer). The rubble of "After the explosion" is drawn on that layer and blocks only once it's revealed.
  `MapWallInfo.InPlay` marks the GM's view of a wall out of play.
- **Object tokens** (migration 14: `SceneTokens.LayerId`, `ItemTemplateId`, `Light` as JSON: radii in
  squares and a color; a token's own image is indexed in `MapImageUses` with its scene, so players may
  download it while they may see the token). `ObjectTokenEditor` (the table's GM): place one on the
  active scene, or change one on any of the table's scenes: name (the item's by default), picture,
  size (0.2-20 m), layer (an Objects or GM layer; by default the first Objects layer in play, an
  "Objects" layer, visible, made if there is none: an ambush prepared on a hidden layer isn't where loot
  goes), `Hidden`, light. Moved and removed as any token (`TokenMover`, `TokenRemover`; players never move
  objects). Players see one that isn't hidden, whose layer is in play and not a GM layer, when their
  characters see it (vision, as for any token).
- **A token's light** (a torch on the floor) lights as a document light does (all round, stopped by
  walls that stop light) where the token is, while players may see the token (a hidden torch, or one on a
  hidden layer, lights nothing): `MapLightField.For(doc, walls, tokens)`; moving it relights (the lit
  tokens are in `SceneVisibility`'s geometry key). Carried lights on character tokens (a torch in hand) and
  lights from items and effects are stage 14's ("Lighting"); the GM sets the radii here.
- **GM notes** (`AddNote`, `UpdateNote`, `DeleteNote`; up to 500, 2000 characters) are always on a GM
  layer (the one chosen, else the first, a "GM notes" layer made if missing). `SceneView.Notes` and
  `SceneView.Layers` are filled only for the GM's own view: not the agent's, not view-as, never a
  player's (a layer's name, "Ambush", gives things away).
- Client: a **Layers** tool on the GM table's map (`MapLayerPanel`: the list top first with Shown /
  Hidden toggles, add, rename, move, delete with a confirm; "New walls, pictures and objects go on";
  "Click on the map to": pick and drag, add a note, place a picture (uploaded there), objects
  (`ObjectTokenPanel`: a new object from an item or a plain marker with a picture, hidden, light;
  those on the scene listed with Show/Hide, change, remove)); "Draw on layer" with the wall tool. The
  library map's setup page has the same Layers tool without objects (`LibraryMapView.Layers`,
  `Overlays`, `Notes`). `threa-map.js`: `setOverlays`, `setNotes`, `setLayerOptions`, the `layer-edit`
  tool (`OverlayMoved`/`OverlayClicked`, `NoteMoved`/`NoteClicked`, `PlaceAt`), walls out of play faded.
- Known limits: a picture is moved by dragging and sized or turned with numbers; a wall's layer can't
  be changed once drawn (delete and redraw it on the layer); there is no light editor yet (stage 12; document
  lights still come from imports); an object token is drawn as a disc like a character's.
- Questions for Rocky: should a hidden layer's walls also not block the GM's NPCs (they don't now: out
  of play is for everybody, and stage 10's NPC sight will follow it)? New layers start hidden: right?
  A hidden torch lights nothing (otherwise its light would give it away): right? *Answered (Rocky
  2026-12-07): no, a hidden token's light shows (its glow, not the token), unless magical darkness
  swallows it: "Lighting", Hidden carriers (stage 14). A torch on a hidden layer is still out of play.*

### Scene (a map in play at a table)

Activating a map at a table makes a **scene**: a snapshot of the map's document plus live state.
Editing the library map later doesn't change a running scene; the GM edits the scene directly
(same editor). A table has many scenes and one **active** scene (`GameTable.ActiveSceneId`).

| Table | Row | Why its own row |
|-------|-----|-----------------|
| `Scenes` | The snapshot, layer visibility, door states, trigger state, `Version` | GM edits; concurrency as tables have it |
| `SceneTokens` | One per token | Moves are frequent single-row writes; no whole-scene save, no conflicts between two players moving |
| `SceneExploration` | One per scene and character | What that character has seen (fog memory) and where it last saw each token |
| `MapImages` | Binary image, content type, hash | See below |

### Tokens

```
Token
  Id, SceneId, LayerId, Kind: Character | Object
  CharacterId?            // PCs and NPCs are both Characters (IsNpc)
  ItemTemplateId?, Name, ImageId?    // Object tokens: loot, a torch on the floor, a barricade
  X, Y, Elevation, Rotation   // Rotation: facing, turned by hand (stage 13); aims carried cones
  SizeMeters              // footprint diameter as set: an object's size, or the GM's size for a
                          // character token; 0 = not set: its species' size (stage 20), 1 m for an object
  Hidden                  // Object tokens; a Character token follows Character.VisibleToPlayers
  Light?                  // an Object token's light: radii, color, cone (stage 12); a character's
                          // lights come from its effects and items (stage 14), not stored here
  MovedThisRound          // meters, for the movement rules (stage 8)
  RoundSprint             // the sprint taken this round: none, sprint, full round (stage 8)
  Posture                 // a character token: Standing, Crouching or Prone (stage 21)
```

- A character has at most one token per scene. Joining a table doesn't place one; the GM places
  the party (a "place party here" tool) or drags from the character panels (built in stage 23).
- Token art is the character's `ImageUrl` (portrait in a ring) unless a top-down image is set; a
  portrait from another site is drawn from a stored copy (stage 23: "Built (stage 23)").
- Vision (how far, in what light) belongs to the character, not the token: see Rules gaps.
- A character token's footprint is its species' size unless the GM sized that token (Rocky 2026-12-08,
  "Decisions on #293": Tiny 0.5 m, Small 0.75 m, Medium 1 m, Large 2 m, Huge 3 m).

**Built (stage 20): token size.**

- **The species' size**: `Species.Size` (`Threa.Dal/Dto/Species.cs`, the name of a `TargetSize` in the species'
  JSON document; null or anything that isn't a size's name reads as Normal) is read by `SpeciesSizes.Parse`
  (`GameMechanics/Reference/SpeciesSizes.cs`; names only, any case, "Medium" for Normal, `TryParseName`: never a number
  or "+1", which `Enum.TryParse` would take; it also has the footprints, `FootprintMeters`, from the `GameRules`
  footprint constants, the names people read, `Name`, the picker text, `Describe`, and the constant lists the NPC
  agent's tool descriptions use, `NameList`/`FootprintList`/`TvList`, which a test holds to the rules). It is the live targeted path's `TargetSize` (`GameMechanics/Combat/RangeModifiers.cs`, the one
  `TargetingDefenderData.Size` uses), not the older one in `ActionRequestBuilder.cs`. Staff set it in the species
  editor (`SpeciesEdit.Size`, a select on `/gamemaster/species/{id}`; the species list shows it); `SpeciesInfo.Size`
  carries it. Stage 20's migration stores Normal on every species that has none (all existing ones: Rocky, existing species
  get Normal) and sets character tokens back to "not set" (below).
- **The token's footprint** is read in one place, `MapTokenSize.Meters(token)` (`GameMechanics/Map/MapTokenSize.cs`):
  a stored `SizeMeters` above 0 is the token's own (an object's, or the GM's for a character), else a character token
  takes its species' footprint and an object 1 m. The species' size comes with the token (`SceneTokenCharacterDto.SpeciesSize`,
  read in `SceneDal`'s token SQL from the character's species row), so nothing loads characters for it. Every reader
  goes through it: `MapQueries.Footprint` (distances edge to edge, melee reach, cover, the targeting facts, a move's
  end not on another token, the NPC agent's facts and pathfinding into reach), `SceneVisibility` (whether a token is
  seen, and its cache key, so a size change is seen again), `SceneFog` (last-seen markers), `MapWallCommands` (a token
  at a door), and `SceneTokenInfo.SizeMeters` (the canvas and area templates, `MapTemplate.TokensIn`). A species' size
  changed in the editor reaches every token of that species on its next read (nothing is copied onto tokens), and the
  save (`SpeciesEdit`, in one unit of work) publishes `TokensChanged`, after the commit, for each scene with a token of
  a character of that species (`ISceneDal.GetScenesWithSpeciesAsync`), so open maps redraw at once; the view fetched
  again recomputes what is seen (the footprint is part of `SceneVisibility`'s key), so no `VisionChanged` is needed. A
  save that leaves the size as it was stored publishes nothing (a new species' insert is an upsert, so it is compared
  with what was stored under its id, Medium for nothing). Deleting a species publishes the same when it wasn't Medium:
  its characters' tokens fall back to Medium (an unknown species). Not refreshed: a Play page's (or the GM's character modal's)
  loaded `CharacterEdit.SpeciesSize`, which fills in that character's defense, stays the old size until the character
  is loaded again.
- **"Unset" vs. a GM-set 1 m**: a stored `SizeMeters` of **0 is "not set"** (the token follows its species); any size
  the GM gives is at least 0.2 m, so a GM-set 1 m is 1 m whatever the species. `TokenPlacer` places character tokens
  at 0; the migration sets every existing character token to 0 (until now they were all placed at 1 m and nothing
  could size one by hand, so no GM's size is lost). `SceneTokenDto.SizeMeters` defaults to 0.
- **The GM's size**: `TokenSizer` (`GameMechanics/Map/TokenSizer.cs`; the table's GM; a character token on any of the
  table's scenes; objects are refused, they are sized in the object panel with `ObjectTokenEditor`) sets a size,
  kept to 0.2-20 m (`ObjectTokenSpec.MinSizeMeters`/`MaxSizeMeters`, rounded to the millimetre), or null for the
  species' size again (a size that isn't a finite number is refused, `TokenSizer.NotASize`); one `UPDATE` (`ISceneDal.SetTokenSizeAsync`), then `TokensChanged`. On the GM table's map
  panel each character token's badge has a size button (`gm-map-token-size-pick`) that opens a row: the size now
  ("its species' size (Large)" or "sized by you"), a meters box and "Set size", and "Back to species size" when the GM
  sized it. `SceneTokenInfo.SizeSetByGm` and `SpeciesSize` carry what the row shows.
- **The target's size**: `CharacterEdit.SpeciesSize` (loaded from the species when the character is fetched or
  created with its species object, and changed by `UpdateSpeciesModifiers` when the species is; on a save, read from
  the stored species whenever `Species` isn't the species it was read for: a character created without its species
  object, Human by default, or a species set directly; not stored with the character) gives
  `DefenseOptions.Size`, and `DefenseOptions.Build` fills in `TargetingDefenderData.Size` from it unless
  `DefenseChoices.Size` says otherwise. Every defense is built there (the Play page's and the GM's defense panel, the
  NPC agent's `defend`, the passive defense `ExchangePayments` locks in at the end of a round), so the size is filled
  in with a map or without. The defense panel (`TargetingDefenderPanel`) shows a **Size** select with the ranged
  conditions (`defense-size`), starting at the species' size and saying so ("Species size: Large"); the defender or
  the GM can change it. The attacker's read-only copy has no defense options, so it shows the size (and counts it in
  its total) only once the defender's side has sent its data. It counts against ranged attacks only, as built before (`TargetingResolver.ResolveRangedAttack`).
  A GM-sized token doesn't change it (default; for Rocky: the size modifier follows the species, not a token sized
  by hand). The local (no exchange) ranged attack's size select keeps its manual choice; its labels said Tiny -4 ...
  Huge +4 and now give the rule's values (Tiny +2, Small +1, Large -1, Huge -2).
- **NPC agents**: `get_surroundings` gives each token's `SizeMeters` (its footprint) and a character's `Size` (its
  species'), and the NPC's own; `get_npc` gives `Size`; `defend` takes an optional `size` (default the species');
  the agent's attacks get the target's size filled in on the target's defense like anyone's, and the tool
  descriptions say so. A proposal's summary names a non-Medium size against a ranged attack.
- Not done (for Rocky): `TokenPlacer` still spreads a party on neighbouring squares whatever their size, so a Large
  token placed next to another can overlap it until moved; the Halfling and other seeded species stay Medium (no
  size was decided for them).

### Images

Map images are 2-30 MB; the `Images` table's string column isn't for that.

**Decided (Rocky 2026-12-06): image bytes are BLOBs in the database.** A `MapImages` table with a
BLOB column in the same SQLite database, read and written as streams, capped (e.g. 8192 px a
side, 30 MB), keyed by hash so re-imports don't duplicate. One file still backs up and restores
the whole game (`k8s/db-pull.sh`). `IMapImageDal` deals in streams and ids only, so a Postgres
DAL (`bytea` / large objects) would fit behind it unchanged. Images are served by an authorized endpoint
(`GET /maps/images/{id}`: the map's GM, or a member of a table with a scene that uses it) with
long cache headers.

**Built (stage 2):**

- Storage (migration 9): `Maps` (Id, OwnerPlayerId, Name, Json, Version, CreatedAt, UpdatedAt;
  indexed by owner) holds the model above as one JSON document per row (`MapDto`, `MapDocumentDto`
  and the element DTOs in `Threa.Dal/Dto/MapDto.cs`; coordinates and radii in grid squares,
  colors CSS hex). `MapImages` (Id, Hash, ContentType, Width, Height, Length, Data BLOB,
  UploadedByPlayerId, CreatedAt; unique per Hash and uploader). `IMapDal`, `IMapImageDal` (`AddOrGetAsync` by hash and uploader, `OpenReadAsync`
  a stream that holds its connection until disposed; SQLite incremental blob I/O both ways).
- The grid's `OffsetX`/`OffsetY` are **background image pixels** (where the grid's corner falls on
  the image) and `PixelsPerSquare` is the image's scale; the background's placement on the
  Background layer (`Images[]`, in squares) is derived from them on save. A new map has one
  Background layer. `MapEdit` saves over the stored document, so the parts it doesn't carry yet
  (walls, lights, regions, notes, other layers) survive; row version as tables have it.
- Who: `MapEdit`/`MapList` are a game master's (`IsStaffRule` to create and list; fetch, save and
  delete only the owner or an administrator: `MapAccessRule`, `MapEditRule`,
  `AccessChecks.CanManageMap`). A map's background must be an image the GM may see.
- Upload (`MapImageService.UploadAsync`, game masters only): the bytes go to a temporary file while
  they are hashed and counted (refused past 30 MB), the type and size come from the header
  (`MapImageHeader`: PNG IHDR, JPEG SOFn, WebP VP8/VP8L/VP8X; nothing else is accepted; refused past
  8192 px a side), and an image the same GM already uploaded (same SHA-256) isn't stored again.
  Another GM's copy of the same bytes is stored as their own row: an upload is what lets a GM use
  an image, so sharing one row would lock the second GM out.
- The endpoint (`Threa/Services/MapImageEndpoint.cs`) answers 401 signed out, 403 not allowed, 404
  missing; `Cache-Control: private, max-age=31536000, immutable`, ETag = the hash (304 on a match).
  Who may see an image: an administrator, the GM who uploaded it, the owner of a map that places it
  (`AccessChecks.CanReadMapImageAsync`; stage 3 added members of a table with a scene using it).
- Deleting a map keeps its images (another map or, later, a scene may use them). Images no map or
  scene uses (including uploads never saved to a map) are left in the database; a cleanup can
  come later.
- Known costs, fine at today's scale: serving an image keeps a SQLite read open for the whole
  download (WAL checkpoints wait for it). ("A map that places it" scanned every map's JSON until
  stage 3's `MapImageUses` index.) Stage 23 stores characters' portraits from other sites as map images
  too, with who may see them ("Built (stage 23)").
- Pages: Game Master → Maps (`/gamemaster/maps`: create, rename, delete) and the setup page
  (`/gamemaster/maps/{id}`: upload, an SVG grid over the image, pixels per square and offset with
  nudge buttons, size in squares fitted to the image and editable, meters per square, ambient light,
  baked lighting). On a map a file was imported into (`MapEdit.IsImported`, kept as the document's
  `GridFromFile`; an older import is known by its imported walls, lights and regions) the boxes that line
  the grid up (scale, offset, size, Fit to image) wait behind **Adjust grid**, which warns that changing the
  scale or offset moves the image but not what the file placed. They open by themselves for a new image and
  for a value that can't be saved.

## Geometry (GameMechanics/Map)

Pure, static, deterministic code with no I/O, tested like the resolvers. Inputs are segments,
points and circles in meters.

| Query | Result | Used by |
|-------|--------|---------|
| `Distance(a, b)` | Meters between two tokens' **edges** (centers minus half sizes, with elevation) | Range, reach, movement |
| `Visibility(origin, walls, maxRadius)` | The visibility polygon (angular sweep over wall endpoints) | Sight, each light's reach |
| `HasLineOfSight(a, b)` | Whether any part of b's footprint is visible from a | Targeting, token visibility |
| `Exposure(a, b)` | Fraction of sample rays from a to b's footprint that arrive, and which object walls they crossed | Cover |
| `PathBlocked(path, walls)` | First wall or closed door a path crosses; the furthest reachable point | Movement, door bumping |
| `LightAt(point)` | Bright / dim / dark, from ambient light and the lights that reach the point | Vision; lighting rules when they exist |
| `TokensIn(shape)` | Tokens whose footprint overlaps a circle, cone or polygon | Area effects, regions |
| `PathLength(path, regions)` | Meters, and which terrain it crossed | Movement cost |

Scale is small (tens of tokens, hundreds to a few thousand wall segments), so the sweep needs no
spatial index at first.

**Built (stage 1):** `MapGeometry` (the queries above; `LightAt` is `MapLighting`), `MapCover.Suggest`
(exposure to a `CoverType`, with the thresholds), `MapRange.RangeValue` (√meters rounded up) and the
model types (`MapPoint`, `MapFootprint`, `MapWall`, `MapLight`, `MapRegion`, shapes). What it settles:

- A ray stops at the first `Normal` wall, or at the second `Limited` one; two pieces of one wall
  that meet where the ray crosses count once. Movement treats `Limited` as `Normal`.
- An open door restricts nothing (a window is a wall whose `Sight` and `Light` are `None`).
- A one-way wall's sides are seen looking from `A` to `B` on the map (Y down); `Left` restricts
  only what comes from its left.
- A point standing on a wall isn't hidden by it; a ray through a wall's end is stopped (corners
  don't leak).
- Sight and exposure are taken from the middle of the viewer's footprint, to points spread across
  the target's width as the viewer sees it. Walls are taller than anything; elevation counts in
  `Distance` only.
- A token's middle moves: `PathBlocked` stops it `WallStandoff` (5 cm) short of the first wall. A
  token whose middle is exactly on a wall line may step off it either way, so placing tokens
  keeps them off wall lines. A path running along a region's edge isn't in the region.
- Ambient light at 0.75 or more is bright, at 0.25 or more dim. A light is bright out to its
  bright radius and dim out to its dim radius.

## Vision and fog of war

For each player character token, the server computes:

1. **Sight polygon**: `Visibility` from the token against walls and closed doors with `Sight`.
2. **Lit area**: ambient light, plus each light's own visibility polygon (walls with `Light`).
3. **Visible now** = sight polygon ∩ (lit area ∪ whatever the character sees without light).
4. **Explored** = everything ever visible, kept per character in `SceneExploration` as a coarse
   bitmask (a quarter square per bit): cheap to union, bounded in size.
5. **Last seen**: when a token that was visible stops being visible (it moved out of sight, or
   the viewer did), the viewer keeps a marker where it was last seen, with the game time. The
   marker goes when the token is seen again, or when the viewer sees that spot and the token
   isn't there. Kept per character with the exploration.

A player's view is then: visible now (map, visible tokens, open/closed doors); explored (map
dimmed, with last-seen markers drawn as ghosts, no live tokens); the rest black. A token's real
position is sent only while it is in "visible now" and not hidden, so **sneaking works**: an NPC
that slips out of sight is known only by where it was. The same holds the other way round for NPC
agents (`get_surroundings` gives an NPC last-seen positions, not the truth).

**Decided (Rocky 2026-12-06): shared or per-character, the GM switches.** A scene has a
`VisionMode`:

- **Shared** (the default, right outside rounds): every player sees what any player character at
  the table sees, has explored, or last saw.
- **PerCharacter** (for rounds, "when time and details matter", or a split party): each player
  sees only their own character's.

The GM switches at any time from the map toolbar, and Start Combat offers the switch. Exploration
and last-seen are **always recorded per character**; Shared is the union of the party's (the most
recent last-seen wins), so switching either way loses nothing and nothing has to be recomputed.

- The GM sees everything, with fog drawn as a tint, and can **view as** any character.
- The GM can reveal or re-hide areas by hand (a brush), and reset exploration.
- **The background image itself is sent whole.** Fog is drawn over it in the browser, so a player
  who digs in the browser's tools can see the unexplored map art (not tokens, not GM layers, not
  secret-door art on a hidden overlay). Every VTT accepts this; cropping the image server-side per
  player is possible later if it matters.

**Built (stage 5): sight, light, fog and exploration, last-seen markers, shared / per-character, view-as, the fog brush.**

- Geometry (`GameMechanics/Map/MapVision.cs`, pure): a player character's **sight polygon** is
  `MapGeometry.Visibility` from its token's middle against walls that restrict sight (closed doors
  are walls), out to `MapVision.VisionRangeMeters` (100 m: Range 10, "maximum visibility"). **Changed (Rocky
  2026-12-07): no fixed cap**: sight reaches across the whole map, limited only by a scene's visibility ("Visibility").
  `MapLightField` holds the scene's ambient level and each light that is on with the area it lights
  (its own visibility polygon against walls that restrict light, or a circle when it ignores walls,
  cut to its cone; the document's light rotation is "clockwise from up", the geometry's 0 is +X).
  A token is **seen** (`MapVision.Sees`) when a point of its footprint (sampled across it as
  `Exposure` does) is in range, not hidden by a wall, and lit at least Dim, or, in the dark, when its
  footprint comes within `MapVision.SeesWithoutLightMeters` (1.5 m) of the viewer's middle.
- **Darkness is one switch** (Rules gap 1 is decided, GAME_RULES_SPECIFICATION.md "Light and Darkness"; the map applies it in stages 15-16, "Lighting"): `MapVision.Darkness` =
  `DarknessRule.SeeOnlyNearby` (above) or `IgnoreLight` (everything in sight is seen). The map applies
  nothing else to light: attacks in the dark are unchanged. Ambient 0.25 or more is Dim, so most maps
  (ambient 1) are lit everywhere and only walls limit sight.
- Masks (`FogMask`): a bit per cell of half a square (a quarter square), row by row; on a map so big
  the mask would pass 1 Mi cells (128 KiB) the cells double until it fits. "Visible now" for a
  character is the cells whose middle is in its sight polygon and lit (or within its darkness radius),
  filled a row at a time.
- Storage (migration 12): `SceneExploration` (SceneId, CharacterId, Columns, Rows, CellSize, Mask BLOB,
  LastSeen JSON, UpdatedAt; one row per scene and character), `ISceneExplorationDal`; and
  `Scenes.VisionMode` (Shared 0 / PerCharacter 1), a column of its own like the token lock
  (`ISceneDal.SetVisionModeAsync`). Rows go with their scene, table and character, and when a
  character leaves the table (as its tokens do).
- `SceneVisibility` (scoped) over `SceneVisionCache` (a singleton, per scene in memory): computes the
  scene's vision **when a viewer fetches `SceneView` and the scene's state has changed** (any token's
  position, size or visibility, the document's version or a door's state), so only scenes someone
  looks at are computed, and every viewer of the same state shares one computation (a per-scene lock).
  The walls, light field and lit cells are kept until the document changes; a token's sight polygon
  until it moves. Then, in one unit of work, each party character's explored mask is unioned with
  what it sees now and its last-seen records are brought up to date (rows written only when they
  change). It is a service rather than a command because the view's fetch is what triggers it.
  A party token that moved since the last computed state also explores what it saw **on the way**:
  up to `SceneVisibility.PathSamples` (8) points about 2 squares apart along the straight line it
  moved (a player's move, stage 8's metered one too, is checked as that line), up to the first wall
  that stops movement (a GM's move through a wall explores only up to it). Tokens seen on the way
  aren't recorded as seen, and several moves between two computed states count as one line from
  the first place to the last. Deleting a scene or a table drops its entries from the cache
  (`SceneVisionCache.Forget`).
- **Last seen** (`MapVision.UpdateLastSeen`, per character): a token it sees is recorded where it is;
  when it stops being seen, its record becomes a marker where it was last seen, timed with the
  table's game time. The marker goes when the token is seen again, when it leaves the scene or players
  may no longer see it (an NPC hidden again), or when the character **sees the spot again** with the
  token not there: "again" means the spot was out of its sight at some point after the marker was
  made, so a marker made while the character still watches the empty spot (the guard ducked round
  a corner) stays until they look away and back (a decision: see the questions).
- `SceneView` for a viewer: a **player** is sent the tokens their characters see now (in Shared
  mode, any party character's: every player character on the scene and every one with a record of
  it), plus their own tokens, never a token players may not see; the **doors** whose cells they have
  seen (explored or seen now); their `Fog` (`SceneFog`: the explored mask in base64, each eye's sight
  polygon and darkness radius, whether all is lit, otherwise `LitNow`: the cells lit and in an eye's
  sight now, a mask, so nothing about lit places out of sight is sent, and the last-seen markers, the most recent one per token across the party in Shared
  mode, not for tokens shown); and `Lights` (glows) only for the lights whose area meets an eye's
  sight polygon (a corner inside the other, or crossing edges). The **GM** gets everything
  plus the party's fog with `Tint` set (no markers), all the lights and `Party` (the player characters
  on the scene). The table's **agent** keeps the GM-like view without fog (its NPCs see for
  themselves through the MCP tools: "Built (stage 10)"). **View-as**: `SceneView` fetched with a second criterion, a character id or
  `SceneView.ViewAsParty` (0), the GM only (`SceneViewRule`): exactly what that character sees on its
  own (whatever the mode), or the party's view, as a player would get it (hidden NPCs left out).
  `BakedLighting`: the lights light for vision and aren't sent as glows.
- **Attack facts follow sight** (`MapQueries.GetFactsAsync`): for a caller who doesn't see everything
  (a player; not the GM, an administrator or the agent), a target the attacker's character doesn't
  see now (or, with Shared vision, that no party character sees) gets `MapTargetFacts.Unseen`: known,
  `CanSee` false, no distance, range, line of sight or cover ("can't see it"). `MapTargeting.Refusal`
  refuses it ("You can't see Guard."), so the Actions tab's target list and the Play page's map card
  show only that; the GM's facts are the map's, so the GM table's character modal can still allow an
  attack the map refuses. A target the party sees but the attacker doesn't is the map's usual "no
  line of sight".
- Commands (`GameMechanics/Map/VisionCommands.cs`, the table's GM, on the active scene):
  `VisionModeSetter` and `FogEditor` (reveal or hide the cells within a radius of a brush stroke, up to
  50 squares and 2000 points, for one character or `FogEditor.Party`; or reset: forget explored area
  and markers). Both publish `MapUpdateKind.VisionChanged`. What a character sees now always comes
  back on the next view (hiding it is undone at once).
- Client: `threa-map.js` `setVision({ fog, lights })` draws the fog as one texture from an offscreen
  canvas a few pixels a square: the explored mask scaled up smoothly (soft edges), then each eye's
  sight polygon cut out where it is lit (the `LitNow` cells scaled up smoothly, its darkness circle,
  or all of it); black
  where unexplored, 60 % where explored, clear where seen; the GM's tint is 45 % / 18 %; outside the
  grid counts as unexplored. Markers are faded, dashed tokens with the name and "2 rounds ago". Lights
  are radial-gradient glows added onto the art, cut to what they light where walls stop them
  (`SceneLightGlow.Lit`; for a player only the part in their sight, so it outlines no room they can't
  see), a cone light's to its wedge. **Changed (Rocky 2026-12-24):** the glow was a whole circle, so in the
  GM's view and in daylight a light next to a wall seemed to shine through it ("A light on a wall" for one exactly on its line). Nothing animates
  (reduced motion has nothing to stop). Any `TokenMoved` makes a fogged view fetch again, and a
  fogged view never applies the move's coordinates itself (the token may have left sight: where it
  went isn't the player's to know); only the GM's own view moves the token at once. Pings carry a
  point someone chose to show, nothing about tokens. Nothing per mouse move: the brush stroke goes once, when the press
  ends (`FogBrushed`).
- GM controls (`MapView`): "Players see: Shared / Per character" (the GM table), "See as" (GM, the
  party, each player character; on every GM map view; a badge says whose view it is; the wall tools
  are off meanwhile), and the **Fog brush** tool (Reveal / Hide, size in squares, for the party or a
  character, Reset exploration with a confirm). `GmMapPanel` offers per-character vision when the GM
  starts combat (a bar with Per character / Keep shared). The table-facing screen
  (`/table/{id}/map`) starts the GM on the party's view.
- A player's view is black until their character (or, shared, the party) has a token on the scene.
  Stage 23: the GM can show players the whole map instead (no fog, every token the GM hasn't hidden; the
  rules still go by each character's sight): "Built (stage 23)".
- Known limits: a player hears that some token moved (their view fetches again) even when they see
  no change; a light counts as reaching what they see when its area and an eye's sight polygon
  overlap (a corner inside the other, or crossing edges), and its glow's position, radii and colour are
  then sent, but where walls cut it only the part of its lit area they see; lit areas are sent as half-square
  cells (the canvas cuts their outer edge to the glows' circles, so only shadow edges cast inside
  sight are soft, and with baked lighting, which sends no glows, the outer edge too); a light's polygon is cut
  to the straight pieces of its reach, so a point at the very edge of its radius may read as dark.

## Lighting

**Designed (Rocky 2026-12-07): stages 12-16; all built.** The rules are GAME_RULES_SPECIFICATION.md
"Light and Darkness"; this is the map's side. What exists already (stage 5): lights on the document
(radii, color, cone, on/off, blocked by walls or not), lit area as each light's own visibility
polygon cut to its cone, vision as sight ∩ lit, a torch on an object token (all round); stage 12 added
placing and switching lights by hand, cones on object tokens and window kinds; stage 13 facing; stage 14
lights that move with characters; stage 15 magical darkness, invisibility and senses; far sight
(binoculars, spyglasses, scopes, far-sight spells) between stages 15 and 16; stage 16 light in the rules
(modifiers, firing blind, passive defense against the unseen, skills' sight settings, noticing at range).

### One light, wherever it is

A light is the same thing wherever it comes from: a **bright radius**, a **dim radius**, a
**color**, a **cone** (a width in degrees, 360 all round, and a direction), and whether **walls stop
it** (walls and closed doors whose Light restriction stops it, as now). A cosmetic **flicker** for
fire. Sources:

| Source | Where it is | Direction | On / off |
|--------|-------------|-----------|----------|
| **Map light** (a lamp post, a brazier) | On the document, on a layer (as now) | Fixed, set in the editor | The GM's switch; a region trigger |
| **Object token** (a torch on the floor, a lantern on a table) | Moves with the token | The token's rotation | The GM (the token's light) |
| **Carried** (a torch in hand, a flashlight, a glowing character) | Moves with the character's token | Relative to the token's **facing** | The item's toggle, the effect's life |

Radii on the document and on object tokens are in grid squares (as now); a carried light's are in
**meters**, because it belongs to an item or effect, not to a map.

### Placing and switching map lights (stage 12)

- A **Light tool** on the library map's setup page and on the GM table's map: click to place, drag
  to move, a handle to aim a cone; a panel for radii, color, cone width, walls stop it, on/off,
  flicker, layer. Lights change only through `MapLightEditor` (library map) and `SceneLightEditor`
  (scene), sending a change, never a document, as walls do. Imported lights can be changed; a
  re-import still replaces only `Imported` ones.
- **At the table**: `LightSetter` switches a scene light on or off in place (as `DoorSetter` sets a
  door), the table's GM only; publishes a vision change.
- **Region triggers** get "turn a light on / off" (the light, the state), done as the other trigger
  actions are; the table's log doesn't name it (a light can give the map away), the players see its
  effect.
- **Object tokens'** light gets a cone, aimed by the token's rotation.

### Windows (stage 12)

Walls already restrict movement, sight and light separately and can be one-way. Window kinds:

| Kind | Movement | Sight | Light |
|------|----------|-------|-------|
| **Window** (as now) | Blocks | Passes | Passes |
| **Frosted window** | Blocks | Blocks | Passes |
| **Shuttered window** | Blocks | Open: passes; closed: blocks | Open: passes; closed: blocks |

Shutters are opened and closed as doors are (`MapDoorKind.Shutter`, `DoorSetter`, a player within
reach, not while the GM has locked tokens; "locked" bars them); movement is blocked either way
(climbing through is the GM's call). A lit room behind an open window lights the street, and
those outside see in: no rule needed, the geometry does it.

**Built (stage 12): the Light tool, `LightSetter`, the trigger's light, cones on object tokens, frosted and shuttered windows.**

- **One light shape.** `MapLightDto` (the document's) gained `Name` (the GM's own: "Brazier", never sent
  to players) and `Flicker`; an object token's `SceneTokenLightDto` gained `Angle` (the cone, 360 all
  round; a token light stored before reads as 360) and `Flicker`. Both become the geometry's one
  `MapLight` (meters; `Flicker` added, for drawing only) through `MapLightField.ToGeometry`, which is
  what stage 14's carried lights will build too; the glows sent to viewers (`SceneLightGlow`) carry
  `Flicker`. No migration: lights live in the documents' and the tokens' JSON.
- **The Light tool's changes** (`GameMechanics/Map/MapLightCommands.cs`): a `MapLightChange` (Add,
  Update, Move, Aim, Delete) is sent, never a document; `MapLightChanges.Apply` (pure) keeps values in
  bounds (radii 0-100 squares, dim at least bright, `#RRGGBB` or white, a cone 1°-360°, a rotation in
  [0, 360), a position on the map, a name of up to 60 characters; up to 2000 lights).
  `MapLightEditor` (a library map's owner or an administrator) and `SceneLightEditor` (the table's GM,
  any of its scenes) each read, change and save the document in one unit of work with the version it
  read, as the wall editor does. A new light goes on the Lights layer (made if missing, hidden from
  players: lights are never drawn, what they light is), or on the layer the GM picks if it takes lights
  (`MapLayers.HoldsLights`: Lights, Overlay, Objects, GM; a lamp in the secret room lights only once
  the room is revealed). An update never moves a light (a drag's `Move` does), and changes the stored
  on/off and rotation only if the GM changed them in the edit (`OnEditStartedFrom`,
  `RotationEditStartedFrom`, as a wall edit's door state), so an edit picked before the light was
  switched at the table, dragged or aimed doesn't undo it. Deleting a light clears the region triggers that named it
  (as deleting a layer clears those naming its lights). `SceneLightEditor` publishes
  `MapUpdateKind.VisionChanged` (every view fetches again; no new update kind), and `RegionsChanged`
  when it cleared a trigger.
- **Imported lights** can be changed (moved too) and stay `Imported`: a re-import still replaces only
  imported lights, but a file light where the file put an imported one before (`MapLightDto.ImportedAt`,
  the file's position, kept when the GM moves it) keeps that one's id (a trigger names it) and what the
  GM set on it: where it is now, name, cone, rotation, on/off, flicker, layer (`UniversalVtt.ApplyTo`, as
  re-imported walls keep the GM's settings by their ends). The radii, color and walls come from the
  file again; several at one place are matched in the order they were imported, and one imported
  before `ImportedAt` was kept gets it from where it stood when it is first moved. Region triggers that
  named an imported light the file no longer has stop naming it. Shutters are worded as shutters
  wherever the GM reads them: "bar the shutters" in a trigger's prompt, "opened the shutters" in its
  notice, Open / Close / Bar in the door menu.
- **At the table**: `LightSetter` (the table's GM only, the active scene) switches a light on or off
  in place (`ISceneDal.SetLightOnAsync`, `json_set` on that light's `On`, as `DoorSetter` sets a door):
  the document's version stays (an editor holding the scene can still save) and `UpdatedAt` moves, so
  `SceneVisibility` works the light out again. Publishes `VisionChanged`. On a library map the list's
  switch is an ordinary update (scenes made from it start that way).
- **Who gets what**: the GM's own view gets the lights with every setting (`SceneView.MapLights`,
  `MapLightInfo`; not the agent, not view-as, never a player); the setup page's `LibraryMapView.Lights`.
  Everyone else gets only the glows, as before.
- **Region triggers**: `MapRegionTriggerDto.LightId` + `LightOn` ("turn a light on / off"); the region
  editor drops a light that isn't on the document; `RegionTriggers.Describe` says "turn the light
  Brazier on" (its name, else where it is) for the GM's prompt; done in the trigger's run as the door
  is (read and switched in one unit of work, `VisionChanged` when it changed). The table's log never
  names it (the GM's notice says "turned the light on"); the players see what it lights.
- **Object tokens' cones**: `ObjectTokenSpec` gained `LightAngle`, `LightFlicker` and `Rotation`; the
  token's `Rotation` (degrees clockwise from up, stored in [0, 360); `ISceneDal.UpdateTokenAsync` now
  writes it) aims the cone (`MapLightField.TokenLight`), so stage 13's `TokenTurner` turns a lantern
  on the map too. `SceneVisibility`'s lit-tokens key holds a lit token's cone, rotation and flicker:
  turning one relights the scene.
- **Windows**: `WallKind.FrostedWindow` (Move and Sight stopped, Light passes) and
  `WallKind.ShutteredWindow` (`MapDoorKind.Shutter`, geometry `DoorKind.Shutter`: `MapWall.RestrictionFor`
  lets open shutters pass sight and light and still stops movement; closed or barred, a wall). The
  wall editor offers both kinds (`MapWallChanges.DoorOf`, `DoorName`: "Shutters"); a door made shutters
  keeps its state. Players are sent shutters as they are doors (`MapWallList.PlayersGet`, those they
  have seen) and open and close them with `DoorSetter` (within reach, not while the GM has locked
  tokens; "locked" is barred: "The shutters are barred."; only the GM bars them). A move into shutters
  stops with "A wall is in the way." (not "The door is closed": opening them doesn't let anyone
  through), and stage 10's pathfinding never goes through them. A trigger's door action can open,
  close or bar shutters. Frosted windows are never sent to players (the art shows them), as windows.
- **Client**: a **Lights** tool on the GM table's map (`MapView.Lights.cs`) and on the setup page
  (`LibraryMapCanvas.Lights.cs`), with `LightEditorPanel.razor`: the settings a new light gets
  (presets, in squares: Torch 2/4 flickering, Brazier 3/6 flickering, Lantern 3/6, Lamp post 4/8,
  Spotlight 8/16 in a 45° cone; or custom), a click on the map places one; the picked light's name,
  radii, color, cone and where it points, walls stop it, flicker, layer, on; Apply, Delete; the list
  of lights with an on/off switch each (`LightSetter` at the table) and a pencil to pick one.
  `threa-map.js` (`setLights`, `setLightOptions`; drawn only in the `light-edit` tool): a marker per
  light (its color, hollow when off, faded on a layer out of play; the picked one with its dim and
  bright circles or its cone's wedge), a cone's line ends in a handle; dragging a marker moves it
  (`LightMoved`; snapped as the wall tool's points are: to grid corners with snapping on, Shift the other way; but never onto a wall's line: there it stays where it is dropped), dragging a handle aims the cone (`LightAimed`, in
  15° steps, Shift for any angle), a click picks (`LightClicked`), a click on the empty map places
  (`LightPlaced`). Flicker is cosmetic and on the client only: a flickering glow's strength (±14 %) and
  size (±3.5 %) waver with a few unrelated sines; still with `prefers-reduced-motion`. Shutters are drawn
  as a slatted bar over the window's line (closed), leaves swung out from both ends (open), red with a
  dot (barred); a frosted window as a pale line; a click on shutters opens and closes them as on a
  door (the GM's door menu says "Shutters"). The object panel has the cone, where it points and flicker.
- Known limits: the Light tool edits the active scene only (as the wall tool); a light's on/off is
  switched from the list, not by clicking its marker; markers aren't drawn outside the Light tool.
- Questions for Rocky (defaults taken): an imported light the GM changed stays imported (a re-import
  replaces it, keeping the GM's settings and position for the one the file puts in the same place); the preset radii; a move into
  shutters says "A wall is in the way."; only the GM switches map lights (a player's lamp is stage 14's).

### A light on a wall (2026-12-26)

- A light placed exactly on a wall's line lit both sides. It is now a fixture on one side
  (`MapWallLights.OffTheWall`): for vision, glows and the rules it stands a fiftieth of a square off the wall; the stored
  position doesn't change. Document lights and object tokens' lights; a light a character carries still
  lights both sides when they stand astride a wall, as they see both.
- **Which side** (a default, for Rocky to confirm): a cone's is the side it points to. A round light's is the
  more enclosed side, however far it reaches: a lamp on a room's wall lights the room, not the open ground
  or rock outside. Spaces under 0.9 squares deep or 2.5 square squares in all (the inside of a pillar or of
  a thick wall drawn as two lines) don't count, a corridor one square wide does; on an object's outline
  (`IsObject`) it shines outward. It is a guess, and can be wrong between two rooms or on a large pillar drawn
  with plain walls: moving the light a little off the wall chooses. Where the sides are much alike (a free-standing wall) it is the one towards the middle
  of the map: drag the light a little to the other side to change it.
- Doors count as closed in picking the side, and walls on hidden layers count, so opening a door or showing a
  layer never makes a light change sides. A light on
  a door or window that lets light through still lights both sides. At the free end of a wall it lights all round.

### Facing (stage 13)

- A token's **Rotation** is its facing. **Players turn their own character's token, the GM any
  token**, by hand: a handle on the selected token, or keys. `TokenTurner`, free (no action, never
  metered: MOVEMENT.md "Free Positioning"); a move doesn't change facing (a side-step keeps it). Not
  while the GM has locked tokens. NPC agents: `move` takes an optional facing, and a `turn` tool.
- Drawn as a small notch on the token's ring, for every token players see.
- Facing does nothing in the rules; it only aims carried cones (and, since "Far sight", a far sight's cone).

**Built (stage 13): facing.**

- **Storage**: no migration. `SceneTokens.Rotation` (stage 3) is the facing, degrees clockwise from
  up the map (north), 0 to 360: the same way as a bearing and a document light's rotation.
  `ISceneDal.TurnTokenAsync` sets that one column (as `MoveTokenAsync` sets the position); a move never
  writes it, so **a move keeps the facing** (a player's, the GM's, an agent's).
- **`MapFacing`** (`GameMechanics/Map/TokenTurner.cs`) is facing in one place: `Normalize` (to
  [0, 360)), `Of(token)` (a token's facing), `ConeDirection(facing, relative)` (a carried cone's
  direction in the geometry's convention, 0 = +X, so facing north is 270: **stage 14 aims a carried
  light with `ConeDirection(MapFacing.Of(token), light's relative direction)`**), `Parse` (degrees or a
  compass point, for agents) and `Whole`.
- **`TokenTurner`** (`Execute(tableId, tokenId, degrees)`): the same rights as moving
  (`TokenMoveRule`, `AccessChecks.CanMoveTokenAsync`): a player their own character's token, the GM any
  token (an object token's rotation is its light direction, stage 12), the table's agent its NPCs'.
  **Free**: no action, nothing paid, never metered, in combat or out. Refused (a message) while the GM
  has locked tokens, for players and the agent, not the GM (Questions #1); a player turns only on the
  active scene; in combat a character who can't act (dead, passed out: `MapMovement.CannotActReason`) isn't
  turned by its player or agent, as it isn't moved (the GM can). Turning to the way it already faces
  changes and publishes nothing (`Turned` false). Publishes `MapUpdateKind.TokenTurned` (the token and
  its `Rotation`), applied by each view only to a token it was sent, without a fetch (facing changes
  no one's sight); a token that carries a light (`SceneTokenDto.Light`) publishes `TokensChanged`
  instead, so every view fetches its lights again once stage 12's cones follow rotation (that stage adds
  rotation to `SceneVisibility`'s lit-token key).
- **Read**: `SceneTokenInfo.Rotation` for every viewer (the canvas gets `rotation` on each token).
- **Client** (`threa-map.js`, `MapView.Facing.cs`): every character token has a notch (a small
  arrowhead in its ring color) on its ring, pointing the way it faces; object tokens don't (their light
  shows its direction). Clicking a token the viewer may move (`CanMove`: the GM any, a player their own
  while not locked; never on the bare `/table/{id}/map` screen) **selects** it; the selected token gets a
  **turn handle** (a line and a knob out of the ring the way it faces): drag the knob round (whole
  degrees; Shift snaps to 45°), and **Q / E** turn it 45° left / right (Shift+Q / Shift+E: 15°, to the
  next multiple of the step), Escape lets go of it. Q / E were picked as the usual rotate keys in games;
  they act only with a token selected, on a map that's on screen, and not while typing in a field or
  drawing a wall or region. The turn goes to the server once (`TurnToken` on release; keys pressed in a
  row as one turn after 0.3 s), never per mouse move; it's shown at once and put back if refused. A locked
  map takes the handle away (the token can't move, so it can't turn) and gives it back when unlocked.
  The hint under the toolbar says how.
- **NPC agents** (`Threa/Mcp`): **`turn(npcId, facing | toward)`**: degrees or a compass point, or toward
  a character (one it sees; where it last saw one it lost sight of; one it has never seen is refused
  without saying where it is, as `move` does: `NpcMapQueries.PlanTurnAsync`). **Not a proposal**:
  turning is free and does nothing in the rules, so `NpcAgentActions.TurnAsync` runs `TokenTurner` as the
  agent at once (the lock and can't-act refusals apply; the GM sees it on the map and can turn it back).
  **`move` takes an optional `facing`** (`NpcMoveRequest.Facing`): once the move is made the token turns
  and the result says "It faces E (90°)" (left out, the move keeps the facing; since Rocky 2026-12-07 the
  move itself is made at once, not proposed). **`get_surroundings`** gives the NPC's own `Facing` and `FacingCompass` and each character it
  sees `Facing` / `FacingCompass` (null for objects). SKILL.md and the server instructions say so.
- Tests: `MapFacingTests` (`MapFacing`, `TokenTurner` rights, lock, combat free and unmetered,
  can't-act, another table's token, a lit token's update, moves keeping facing, the agent's `turn`,
  `move` with and without a facing, `get_surroundings`' facings).
- Decisions (Rocky to confirm): the agent's `turn` isn't a GM-approved proposal; a character who can't
  act in combat isn't turned by its player or agent; the notch is on character tokens only; Q / E as the
  keys.

### Carried lights: items and effects (stage 14)

- A light is a setting of an **effect** (`EffectState.Light`: radii in meters, color, cone width,
  direction relative to facing, flicker). A **glowing** character is an effect with a light (a spell,
  a GM effect, a template: "Glowing"). The effect form and the item effect dialog get the light
  fields.
- **Items give lights through their item effects**: a torch, lantern or flashlight has a toggleable
  item effect with a light (`IsToggleable`, its `ToggleApCost` the cost of lighting or switching it,
  the GM's per item), on only while the item is **equipped** (in hand, on a belt clip, a helmet lamp);
  unequipping or dropping it ends the effect (ITEM_EFFECTS_SYSTEM.md "Activating Items", as now).
  A dropped lit torch becoming an object token with its light is later.
- A character token's lights are **its character's active effects' lights**, each centered on the
  token, its cone turned by the token's facing. Read with the token (`SceneTokenCharacterDto`, as
  the character's state for movement is), so vision doesn't load characters; part of
  `SceneVisibility`'s state key, so equipping, toggling or an effect ending relights.
- **Fuel**: a light item keeps its remaining burn time (seconds, on the item; its template gives a
  full item's). Turning the light on makes its effect last that long (the effect's expiry, so the
  time system and time skips run it out with no new machinery); turning it off writes back what's
  left. When it runs out the light goes out; a torch is used up, a lantern or flashlight is empty
  until refilled (the GM sets its burn time; batteries as ammunition, `AmmoContainerState`, later).
- **Hidden carriers** (Rocky): a light carried by a token players can't see (a hidden NPC, a hidden
  object token) **still lights**: players see the glow and what it lights, never the token. (A light
  on a layer out of play still lights nothing.)

**Built (stage 14): carried lights from effects and items, hidden carriers' glow, fuel.**

- **The light on an effect**: `EffectLightDto` (`Threa.Dal`: `BrightMeters`, `DimMeters`, `Color`, `Angle`
  (the cone, 360 all round), `Direction` (degrees clockwise from the way the character faces, 0 ahead),
  `Flicker`), stored as the **`Light` key of the effect's behavior state**, whatever its kind:
  `EffectState.Light` (the GM's effect form and templates; a form key, so `ApplyFormSettings` keeps
  behavior tags and other state), `ItemEffectState.Light` (the item effect dialog's ItemEffect kind), or
  set into a template kind's own state (`EffectLights.With`; the behavior states that write themselves back
  each tick, `SpellBuffState`, `PoisonState`, `WoundState`, `DrugState`, `DebuffState`, keep keys they don't
  know in `Extra`, `[JsonExtensionData]`, as `ItemEffectState` does, so the light survives). `EffectLights` (GameMechanics/Effects) reads
  it from any state (`Of`), keeps it in bounds (`Normalize`: radii 0-300 m, dim at least bright,
  `#RRGGBB`, a cone 1°-360°, a direction in [0, 360)), lists a character's active, unexpired lights
  (`On`), and describes it ("light 3/6 m, flickers"; `ItemEffectSummary` adds it). Presets (meters):
  Torch 3/6 flickering, Candle 0.5/1.5, Lantern 4.5/9, Hooded lantern 6/12 in a 90° cone, Flashlight 12/24
  in a 45° cone, Glow 2/4.
- **The effect form and the item effect dialog** get `EffectLightFields` (Shared): "Gives light", a
  preset, radii in meters, color, cone, "Points (° from facing)" for a cone, flickers. The item dialog shows
  it for a worn, carried, used or picked-up item's effect (not an attack's: an attack trigger clears it),
  with a hint to make a worn light switchable; "Make it a plain item effect" keeps the light.
- **The "Glowing" template** (migration 15, `AddGlowingTemplate`: system, Spell Effect, an hour, a 3/6 m
  pale glow), added unless a template of that name exists. Effect templates live only in the database, so a
  migration is how existing databases get it.
- **On the map**: `SceneTokenCharacterDto.Lights` is read with the token (`SceneDal`: the `Light` key of
  each effect in the character's JSON that is active and not expired by its clock, malformed states
  skipped), so vision never loads characters. `CarriedLights` (GameMechanics/Map) turns each into the one
  light shape: `ToMapLight` makes a document light in squares (meters over the map's scale) on the token's
  middle, rotation = facing + the light's direction, and `MapLightField.ToGeometry` makes the geometry's
  light, its cone aimed with `MapFacing.ConeDirection(MapFacing.Of(token), direction)` (`For`; ids
  `{token}:{n}`, never sent: glows carry no ids). `MapLightField.For` takes `TokenLights` (an object
  token's own light and a character token's carried lights). `SceneVisibility`'s lit-tokens key lists
  every token light as the geometry has it (position, radii, color, cone, rotation, flicker), so lighting,
  putting out, moving or turning a carrier relights, and NPC sight (`GetNpcSightAsync`, same light field)
  counts carried lights: an agent's NPC sees a player by her torch.
- **Relighting when a character's lights change**: `CharacterEdit`'s save compares the lights as stored
  with the lights it saves (`EffectLights.On`) and, when they differ, publishes `MapUpdateKind.VisionChanged`
  for each table the character is at, **after the commit** (`IUnitOfWork.AfterCommit`, new: queued on the
  unit, run once it commits, dropped on rollback, at once outside a unit; the interface's default runs it
  at once; `SqliteDatabase` logs an action that throws and runs the rest, never failing the committed unit). So equipping, switching, unequipping, the GM's effect form and an effect running out in round
  or time-skip processing all relight with no caller doing anything. `TokenTurner` publishes
  `TokensChanged` for a token with carried lights too (a hidden carrier's turn names no token).
- **Hidden carriers** (`MapLightField.LightsInPlay`): a character token's lights are in play while its
  character exists (hidden NPCs too); an object token's while its layer is in play (`MapLayers.InPlay`),
  hidden by the GM or not. **Changed from stage 6**: an object token the GM hid used to light nothing; it
  lights now. Players get the glow (`SceneView.Lights`, where its area meets an eye's sight) and the lit
  cells, never the token or a marker.
- **Items**: a light item is a template with a **switchable while-equipped item effect with a light**
  (`IsToggleable`, its `ToggleApCost` the cost of lighting or putting it out, existing mechanics,
  `ItemActivationService`); equipping doesn't light it, unequipping, dropping or handing it over removes
  the effect (`ItemEffectService.OnItemUnequipped`/`OnItemDropped`, as before). **Light items are
  equippable whatever their type** (`EquipmentRules.IsEquippable(template)`: an equippable type, or a
  template with a slot and a while-equipped light effect: a torch can be a Consumable, a lantern or a
  flashlight a Tool), used by `EquipmentService`, the Play inventory and the agent's inventory. The item
  editor's Basic tab offers the slots for an equippable type, for a template with a while-equipped light
  (`ItemTemplateEdit.GivesLightWhenEquipped`), whatever its type, and for one that already has slots; a
  light without a slot gets a hint to pick one.
- **Fuel**: `ItemTemplate.BurnSeconds` (a full item's; the item editor's Basic tab, "Burns for (minutes)",
  `ItemTemplateEdit.BurnMinutes`) and `CharacterItem.BurnSeconds` (what's left while off; null = full;
  `json_set`; since powers stage 2c both are the item's **fuel pool**, `ItemTemplate.Pools`/`CharacterItem.Pools`,
  set with `ICharacterItemDal.SetPoolLevelAsync`, design/POWERS.md "Built (stage 2c)"), at most `ItemFuel.MaxBurnMinutes` (10,000,000
  minutes, so seconds fit an int; the template's a validation rule; a burn time needs a switchable light
  effect on the template, another rule, checked again when an effect changes; the template keeps the
  seconds it was loaded with unless the GM changes the minutes, so a 90 s burn time isn't grown to 2 min
  by an unrelated edit). No migration (both in the JSON). `ItemFuel`
  (GameMechanics/Items): lighting a burning item's light (`ItemActivationService`) sets its effect's
  `ExpiresAtEpochSeconds` to now + what's left ("1 h of burn time" in the log line) and marks it the
  **fuel light** (`"BurnsFuel": true` in its state, `ItemFuel.IsFuelLight`): only that effect burns the item's
  fuel, never another timed light from the item (an On Use flare), so round processing and
  time skips run it out with the existing expiry. An empty one won't light ("is empty: the GM sets its burn
  time", "has burned out"). **Write-back is in `CharacterEdit`'s save** (`ItemFuel.Ended` over
  `EffectList.Removed`, the stored effects removed since the load, as they were, before the effects are
  stored; the writes go through `ItemManagementService.WriteBackFuelAsync`): every way a lit light
  goes (switched off, unequipped, dropped, the GM's removal, running out) writes back what its effect had
  left by the character's clock; one that ran out burned the item out: a consumable (`ItemActivationService.IsUsedUp`:
  a torch) is used up (one from its stack, the next one full; deleted with the last, its other effects, a
  while-carried one, leaving the character with it; an item no longer the character's, handed over while
  lit, only gets the time it had left back, never burnt out through the old owner's save), anything else is
  left at 0. The time system's log says "Alia's Torch burned out" / "Alia's Lantern ran out" (only once
  every character's save succeeded: a rolled-back batch logs none).
- **The GM's burn time**: `ItemPoolSetter` with the fuel pool (GmCharacterCommands, the table's GM; `BurnTimeSetter`
  until powers stage 2c) through `ItemManagementService.SetPoolAsync`/`SetBurnTimeAsync` (its rights checks): sets an item's burn time (more than a full
  one is the GM's call); on a lit one, its light lasts that long from now; 0 burns it out, lit or not (a
  torch used up, one from its stack; a lantern empty). The GM's inventory shows a burning item's time left (a flame by an equipped
  one, "Burn time" in a carried one's menu) and edits it in whole minutes (rounded up, the same way for
  "Full"; worked in seconds, so Set with nothing changed sends nothing). The Play page's
  Activate screen shows each light's burn time left.
- Tests: `MapCarriedLightTests` (meters to squares, cones by facing, the form's and item state's light,
  the summary, a glowing token lighting a dark scene with its glow in squares, a cone turned by
  `TokenTurner`, what `SceneDal` reads, equip/light/put out/unequip relighting, not equipped refused, a
  hidden NPC's glow without its token, a GM-hidden object lighting and a hidden layer's not, NPC sight by a
  carried light, a lantern running out in a time skip, torches used up from a stack, write-back on putting
  out, the GM's burn time, the Glowing template; review round 1: the editor's slots for a light, the burn
  time's cap, a light surviving each rewriting kind's tick, an On Use flare not burning the lantern's fuel,
  a burnt-out torch's other effects going with it, the GM's 0 on an unlit torch using one up, after-commit
  actions that throw).
- Decisions (Rocky to confirm): the light is a key of any effect's state, not a column; meters on effects
  and items, converted at the map's scale; a GM-hidden object token's light now lights (Rocky's
  hidden-carrier rule, which stage 6 didn't have) while a GM-layer object's light, in play, lights as a
  GM-layer document light does; light items are equippable whatever their type; a torch is "used up"
  because it is a consumable (`IsUsedUp`: Consumable, Food, Drink), not by a flag of its own; when a torch
  of a stack burns out, the next one is a full one; fuel is written back in the character's save, so any
  way the light goes counts; the GM can set more than a full item's burn time; the Glowing template is a
  Spell Effect lasting an hour.
- Known limits: the glow of a hidden carrier is sent where it is (the light's own position: players see a
  light moving in the dark, as they would); a lit item handed over keeps the fuel it had left, unlit; the
  Play inventory doesn't show burn time (the Activate screen does); turning a light on still takes the
  toggle's AP only (how long it takes, ACTIONS.md, is issue #309); a dropped lit torch isn't an object
  token (stage 26, Later); batteries as ammunition are stage 26.

### Darkness, invisibility and senses (stage 15)

- **Magical darkness** comes from a **region** (a region property, as terrain is) or an **effect**
  with a darkness radius (moves with its creature, or centered on a token by a spell). Inside it the
  light level is Dark whatever lights reach it, a light inside it is swallowed (no glow sent), and it
  **blocks sight through it**: for viewers outside, its edge stops sight as a wall that blocks sight
  and light (not movement) does. A viewer inside sees nothing (only senses what is within 1.5 m, as
  in the dark). Senses don't pierce it unless the effect says so.
- **Invisibility** is an effect: the token is never seen by vision (players aren't sent it; NPC sight
  doesn't see it) unless a sense sees invisible; it blocks nothing (sight goes through it). A light it
  carries still shows its glow (as a hidden carrier's).
- **Senses** are effect settings (from species, implants, spells, items): low-light vision (Dim counts
  as Bright), darkvision (meters: Dark counts as Dim within it), thermal sight (sees characters in the
  dark as Dim, not detail; every character is warm until a creature flag says otherwise). Vision
  computes each viewer's lit-for-them area with its senses; the GM's view-as shows it.

**Built (stage 15): magical darkness (regions and effects), invisibility, senses, what is only sensed.**

- **The setting on effects**: `EffectVisionDto` (`Threa.Dal`: `DarknessMeters`, `Invisible`, `LowLight`,
  `DarkvisionMeters`, `Thermal`, `SeeInvisible`, `PiercesDarkness`; meters), stored as the **`Vision` key of
  the effect's behavior state** whatever its kind, as stage 14's `Light` is: `EffectState.Vision` (a form
  key: the effect form and templates), `ItemEffectState.Vision` (the item effect dialog), or set into a
  template kind's own state (`EffectVision.With`; the rewriting states keep it in `Extra`). `EffectVision`
  (GameMechanics/Effects) reads (`Of`), bounds (`Normalize`: radii 0-300 m; the piercing flag only with
  darkvision or thermal sight), lists a character's active ones (`On`) and describes them
  (`ItemEffectSummary` adds it). The effect form and the item effect dialog (not an attack's) get
  `EffectVisionFields` (Shared): "Changes sight", presets (Darkness 4.5 m, Invisibility, Low-light vision,
  Darkvision 18 m, Thermal sight, See invisible) or custom, "Its senses see into magical darkness". Items with
  a while-equipped sight effect are equippable whatever their type, as lights are (review round 2:
  `EquipmentRules.ChangesSight`; `ItemTemplateEdit.WornEffectWantsSlot` gives the editor's slots: darkvision
  goggles as Miscellaneous).
- **The cold flag**: `Character.IsCold` / `CharacterEdit.IsCold` (default false: every character is warm),
  on the character's Details tab (for staff only: `CharacterEdit.CanWriteProperty` refuses it to players,
  `CanEditIsCold`) and the NPC template editor; copied to spawned NPCs, new templates and cloned templates.
  Ticking "Changes sight" in the forms starts with nothing set (Custom), not a preset.
- **Templates** (migration 16, `AddSightTemplates`, each unless a template of that name exists, system):
  Darkness (Spell Effect, 10 minutes, 4.5 m), Invisibility and See invisible (Spell Effects, 10 minutes),
  Low-light vision, Darkvision (18 m) and Thermal sight (Buffs, permanent: a species', an implant's).
- **Read with the token**: `SceneTokenCharacterDto.Vision` (each active, unexpired effect's `Vision` key,
  SQL in `SceneDal` as the lights are) and `IsCold`, so vision still never loads characters.
  `MapSenses.Of(token)` puts a viewer's together (the best of each; darkvision and thermal sight that pierce
  darkness kept apart) and `MapTargetTraits.Of(token)` says whether a target is invisible and warm (a
  character not cold; objects never are).
- **Magical darkness** (`MapDarkness`): the zones are the darkness regions in play (`MapRegionDto.Darkness`,
  a region property next to terrain; the region editor's "Magical darkness" checkbox; drawn deep violet on the
  GM's canvas) and a circle round each character token whose effects give a darkness radius (the largest; a
  hidden NPC's too, as its light). Every zone is a polygon in meters (a circle as 32 corners on it), so what
  is inside and where its edge stops sight are one shape. `SceneVisibility` adds the zones' edges to the
  walls sight and light stop at (`MapDarkness.EdgeWalls`: sight and light Normal, movement None, both sides),
  so a viewer outside doesn't see into or past it and one inside doesn't see out; moves, cover and
  pathfinding never see them. `MapLightField` takes the zones: `LevelAt` is Dark inside whatever reaches it,
  a light whose source is inside is swallowed (it lights nothing, so no glow is sent to anyone, a hidden
  carrier's included), `LitCells` leaves the zones' cells out (`MapDarkness.Cells`) and `AllLit` is false
  with any darkness (a lit map gets its `LitNow` cells). A viewer inside sees only what is within 1.5 m
  (the edges hold its sight polygon to the zone, and nothing there is lit). Changing a darkness region
  (draw, change, delete) publishes `VisionChanged` (`SceneRegionEditor`, `MapDarkness.RegionsKey`); a
  darkness effect is a character change (below); the moving circles (token, position, radius) are in the
  geometry key (`DarkTokensKey`), so moving the character moves the darkness.
- **Vision with senses** (`MapVision.See`, returning `MapSighting` Unseen / Sensed / Seen; `Sees` is "not
  Unseen"): an invisible target is Unseen unless the viewer sees invisible (even adjacent, even in light);
  otherwise a point of its footprint in range and clear of walls and darkness edges is **Seen** when lit at
  least Dim (never in magical darkness), within the viewer's darkvision (not in magical darkness), or warm to
  its thermal sight (not in magical darkness); senses that pierce darkness see into it and through its
  edges (checked against the walls without them); within 1.5 m (any part of the footprint, clear of walls and
  darkness edges) it is only **Sensed**. `FillVisible` gives each eye's cells: lit, or within its darkvision
  and not darkness, or (piercing) within its darkvision in the sight polygon without the edges; within 1.5 m;
  and `SeesLit` (the same without the 1.5 m circle). `MapSenses.Perceived` turns a light level into what
  the viewer sees in (low-light: Dim → Bright; darkvision: Dark → Dim in range): for stage 16.
- **Per viewer** (`SceneVisibility.Look`, one method for the party's eyes and an NPC's): each `SceneEye` has
  its `Senses`, `Sees` (seen or sensed: what it is shown), `Sensed` (the subset only sensed: **what stage 16
  needs** for "unseen for the rules"), `SeesLit`, and with piercing senses `PiercingSight` (the polygon
  without the edges, kept per position as `Sight` is; the fog draws it, `DrawnSight`). The state key holds
  each token's traits (invisible, warm) and its character's senses, so a sense, invisibility or the cold flag
  changing makes a new state; the geometry key holds the darkness circles. Cost: the geometry (walls with
  edges, light field, dark and lit cells) is still built once per document / token lights / darkness change
  and shared by every viewer; a viewer's polygons are still cached per position; the extra polygon is
  computed only for a viewer with piercing senses on a scene with darkness; darkvision adds a distance test
  per cell of the polygon fill.
- **What players get**: `SceneFogs` sends `LitNow` as the union of the eyes' `SeesLit` (so darkvision's area
  is drawn as seen; thermal sight shows creatures, not cells) and each eye's `DrawnSight`; `SceneFog.LitWhole`
  holds the part of `LitNow` not lit by a light (all of it when the ambient light lights the scene, else what
  darkvision sees), which the canvas draws whole while it cuts the rest to the glows' circles (review round
  1: a darkvision character with a torch, or a daylit scene with darkness and a lantern, was fogged outside
  the light's circle); glows are sent for lights whose area meets an eye's sight polygon, or (review round 2) its
  piercing polygon where the light comes within the piercing sense's reach (`SceneEye.LightReaches`); the tokens are the
  eyes' `Sees` as before, so an invisible character, or one in or behind darkness, isn't sent; a token shown
  only because it is sensed has `SceneTokenInfo.OnlySensed` (drawn faded). The GM's view marks an invisible
  token (`IsInvisible`: faded on the canvas, "(invisible)" in the token list). View-as uses the character's
  eye, so it shows its senses. Shared vision is the union of the party's eyes, each with its own senses. A
  party member's own token is always in its eye's view, so with Shared vision the party is shown an invisible
  party member (they know where their friend is).
- **Last seen**: the rules are unchanged; a token that turns invisible (or is swallowed by darkness) stops
  being seen, so a marker stays where it was last seen (it vanished there) until it is seen again or the
  viewer looks at the empty spot again.
- **Relighting**: `CharacterEdit`'s save also compares the character's sight settings (`EffectVision.On`) and
  its cold flag before and after, and publishes `VisionChanged` for its tables after the commit, as it does for
  lights: an effect added, ended or run out, goggles equipped, the cold flag set.
- **NPC agents**: NPC sight is the same `Look`, with the NPC's own senses; `get_surroundings` lists only what
  it sees or senses (an invisible character, or one in or behind darkness, isn't there; only where it last saw
  it), `NpcSeenToken.OnlySensed` marks what it only senses; `move`'s "X is there" and `attack`'s "can't see"
  read the same sight. The tool description and SKILL.md say so.
- Tests: `MapDarknessTests` (the zone geometry: sight stopped by the edge, Dark inside, lights swallowed and
  stopped at the edge, a viewer inside; each sense, piercing, invisibility, `Perceived`, darkvision cells,
  merging senses; the setting's round trip, the summary, the templates, `SceneDal` reading it and the cold
  flag; on a scene: a darkness region across a lit room and turned off, a hidden NPC's torch swallowed, a
  viewer inside, a darkness effect moving with its token, an invisible NPC not sent and seen with see
  invisible, an invisible torch-bearer's glow, the marker when he vanishes, darkvision, thermal sight and the
  cold flag relighting, only sensed, the state key, view-as; NPC sight and `get_surroundings`).
- Decisions (Rocky to confirm): one `Vision` key holds darkness, invisibility and the senses (one set of
  fields in the forms) rather than a key each; the darkness edge is a wall for **everything** sight-like, the
  1.5 m sensing too, both ways (a creature just inside a darkness cloud isn't sensed by someone just outside,
  nor the other way): "as a wall does" taken literally; an invisible creature is never shown, even within
  1.5 m (Questions #3 is about the dark, not invisibility); with Shared vision the party is shown an
  invisible party member; thermal sight has no range of its own (warm characters to the scene's visibility, any distance when clear); the piercing flag is
  one per effect, for its darkvision and thermal sight; a character's darkness radius is the largest of its
  effects'; the cold flag is on the character, not the species; the templates' durations (10 minutes for the
  spells, permanent for the senses) and the presets' radii (darkness 4.5 m, darkvision 18 m).
- Known limits: the fog draws a viewer's 1.5 m circle inside its drawn polygon, so a viewer with piercing senses gets that
  circle into darkness drawn clear (it sees there anyway); a light's glow is still sent when its area meets a
  viewer's sight polygon, so a light behind darkness may be sent and covered by the fog; a character's
  darkness circle isn't drawn on the GM's canvas (darkness regions are); low-light vision changes nothing
  that is shown (Dim is already seen): it matters for stage 16's modifiers.

### Light in the rules (stage 16)

- `MapQueries.GetFactsAsync` gives the **light on the target as the attacker sees it** (Bright, Dim,
  Dark, Unseen: senses applied) and the light at each token; `AttackOptions.WithMap` suggests the
  modifier (dim ranged +1 TV, unseen melee +2 TV) as it suggests cover: shown, and the defender or GM
  can change it.
- **Within 1.5 m in the dark** a token is shown to the player (they sense it) but counts as **unseen**
  for the rules (+2 TV in melee).
- **Firing blind** replaces the refusal for an unseen target (`MapTargetFacts.Unseen`): the attacker
  picks a spot (a last-seen marker, a point); a token whose footprint holds it is attacked at +4 TV,
  otherwise the shot misses (the GM's call on what else it could hit).
- **Unseen attackers**: `DefenseOptions` offers only passive defense against an attacker the defender
  doesn't see (map facts from the defender's side).
- **Skill checks**: each skill definition gets a **sight setting** (Not affected, Uses sight, Fine
  visual work; the GM's skill editor; combat skills count as Uses sight). Use Skill and the standard
  skill tiles suggest the light modifier from the light at the character's token; the GM can change
  it. Stealth gets the carrying-a-light penalty from the character's lit lights.
- NPC agents get the same facts and modifiers (`get_surroundings` reports light; `attack` suggests).
- **Noticing at range** (built with "Far sight"): noticing checks add `MapNoticing.ModifierFor` (the
  distance, moved this round, the viewer's far sight toward the target) to the light modifier, and
  `get_surroundings` reports it per token seen.

**Built (stage 16): light in the rules.**

- **The rules in one place** (`GameMechanics/Map/LightRules.cs`, pure; the numbers are `GameRules`':
  `DimRangedAttackTV` 1, `UnseenMeleeAttackTV` 2, `FiringBlindTV` 4, `NoticingDimAS` -2, `NoticingDarkAS` -4,
  `FineWorkDimAS` -1, `FineWorkDarkAS` -4, `StealthDimAS` 1, `StealthDarkAS` 2, `StealthCarryingLightAS` -2).
  `MapSeenLight` (Bright, Dim, Dark, Unseen) is the light on a target as a viewer sees it; `LightRules.Attack`
  gives an attack's TV modifier (`LightModifier`: value and reason), `LightRules.ForCheck` a check's AS
  modifier (`SkillLightSuggestion`, with `CantRead`).
- **What a character sees, for the rules**: `SceneVisibility.GetRulesSightAsync` gives `SceneRulesSight`: the
  character's **own** eye (a party member's from `GetAsync`, an NPC's from `GetNpcSightAsync`; never the party's
  Shared vision: each character attacks, defends and notices with its own sight, Questions #4), the scene's light
  field and walls, its token now. `SightingOf` (Unseen / Sensed / Seen; a player character looking at an NPC the
  GM hid from the players is tested with the same `MapVision.See`), `LightOn` (`MapVision.LightOn`: Unseen unless
  Seen, so only sensed within 1.5 m counts as unseen, Questions #3; else Bright when a point of the footprint clear
  of walls is lit Bright **as the viewer sees it**, `MapSenses.PerceivedToward`: low-light vision, a far sight that
  gathers light; else Dim: dim light, darkvision's dark, thermal sight), `LightAt` (the light at a token as it is),
  `SeesIn` (the light at its own token as it sees in it, darkvision and low-light applied; thermal sight doesn't
  help close work) and `NoticingModifier` (`MapNoticing.ModifierFor` with the token as stored now: its facing aims
  its far sight).
- **Map facts** (`MapQueries.GetFactsAsync`): `MapTargetFacts.TargetLight` (the attacker's own sight; `TargetUnseen`),
  `AttackerLightLevel`, `TargetLightLevel`; `Describe` adds ", dim light" or ", can't see it (only sensed in the dark)".
  It now computes the attacker's sight for every caller (the GM's and the agent's too, so a GM attacking with an
  NPC from the GM table makes that NPC look, as its agent's `attack` does). `CanSee` stays what the caller's side may
  know (a player with Shared vision learns of a target the party sees); `TargetLight` is the attacker's own.
- **The suggestion, as cover** (`MapTargeting.SuggestedLight`, `DefenderLightTV`): from the attack's facts (taken
  when it was built) or its blind spot: ranged dim +1, ranged unseen +4 (firing blind where it is sensed), melee
  unseen +2, struck blind +2. It is the **defender's** side, as cover: `TargetingDefenderData.LightTV` (0 to 4,
  `DefenseChoices.LightTV`, validated), added by `TargetingResolver` to the TV of melee (after the defense) and ranged
  (with cover, moving, prone, size: they stack) attacks, in the breakdown as "+ 1 (light)". The defender panel has a
  **Light** select starting at the suggestion ("The map suggests +1 TV (dim light on the target)"; "changed to"), shown
  for melee and ranged, and its total TV modifier adds it to cover's; the attacker panel shows "Light: +1 TV (...)
  (the defender's side can change it)". A defender who never answered gets it with the passive defense at round end
  (`ExchangePayments.EndOfRoundAsync`); an NPC agent's `defend` takes `light`, default the suggestion.
- **Firing blind** replaces the refusal for an unseen target: `MapTargeting.Refusal` for a target the side doesn't
  see now says "You can't see Guard: fire blind at a spot instead (where you last saw it, or a point on the map)."
  `MapQueries.LastSeenSpotAsync` gives the side's last-seen marker of a token (the character's own or the party's
  with Shared vision; an NPC's own); `MapQueries.PlanBlindAttackAsync(table, attacker, spot)` gives a `MapBlindSpot`:
  the character token whose footprint holds the spot (the nearest middle; any character, a GM-hidden NPC too: it's a
  shot in the dark) with its name, the facts to the spot (distance and range value, melee reach, line of sight to
  the spot; the cover is the target's own), or a refusal (no map, off the map, a wall in the way).
  `AttackOptions.AimBlind` builds the attack (`TargetingAttackerData.BlindSpot`, `FiredBlind`, kept through the panel's
  edits): beyond Extreme or out of reach is refused as for any attack. A token there: the exchange starts against
  it (the attacker's modal says "Firing blind at a spot" and "Whoever is at the spot", not the name); nobody there:
  `ExchangePayments.FireBlindMissAsync` (`TargetedExchange`) makes the attack anyway on the stored attacker in one unit
  of work (ends concentration, pays, ends parry mode, a ranged attack uses its rounds), logs "Alia fires blind with
  the Bow and hits nothing." and tells the GM with a notice in the trigger prompt panel (`TriggerPromptQueue`,
  "...at (12, 4): nothing is there, so the attack misses. Your call what else it could hit."). **Players**: the
  Actions tab's refusal for an unseen target offers "Fire blind at where you last saw Guard" (ranged; "Strike blind"
  for melee) when there is a marker; the Map tab's Area tool, with a circle placed, offers **Fire blind here** at its
  middle (the first ranged weapon, else a melee strike). **The GM table**: the GM sees every token, so an NPC's attack
  on a target it doesn't see goes ahead at the suggested +4 / +2 (the GM's "Allow anyway" still covers the map's
  refusals). **NPC agents**: `attack` with `atX`/`atY` (no target) fires blind; a named target the NPC doesn't see is
  refused with where it last saw it.
- **Unseen attackers**: `DefenseOptions.AgainstUnseenAttacker` (`AttackerUnseen`: `GetAvailable` gives Passive only,
  `Validate` refuses the rest, "You can't see the attacker: passive defense only."), from
  `MapQueries.AttackerUnseenAsync(table, defender, attacker)` (the facts from the defender's side, its own sight). The
  targeting modal reads it for the defender's side (player, GM modal, GM's NPC) and the panel shows the warning and
  disables the active defenses; the agent's `defend` context applies it.
- **Skills' sight setting**: `SkillSight` (Not affected, Uses sight, Fine visual work, **Reading**, **Stealth**) on the
  skill definition (`Skill.Sight`, `SkillDefinitionEdit.Sight`; the GM's skill editor, "Light (sight)", with a hint per
  setting; a combat skill shows "Uses sight", fixed: `SkillSightRules.Effective`). Checks read the definition loaded
  with the character (`SkillSightRules.Of`, by id then name; without definitions the defaults by id and category), so
  characters' copies of their skills aren't changed. `SkillCheckContext.Sight` (`Find`, `ForChip`, `ForAnyone`: the
  standard skill tiles too). **Migration 19** (`AddSkillSight`) sets it on every skill definition that has none, by
  `SkillSightDefaults`; `TestDataSeeder` does the same.
- **Use Skill** (`SkillCheckMode`, the Actions tab, and the standard skill tiles through it): a **Light** card for a
  skill whose setting isn't Not affected: for Uses sight, "What is noticed" (the table's characters; nothing in
  particular: the light here), the AS modifier (a number the GM can change on the GM table; shown to a player) and
  "The map suggests -4 AS (dark)" (`MapQueries.GetCheckLightAsync`: the light at the actor's token as it is and as it
  sees in it, and for a named target the light on it as the actor sees it, its distance and `NoticingRange`; a player
  learns nothing of a target the character doesn't see: Unseen, no distance). `CombatService.UseSkill` takes the
  `LightModifier` (added to the skill AS for the roll; the log line says "Awareness (-4 AS (dark)) AS ..."). Reading in
  the dark: **refused** for players and NPC agents ("It's too dark to read."), a warning the GM may roll past.
- **Stealth**: `LightRules.ForCheck` gives -2 AS while the character carries a lit light (`EffectLights.On`: any active
  effect with a light, items or spells), else +1 / +2 by the light at its token as it is (what others see it in).
- **NPC agents**: `get_surroundings` gives each token's `Light` (as the NPC sees it) and `NoticingModifier` (0 when
  unseen), and the NPC's `LightHere` and `SeesInHere`; `attack` puts the light's modifier in the GM's summary and
  fires blind at `atX`/`atY`; `defend` takes `light` and is passive only against an attacker it doesn't see;
  `use_skill` takes `noticeId` and applies the suggestion (in the GM's proposal; reading in the dark refused). The tool
  descriptions and SKILL.md say so.
- **Skill sight mapping** (`SkillSightDefaults`, migration 19; Rocky to confirm): Uses sight: Awareness, Tracking and
  every Combat skill; Stealth: Hiding, Silent movement; Fine visual work: Lockpick, Traps, Cartography, every Crafting
  skill (Blacksmith, Carving, Chef, Cooking, Electronics, Forgery, Gunsmith, Herbalist, Jeweler, Masonry), every
  Medical skill (First aid, Medical tech / nurse / doctor / surgeon, Nursing, Doctor); Reading: Reading (already
  speak), Reading (don't speak), Writing (already read); everything else Not affected (the other standard skills,
  Knowledge, Social, Movement, Mana and spells, vehicles and piloting, the comp operators, Pickpocket, Intimidation
  counts as Uses sight only because it is a Combat skill).
- Tests: `MapLightRulesTests` (every row of the table for attacks and checks, stealth with a lit light, no map, noticing
  a target with its range, the default mapping, combat skills, `LightOn` with senses and only sensed, passive-only
  options, the light in melee and ranged resolution stacking with cover, firing blind's suggestion; on a scene: dim
  light +1, bright none, low-light vision, a sensed guard +2/+4, an unseen guard refused with firing blind offered, the
  last-seen spot, the blind spot on him / empty / behind a wall / off the map / out of reach, a blind miss paid, logged
  and noticed, the unseen attacker with and without Shared vision, the check light in the dark and with darkvision,
  noticing a far guard still and moving, through binoculars facing him or not, a player naming a guard she doesn't
  see, stealth with a torch, the seeded sight settings, the roll with a light modifier; the agent's surroundings,
  a sensed target at +2, an unseen one refused with where it last saw her, firing blind at an empty spot and at her
  spot, passive-only defense with +4, Awareness in the dark and noticing a far target in dim light), and
  `DalHardeningTests.EnsureSchema_VersionEighteenDatabase_GivesEachSkillItsSightSetting` (migration 19).
- Decisions (Rocky to confirm): **Reading** and **Stealth** are two more values of the one sight setting (not flags of
  their own), so the GM picks one thing per skill; reading in the dark is **refused** (players, agents), the GM's call
  on the GM table; a combat skill always counts as Uses sight (Intimidation too); the carried-light penalty
  **replaces** the dim/dark bonus (the table's "or"); stealth reads the light at the token as it is, noticing and close
  work the light as the actor sees it; noticing an **unseen** target takes -4 and no range modifier (no distance by
  sight; a player learns no distance); the light's TV modifier is the **defender's** side like cover (0-4), for melee too;
  firing blind at a spot with nobody there still costs the action and the rounds; a blind shot hits whoever is there,
  a GM-hidden NPC or a friend included; the light modifier for a Use Skill check is a number only the GM can change.
- **Review round 1**: the GM's skill editor now loads and saves the sight setting (`SkillDefinitionEdit` Fetch/Save),
  and a new skill's setting follows its id and category (`SkillSightDefaults`, now in GameMechanics) until the GM picks
  one; Threa.Admin's `import-skills` gives skills new to the database their default (existing ones keep theirs);
  migration 19 has its own frozen copy of the mapping (`Migration19Sight`), so later changes to the defaults don't
  change what it wrote. Use Skill's picker reads each skill's definition (`SkillCheckContext.For(character, skill)`), as
  the standard tiles and NPC agents do. **Firing blind never tells a player who is at the spot**:
  `MapQueries.PlanBlindAttackAsync` names the target only to a caller who sees every token (the GM, the agent);
  screens fire through the new `BlindAttacks.FireAsync` (only someone who may act for the attacker; it finds the target
  itself, starts the exchange, `CombatContent.OnTargetingStarted` hands it to the page, or misses), and the queued line
  doesn't name the target. The Actions tab's blind miss runs through the character's owner
  (`CharacterSaving.RunCommandAsync`), so no stale copy is saved after it. `MapQueries.AttackerUnseenAsync` works the
  defender's sight out from every token, so an attacker players aren't shown (a GM-hidden NPC) in the dark still
  leaves a player passive defense only. An NPC's blind shot at a token whose character isn't in the table's list is
  made against it, as a player's. An NPC's approved skill check rolls with the light modifier the GM approved; the
  result says when the map suggests another by then.
- **Review round 2**: `PlanBlindAttackAsync` finds who is at the spot before a wall's refusal, so a blind shot the GM
  allows through a wall is still at them (`BlindAttacks`). **Passive-only is enforced at lock-in**:
  `ExchangePayments.LockInDefenseAsync` refuses an active defense against an attacker the defender doesn't see
  (`MapQueries.AttackerUnseenAsync` as the caller, read before the paying unit of work); the defender's confirm waits
  for the sight check to load. A skill with pre-use concentration carries the light's modifier on its deferred roll
  (`SkillUsePayload.LightModifier`/`LightReason`, in the log line when it starts and in the completion roll's). `LastSeenSpotAsync` and
  `PlanBlindAttackAsync` give a caller who doesn't see everything nothing about a token players aren't shown, as
  `GetFactsAsync` does. An NPC's sight for the rules (`GetRulesSightAsync`) is read-only: its agent's last look when the
  state is the same, else worked out without recording, so GM screens and defenses never change what it remembers. Use
  Skill reads the light again before rolling and, when the map's suggestion changed, shows it instead of rolling (the
  GM's own number stays). The defender's light choices are built from `GameRules`.
- Known limits: (fixed after stage 16: a skill's pre-use concentration is now rolled when it completes,
  `CombatService.CompletePreUseSkill` from the time system, with the light's modifier carried on the deferred action; before,
  the time system only reported it ready) an attribute check (Action) has no sight setting; the attacker's panel still shows the defender's
  side read-only with its choices once the exchange is under way (a blind shot's target is named in the result);
  thermal sight counts as Dim for attacks (Rocky's rule: "as Dim") whatever the light; the Map tab's spot is picked
  with the Area tool's circle (no click-to-aim mode); the GM table's NPC attack on a target it doesn't see isn't
  aimed at a spot (the GM knows where it is); the project's CLAUDE.md still describes far sight and the unseen
  refusal as before stage 16.

### Visibility: no fixed sight cap (built with stage 15)

**Decided (Rocky 2026-12-07)**: there is no fixed sight cap (the 100 m of stage 5 is gone); sight reaches
as far as the map does, and walls, closed doors and magical darkness still stop it. A scene may have a
**visibility** (fog, rain, a blizzard, haze, smoke), in meters, set by the GM; then how far a thing is seen
depends on the light on it, "bright light visible the whole way, dim light part way, based on physics":

- **Koschmieder's law**: through haze or fog an object's apparent contrast falls as C = C0·e^(−βd), and the
  visibility V is where full contrast (C0 = 1) falls to the 2 % threshold: β = ln 50 / V ≈ 3.912 / V. A
  brightly lit thing (C0 ≈ 1) is seen out to **V**; a dimly lit one starts at about C0 ≈ 0.2 and reaches the
  threshold at ln(C0 / 0.02) / β ≈ 0.59 V: **0.6 V** (`MapVision.DimVisibilityFraction`).
- **Senses**: darkvision's Dim counts as dim (0.6 V); low-light vision's Dim-made-Bright counts as bright (V);
  thermal sight sees warm characters out to V (heat isn't scattered quite as visible light is; kept simple).
  Sensing within 1.5 m is unaffected.
- **Light sources themselves (Allard's law)**: a lamp is seen through fog farther than what it lights. A
  light that is on is seen as a point of light out to V even when what it lights is past the dim limit, and
  with no visibility set at any distance on a line of sight (Rocky: "a candle is visible from afar").
  Players get the point (not the token carrying it unless that is seen); what is round it stays fogged.
- NPC sight goes through the same code.

**Built**:

- **Storage** (migration 17): `Scenes.VisibilityMeters` (REAL, null: clear), its own column like the vision
  mode (`SceneDto.VisibilityMeters`, `ISceneDal.SetVisibilityAsync`, one field in place).
- **The GM's setting**: `SceneVisibilitySetter` (VisionCommands.cs; the table's GM, the active scene): meters, 0
  or less is clear, kept within 1 m to 100 km to a tenth of a meter (`Clean`), nothing published when
  unchanged, else `VisionChanged`. Presets (`SceneVisibilitySetter.Presets`): Haze 1000 m, Heavy rain 300 m,
  Fog 100 m, Thick fog 40 m, Blizzard 20 m, Smoke 10 m. The GM table's map toolbar has "Visibility" (Clear,
  the presets, Custom with a number and Set) next to "Players see"; every viewer's map shows a "Visibility
  N m" badge (`SceneView.VisibilityMeters`).
- **Geometry**: `MapVision.VisionRangeMeters` is gone. `MapVision.SightRangeMeters(doc, V)` is the bound the
  sight polygon needs: the map's diagonal and a square, or V when less (nothing at all is seen past V, a
  light source included). `MapVision.SeenOutTo(level, V)`: Bright V, Dim 0.6 V, Dark 0, anything when clear.
  `MapLightField.VisibilityMeters` carries V; `MapVision.See` applies it per sample to the light as the
  viewer sees it (`MapSenses.Perceived`; it now keeps darkvision's Dim dim even with low-light vision),
  thermal and piercing senses as above; `FillVisible` takes the Bright cells (`MapLightField.BrightCells`,
  worked out only when there is a visibility) and V, a distance test per cell (the circle intersection);
  `MapLightField.SeesSource` (the source in a sight polygon and within V); `SceneEye.SeesLightSource` tests its
  `Sight` (darkness's edges stop it) and, through darkness, its piercing polygon only within the piercing
  sense's reach (review round 2: not a lamp behind a darkness cloud at any distance). A light with no bright
  radius no longer lights its own point Bright.
- **Caching**: V is in the geometry key (so in the state key): changing it rebuilds the shared geometry once
  (walls, light field, lit, dark and bright cells, the range); sight polygons stay cached per position as
  before.
- **What players get**: with a visibility, a scene is "all lit" for the fog only under bright ambient light
  (the polygon then reaches V, so it is all seen); otherwise the cells are sent. `SceneView.Beacons`
  (`SceneFogs.Beacons`): the lights whose source an eye sees within V where the fog doesn't already show the
  place lit; the canvas draws them over the fog as small points in their color (`drawBeacons`, the `beacons`
  layer above the fog). The GM's own view gets none (it sees everything); view-as gets them.
- **NPC agents**: `get_surroundings` lists `Lights` (`NpcSeenLight`: where, how far, which way) for the
  lights the NPC sees burning (`SceneNpcSight.LightSources`, each with its carrying token kept server-side), not its
  own nor those of tokens it sees (the carrier isn't named: it may be unseen), and its sight of tokens follows V as a player's.
- Tests: `MapVisibilityTests` (the range, no cap in clear air, bright V / dim 0.6 V, each sense, sensing in
  smoke, cells through a visibility with and without low-light vision, light sources in clear air and fog, the
  setter's bounds, publishing and rights, fog hiding the guard, a far lamp in clear air, the beacon in fog
  and its loss beyond V, the NPC's `Lights`).
- Decisions (Rocky to confirm): the visibility's presets and bounds; beacons are drawn even with baked
  lighting (they are points over the fog, not glows); a beacon isn't sent for a light whose place the fog
  already shows lit (its glow is drawn with what it lights); thermal sight limited by V as visible light.

### Far sight (between stages 15 and 16)

**Decided (Rocky 2026-12-07)**: binoculars, a spyglass, a scope and a far-sight spell are **a sense like the
others**, a setting in an effect's `Vision` key. **Remote viewing** (clairvoyance, a scrying sensor, a drone's
camera: seeing from somewhere else) is not this: it is stage 26's (Later). **Distance makes things harder to notice in the
rules** ("like in real life, it is hard to see still things at 200 m, though motion makes a thing easier to see"):
GAME_RULES_SPECIFICATION.md "Noticing at Range".

- **The setting**: a **magnification** (×, how many times nearer things look in the cone), a **cone** (width in
  degrees, 360 all round) and its **direction from facing** (as a carried light's, aimed by `MapFacing`), a **fog
  reach** (× the scene's visibility in the cone), **sees through fog** (the scene's visibility doesn't limit the
  cone; walls and magical darkness still do) and **gathers light** (Dim counts as Bright in the cone: low-light
  vision through it).
- **Vision**: within the cone the viewer's V is multiplied by the fog reach (unlimited when it sees through fog):
  what is lit Bright is seen to it, Dim to 0.6 of it, a light source itself to it; light gathering applies in the
  cone. **In clear air nothing shown changes** (there is no cap); the far sight matters there only for noticing.
  Players' and NPCs' sight alike.
- **Items**: binoculars or a spyglass is a switchable while-equipped item effect with a far sight: raising them is
  the toggle (its `ToggleApCost`, the existing mechanics), lowering them the other way.
- **Noticing at range** (stage 16 wired it into skill checks and `get_surroundings`): -1 AS per doubling of the
  distance past 25 m; a target that moved this round half that, rounded toward 0; far sight divides the distance by
  its magnification when the target is in its cone; added to the light modifiers (noticing -2 dim, -4 dark).
- **Defaults for Rocky to confirm** (proposed 2026-12-07, not objected to): the noticing table (−floor(log2(d / 25))
  past 25 m: under 50 m 0, 50 m −1, 100 m −2, 200 m −3, 400 m −4, 800 m −5; moving: 100 m −1, 200 m −1, 400 m −2,
  800 m −2); the presets: **Binoculars** ×7, 30° cone, fog reach ×1.5; **Spyglass** ×10, 15°, ×1.5; **Scope** ×4, 10°,
  ×1.2; **Far sight** (spell) ×10, all round, sees through fog. With the formula a still person 200 m off through 7×
  binoculars counts as 28.6 m: **0**, not the −1 an earlier message said (the formula rules).

**Built**:

- **The setting on effects**: `EffectVisionDto` gained `FarSightMagnification` (0: none), `FarSightAngle`,
  `FarSightDirection` (degrees from facing), `FarSightFogReach`, `FarSightIgnoresFog` and `FarSightGathersLight`,
  written only when set (an effect without far sight stores none of them); `EffectVision.Normalize` keeps them in
  bounds (magnification and fog reach 1 to `EffectVision.MaxMagnification` 100, a cone of 1° to 360° with 0 all
  round, a direction in [0, 360); no magnification clears the rest), `Describe` says "far sight ×7 in a 30° cone,
  fog reach ×1.5" (`ItemEffectSummary` adds it). The presets (`EffectVision.Presets`, the "Like" list of
  `EffectVisionFields`: Binoculars, Spyglass, Scope, Far sight); a **Far sight** checkbox in the fields (on: as
  binoculars) shows magnification, cone, points (° from facing), fog reach, sees through fog and gathers light. The
  item effect dialog hints that binoculars are usually switchable. No migration for the setting (it is in the
  effects' JSON); far-sight items are equippable whatever their type (stage 15's `EquipmentRules.ChangesSight`).
- **Templates** (migration 18, `AddFarSightTemplates`, each unless a template of that name exists, system):
  Binoculars, Spyglass and Scope (Buffs, until removed: the GM's when no item gives it) and Far sight (Spell Effect,
  10 minutes). Item templates aren't seeded by migration in this repository, so there are no binoculars items: the GM
  makes them (a switchable while-equipped item effect with the preset).
- **Senses**: `MapSenses.FarSight` lists the viewer's far sights as `MapFarSight` cones (magnification, width,
  direction in the geometry's convention from `MapFacing.ConeDirection(facing, direction)`, fog reach: infinity when
  it sees through fog, gathers light); `MapSenses.Of(token)` aims them by the token's facing. `FarSightToward(eye,
  point)` puts together the cones holding a direction (`MapFarSightView`: the most magnification, the farthest
  reach), `MagnificationToward`, `VisibilityToward`, `FarthestVisibility` and `PerceivedToward` (Dim made Bright
  where a cone gathers light, for stage 16). `MapSenses` compares its far sights by value. The vision state key
  holds a far sight only where it changes what is seen (`MapSenses.SightKey(visibility)`, `MapFarSight.ChangesSight`:
  through a scene's visibility a cone that reaches farther, or one that gathers light), a cone with its direction,
  so **turning a far-sighted token in fog makes a new vision state**; in clear air turning it recomputes nobody's
  sight (review round 1). Only a party member's far sight is in the party's state key; an NPC's is in its own look's
  key (`GetNpcSightAsync`), so turning an NPC lookout recomputes only its sight (review round 2). A cached eye's
  `Senses` may therefore hold far sights aimed as they were (or not yet raised) where they change nothing shown:
  noticing reads the token as it stands now (`SceneEye.MagnificationToward(tokenNow, point)`, `MapNoticing`).
- **Vision**: `MapVision.See` uses, per sample point, the visibility and light gathering of a cone holding its
  direction (its early out the farthest reach of any cone). `SceneVisibility.Look` gives each eye its
  `SceneEye.FarSight` cones only through a scene's visibility and only for a far sight that reaches farther or
  gathers light (`MapFarSight.ChangesSightInFog`): each is its sight polygon out to where its visibility reaches
  (`MapVision.SightRangeMeters`; the eye's own polygon when that is no farther), cut to the cone
  (`MapGeometry.Cone`, the cone light's cut, now shared) with its visibility; `MapVision.FillFarSight` adds the lit
  cells in the cones, each by the same view `See` takes toward it (overlapping cones put together, best of each, so
  cells and tokens shown agree; review round 1); the walls the token tests reach as far. **A far sight extends only
  what light shows**: darkvision's Dim and thermal sight keep the scene's own visibility, in `See` and in the cells
  (review round 1).
  `SceneEye.SeesLightSource` sees a lamp in a cone to its visibility (Allard's law through the glass) and
  `LightReaches` sends the glows a cone meets. The whole polygons are cached per token (`SceneVisionCache.Entry.FarSight`:
  position and reach; each look replaces its token's with what it used, so a reach that changed or binoculars lowered
  leave nothing behind; dropped with the geometry and for tokens gone from the scene), so turning only cuts again. NPC sight is the same `Look`: an NPC agent's NPC with a spyglass sees farther in fog the way it faces.
- **What players get**: each cone is sent as another polygon of its eye's (`SceneFogEye` with no dark radius); the
  canvas clears the union of every eye's polygons, so no client change. Last-seen markers, beacons and glows follow.
- **Turning**: `TokenTurner` publishes `TokensChanged` (every view fetches) for a token with a far sight that isn't
  all round and changes sight on the scene (`MapFarSight.ChangesSight`: fog, or light gathering) and is a party
  member's (an NPC's changes no player's view), as for a carried light; otherwise `TokenTurned` as for any token.
- **Noticing at range**: `MapNoticing` (GameMechanics/Map; 25 m is `GameRules.NoticingFreeMeters`): `RangeModifier(meters, moved, magnification)`,
  `EffectiveMeters`, `Doublings` (counted, so 50 m is exactly one), and for stage 16 `ModifierFor(viewer, target,
  metersPerSquare)` (edge to edge, `MapMovement.IsMoving` for moved this round, the viewer's magnification only when
  the target's middle is in a cone) and `MagnificationToward(viewer, target, mps)`; `SceneEye.MagnificationToward(tokenNow,
  point)` for an eye, reading the token as stored now. Stage 16 calls them for noticing checks and `get_surroundings` ("Built (stage 16)").
- Tests: `MapFarSightTests` (the noticing table still and moving, through ×7 and ×10, the 200 m binoculars case,
  magnification in and out of the cone and with a direction from facing, `ModifierFor` on tokens, the setting's
  bounds, form round trip and summaries, the state key turning; `See` in and out of the cone in 20 m of fog, the
  spell through smoke but not walls, light gathering in the cone, `PerceivedToward`; on a scene: binoculars
  raised in 20 m of fog seeing the guard 25 m off only while facing him, with the cone sent and a marker when she
  turns away, nothing changed in clear air, the spell all round in smoke, a lamp seen as a beacon only through the
  glass, light-gathering cells in the cone only, a binoculars item raised (its AP) and lowered, the turn's update,
  an NPC's spyglass, the templates; review round 1: darkvision and thermal sight not extended in the cone (`See` and
  cells), overlapping cones' cells agreeing with the tokens shown, the turn in clear air and in fog, the sight key;
  review round 2: an NPC's scope turned in clear air read the way it faces now from its cached look, an NPC's
  spyglass turned in fog refreshing its own look without a party refetch).
- Known limits: far sight on the way of a move isn't counted (what is seen on the way uses ordinary sight); the
  cone isn't drawn as such on the canvas (what it shows is cleared from the fog); a far sight doesn't extend
  darkvision, thermal sight or senses that pierce magical darkness (by design: it shows farther what light shows); the Play page has no "raise binoculars" button of its own
  (the item's toggle on the Activate screen is it).

### Questions (defaults taken)

1. Turning is refused while the GM has locked tokens (lock means nothing moves).
2. A viewer inside magical darkness sees nothing beyond 1.5 m, and senses nothing more.
3. Within 1.5 m in the dark: shown (sensed) but unseen for the rules.
4. Firing blind: the defender defends as their own sight allows (passive only if they don't see the
   shooter).
5. Thermal sight: every character is warm until a creature flag says otherwise (undead, robots).
6. Lighting or switching a light costs what the GM sets on the item (`ToggleApCost`), not a rule; and the GM sets how long it takes (lighting a torch: a full round, ACTIONS.md "How Long an Action Takes").

## Using positions in the rules

A scoped `MapQueries` service (GameMechanics) answers for the table's active scene; when there is
no scene or a token is missing it answers "unknown" and everything behaves as today.

### Range and reach

- `Distance` → Range value (Distance = Range², so Range = √meters) → for a ranged weapon the
  `RangeCategory` from its Short Range → `AttackChoices.Range`, filled in when `AttackOptions`
  builds the attack.
- Beyond Extreme: the attack is refused with a message (RANGED_WEAPONS_SCIFI.md notes the
  Extreme-range limit as not implemented; the map makes it implementable).
- Melee needs the target within reach: the weapon's Reach, Range 1 or 2 (stage 17, "Built (stage 17)" below).
- **Decided (Rocky 2026-12-06): round up.** A distance past a range value's meters is the next
  range value (17 m is past a bow's Short Range of 4 = 16 m). `Movement.MetersToRange` rounds
  down today; weapon range gets its own conversion, and COMBAT_SYSTEM.md says so.
- **The scale is the documents'** (Rocky 2026-12-06): Distance = Range², as COMBAT_SYSTEM.md and
  MOVEMENT.md have it (1 m, 4 m, 9 m, 16 m ...; a pistol's Short Range is 4 = 16 m). So the range
  value of a distance is √meters rounded up.
- **Decided (Rocky 2026-12-06): refuse, with a GM override.** No line of sight, out of reach and
  beyond Extreme are **refusals** for players and agents, with a GM "allow anyway" on the GM table
  (the map can be wrong or behind the fiction). Range category and cover are **filled in** and
  shown; the GM can change them.

**Built (stage 17): reach.** Rocky 2026-12-08 ("Decisions on #293": gap 4, questions 18 and 20).

- **The setting**: an item template's `Reach` (`ItemTemplate.Reach`, a range value, 1 by default; stored in the
  template's JSON document, read and written through `ItemTemplateEdit.Reach`, 1 or 2 by its rules). The item editor's
  Weapon and Implant tabs have a **Melee Reach** row (`ItemEditTabs/MeleeReachRow.razor`: Range 1 (1 m) / Range 2
  (4 m), built from `GameRules.MeleeReach` to `MaxMeleeReach`) for a weapon with melee use (not an unarmed one; a
  ranged one only with a melee skill). Threa.Admin's `weapons` and `ranged-weapons` CSV/TSV files carry an optional
  `Reach` column (exported; on import an empty cell or no column keeps an existing template's, a new one gets 1;
  outside 1-2 is refused). `Combat.MeleeReach`
  (GameMechanics) is the rule in one place: `Of(template)` (an unarmed or virtual attack, Punch and Kick, reaches 1
  whatever is stored; at most `GameRules.MaxMeleeReach`, 2), `Meters(reach)` (the range value's meters plus
  `GameRules.MeleeReachToleranceMeters`, 0.25: 1.25 m and 4.25 m), `InReach(meters, reach)`, `Longest(equipped items)`
  (the longest reach among the melee weapons a melee attack can be made with, `WeaponSelector.GetMeleeWeapons`: in
  hand, or an implant weapon; 1 without one). `MeleeWeaponInfo.Reach` carries a weapon's reach into `AttackOptions`.
- **The migration** sets Reach 2 on the existing polearm and spear templates: weapon templates of the `Polearm` weapon
  type, or whose name has a polearm or spear word (spear, pike, halberd, glaive, poleaxe, polearm, partisan, bardiche,
  naginata, voulge, guisarme, ranseur, lance), and no reach yet. On the local copy of the data that is **Pike**,
  **Halberd** and **Spear**. Not **Staff** (it uses the polearms skill, but a quarterstaff isn't a reach weapon) nor
  **Javelin** (a throwing weapon with a staff skill): default; for Rocky, who sets either in the item editor.
- **Distance only**: `MapQueries.MeleeReach(gridMeters, ...)` and "squares that touch, diagonals included, are always
  in reach" (stage 7) are gone; `MapTargetFacts` no longer carries `InMeleeReach`/`MeleeReachMeters` but answers
  `InReach(reach)` (known, seen, and within the reach's meters, edge to edge). With the 0.25 m tolerance a diagonal
  neighbour on 1.5 m squares (1.12 m) is still within Range 1 (the decision's note that it falls out is the arithmetic
  without the tolerance; the tolerance was kept, as decided); on 3 m squares a neighbour beside you (2 m) is out of
  Range 1 and within Range 2, a diagonal one (3.24 m) the same. With stage 20's footprints (`MapTokenSize.Meters`)
  a bigger token's edge is nearer: a Huge ogre (3 m) two 1.5 m squares away is 1 m off.
- **Snapping only on small squares (Rocky 2026-12-09).** A token dropped on a square grid settles in the middle of
  its square only when the squares are at most `GameRules.TokenSnapMaxMetersPerSquare` (2 m: two Medium tokens in
  neighbouring squares are then 1 m apart, edge to edge, within Range 1); on bigger squares it stays where it's
  dropped (`TokenLayout.SnapsToSquares`, sent to the canvas as the scene's `snapTokens`, `SceneView.SnapTokens`). With
  snapping on squares over 2.25 m no two Medium tokens dropped on the grid would ever be within Range 1. Placing
  tokens on the server follows the same rule (`TokenLayout.Spread`: the GM's drop from the roster and Place party,
  a region trigger's move, stairs): on bigger squares, and on gridless scenes, they go to free points
  `GameRules.DefaultMetersPerSquare` (1.5 m) apart round the point, starting at the point itself, none nearer than
  that to a token already there (token sizes aren't read), not to square middles (a gridless scene's trigger move
  and stairs used to put every token on the one point). NPC agents' `move` ends at an exact point within reach
  either way (below).
- **Every reach reads the weapon's**: the attack carries its weapon's reach (`TargetingAttackerData.Reach`, set with
  the weapon by `With`); `AttackOptions.WithMap` checks it (`MapTargeting.Refusal(..., reach, weaponName)`: "Brute is
  out of reach: 3 m away; the Short sword reaches Range 1 (1 m)."). A weapon switched on the targeting panel is checked
  again (`TargetingAttackerData.With` with the map's facts and `MapTargetName`; only the reach can change, sight and
  line of sight don't depend on the weapon; a GM's "allow anyway" stays), with the map's facts read again for the
  tokens as they are now (`TargetingModal`, `TargetingAttackerData.WithMeleeFacts`); the panel shows the refusal and
  won't confirm, except that the GM's (the GM table's character modal, `AllowMapOverride`) offers **Allow anyway**
  (`AllowedByGm` on the rebuilt attack). `ExchangePayments.LockInAttackAsync` refuses an attack the map refuses
  (nothing charged), reading a melee attack's facts again first (where the tokens are now, not where they were when it
  was built; a GM's allowance and a blind attack at a spot aren't checked again; stage 19 checks everything again at
  resolution). When no weapon
  was chosen, the attack is made with one that reaches (`AttackOptions.MeleeWeaponFor(facts, preferred)`: the chosen
  or default weapon when it reaches or the map can't tell, else the first that does): the Map tab's card ("Melee (Spear)"), firing blind at a spot, and the NPC agent's `attack` without a weapon. The
  Actions tab has a button for each weapon (2026-12): the attack uses that weapon, one that doesn't reach is refused,
  and the target list's "out of reach" uses its reach.
- **NPC agents**: `get_surroundings` reports `MeleeReach` (the longest reach of the NPC's equipped melee weapons,
  `NpcAgentActions` reads its items) and `MeleeReachMeters`, and each token's `InMeleeReach` is within it (with a line
  of sight); `move` toward a character stops within that reach (`NpcMapQueries.PlanMoveAsync(..., reach)`: a spearman
  stops 3.5 m away, not beside its target); `attack` naming a weapon that doesn't reach is refused naming it. With
  reach distance only, on large squares (over 2.25 m for Range 1) no square's middle is within reach of a token in
  the middle of its own, so the way's last step may end at an exact point (`MapPathGoal.Approach`,
  `NpcMapQueries.ReachPoints`): straight toward the target from the start or a square's middle near it, wall-checked,
  stopping at the reach's own meters (1 m, 4 m; else half that, else almost touching) where it is free and in sight.
  A square's middle in reach still wins when it's within a square's walk of that (`ApproachPenalty`), so on 1.5 m
  squares the NPC stops on a square as before.
- **Leaving reach** (stage 8's log line): an opponent's reach is the longest of its equipped melee weapons
  (`TokenMover` reads them, `ICharacterItemDal`, only for opponents within Range 2 before the move and out of Range 1
  after it).
- **Medical reach**: a medical action on someone else is refused, with a battle map up, unless the patient is within
  Range 1 of the healer (`MapTargeting.MedicalRefusal`: "Alia is out of reach: 2 m away; a medical action needs the
  patient within Range 1 (1 m)."); also refused when the healer's side doesn't see the patient or the map shows no line
  of sight (default; for Rocky: you can't reach through a wall). Treating yourself never is (the facts for oneself are
  unknown), nor anyone without a map or tokens. Everywhere a medical action is built: the targeted Medical Action
  (`AttackOptions.WithMap` gives a medical action the facts and the refusal, `TargetingAttackerData.WithMap`; the Actions
  tab shows it with the GM's **Allow anyway**, no firing blind), the Play page's Medical screen (`MedicalMode`: each
  patient's distance, in red with "out of reach" or "can't be reached" when `MedicalRefusal` refuses them, the refusal
  under the Roll button; read again when a patient is chosen and on each
  map update at the table that can move them (a token moved, placed or removed, a scene switched, walls, vision or
  layers changed), and once more from the tokens as they are when the roll is made; a medical action keeps its SV
  bonus and treatment rounds through the map and the GM's allowance; the GM's character modal has **Allow anyway**, `IsGameMaster`), and the NPC agent's `treat`
  (refused before the GM sees the proposal, and again when it's approved; "(The GM can allow it from the GM table.)").
- Tests: `MapCombatTests` (distance only, the reach table, 3 m squares, weapons' reach, the refusal per weapon, the
  panel's switch, the GM's override, `MeleeWeaponFor`, `MeleeReach.Of`/`Longest`, medical reach), `MapAgentTests`
  (surroundings, a spearman's move, moves into reach on 3 m squares (in line, diagonally, round a railing; a spear's
  square middle) and on 1.5 m squares (a square's middle), `ReachPoints`, an attack without a weapon named, a weapon named that doesn't reach, `treat` out of
  reach / behind a wall / in reach / itself / without a map), `MapMovementTests` (leaving a spearman's reach, a spear
  on the back, the diagonal neighbour), `ExchangePaymentsTests` (lock-in refused, or allowed by the GM; refused when the tokens moved apart
  since the attack was built, allowed when they moved together),
  `ItemTemplateSettingsTests` (the setting and its rules), `DalHardeningTests` (the migration).

### Cover

`Exposure(attacker, target)` gives the suggested `CoverType`:

- Rays stopped by `Sight: Normal` walls (a corner, a doorway): none arrive → no line of sight (Full);
  under about a quarter arrive → ThreeQuarters; under about three quarters → Half; else None.
- Rays that cross an object wall with a `Cover` value give at least that cover when the target is
  next to the object and the attacker isn't (the usual low-wall rule).
- The result fills in the defender's `Cover` for the exchange, ranged attacks only as the rules
  have it. The thresholds are tuning values, set in one place.
- People in the line of fire give the target ½ cover, the higher of it and the walls' (stage 18, below).

**Built (stage 18): cover from people.** Rocky 2026-12-08 ("Decisions on #293", gap 2; COMBAT_SYSTEM.md "Cover from
people").

- **Who stands in the way** (`MapCover.StandsInTheWay`, the one place that says it): a character token whose character
  is still there, any side, not the attacker or the target. Not an object token (an object's cover is its object walls,
  stage 7). Not a character who is **down**, dead or passed out (default; for Rocky: they lie on the floor, as a prone
  one does). Not a token lying **prone** (stage 21, built there: `SceneTokenDto.Posture` Prone; "a prone token doesn't
  block"; a crouching one still does), in the facts and in the GM's line on a miss alike. "Not a token on
  a layer out of play" is already true: only object tokens are on layers; character tokens are always on the Tokens
  layer.
- **The line of fire** (`MapCover.InLineOfFire`): the straight segment from the attacker's token's middle to the
  target's crosses the person's footprint circle (`MapTokenSize.Meters`, stage 20: a Huge ogre blocks a wider band than
  a halfling): the segment passes within `MapCover.PersonInTheWayRadiusShare` × its radius of its middle, strictly (a
  line that only touches the edge doesn't cross it). The share is the rule's one tuning value, 1 (the whole footprint).
  Why the middle-to-middle line and not a share of `Exposure`'s rays: the decision is a yes or no ("in the way or
  not", always ½ cover), and the aimed line is the shot's path as the table pictures it; a share of rays would make
  half a person in front of a big target count as nobody, or need a second threshold. Elevation doesn't count (flat,
  as `Exposure` is; default; for Rocky: a flier high above the line still blocks it). A person behind the target or
  the attacker isn't on the segment. **The line ends at the first wall that stops sight** (`MapCover.LineOfFireEnd`:
  `Exposure`'s walls, a Normal wall or the second Limited one; an open door, a low object wall or a wall that lets sight
  through doesn't end it): a person past it, in the next room behind the wall the line runs into, isn't in the way,
  while one on a line through a doorway is.
- **The cover** (`MapCover.WithPeople`): ½ when anyone is in the way, the higher of it and the walls' (they don't add);
  Full (no line of sight) stays Full. `MapTargetFacts.InTheWay` lists them (`MapPersonInTheWay`: character, name (its
  character's, else the token's, as the map shows it), `Named`), nearest the attacker first;
  `MapTargetFacts.WithPeople` sets them, the cover and `WallCover` (the walls' alone). `MapQueries.GetFactsAsync` adds them to
  every pair's facts, so every attack builder has them (the Actions tab, the Map tab's card, the GM's character modal,
  NPC agents); firing blind (`PlanBlindAttackAsync`, revealing callers only) counts them toward whoever is at the spot,
  or toward the spot when nothing is there (no cover then; the GM's notice names who is there, read server-side).
- **Unseen people still give cover** (physically they are in the way): a character the attacker's side doesn't see (in
  the dark, invisible, out of its sight) counts the same, as "someone": a real clue in the fiction (something is there).
  It is only **named** when the attacker's side may know it (`MapQueries.NamedInTheWayAsync`): a token players are shown
  (`SceneView.PlayersSee`) that the attacker's side sees now: a player character's own sight, or the party's with
  Shared vision (the party knows where its own members are), whoever builds the attack (the GM building a player's
  attack gets the same text); an NPC's own eye (the rules sight, `SceneVisibility.GetRulesSightAsync`, which records
  nothing; as `get_surroundings` names what the NPC sees: an invisible PC is "someone"). Several unnamed are "2 people".
  Each person is listed once, by character: two Goblins are "Goblin and Goblin".
- **An NPC the GM hid** (a token players aren't shown) is the exception, one rule whoever asks
  (`MapCover.CountsInTheWay`, review of #330): it never adds to the suggested cover or the note, and isn't in
  `MapTargetFacts.InTheWay` at all, in any facts: a player's, the GM's building any attack, the NPC agent's, and
  `get_surroundings`. A "someone in the way" would give the ambush away, and facts the GM or an agent builds for an
  attack on a player character reach that player's panels, so the result can't depend on who built it. An attack
  between two NPCs doesn't count it either (the facts don't know who will read them; for Rocky: the GM gives the cover
  on the defender's side when it matters, as for any hidden NPC). Only the GM's line on a miss names it, read from the
  scene server-side at resolution (below).
- **The suggestion names who**: `MapTargetFacts.Describe()` says "12.5 m (Range 4), half cover (Bram in the way)" ("Bram
  and someone in the way") when the ½ cover is the people's (`CoverNote`: the walls alone give less, `WallCover`); with
  the walls' ¾ it says "three-quarters cover" and names nobody, and a low wall that alone gives ½ says "half cover"
  without crediting anyone. Shown wherever the facts are (the target list, the Map tab's card, the attacker's panel "On
  the map: ..."), and on the defender's panel: "The map suggests half cover (Bram in the way)"
  (`MapTargeting.DefenderCoverNote`, `TargetingDefenderPanel.MapCoverNote`). The defender's side reads the attacker's
  side's names (a defender's player can learn the name of someone players are shown who is outside their own fog:
  default; for Rocky).
- **A miss past someone** (`MapCover.MissLine`): when a ranged exchange resolves as a miss (the single shot, or every
  round of a burst), `ExchangePayments` (at resolution, once, beside the map effects, apart from the exchange) reads
  who is in the line of fire from the attacker's token to the defender's on the scene as it stands then
  (`MapQueries.EveryoneInTheWayAsync`, internal: the server's own reading, no caller asked, never given to a page) and,
  with anyone, publishes a GM-only activity line (`ActivityLogMessage.GmOnly`: the GM table and its character modal show
  it, the Play page doesn't) naming everyone, whatever the attacker's side knows (a GM-hidden NPC too, and whatever the
  cover was): "Alia's shot missed; Bram was in the line of fire: your call." ("Alia's burst missed; Bram and Cara
  were ..."). Nothing is rolled or applied. Firing blind at a spot where nothing is: the GM's notice adds "Bram was in
  the line of fire.", read the same way toward the spot (`TargetingAttackerData.BlindSpot`).
- **NPC agents**: their attacks get the same facts (the summary for the GM: "on the map 12.5 m (Range 4), half cover
  (Bram in the way)", named as the NPC sees them); `get_surroundings` gives each character it sees `InTheWay` by the
  same rules ("Bram in the way"; "someone" for a person the NPC doesn't see or only senses in the dark; never an NPC
  the GM hid) beside its `Cover`; `get_pending_attacks` gives each attack on an NPC its `SuggestedCover` (`defend`'s
  default) and `CoverNote`.
- Tests: `MapPeopleCoverTests` (the line of fire's geometry, a big person, the higher not added, who stands, the text,
  a PC shooting past an NPC, a GM-hidden NPC in the way giving nothing whoever builds the attack (a player, the GM for
  either side, the agent, NPC against NPC) and a player's facts holding nothing of it, an invisible person
  ("someone"), an NPC attacker naming by its own eye, a low wall's ½ not credited to people, a nameless character, the
  wall between rooms (behind the wall, through the doorway, before it), nobody on the line, the dead and passed out,
  the walls' ¾ winning, several nearest first, two of one name, firing blind, the blind miss's notice naming a hidden
  NPC, the defender's cover and note, the GM's line and when there's none, `get_surroundings` with someone seen, only
  sensed, and hidden), `ExchangePaymentsTests` (the GM-only line at resolution read from the scene, naming a hidden
  NPC; none with nobody in the way).

### Movement

- A move is a path (the drag's waypoints). The server checks it against `Move` walls and closed
  doors, stops it at the first one, measures it, and records it on the token.
- Out of combat: free, unmetered.
- In combat, per MOVEMENT.md: up to 4 m in a round is free positioning; a move that takes the
  round's total past 4 m asks to pay a **Sprint** (1 AP + 1 FAT or 2 AP, up to 9 m, an action);
  past 9 m is the full-round sprint (up to 25 m, no other action). This needs a live
  `CombatService.Sprint` (today's `SprintResolver` is test-only), with the map as its first caller.
  The Play page should offer the same sprint without a map.
- Difficult terrain is a region property; MOVEMENT.md's "-1 Range category" applies to the move's
  limit when the path crosses it.
- A character who has moved this round has `IsMoving` filled in on attack and defense.
- Leaving an opponent's reach is noted in the activity log for the GM ("may allow an opportunity
  attack, GM discretion"), nothing more.
- The GM moves any token without checks or cost (and can undo a player's move). Round end
  (`TableTimeService`) clears `MovedThisRound`.
- **Decided (Rocky 2026-12-06):** a player moves their own token at any time, as acting outside
  your phase isn't blocked today; the GM can lock token movement for the scene.

**Built (stage 8): movement in rounds.**

- Metering (`TokenMover`, `MapMovement`): only while the table `IsInCombat`; out of combat moves are
  free and nothing is recorded. A player's move is measured along its checked path (from where the
  token is stored to where walls let it stop; a straight line, as the canvas has no waypoints yet)
  with `MapGeometry.PathLength`, and added to the token's `MovedThisRound` (meters). The round
  allows 4 m of free positioning; a sprint action raises the round's limit to 9 m, a full-round
  sprint to 25 m (`MapMovement.LimitMeters`). **Sprints don't add up**: the round's limit is the
  highest sprint taken (MOVEMENT.md leaves stacking open; Rocky to confirm).
- The allowance is kept **on the token row**: `SceneTokens.RoundSprint` (migration 11; none /
  sprint / full round, `TokenRoundSprint`), next to `MovedThisRound`, rather than derived from the
  character: a move then reads only its token row, never loads the character, and round end clears
  both with one statement. A sprint taken before the GM places the token isn't on it (the player
  takes it again on the map, or the GM moves the token).
- A move that would take the round past its limit **isn't made** (not cut short): `TokenMover`
  returns `Refusal` ("Alia has moved 3 m this round and this move is 3 m: 6 m is more than the 4 m
  free positioning allows. A sprint (an action: 1 AP + 1 FAT, or 2 AP) allows 9 m this round."),
  `SprintOffer` (the lowest sprint above the one taken that would allow it; none past 25 m) and
  `SprintOfferRefusal` (`CombatService.SprintRefusal` on the stored character: a full-round sprint
  only before acting). The Map tab puts the token back and shows the offer (`SprintOfferPanel`:
  "Sprint (1 AP + 1 FAT, or 2 AP) and move?", the cost to choose; or why the character can't).
  Accepting runs `TokenMover` again with the sprint and cost: in one unit of work it loads the
  character as stored, pays through `CombatService.Sprint`, saves it, raises the token's
  `RoundSprint` and moves; a refused sprint, or one that still doesn't allow the move, changes
  nothing. A move that fits without the sprint isn't charged. The Play page runs it through its
  `ICharacterOwner` (`CharacterSaving.RunCommandAsync`), so its character reloads; the sprint is
  logged and a `CharacterUpdateMessage` published.
- The Play page's Sprint tile (no map) records its sprint on the character's token on the table's
  active scene after the save (`TokenSprintRecorder`, whoever may change the character; nothing out
  of combat or without a token), so the map's limit rises with it.
- **The GM's moves are never metered or charged.** The GM moving an NPC is the NPC moving, so it is
  recorded in `MovedThisRound` (for the moving flags); the GM moving a player character is placing
  or correcting it, so it isn't (Rocky to confirm).
- Round end clears it: `TableTimeService` round advance, a time skip or set time of at least a
  round, End Combat and Start Combat clear every token's `MovedThisRound`, `RoundSprint` and `RoundDifficultTerrain` on the
  table's scenes (`ISceneDal.ClearRoundMovementAsync`, one `UPDATE`, right after the table is saved)
  and publish `TokensChanged`.
- Difficult terrain: a region with `Terrain = Difficult` (`MapMovement.DifficultRegions`: rectangle,
  circle and polygon regions in meters) lowers the round's limit one range category once a path
  crosses one (`PathLength(...).DifficultMeters > 0`): 4 m → 1 m, 9 m → 4 m, 25 m → 16 m, and the
  round's whole movement must fit in it (Rocky to confirm: the alternative is to count only the
  difficult meters dearer). The token keeps it for the round (`SceneTokens.RoundDifficultTerrain`,
  same migration, cleared with the rest), so every later move that round has the lower limit and
  splitting a move doesn't get round it; the crossing move is checked against the round's total so
  far. Regions are drawn with the region editor (stage 9).
- **Impassable and clear ground** (Rocky 2026-12-27, issue #450; `MapGround`). An impassable region (a
  chasm, lava, deep water) stops movement and nothing else: sight, light, cover, ranged attacks and
  reach go across it. A clear region (a bridge, a plank) is a way over whatever it overlaps. Where regions
  overlap the order is fixed: Clear, Impassable, Difficult, Normal; a trap or an alarm drawn over a chasm
  (normal ground) opens nothing. Regions in play count, so hiding a collapsed bridge's layer closes the
  way again.
  - A player's move, and an NPC agent's, ends `WallStandoff` (0.05 m) short of the edge with "The ground there
    can't be crossed.", in and out of combat; a wall that comes first says so instead (`MapMoves.Walk`). Only
    the way walked is metered. The whole way across has to be clear, not only the edge: stepping
    off the side of a bridge is stopped too. Moving along an edge isn't entering. Impassable (or difficult)
    ground narrower than a crack beside clear ground (a bridge drawn a hair short: 1 cm, or 0.3% of a square when
    that is more) is stepped over; between two impassable regions a crack, or a corner they share, is no way through.
  - The GM's moves are never stopped, and a trigger or a power that moves a token can put it inside. From inside
    a token walks out, or nearer to the nearest way out when that is all the round allows, but never farther in than
    it stands: someone pushed over the near edge can't walk across to the far one. The map's border is no way out, nor is
    an edge with a wall or a closed door along it.
  - **A chasm's own triggers don't fire on someone on the bridge**: a token on clear ground isn't in an impassable
    region under it (`RegionTriggers.Inside`, `Crossings`), so "falls in: 2d6" waits for someone who does. Any other
    region under or on a bridge (a trap on its planks) fires as ever.
  - An NPC agent's way goes round it or over the bridge (`MapPathfinding` with a `MapGround`); with none it
    is told "the ground in the way can't be crossed" (or that a closed door is in the way too). A chasm with a
    trigger isn't gone round as a trap is: the ground keeps the NPC out of it, and the bridge stays open.
  - Meters in clear ground don't count as difficult terrain.
  - Flying, swimming and climbing are out of scope: the GM moves those tokens.
- A character who can't act (dead, passed out, no FAT, VIT 1 or less:
  `CharacterEdit.CannotActReasonFor`, read from the token's character as stored) can't be moved by
  its player in combat; the GM still can.
- The move is published (`TokenMoved`) as soon as it is saved; the sprint's `CharacterUpdateMessage`
  after it, and a failure there only logs (the move and the payment stand).
- Moving flags, **ranged attacks only** (the -2 AV and +2 TV are ranged modifiers; closing in and
  striking is ordinary melee): a token that has moved this round (`MovedThisRound` at least
  `MapMovement.MovingThresholdMeters`, 0.1 m, so a nudge isn't moving; only in combat) fills in `IsMoving` on its character's ranged attack (`AttackChoices.IsMoving`,
  -2 AV) and on its defense against a ranged attack (`DefenseChoices.IsMoving`, TV +2), as a default
  the attacker, defender or GM can change, as stage 7 fills in range and cover (taken again when the exchange
  resolves, stage 19: a token that moved since counts)
  (`MapTargetFacts.AttackerMoving` / `TargetMoving` from `MapQueries`; `TargetingAttackerData.WithMap`
  ticks the attack's "moving", `IsMovingFromMap`; `MapTargeting.DefenderMoving` starts the defense
  panel's "moving" ticked and is in the passive defense an exchange settles at round end). An NPC
  agent's `attack` and `defend` take it as the default when the agent doesn't say (`moving` is
  optional; an explicit `false` wins, `AttackChoices.MovingFromMap`), and the attack's summary for
  the GM says when it came from the map.
- Leaving reach: when a player's move in combat takes their token from within an opponent's melee
  reach (since stage 17 the longest reach of the opponent's equipped melee weapons, by distance) to outside it, the activity log says "Alia leaves
  Goblin's reach (may allow an opportunity attack, GM's call)." Opponents are the other side's
  character tokens (player characters and friendly NPCs against hostile NPCs, by the NPC's
  `DefaultDisposition`; a neutral NPC is nobody's) who can act; NPCs hidden from players are left
  out, as the log is the whole table's. The GM can change an NPC's disposition in play (the
  character modal's select; an NPC agent's `set_disposition` proposal, GM-approved —
  design/NPC_DISPOSITION.md "The map"), and the canvas colours an NPC token's ring by it — hostile
  vermilion, neutral grey, friendly bluish green (defaults — Rocky to confirm) — and styles it by
  disposition too (hostile solid, neutral dashed, friendly double ring), a cue that isn't colour.
- Client: the Map tab shows the player's own tokens' movement in combat ("Moved 3 / 4 m this round");
  the sprint offer above the canvas (dropped when the map is fetched again or the token moves). `threa-map.js` is
  unchanged (a refused move is put back with its `moveToken`).
- On a 1.5 m grid free positioning is two squares straight (3 m) or one diagonal and one straight
  (3.6 m); two diagonal squares are 4.24 m and need a sprint. Limits have 1 cm of slack
  (`MapMovement.ToleranceMeters`).

### Map facts at resolution (stage 19)

Rocky 2026-12-08 ("Decisions on #293", question 21): *"the important thing is that there are AV and TV
changes if the attacker or defender moves during a ranged attack, so we need to handle that."* When an
exchange resolves, the map's facts are taken again from where the tokens are now: an attacker who moved
since the attack was built is moving (-2 AV), a defender who moved is moving (+2 TV), the range category
and the suggested cover come from where they are now; a value a side changed by hand stays theirs, one the
map filled in follows the map; a target now out of reach, beyond Extreme or out of sight (unless the GM
allowed the attack) calls the exchange off with the reason, refunded; the result says what changed.

**Built (stage 19): map facts at resolution.**

- **Every path**: an exchange resolves in one place, `TargetingInteractionManager.ResolveInteractionAsync` (both
  sides locked in, the GM locking in a side, `ExchangePayments.EndOfRoundAsync`'s passive defense or forced
  resolution). Just before it rolls, the manager asks its `IExchangeResolutionCheck` (`GameMechanics/Messaging`;
  registered as `Map.MapResolutionCheck`, a singleton; a manager without one resolves as before). The check reads the
  map's facts once, before the exchange's lock (reading is async), for the attack as it is (`ReadAsync`), and returns a
  pure rule (`ExchangeResolutionRule`) that the manager applies **under the lock, to the sides exactly as they
  resolve** (`ExchangeAtResolution`: the sides and the changes, or `CallOff`; the facts are the tokens', so they hold
  for whichever attack they were read for). Under that lock the manager first checks that **both sides are still
  locked in**: a side unconfirmed while the facts were read (and so refunded) is never rolled; the resolve its
  re-confirm starts does it. Only when nothing was read (the attack as it was had no map facts) and the attack was
  replaced meanwhile is it read once more; replaced again with still nothing read, the exchange is called off ("the
  exchange kept changing as it resolved; try again."), refunded: it is **never resolved unchecked** (reviews of
  #333). A call-off is decided and made
  (`Cancelled`, `CancelReason`, `CalledOffAtResolution`) in that one locked step, so no resolve or cancel lands in
  between; the event (refunds), publish and queue follow outside the lock. A map that can't be read (an error) resolves
  it as its sides left it, logged (default; for Rocky: failing the exchange for a broken map would stall combat).
- **Server-side**: `MapResolutionCheck` reads the scene in a scope of its own, apart from the caller's flow
  (`MapQueries.GetFactsAtResolutionAsync`, internal: the facts as a GM's are, every token counted, so the result
  can't depend on who locked in last; reading as the last one to lock in would give a player who defends against an
  NPC facts from the NPC's side as players see it). What reaches pages is only the outcome: the people in the way are
  named as the attacker's side may know them, and an NPC the GM hid is never counted (`MapCover.CountsInTheWay`), as
  in any facts.
- **"Moved since"** (`MapResolution.MovedSince`): the facts carry where each token was when they were taken
  (`MapTargetFacts.AttackerPlace`/`TargetPlace`, an internal `MapTokenPlace`: its middle in meters, elevation and
  `MovedThisRound`; set by `GetFactsAsync` for every pair it knows, never for a target the side doesn't see; internal,
  so no page or agent is given another token's exact place). A token moved since when its middle or elevation is
  `MapMovement.MovingThresholdMeters` (0.1 m) or more from where it was, or its `MovedThisRound` grew by that much (a
  move away and back). So it counts out of combat too (moves aren't metered there) and a GM's correction of a token
  counts as a move (default; for Rocky: the map can't tell a correction from a move; stage 8 doesn't record a GM's
  move of a player character in `MovedThisRound`, but its place changes). The map's moving now is "moved this round"
  (stage 8's rule) or moved since.
- **Which values the map filled** (`MapResolution.Apply`): each value is compared with **one** default, the newest the
  side was actually filled in from; equal, it is the map's and follows the map; any other value was changed by hand and
  stays (a value set back by hand to what an older set of facts would have given stays too: review of #333). The
  attacker's side: the facts the attack was built with (`TargetingAttackerData.MapFilledFrom`: an internal
  `MapAsBuilt` set by `WithMap` and kept when a melee attack's facts are read again at lock-in, `WithMeleeFacts`, which
  replaces `Map`): its `IsMoving` against `AttackerMoving`, its `Range` against `MapRangeCategory` (Extreme for
  beyond). The defense's side: what `ExchangePayments.LockInDefenseAsync` records as it locks the defense in (always
  the server's own reading, whatever the caller sent): the attack's facts then (`TargetingDefenderData.MapFactsAtLockIn`,
  internal; a defense locked in before the attack's melee re-read keeps the built facts) and, against a ranged attack,
  how the defender's token lies (`MapPosture`, internal, read with `MapQueries.PostureOfAsync`: stage 21 fills the
  posture from the token, not the facts; the posture the defense was built from, `MapPostureBuiltFrom`, comes first,
  below); without a record (a defense not locked in through it), the attack's facts
  now. The defense's `Cover` against the suggested cover, `IsMoving` against `TargetMoving`, `LightTV` against the
  light's modifier (stage 16's light: it fits the same way, so it is built: melee and ranged), and, against a ranged
  attack, `IsProne`/`IsCrouching` against the posture (stage 21, below). A value set by hand to exactly the map's
  default counts as the map's (default; for Rocky: an NPC agent's explicit `moving: false` when the map also said not
  moving then follows the map). The range category needs the weapon's four range values at resolution:
  `TargetingAttackerData.RangeValues` (the `Combat.WeaponRanges` type, `WeaponRanges.Of(weapon)` in
  `AttackOptions.BuildRanged`; `CategoryAt` is its rule, null without ranges).
- **Changes, ranged only for moving, range and cover** (as built: the -2 AV and +2 TV are ranged modifiers, and cover
  counts against ranged attacks): "Ligo moved: -2 AV", "Bram moved: +2 TV", "now at Long range (TV 10)", "cover now
  half (Goblin in the way)" / "cover now three-quarters" / "no cover now", "Guard 1 is now prone: +2 TV" / "...is now
  crouching: +2 TV" / "...is now standing: no +2 TV for prone or crouching"; the light (melee and ranged): "light now +1
  TV (dim light on the target)", "no light modifier now". The changed sides (`TargetingAttackerData.AtResolution`, with
  the new facts, `MapChangesToAttack`/`MapChangesToDefense`; `TargetingDefenderData.AtResolution`, everything paid and
  attached at lock-in kept) become the exchange's `AttackerData`/`DefenderData`, so the hit and the attacker's
  aftermath read them. `TargetingResolver` adds the changes to the breakdowns ("...= AV 8; on the map at resolution:
  Ligo moved: -2 AV", "Ranged TV: Long range (10) + 2 (moving) = TV 12; on the map at resolution: now at Long range
  (TV 10), Bram moved: +2 TV") and `TargetingResolutionData.MapChanges` lists them; the results panel shows them ("On
  the map as it resolved: ...").
- **Called off** (`MapResolution.Apply`'s `CallOff`): `MapTargeting.Refusal` with the facts now (a melee attack out of
  its weapon's reach; no line of sight; a medical action's patient out of Range 1: default; for Rocky, the decision
  names melee and ranged, and a patient who walked away can't be treated either), beyond the ranged weapon's Extreme
  range ("Brigand is out of range: beyond the Bow's Extreme range."), or **out of sight**: the
  attacker's side saw or sensed the target when the attack was built and neither sees nor senses it now ("Ligo can't
  see Brigand any more."). The side is as building allows a target (`MapTargetFacts.TargetSighting`): the attacker's
  own eye (stage 16), or for a player character with Shared vision the party's too, the best of them (`SceneEye.Sees`
  less `Sensed` is seen, `Sensed` only sensed; review round 3), so a target only Alia saw is called off once nobody on
  the side sees it. Only sensed (within 1.5 m in the dark) isn't out of sight: the light's modifier follows instead (+2
  melee, +4 ranged). An attack whose target was already unseen when built (the GM's NPC attacking at +4) isn't called
  off for sight, only for a wall (default; for Rocky). Each reason ends "(The map was read again as the exchange resolved.)". The reason reaches both sides'
  players (the modals, the table's log), and a player mustn't learn where a token they don't see is (an attacker in
  fog, a GM-hidden NPC), so **no reason gives a distance or range value** ("Ligo is out of range: beyond the Bow's
  Extreme range.", "...is out of reach: the Sword reaches Range 1 (1 m).", "...can't be seen from here: the map shows
  no line of sight.", "...can't see ... any more."). The numbers go to the GM only (`ExchangeAtResolution.GmDetail`,
  kept on the exchange as the internal `TargetingInteraction.CallOffDetailForGm`; `ExchangePayments` logs a GM-only
  line, "Brigand's attack on Ligo, called off on the map: Ligo is 50.8 m away (Range 8); the Bow's Extreme range is
  7."). An attack the GM allowed anyway
  (`MapOverride`) is never called off; beyond Extreme it is shot at Extreme. The manager cancels it
  (`TargetingInteraction.CancelReason`, `CalledOffAtResolution`) instead of rolling: `ExchangePayments` refunds both
  sides as for any called-off exchange (its books first, then the log lines, each publish in its own try/catch: a log
  subscriber that throws can't skip a refund), the lock-in returns Ended with "This exchange was called off: <reason>",
  the table's log gets "Ligo's attack on Brigand was called off: <reason>" (once; the end of the round adds no second
  line), the targeting modal says why ("... Anything paid for it will be refunded.": a passive defense paid nothing).
  Nothing claims a refund before the settling has made it (a refund that fails is retried).
- **As it is**: firing blind at a spot keeps its own rules (nothing is taken again); an attack built without the map's
  facts (no map up, a token missing, a target the side didn't see), or a map that can't tell now (no scene, a token
  gone), resolves as it is. So does a read that fails (throws): the manager logs it and resolves as it is; a failed
  read is never taken for "no map facts", so it isn't read again or called off as "kept changing".
- **Posture** (stage 21): against a ranged attack, a map-filled `IsProne`/`IsCrouching` follows the defender's token
  as it lies at resolution (`MapTargetFacts.TargetPosture` now), as stage 21 fills it in: prone, crouching (+2 TV each)
  or standing. "Map-filled" is judged against the posture the default came from when the defense was **built**
  (`TargetingDefenderData.MapPostureBuiltFrom`, from `MapTargeting.DefenderPosture`: set by the defense panel when it
  opens, the agent's `defend` and the end of the round's passive defense; review round 3), else the token as the
  defense was locked in (`MapPosture`), else the attack's facts: filled in prone, then stood up before locking in, the
  +2 goes. Melee, as stage 21: posture isn't a melee modifier.
- **NPC agents**: their exchanges resolve the same way. `attack`'s and `defend`'s results say what changed ("On the
  map as it resolved: ...", `AgentExchangeResult.MapChanges`), or why it was called off as it resolved ("...was called
  off as it resolved: <reason> Anything paid for it will be refunded."; a defense says "the defense's cost will be
  refunded" only when it cost something, not a passive defense or a free parry, and, when its own lock-in resolved the
  exchange, only when that lock-in charged it: `LockInResult.RefundOwed`, owed back, not yet given); the `attack`,
  `defend` and `get_pending_attacks` descriptions and SKILL.md say the facts are taken again.
- Tests: `MapResolutionTests` (deterministic dice, on a scene: the defender moved (+2 TV) or not, the attacker moved
  (-2 AV), a move away and back, a melee shuffle within reach changing nothing, the range category following the map,
  a range set by hand kept, someone stepping into the line of fire (½ cover, named), cover and moving changed by hand
  kept, an attacker's unticked moving kept; out of reach called off and both sides refunded with the log line, or kept
  when the GM allowed it; beyond Extreme called off, or shot at Extreme when allowed; behind a wall called off; firing
  blind unchanged; the end of the round resolving with the map now, and calling one off once; a call-off reason without
  a distance for a shown and a GM-hidden attacker, with the GM-only line giving it; a log subscriber that throws not
  skipping the refunds; a target only the party (Shared vision) sensed called off once nobody on the side senses it; the
  defender's posture followed (prone, crouching, stood up since; changed between building and locking in) or kept when
  set by hand (prone unticked while prone included), and not for melee; a
  melee defense locked in before the attack's re-read whose light still follows the map; `MapResolution.Apply`'s light
  changes, a melee light filled in from the facts now followed, one set by hand (to the build's default, or to any
  value) kept, out of sight, the moving flags, a medical patient out of reach with the GM's numbers, no map then or
  now) and `ExchangeResolutionCheckTests` (the manager with a fake check: concurrent resolves and a cancel give one
  outcome everyone sees, a call-off made in the step that decides it, a defense or an attack unconfirmed while read
  never rolled until confirmed again, an attack replaced while read checked as it is, a read that fails resolving as
  is, also with the attack replaced meanwhile, without a second read).

### Prone and crouching (stage 21)

Rocky 2026-12-08 ("Decisions on #293", gap 5; MOVEMENT.md "Prone and Crouching", COMBAT_SYSTEM.md "Target Value
Modifiers"):

- A character token has a **posture**: Standing (the default), Crouching or Prone, stored on the token. Who may move a
  token may set it (a player their own character's, the GM any, the table's NPC agent its NPCs'); refused while tokens
  are locked, as moves are.
- Going down (standing to a crouch, standing or a crouch to prone) is free, and so is rising from a crouch. **Standing
  up from prone** (to standing or a crouch) is an **action** in combat, paid through `CombatService` like other actions
  (1 AP + 1 FAT or 2 AP; it ends concentration and parry mode; refused in the usual words, and while a full-round action
  holds the round's AP); out of combat it is free.
- A prone token's round limit is **1 m** (crawling): no sprint offer while prone, and a sprint asked for is refused with
  a clear message. If it stands up mid-round, what it already moved counts against the normal limits. Crouching doesn't
  change movement.
- Prone or crouching fills in the defense's `IsProne`/`IsCrouching` (+2 TV each, ranged) wherever the defender's data is
  built, as a default still changeable on the exchange (like the moving flag).
- A prone token gives no cover from people (stage 18, "Decisions on #293": that stage reads the token's `Posture`).
- The canvas shows it; the Play page and the GM set it (buttons, and keys on the selected token in the style of the turn
  handle's Q / E); the NPC agent has `set_posture` and sees others' postures in `get_surroundings`.

**Built (stage 21): prone and crouching.**

- **Storage**: `SceneTokens.Posture` (an integer, `TokenPosture` in `Threa.Dal/Dto/SceneDto.cs`: 0 Standing, 1 Crouching,
  2 Prone; the migration adds the column, every existing token standing), read with every token (`SceneDal`'s
  `TokenColumns`, `SceneTokenDto.Posture`) and set only by `ISceneDal.SetTokenPostureAsync` (one `UPDATE`). Rounds, time
  skips and combat's end don't clear it (a character lying down stays down); a new token stands.
- **`TokenPostureSetter`** (`GameMechanics/Map/TokenPostureSetter.cs`; `Execute(tableId, tokenId, posture)` and
  `Execute(tableId, tokenId, posture, costType)`): the same rights as moving (`TokenMoveRule`,
  `AccessChecks.CanMoveTokenAsync`); character tokens only (`NotACharacter`); for a player or the agent refused while
  tokens are locked, off the active scene (a player) and, in combat, for a character who can't act (as `TokenTurner`).
  The posture it has already changes and publishes nothing. Standing up from prone in combat (a player's or the agent's):
  without a cost nothing changes and `ActionNeeded` says so, with `CostType` (`ActionCost.DefaultType`) and
  `ActionRefusal` (`CombatService.StandUpRefusal`) to offer it; with a cost, in one unit of work it loads the stored
  character, pays through **`CombatService.StandUp`** (an action: `Charge`, so it ends parry mode, after
  `EndConcentrationForAction`; refused with `CannotPay`, which gives `FullRoundActions.HeldRefusal` while a full-round
  action holds the AP), saves it and sets the posture (`Paid`). A free change given a cost isn't charged. Publishes
  `TokensChanged` (every view fetches again: the badge and a prone token's limit), then in combat logs the change for the
  table ("Alia drops prone.", "Alia crouches.", "Alia stands up (an action: 1 AP + 1 FAT)."; not an NPC hidden from
  players), and after a paid stand-up a `CharacterUpdateMessage`.
- **Crawling**: `MapMovement.LimitMeters(sprint, difficult, prone)` is `GameRules.CrawlMetersPerRound` (1 m) for a prone
  token, whatever its sprint or terrain; `MapMovement.Check(..., prone)` refuses past it with no `SprintNeeded`
  ("Alia is prone: crawling allows 1 m a round ... No sprint while prone: stand up first ..."). `TokenMover` reads the
  token's posture: a metered move of a prone token is checked against the crawl, and a move with a sprint is refused
  (`MapMovement.ProneSprintRefusal`) before anything is paid. The limit follows the posture now, so after standing up the
  round's `MovedThisRound` (crawled meters included) counts against 4 m (or a sprint's). The Play page's Sprint tile (no
  map) reads its own token's posture when its screen opens, which then shows the refusal with Sprint disabled
  (`SprintPanel.Prone`), and again at Sprint (`MapQueries.PostureOfAsync`, which always gives a player their own character's) and
  `CombatService.Sprint`/`SprintRefusal(..., prone)` refuse a prone character's sprint (nothing paid); a map that can't be
  read refuses the sprint rather than allow it, and `TokenSprintRecorder` records no sprint on a prone token.
  `SceneTokenInfo.Posture` and `RoundLimitMeters` (1 m prone) feed the Map tab's "Moved x / 1 m this round (crawling)".
- **The defense**: `MapTargetFacts.TargetPosture` (from the target's token in `MapQueries.GetFactsAsync`, and a blind
  shot's revealed target) and `MapTargeting.DefenderProne`/`DefenderCrouching` (ranged attacks only, with a map) fill in
  the defense as `DefenderMoving` does: the defense panel's "Prone"/"Crouching" start ticked with "Prone on the map"
  (`TargetingDefenderPanel.MapSuggestsProne`/`MapSuggestsCrouching`, from `TargetingModal`), the passive defense
  `ExchangePayments` settles at a round's end, and the NPC agent's `defend` (`prone`/`crouching` now optional, default
  `NpcAgentActions.GetSuggestedPostureAsync`). Unlike moving, the defense reads the defender's token as it stands when the
  defense is built (review of #332: a defender who drops prone after seeing the attack gets the +2): `DefenderProne(attack,
  now)` with `now` from `MapQueries.PostureOfAsync` (the panel when the defender's side opens, the agent's `defend`, the
  passive defense at a round's end), the attack's facts only when it can't be read. Still a default the defender changes.
- **Stairs** (stage 24): a token taken to another scene keeps its posture (a new token is made with it, a token already
  there takes it): a prone character arrives prone, with no free stand-up.
- **Canvas** (`threa-map.js`): tokens carry `posture`; a crouching token gets a "CROUCH" badge on its lower edge, a prone
  one a red "PRONE" badge and its disc drawn flattened (`drawPosture`; `postureOf(id)` for browser tests). With a token
  selected (the turn handle's selection), **C** crouches (again: stands) and **Z** drops prone (again: stands up); the
  canvas calls `SetPosture` (`MapView.Posture.cs`). The Map tab's toolbar has Stand / Crouch / Prone buttons for the
  viewer's own tokens (`map-posture-*`); standing up from prone in combat shows the stand-up offer
  (`StandUpOfferPanel`: the cost, "Stand up" or "Stay down", or why it can't), paid through the Play page's owner
  (`CharacterSaving.RunCommandAsync`). The GM table's map panel has a posture button on each character badge
  (`gm-map-token-posture`: STAND, CROUCH, PRONE, a click moves it on), free.
- **NPC agents**: `set_posture(npcId, posture, payWith?)` (not a proposal, as `turn`; `NpcAgentActions.SetPostureAsync`,
  `NpcMapQueries.PlanPostureAsync`): standing up from prone in combat is paid at `payWith` (default 1 AP + 1 FAT when it
  has the FAT). `get_surroundings` gives the NPC's `Posture`, each character's `Posture`, and in combat `Movement.Prone`
  (1 m limit, no `NextSprint`); a prone NPC's `move` stops after 1 m and says why ("it is prone: crawling allows 1 m a round
  and no sprint; set_posture Standing first"). NPC_AGENT_MCP.md and SKILL.md say so.
- **Cover from people** (stage 18): a prone token is never in the line of fire (`MapCover.StandsInTheWay`, the one place:
  so neither the facts' ½ cover and "in the way" note, the NPC's `get_surroundings` `InTheWay`, nor the GM's line on a
  miss, `MapQueries.EveryoneInTheWayAsync`, counts it). A crouching token still stands in the way (default; for Rocky).
- Tests: `MapPostureTests` (the crawl limit and check, storage and view, rights, lock, object tokens, can't act, free
  changes, the stand-up offer and payment, can't pay, a held full-round action, `StandUp` ending parry mode and
  concentration, crawling moves, the sprint refusal, standing up mid-round, the defense's defaults, the facts, the agent's
  `set_posture`, surroundings and crawling move).
- Decisions (defaults; for Rocky): the GM's posture changes are never charged (a GM standing an NPC up is free, as the
  GM's moves are); a prone token's 1 m isn't lowered by difficult terrain; a passed-out or dead character keeps its
  posture (nothing drops it prone; the GM sets it); the change is logged in combat only; C / Z as the keys (a held key
  changes it once); the defense reads the posture when it is built, not again at lock-in (the defender's own choice
  stands; stage 19 then follows a map-filled posture to how the token lies at resolution); the Play page's Sprint tile is refused for a
  prone character rather than paid and wasted; a prone token dropped on a square grid stays where it is dropped instead of
  settling in its square's middle (`threa-map.js`), since 1 m is less than a usual 1.5 m square and it could otherwise
  never crawl.

### Area effects and locations

A circle / cone / line template the GM or attacker places gives `TokensIn(shape)`: the targets for
a grenade (3 m), suppression, and later area spells. A `SpellLocation` can point at a region, which
is how environmental spells get a place once magic is wired up.

**Built (stage 7): range, sight and cover in the targeted exchange; targets and templates on the map.**

- `MapQueries` (scoped, `GameMechanics/Map/MapQueries.cs`) reads the table's active scene (the
  `ActiveSceneId` column, the scene's document and tokens) and gives `MapTargetFacts` for an
  attacker and a target: meters between the tokens' edges (squares × `MetersPerSquare`, elevation
  counted), the range value (`MapRange.RangeValue`), line of sight and exposure against the scene's
  walls (`MapWallMapping.ToGeometry`, shared with stage 4b: the walls in play, stage 6; an open
  door restricts nothing), the suggested cover (`MapCover.Suggest`) and whether the target is in
  melee reach. No active scene or a token missing is `Unknown`, and then nothing changes: attacks
  are built exactly as before. Only the table's members may ask (`AccessChecks.IsTableMemberAsync`,
  as `SceneView` is read; anyone else gets a `SecurityException`), and a caller who doesn't see
  every token (a player) gets `Unknown` for a pair where either token is one players aren't shown
  (a hidden NPC), so a distance never gives a hidden token away. It is a service rather than a
  read-only business object because its answer is about two tokens, not one stored thing, and the
  same rule as `SceneView`'s is checked in it.
- `AttackOptions.WithMap(attack, facts, targetName, fillRange)` and `MapTargeting` (static) turn
  the facts into the attack: a ranged attack's `RangeCategory` is
  `RangeModifiers.DetermineRangeCategory(rangeValue, short, medium, long, extreme)` with the
  weapon's four range values (filled in unless an NPC agent named a range). The four are **range
  values**, not meters (COMBAT_SYSTEM.md "Weapon Range Categories": a Straight bow is 4/5/6/7; the
  item editor said "(m)" and now says range value, with the meters beside it).
  `RangedWeaponProperties.NormalizedRanges` fills unset Medium/Long/Extreme in as Short + 1/+2/+3;
  a weapon without a Short Range has unknown ranges: no category from the map and never out of
  range (line of sight still counts). There are no metric fallbacks any more. `TargetingAttackerData`
  carries `Map` (the facts), `MapRangeCategory`, `MapRefusal` and `MapOverride`, and keeps them
  through the targeting panel's edits (`With`). The panel shows "On the map: 14 m (Range 4), in
  sight" and "Short on the map" (or "changed to Medium"); the range stays the attacker's to change.
  The range → TV conversion (`RangeModifiers.GetBaseTV`) is untouched.
- Refusals (Rocky 2026-12-06): no line of sight (melee and ranged), beyond the weapon's Extreme
  range, and melee out of reach. Melee reach was Range 1 (1 m) plus a 0.25 m tolerance, and on a
  square grid at least the edge gap between tokens in diagonal squares, so squares that touch were
  always in reach; **stage 17 replaced it**: reach is the weapon's (Range 1 or 2), by distance only,
  and a medical action needs the patient within Range 1 ("Built (stage 17)" above). Players: the Actions tab's target list
  shows the refusal and starts nothing; NPC agents: `attack` fails with the reason before anything
  reaches the GM. The GM: the GM table's character modal shows the refusal with **Allow anyway**
  (`TargetingAttackerData.AllowedByGm`); the attack panel then says "Allowed by the GM: ...". An
  allowed attack beyond Extreme is shot at Extreme.
- Cover is for ranged attacks only: the defender's panel starts at the map's suggestion and says
  so ("The map suggests half cover"; "changed to ..."), an NPC agent's `defend` without `cover`
  takes it (`NpcAgentActions.GetSuggestedCoverAsync`), and a defender who never answered gets it
  with the passive defense at the end of the round (`ExchangePayments.EndOfRoundAsync`). Full
  (no line of sight, an attack the GM allowed anyway) becomes ThreeQuarters, the most the rules
  count.
- The facts are taken when the attack is started (as the targeting panel's other defaults are), and
  again when the exchange resolves (stage 19, "Map facts at resolution" below: since then, tokens moving
  during the exchange count).
- Picking targets: a click (no drag) on a token calls `TokenClicked(id)` in `MapView` (an additive
  callback in `threa-map.js`). On the Play page's Map tab a click on a character the player may
  attack (the Actions tab's targets: not themselves, not hidden NPCs) shows a card with the facts
  and **Melee** / **Ranged (weapon, category)** buttons, built and checked as above and started
  through the page's `InitiateTargeting`, the Actions tab's entry point; a refused one is disabled
  with its reason. The Actions tab's target list shows each target's facts too. Nothing is sent
  per mouse move: no hover readout; the facts show on the card and in the attack screen. A GM's
  click does nothing new yet (the GM attacks from the character modal).
- Area templates: an **Area** tool on every map view (Play, GM table, the table-facing screen):
  a circle (radius, 3 m by default: a grenade), a cone (length and angle, 60° by default) or a line
  (length and width, 1 m by default); click where a circle lands, press and drag the way a cone or
  line points. `MapTemplate` (`GameMechanics/Map/MapTargeting.cs`) makes the shape in meters and
  `MapTemplate.TokensIn` lists the tokens whose footprint overlaps it (`MapGeometry.TokensIn`,
  footprints from `SizeMeters`), from the viewer's own view (a player isn't told about hidden NPCs)
  and where the tokens are now. The list is shown under the toolbar, and those tokens are ringed;
  it is information: the GM applies the effect, as the rules say. Templates are transient: drawn
  for the viewer who placed them only, not stored, not shared; a new scene clears them.

### Regions and triggers

A region is a shape with zero or more triggers:

- **When**: a token enters; a token leaves; a token ends its round inside; the GM fires it by hand.
- **Then**, any of: tell the GM (always); stop the token at the edge; show a message to the table
  or the player; reveal or hide a layer; apply an effect template to the token's character
  (through the existing `EffectSetter` path); deal a fixed amount of damage (stage 24); open, close
  or lock a door; switch a light; move the token (a pit, a teleporter, stairs to another scene).

Filters: player characters only, NPCs only, once only, armed/disarmed.

A **trap** is a region on a GM layer: enter → stop the token → the GM gets a prompt (in the same
card style as NPC proposals) showing what it would do. Recommended default is **GM confirms**;
"automatic" is a per-trigger setting. Triggers never roll for a player: a trap that calls for a
check tells the GM, who calls for it.

Regions also carry passive properties: difficult terrain, darkness or light, "obscured" (fog
cloud). (Built: difficult terrain, stage 9; impassable and clear ground, "Impassable and clear ground" under "Movement"; magical darkness, stage 15, `MapRegionDto.Darkness`.) Whether a trap is noticed: a region's notice TV and the Search action (stage 22, "Built (stage 22)" under "Decisions on #293"); a passive check on approach stays the GM's.

**Built (stage 9): regions and triggers.**

- Model (`Threa.Dal/Dto/MapDto.cs`, JSON in the map and scene documents, no migration):
  `MapRegionTriggerDto` { Id, When (`TokenEnters`, `TokenLeaves`, `TokenEndsRoundInside`,
  `Manual`), Automatic (false: the GM confirms, the default), Armed, OnceOnly, Fired (a scene's state;
  never set on a library map), Who (`Anyone`, `PcsOnly`, `NpcsOnly`), StopToken, Message +
  MessageTo (`Table`, `Player`), RevealLayerId, HideLayerId, EffectTemplateId (+ EffectName, the
  template's name when chosen, for the prompt), DoorId + DoorState, MoveToRegionId or MoveToPoint,
  GmNote }. A document stored before stage 9 (triggers with only an id) reads as armed, GM-confirmed,
  on entry, doing nothing but telling the GM. "Tell the GM" isn't a setting: every trigger does.
  "Switch a light" and "stairs to another scene" aren't there yet (lights are stage 5's, other scenes
  later); "deal damage" isn't an action: the GM note says it ("Dodge check TV 8 or fall: 2d6") and
  the GM deals it, as triggers never roll.
- Editor (`GameMechanics/Map/MapRegions.cs`): `MapRegionEditor` (a library map's owner or an
  administrator) and `SceneRegionEditor` (the table's GM) draw a rectangle (two corners), circle
  (middle and radius) or polygon (its corners) on the document's Regions layer (made if missing,
  hidden from players), change a region's name, notes, terrain and triggers (sent as the region's
  JSON; `MapRegionChanges.Update` keeps every trigger's stored `Fired`, so an edit from a copy read
  before it fired doesn't re-arm it; values are cleaned: unknown enums, a door that isn't one, a
  layer or region that isn't there are dropped; texts trimmed and capped), re-arm a region's spent
  triggers, or delete it; each a unit of work with the version it read, as the wall editor. A
  region's shape isn't changed once drawn (delete and redraw). The scene editor publishes
  `MapUpdateKind.RegionsChanged` (only the GM's views fetch again). Up to 1000 regions a map and 10
  triggers a region.
- Players are never sent regions: `SceneView` has none (and never had); the GM's editor reads
  `SceneRegions` (the table's GM) or `LibraryMapRegions` (the map's owner). Only what a trigger does
  reaches players. (Later: a found trap's outline, `SceneView.FoundRegions`, stage 22; and a power cast
  on a place, its shape and label only while their side sees it, `SceneView.Places`, design/POWERS.md
  "Built (stage 7)"; drawn by `setPlaces` just under the fog, never interactive.)
- Inside a region = the token's **middle** strictly inside its shape (in meters); a token standing
  on the edge isn't, and a path along an edge doesn't enter (as `PathLength`). Object tokens never
  fire triggers.
- Moves (`TokenMover`): the checked path (from where the token is stored to where walls let it stop)
  is walked through every region (`RegionTriggers.Crossings`: each edge crossing in order, so a move
  straight through a region enters and leaves it); each armed trigger on a matching crossing fires
  once per move. **A player's move** stops at the first crossing with a `StopToken` trigger,
  `RegionTriggers.StopStandoffMeters` (5 cm) short of the edge (outside it, never behind the start);
  nothing further along fires, and the move is metered only that far (a stop can make a too-long move
  fit). The player is told "Something stops the move here." (not why). **The GM's moves fire
  triggers too (Rocky to confirm)**, with the GM confirming by default, but are never stopped (the
  GM's moves go where they are dropped, as walls don't stop them). Once-only triggers are marked
  fired in the move's unit of work; a move refused for the round's limit fires nothing.
- Round end: `TableTimeService.AdvanceRoundsAsync` (the GM's End round, in combat or out) fires the
  active scene's `TokenEndsRoundInside` triggers for the tokens inside, once per advance however
  many rounds it is (time skips don't fire them; Rocky to confirm), **after** the characters' round
  processing, so an effect a trigger puts on starts at the table's time (fired before it, the
  effect's clock sync put the character a round ahead of the table).
- `SceneTriggers` (scoped service; `GameMechanics/Map/SceneTriggers.cs`) dispatches what fired: a
  GM-confirmed trigger becomes a `TriggerPrompt` in the `TriggerPromptQueue` (a singleton, in memory
  as NPC proposals are: a restart drops pending prompts; the same trigger waiting for the same
  token isn't queued twice); an **automatic** one is done at once, and the GM gets a notice card
  saying all it did (dismissed with OK), unless its token is one players don't see (a hidden NPC):
  then the GM is asked instead, so nothing gives the NPC away. **The table's activity log never
  names a region and never carries a message meant for one player** (Rocky to confirm the wording):
  it gets only what the party could see happen, "Alia sets something off: Prone on Alia." (an
  effect, a token moved; a door or layer is left out, as it could give a secret door or room away;
  stage 24 tells the table of a door the party has seen and of a layer change, without names: "Built
  (stage 24)"),
  and names only tokens the party sees now (stage 5 vision: every party character's sight, the
  party's own tokens; a goblin behind a wall isn't named, and when vision can't say, nobody is); a
  message to the table is its own announcement; a failure (a round-end check that failed too) goes
  to the GM's notice and the server log only. One firing is one trigger with all its tokens: three
  tokens ending a round in a region make one prompt (or one run: the table's message, a door, a
  layer once; the effect and move for each). The queue is kept in bounds: 50 a table (oldest
  notices dropped first), notices expire after 2 hours and prompts after 24, a trigger's notices
  are merged ("(2 times)"), and a scene's prompts go when the map is taken down or another put up,
  the scene is deleted or the table is. Spending a once-only trigger tells the GM's region views
  (`RegionsChanged`); the GM's map fetches regions only then, on another scene or after the GM's
  own region commands. Doing a trigger reads it as
  stored now and does: the message (to the table: the activity log, as an announcement, and a
  banner on every map view; to the player: a banner on that player's map only; nothing for an NPC's
  token), the layers (stage 6: `SceneLayerReveal`, as the GM's `LayerRevealer` does it, so a
  revealed or hidden overlay or object layer's art, objects, walls, lights and regions come into or
  go out of play together; the trigger editor offers only those layers, and a region on a hidden
  layer doesn't trigger: `MapLayers.RegionsInPlay`), the door (`ISceneDal.SetDoorStateAsync`, as
  `DoorSetter` sets it), the effect (the template through `EffectSetter.ApplyTemplateAsync`, the GM
  effect command's own path: the template's type, name, state, duration and next effect, source
  "GM", the character's clock brought up to the table's; a `CharacterUpdateMessage` follows), and
  the move (to a point, or into another region: free squares inside it, nearest its middle first; a
  concave polygon's middle is a point inside it, the sampled one farthest from its edges, when its
  centroid falls outside; read and moved in one unit of work, as the door's check and set are; no
  triggers fire on the way). A part that fails says so and the rest goes on.
- The GM's prompts: a **Map triggers** card in the GM table's "Waiting on you", in the NPC proposals' style: "Adalet entered Pit trap (stopped at the edge):
  put Stunned on Adalet?" with the GM note under it and **Apply** / **Ignore** (just **OK** when it
  only tells the GM): `TriggerResolver` (the table's GM) runs it, or drops it. What was applied goes
  to the table's log as above ("Adalet sets something off: Stunned on Adalet.").
- Manual fire: the region list (the Regions tool) has a **Fire** button per trigger: `TriggerFirer`
  (the table's GM) runs it on the active scene for every token inside the region that the trigger is
  for (none inside: only what concerns the scene), armed or not, without marking it fired; the
  table's log says "Something happens: ..." for what players could see. Deleting a region clears
  the triggers that moved tokens to it.
- Canvas (`threa-map.js`, GM only): regions drawn under the tokens, faint fill and outline (red with
  an armed trigger, brown for difficult terrain, else blue), their names; `region-draw` (rectangle:
  drag corner to corner; circle: press at the middle, drag the radius; polygon: click corners, a
  click on the first or last corner, Enter or Finish ends it, Esc drops it, Backspace takes one back;
  snapping as the wall tool) calls `RegionDrawn`, `region-select` picks the smallest region under a
  click (`RegionClicked`). `RegionEditorPanel.razor` edits a region's name, terrain, notes and
  triggers (Apply saves), on the scene (`MapView` with `EditRegions`) and the library map's setup
  page (`LibraryMapCanvas`). Fixed on the way: a token's glide still running from an older update
  no longer carries it off after a newer one put it in place (fogged views reload on every move).
- Open for Rocky: whether the GM's moves should fire triggers; whether a stop should leave the
  token at the edge (as built) or let it step in (a pit's "you fall in" is the GM's Apply with a
  move); end-of-round triggers on time skips; prompts surviving a restart (a scene table instead of
  memory).

**Built (stage 24): stairs to another scene, damage, doors and layers in the table's log** (Rocky
2026-12-08, "Decisions on #293", questions 39 and 40).

- Model (`MapRegionTriggerDto`, JSON in the documents, no migration): `MoveToSceneId` (+ `MoveToSceneName`,
  the scene's name when chosen, for the prompt) and `MoveToScenePoint` (squares on that scene; its middle
  when none); `DamageSV`, `DamageType` and `DamageLocation` (the enums' names, as the DAL has no
  GameMechanics types). Cleaning (`MapRegionChanges.Update`): stairs are kept only on a scene and only to
  another scene of the same table (`SceneRegionEditor` passes the table's scenes; the stored scene's name
  is kept, the point clamped onto that scene), and they replace a move on this scene (`MoveToRegionId`/
  `MoveToPoint` cleared); a library map's stairs are dropped (it has no scenes). Damage: SV 1
  (`MapRegionChanges.MinDamageSV`; below it, no damage action) to `MapRegionChanges.MaxDamageSV` (30; default; for Rocky), an unknown type reads as Bashing, an unknown or
  missing location as the torso (`TriggerDamage.DefaultLocation`; default; for Rocky: a location is needed
  because armor covers locations and wounds are taken at one, and picking one at random would be a roll);
  no SV clears the type and location. Damage class 1 against the character's own class (default; for
  Rocky).
- **Stairs** (`SceneTriggers.StairsAsync`): **always a GM prompt**, whatever the trigger's automatic
  setting (`DispatchAsync`: "(automatic, but its stairs go to another scene: you confirm)"), since players
  see only the active scene. The prompt carries the scene (`TriggerPrompt.ToSceneId`/`ToSceneName`) and the
  card has **Also put Cellar up at the table**: `TriggerResolver`'s overload with `activateScene` runs
  `SceneActivator` (the GM's own command, so the GM's check runs again) after the move, if a token went
  (`TriggerRun.MovedToSceneId`; `ActivatedSceneId` says it was). Putting a scene up drops the prompts for
  other scenes (`TriggerPromptQueue.KeepOnlyScene`), but a waiting stairs prompt to the scene now up stays (it
  still makes sense: another party member's stairs); the checkbox says beforehand how many others would go
  (`WouldDrop`), and what applying did says how many went (`SceneActivator.DroppedPrompts`). Such a prompt,
  applied once its own scene is no longer up, takes **only its stairs** (`RunAsync`'s `stairsOnly`: the
  door, layers, light, message, effect, damage and move are for a map players no longer see, so they
  aren't done or logged); the GM reads "the rest of the trigger was skipped (that map is no longer up)"
  (`SceneTriggers.SkippedOffMap`). What applying did says whether a part wasn't done
  (`TriggerOutcome.Failed`, `TriggerRun.Failed`, `TriggerResolver.Failed`, `TriggerFirer.Failed`): the
  Map triggers card and the Fire button show that as an error, not by reading the text. In one unit of work: the target scene is
  read (gone, or not the table's: "The scene the stairs go to is no longer at the table.", the token
  stays), the tokens as stored now (one moved off the scene since stays), spread over free squares round
  the point as the GM places the party (`TokenLayout.Spread`, square grids); a character that already has
  a token on that scene has **that token moved** (one token per character per scene, `ISceneDal.AddTokenAsync`'s
  duplicate key), else its token is made there as it was (name, art, size, facing, elevation, light); the
  round's movement goes with it (`MovedThisRound`, `RoundSprint`, `RoundDifficultTerrain` copied onto the
  token there, new or existing, so stairs don't reset a round's metering); then its token here is removed
  (no token left here to take: "the tokens weren't taken to the other scene", told to the GM). Both scenes' views get `TokensChanged`. **Object tokens** never fire triggers,
  so stairs never move one. **An NPC's token** goes as a player character's does; its visibility is its
  character's, so a hidden NPC stays hidden there; its agent sees it off the map (`OnMap` false) until
  that scene is up (agents read the active scene). The GM's **Fire** button runs a stairs trigger at once
  (the GM asked; default; for Rocky), without putting the scene up (the scene list does that). A deleted
  scene's stairs elsewhere aren't cleared (another scene's document); they say so when applied and are
  dropped on the region's next edit.
- **Damage** (`CombatService.ApplyFixedDamageAsync`, `FixedDamageOutcome`): the target's equipped armor and
  Armor skill as `AttachDefenderEquipmentAsync` gives a defender (no shield: nothing was blocked) in
  `MultiDamageResolver` with `WeaponDamageProfile.FromSingle(type, 0)` at the fixed SV, then
  `ApplyDamageAsync` (pending FAT/VIT, wounds at the location, the armor's durability written to the items),
  and an incapacitating hit breaks concentration (`BreakConcentrationIfIncapacitated`; no concentration
  check, as it isn't an attack: default; for Rocky). The trigger makes no check of its own; the damage path's own rolls
  (the armor skill check, the damage table's dice) are made as for any hit. `SceneTriggers` runs it on the
  stored character in one unit of work (`GmCharacterChange.RunAsync`, the clock brought up to the table's,
  as wounds are timed), for each token's character, automatic or GM-confirmed, and publishes a
  `CharacterUpdateMessage` (Damage), so an NPC's sheet and agent see it as any damage. The GM sees what
  was dealt: the notice card, or (applying a prompt) an info line on the Map triggers card, "dealt Alia SV 4
  Bashing (Torso): 3 FAT and 1 VIT damage (armor: Breastplate: 40 → 38)" or "no damage (the armor took it
  all)". The table reads it as an exchange's hit is logged, only for a token the party sees: "Alia sets
  something off: Alia takes 3 FAT and 1 VIT damage."
- **The log** (`TriggerOutcome.OwnLine`, `TriggerLog`): the wording stays ("Alia sets something off: Prone on
  Alia.", never a region or layer name, never a message meant for one player); stairs add "Alia left the
  map" (the other scene's name is the GM's). Door and layer changes are their own lines, each once a firing:
  a **door** (or shutter) the party has seen (`PartyView.SeesDoor`: shown to players, so not secret and on a
  layer in play, and any party character has explored it or sees it now: the union of the party's
  characters, per-character or shared vision alike, as a player's `SceneView` sends doors; read before the
  trigger changes anything) that opens or closes as players see it (locked looks closed: `TriggerLog.DoorChange`)
  → "A door opens." / "A door closes." ("A shutter opens." / "A shutter closes." for a shuttered window;
  default; for Rocky); a **layer** revealed **or hidden** → "The scene changes." (hiding too, as it changes
  what players are shown; default; for Rocky), never the layer's name.
- Editor (`RegionEditorPanel.razor`): **Damage (SV)** (empty: none) with the type and location; the **Move
  the token to** list gets "Another scene (stairs: always asks you)" with the table's other scenes
  (`SceneRegions.OtherScenes`, a scene's editor only) and the spot on it (squares, its middle at first).
  `TriggerPromptsPanel.razor`: the put-up checkbox on a stairs prompt and what applying did.
- Tests: `MapTriggerActionTests`.

### NPC agents (MCP)

Agents can't look at a picture, so they get the facts for one NPC at a time:

- `get_surroundings(npc)`: every token the NPC can see with distance, range value, bearing, cover
  from the NPC, whether it's in reach; doors and exits it can see; its movement left this round.
- `move(npc, to | toward target, distance)`: the server finds the path (straight line, then around
  walls). First a proposal like any other action; **Rocky 2026-12-07: agents move their NPCs at once**
  ("an agent should be able to move an npc it controls"): not a proposal, the GM watches the map and
  gets a notice of each move (see "Built (stage 10)").
- `attack` gains nothing new: range and cover are filled in server-side.

**Built (stage 10): NPC agents on the map.**

- **NPCs see for themselves** (`SceneVisibility.GetNpcSightAsync`): the same geometry as a player
  character's (sight polygon, light, the darkness switch, `MapVision.Sees` for tokens), from the NPC
  token's middle. An NPC sees every character token (NPCs hidden from players too: they are in the
  fiction, only not shown to the players) and objects that aren't hidden. **Computed only when its
  agent asks** (`get_surroundings`, `move`, `attack`) and the scene's state changed since the NPC's
  last look (per NPC in `SceneVisionCache`; its sight polygon kept while it and the walls stay put), so
  scenes cost nothing more for NPCs nobody asks about, and what players are sent is unchanged.
  - Its explored cells and last-seen records are kept like a player character's, in
    `SceneExploration` (migration 13: `IsNpc`, set too on rows stage 5 had made for NPCs, the GM's
    fog brush on one), and kept apart: `ISceneExplorationDal.GetExplorationAsync`
    gives the party's rows unless asked for the NPCs', so Shared vision, the GM's party fog, the fog
    brush and view-as never see them; a row's `IsNpc` is set when it's added and never changes, the fog
    brush (`FogEditor`) refuses an NPC ("The fog brush is for the players' characters: an NPC sees for
    itself.") and `SceneVisibility.EditAsync` leaves NPC rows alone (a party reset too). They go with
    their scene, table and character as the rest do.
  - Because an NPC looks only when asked, **what happens between two looks isn't noticed** (a player
    character who crosses its view and leaves between them was never seen), and a token it saw at its
    last look and doesn't now was **last seen at that look** (the record is timed with each look that
    sees it, and keeps that time when it's lost; the cached sight is per game time as well as per
    state, so a later look with nothing moved still times them), not at the moment it's noticed missing. In combat the
    agent looks every time an NPC decides, so this is close; a decision for Rocky if eager sight (every
    NPC on every state change, as for the party) is wanted.
  - No "seen on the way" for NPCs (a moving NPC looks from where it ends up).
- **`get_surroundings(npc)`** (`NpcAgentActions.GetSurroundingsAsync` over `NpcMapQueries`; no proposal,
  but not marked read-only: looking updates what the NPC remembers; `Threa/Mcp/NpcAgentActionTools.cs`): `NpcSurroundings` with each token it sees
  (`NpcSeenToken`: character id, name, PlayerCharacter / Npc / Object, position in squares, meters edge to
  edge, range value, bearing in degrees clockwise from north = up the map and compass point, the cover the
  token has against the NPC's ranged attack (`MapCover.Suggest`, Full read as ThreeQuarters as the rules
  count it), in melee reach (since stage 17 its longest melee weapon's reach, `MeleeReach`, with a line of sight), moving this round, down
  (dead or passed out), hidden from players); `LastSeen` markers (`NpcLastSeenMarker`: the spot, its
  distance and bearing, seconds and "2 rounds ago"), **never a lost token's true position**; the doors it
  sees (`NpcVisibleDoor`: Door or Secret, Open / Closed / Locked as they are, its middle; a door is seen
  when a point just either side of it is in the NPC's lit sight); its own position, the map's size and
  meters per square, whether the GM locked tokens; in combat `Movement` (moved, the round's limit,
  left, the sprint taken, difficult terrain, the next sprint, its limit and why the NPC can't take it,
  `CombatService.SprintRefusal`). Without a map up, or a token for the NPC, `OnMap` is false with a
  message ("play without positions"). The NPC agent's tools are its only way to the map: it gets no
  `SceneView`.
  - **No exits**: the map has no exit concept yet (a region that moves a token to another scene is
    stage 9's); doors are what it gets. A question for Rocky: what an exit is (map edges? marked regions?).
  - Secret doors are listed (as Secret) with their real state: NPCs are the GM's and may know their
    home's doors; the agent decides what its NPC knows. A question for Rocky. NPCs don't search (stage 22):
    the agent has no search tool, and `MapSearch` refuses an NPC.
- **`move(npc, toward | x,y, distance?, sprint?, payWith?)`** (`NpcAgentActions.MoveAsync`): **made at
  once** (Rocky 2026-12-07: "an agent should be able to move an npc it controls"; it was a proposal of
  kind `Move` until then, and that kind is gone). The result is `Done` with "Goblin moved toward Alia (9
  m, now within reach), now at (7.5, 1.5); it sprinted. Moved 9 of 9 m this round.", "Goblin moved
  toward Alia (3 m), now at (3.5, 1.5); 12 m short of the whole way (it doesn't sprint (sprint: none))",
  "... to (5.5, 1.5) ...", "... toward where it last saw Alia (2 rounds ago) ..."; a move that can't be
  made is a tool error (`AgentActionException`) with the reason. The GM sees the token move (`TokenMoved`,
  as any move) and gets a **GM-only notice** on the map panel (`TriggerPromptQueue`, as a blind miss's:
  "Goblin (agent) moved: 9 m east toward Alia, now within reach, sprinted (1 AP + 1 FAT)"; an NPC's moves
  on a scene merge into one notice, `NpcAgentActions.MoveNoticeKey`, "(3 times)", keeping its id so the
  GM's OK racing a merge still dismisses it, until the GM dismisses it); never the table's log, so a hidden NPC's move gives players nothing. The GM moves or turns the
  token back by hand if they don't like it.
  - **The way** (`MapPathfinding`, pure, meters): a straight line when no wall or closed door that
    stops movement is in the way (as `MapGeometry.PathBlocked` checks a player's move), else A* over
    the middles of the grid's squares, eight ways, each step checked the same way (walls bucketed by
    square so a step checks only walls near it), then straightened (each point kept goes straight to the
    farthest point it can). The search looks at up to `MaxExpanded` (40 000) squares, so a map of up to
    200 × 200 squares is searched whole and "no way" there is certain; past that it gives up and says so
    ("The way there is too long to work out: move Goblin closer first", `MapPathfinding.Search`'s
    `GaveUp`). Other tokens are no obstacle on the way (nothing checks moving through them anywhere), but
    **a move never ends on another character's token** (footprints overlapping): a point there is
    refused ("Borin is there." only when the NPC sees Borin; else "That square is taken.", so the agent
    can't probe squares for hidden tokens), a cut-short move stops on a free square
    (`MapPathfinding.Cut`'s `free`), and a last-seen spot someone stands on is approached to the
    nearest free square. **Doors are never opened**: a way only through a closed (or locked, or
    secret) door the NPC sees is refused as "a closed door is in the way (the GM opens doors)", found by
    searching again with the doors it sees open (a door it doesn't see, a secret one above all, is
    never named); no way at all is "can't find a way there". An agent door tool is a later step.
  - **Toward a character it sees**: the end is the nearest square (along the way) whose middle is
    within melee reach of the target (since stage 17 the NPC's longest melee weapon's reach, by distance), from
    which it has a line of sight to it, and where its token wouldn't overlap anyone's, the target's
    included; already in reach is refused, and so is a target with no such square it can get to ("can't
    get within reach of Alia: no free square in reach of it", a corridor with someone in the way). **Toward one it has lost sight of**: to the last-seen spot (it goes to look). One
    it has never seen (or that isn't on the map) is refused without saying which: "doesn't see Alia and
    hasn't seen it on this map".
  - **Metering, as a player's** (stage 8): out of combat free; in combat the move must fit the round
    (`MapMovement`, with difficult terrain on the way counted). When it doesn't fit, the move takes
    the **lowest sprint that allows the whole way** (policy `sprint`: `"sprint"`, the default, only a
    sprint action, 9 m; `"fullround"` also a full-round sprint, 25 m; `"none"`), paid with `payWith`
    (default `ActionCost.DefaultType`: 1 AP + 1 FAT when the NPC has the FAT), if the NPC can pay
    (`CombatService.SprintRefusal`); if none allows the whole way it takes the highest it may and
    **stops short**: at the round's limit, or at `distance`, cut to the middle of a square within the
    meters (`MapPathfinding.Cut`; else at the exact cut). The result says how far short and why. A
    full-round sprint is never taken unasked (it costs the NPC its round). Difficult terrain lowers the
    limit only when the part walked crosses it: a way that reaches difficult terrain past where the
    round's movement ends is cut at the ordinary limit (as long as that part stays out of it).
  - **Once planned** (with the table's state as it is: "toward" is toward where the target is now), the
    token moves at once through **`TokenMover` as the table's agent**: a new `Execute`
    taking the waypoints (`MapPoint[]`, squares; `MapMoves.Walk` checks a path of several legs as
    `Check` checks one) and, when the plan needs it, the sprint and its cost. The agent is **not the GM**
    there, so its NPC's move is checked against walls and **metered like a player's** (`MovedThisRound`,
    the round's limit) and the sprint is paid by the NPC through `CombatService.Sprint` in the move's
    unit of work (`TokenMover.SprintTaken` says what the move paid,
    and **region triggers fire along every leg as for a player's move**: `RegionTriggers.PlanMove` takes
    the path, a stop trigger ends the NPC's move at the region's edge on whichever leg it crosses, and
    only the way walked to there is metered; the agent's result says "but stopped at (x, y) after 2.3 m:
    Something stops the move here." as a player's move is told, never the region or its trap ("didn't move
    ...: Something stops the move here." when the edge was right where it stood; `TokenMover.WalkedMeters`),
    with "now at" where it is after the triggers the move fired (an automatic one may move it on), and the
    GM gets the trigger's prompt as for a player's move; the planner knows nothing of regions, as players don't),
    and the agent's result says "it sprinted" only then), the moving flags follow and leaving an
    opponent's reach is logged; a move the GM makes by hand stays free. The lock (`TokensLocked`)
    refuses the agent as it refuses players (the GM unlocks), and an NPC that can't act can't move in
    combat. `AccessChecks.CanMoveTokenAsync` lets the table's agent move NPC tokens of its table's
    scenes (not player characters'). The move publishes `TokenMoved` as any move does. A move of an NPC
    hidden from players isn't logged (`TokenMover` logs nothing for a token players don't see: the log is
    the table's). A move `TokenMover` refuses is a tool error with its reason; one a wall stopped short is
    `Done` with where it stopped.
- **`attack`** uses the NPC's sight: a target it doesn't see now is refused before the GM sees anything
  ("Goblin can't see Alia (get_surroundings lists what it sees). (The GM can allow it from the GM
  table.)"), checked after stage 7's map refusals (a wall in the way still says "no line of sight";
  this catches what's in line but unseen, in the dark); the agent itself still reads every character in
  `get_table_state`. The tool's description now lists the map refusals.
- Tests: `MapAgentTests` (sight, markers, doors, darkness, the way round walls, reach, sprint, the
  round's limit, doors refusing, never-seen targets, the lock, the agent's `TokenMover` rights, the
  unseen attack, `MapPathfinding`, bearings; since 2026-12-07 the move made at once: no proposal, the
  sprint paid, a full-round sprint, no movement left, can't act, a player character's token, a stop
  region, stopped before its first step, an automatic trigger moving it on, the GM's merged notice keeping
  its id, a hidden NPC's move out of the table's log, two moves at once for one NPC run one after the other
  (a per-NPC gate, gone once no move holds it)).

## Client

**Decided (Rocky 2026-12-06): a GPU renderer, with room for spell and explosion effects.** The
map is drawn with **PixiJS** (WebGL / WebGPU; what Foundry draws with): a scene graph of
containers that maps onto the layers, sprites for tokens and art, masks and blend modes for fog
and light, filters and shaders for glow, blur and distortion, and particle emitters. It is
vendored as one pinned ES module under `wwwroot/js/map/` and loaded by Threa's own module, so
there is still no JS build step. Panning, zooming and dragging happen entirely in the browser;
Blazor hears only finished gestures.

**Effects** are a layer above the tokens, driven by the server like everything else:

- An effect is a named, data-described animation (`fireball`, `explosion`, `muzzle-flash`,
  `heal`, `beam`): particles, a sprite sequence or a shader, with a duration. The set lives in
  the module and grows without touching the server.
- The server publishes `MapEffectMessage { Effect, From?, To?, Radius?, Color? }` when something
  that has one happens: a resolved exchange (a shot from attacker to target, hit or miss), an
  area template going off, an effect template applied, a trap. A viewer is sent it only if they
  can see where it happens.
- Which effect goes with what is data on the thing: an item template (a weapon or ammo's shot and
  impact), a spell definition, an effect template, a region trigger. Nothing is hard-coded by name.
- Lasting effects (a wall of fire, a fog cloud, a burning torch) are a region or a light with a
  looping effect attached, so they persist for late joiners and end with the region.
- A "reduce motion" setting on the client turns animations into a brief static marker.

**Built (stage 11): effects.**

- `MapEffectMessage` (`GameMechanics/Messaging/MapEffectMessages.cs`: TableId, SceneId, Effect,
  From?, To? in squares, Radius? in meters, Color? CSS hex) goes through its own per-table stream,
  `IMapEffectService` (in memory, `InMemoryMapEffectService`), next to `IMapUpdateService` and used
  the same way. Each point (`MapEffectPoint`) says which token it is anchored at, if any.
- Who gets it: each `MapView` filters on the server with `MapEffectVisibility.ForViewer` before
  anything reaches the browser (the browser gets the name, the points, the radius and the color, no
  token ids): another scene's effect is dropped; a point anchored at a token is seen only if the
  viewer was sent that token (a player's view holds only the tokens their characters, or the party,
  see now, never hidden NPCs: a shot at a token they don't see plays for the GM only; a shot, beam
  or muzzle flash *from* one isn't sent to them at all (`MapEffectNames.Travels`: drawn without its
  start it would look like a hit), while its impact or miss still plays at the target, which keeps
  only its end); a bare point (a template's blast) when their fog says they see it now
  (`MapEffectVisibility.PointSeenBy(view.Fog)`: inside an eye's sight polygon, and there lit or
  within its darkness radius, as stage 5 works out "visible now": a wall stops it even in the
  dark), an area when its middle or one of 8 points just inside its edge is. The GM's own view (the fog as a
  tint) and the agent's see every effect; the GM viewing as a character sees what that character
  would.
- What publishes: `MapEffectPublisher` (scoped, `GameMechanics/Map/MapEffects.cs`). A targeted
  exchange's effects are published by `ExchangePayments` when it **resolves** (the manager's
  `Resolved` change, once per exchange, whatever happens to the hit's save, so a retried save
  doesn't play them late; in a scope of its own, started and not awaited; any failure is logged,
  never the exchange's). On the table's active scene, with the target's token (none without a
  scene or that token): a ranged attack plays its shot from the attacker to the target (only when
  the attacker has a token too), then `impact` on the target on a hit (`explosion` with the blast
  radius for an area weapon or round) or `miss` beside it; a melee hit `impact`; a successful
  medical action `heal` on the patient. A ranged attack's names are taken when the attack is built
  (`AttackOptions`: `RangedWeaponInfo.MapEffects`, carried in `TargetingAttackerData.MapEffects`,
  a `MapShotEffects` with the blast radius), from the round loaded then, as its damage modifier
  is; an attack built without them gets them looked up when it resolves.
  `PlayOnCharacterAsync(table, character, effect)` is the hook for region triggers (stage 9) and
  effect templates.
- Names are data: a ranged weapon's and a round's settings carry `shotEffect`, `impactEffect` and
  `effectColor` (`RangedWeaponProperties`, `AmmunitionProperties`, both `IMapEffectSettings`; JSON in
  `CustomProperties`, read and written through `ItemTemplateEdit` as before). The round's win over
  the weapon's, the weapon's over the defaults (`shot`, `impact`); `none` plays nothing
  (`MapEffectChoice.Ranged`). The item editor's ranged section and Ammunition tab have the fields
  (`MapEffectFields.razor`: a dropdown of `MapEffectNames.Known`, and a hex color; a color that
  isn't one stays in the box with a message and isn't saved). Names and colors are normalized on
  the server (`MapEffectNames.Normalize`, `NormalizeColor`: lower-case letters, digits and dashes;
  `#rgb`/`#rrggbb`), so nothing else reaches the canvas.
- The GM's **Play effect** on a placed area template (`MapEffectPlayer`, the table's GM): an
  `explosion` at a circle's middle with its radius, or halfway along a cone or line with half its
  length (`MapEffectPlayer.BlastOf`); every map at the table plays it. Templates stay the placing
  viewer's own; only the blast is shared.
- Client (`threa-map.js` `playEffect`): a container made on first use, over the tokens, templates
  and ruler and under the pings for everyone. A fogged player's is masked to what they see now
  (`maskEffects`: each eye's sight polygon, where lit or within its darkness radius, as the fog is
  cleared), so nothing draws over the fog and a blast seen only at its edge shows only there; the
  GM's tint and views without fog aren't masked. The set (`EFFECTS`, looked up by own name only):
  `shot` (a tracer with a muzzle flash), `beam`,
  `muzzle-flash`, `impact` (a burst and sparks), `miss` (a puff past the target), `explosion` (a
  flash and ring out to the radius, sparks), `heal` (a glow and rising crosses); any other name a
  plain ringed marker; a shot or beam without its start draws nothing (the server never sends one).
  Each has a duration (0.2–1.3 s) and its Graphics is destroyed at the end. An
  impact on a point a shot is still flying to waits for it to arrive. With `prefers-reduced-motion`
  every effect is a still marker for about a second (a shot or beam: a line to the target).
  `shownEffects()` lists what is playing (for browser tests).
- Not done: effect templates naming a map effect (stage 25 did it: "Built (stage 25)" below), lasting
  effects (regions and lights, later stages), spell effects (magic isn't wired up), one tracer per
  round of a burst (one shot plays).

**Built (stage 25): default effects by weapon kind, effect templates naming a map effect** ("Decisions
on #293", questions 46 and 47).

- **What kind of ranged weapon** (one place: `RangedWeaponKinds.Of`, `GameMechanics/Combat/RangedWeaponKinds.cs`;
  a `RangedWeaponKind` Unknown / Bow / Crossbow / Firearm / Energy / Thrown, read only for the map, never by
  the rules). From what the item template already has, the first that says wins: (1) thrown: the ranged
  settings' Is Thrown, or weapon type Thrown; (2) energy: the loaded round's Is Energy Ammo, reload type
  Battery, a main damage type of Energy (the ranged settings' per-type modifiers, the round's, the
  template's weapon damage or damage type; the type with the highest modifier, above 0), or an ammo type
  with the word "energy", "laser", "plasma" or "blaster", or that is just "blast"; (3) the weapon type: Bow,
  Crossbow; Pistol, Rifle, Shotgun, SMG a firearm; (4) the skill (the ranged skill, else the related skill):
  "crossbow"; "bow", "longbow", "shortbow" or "archery"; "throw", "throwing", "thrown", "sling" or
  "slingshot"; "gun", "handgun", "shotgun", "pistol", "rifle", "smg", "firearm" (and plurals); (5) the ammo
  type: "bolt" a crossbow, "arrow" a bow; else unknown. Each is a whole word of the name (split on anything
  but letters): a blowgun or speargun isn't a firearm, a blasting cap or blast grenade isn't energy. Energy
  goes before the weapon type because a blaster is a Pistol.
  Default; for Rocky: the ammo-type words for energy (the live Hand blaster is a Pistol on the handgun skill
  whose only energy sign is its ammo type "blast"), and a sling's stone as a thrown object.
- **The default shot** is `MapEffectChoice.DefaultShot(kind)`: `arrow`, `bolt`, `tracer` (firearm),
  `beam` (energy), `thrown`, and the plain `shot` for unknown. It is only the fallback of
  `MapEffectChoice.Ranged`: the round's setting, then the weapon's, then the kind's default, so any
  explicit setting wins (and `none` still plays nothing). `AttackOptions` passes the weapon's template
  (`MapEffectChoice.ForWeapon(template, ranged, round)`), and `MapEffectPublisher`'s lookup for an attack
  built without its effects reads the template too. The NPC agent's attacks are built by `AttackOptions`,
  so they get the same. The item editor's shot effect says what an unset one plays for that weapon
  ("default for its kind: arrow"; `ItemTemplateEdit.DefaultShotEffect`, the weapon tab's and the weapon
  implant's).
- **Impacts, misses and heals stay as they were** (no kind needed its own: an arrow or bolt hitting is
  the burst, a thrown grenade still explodes by its area setting). Default; for Rocky. A hit effect plays
  on the target with no start, so the item editor's Hit select offers only `MapEffectNames.ForImpact` (those
  that play at a point, and `none`), `ItemTemplateEdit` refuses a travelling one when saving
  (`MapEffectNames.ImpactTravels`), and one stored before that counts as unset at play.
- **Canvas** (`threa-map.js` `EFFECTS`): `arrow` (a shaft, head and fletching on a slight arc, pointing
  along it), `bolt` (shorter and faster, flat), `tracer` (a fast thin streak with a muzzle flash and a wisp
  of smoke), `thrown` (spinning end over end on a higher arc, its shadow on the ground line), all
  travelling (`MapEffectNames.Travels`: from an unseen shooter they aren't sent, as a shot isn't), and
  `aura` (a shimmering ring and rising sparkles on a token, or over a radius), offered for effect
  templates (a buff or spell put on someone). Reduced motion: the travelling ones are a still line, aura a
  still ring.
- **Effect templates name a map effect**: `EffectTemplateDto.MapEffect`/`MapEffectColor` (columns added by
  a migration, null for every existing template: default; for Rocky, no standard template was given one),
  on `EffectTemplate` and `EffectForm`. The Effect Templates page's form (`EffectFormFields`) has a Map
  effect select (`MapEffectNames.AtAPoint`: the known names that play at a point, not the travelling ones)
  and a color. `EffectTemplateCreator`/`Updater` check it (`EffectTemplateRules.CheckMapEffect`: blank or
  `none` is none; a travelling name or a non-name is refused, `BadMapEffect`; a bad color, `BadMapEffectColor`).
- **Played when a template is put on someone** on the table's active scene, at the character's token
  (`MapEffectPublisher.OnCharacterAsync`: a point anchored at the token, so `MapEffectVisibility` sends it
  only to viewers sent that token: nothing about a hidden or unseen token reaches a player). Covered:
  - the GM's effect form (`EffectFormModal`) adding a new effect: the form carries the picked template's
    map effect (shown, and changeable, in the form for a new effect), and `EffectSetter`'s overload with a
    map effect plays it; changing an existing effect plays nothing;
  - region triggers' effects (`SceneTriggers` → `EffectSetter.ApplyTemplateAsync`, automatic or confirmed,
    and `TriggerFirer`);
  - the GM table's batch Add Effect from a template (`BatchEffectAddModal` → `BatchActionRequest.MapEffect`,
    `BatchActionService.AddEffectAsync`: each character that got it and has a token).
  Not covered: an item effect or next effect copied from a template (a copy, not "applied": no template
  is known then).
  `EffectSetter` works the message out inside its unit of work and publishes it after the commit
  (`MapEffectPublisher.PlayOnCharacterAfterCommitAsync`, `IUnitOfWork.AfterCommit`: never on a rollback or a
  refusal; queued only once the character is saved, so a failed save inside an outer unit whose caller
  catches it and commits, as `SceneTriggers`' parts do, plays nothing); the batch publishes after its unit.
  Any failure is logged and never fails the change. The batch modal keeps the picked template's map effect
  only while the effect's type and name are still the template's (shown under the template button), and
  "Save as template" keeps it while the type is (as the template's state is kept).
- **The area template's Play effect** (`MapView`): next to the button, a select of Explosion (as before)
  and every effect template that names a map effect ("Fireball (explosion)"); `MapEffectPlayer` plays the
  picked one's name and color at the area's middle with its radius. The list is loaded once per GM view, in
  the background (never on the view's update path; a failed load is tried again with a later view after a
  wait that doubles, up to 5 minutes), and read again just before playing, so a template changed meanwhile
  plays as it is now; one deleted, or no longer naming a map effect, plays nothing (the GM is told to pick
  again). The batch's publish reads the scene and its tokens once for all its characters.
- Tests: `MapEffectStage25Tests` (the kinds table, the defaults, settings winning, `AttackOptions`
  carrying an arrow, the lookup's bolt, travelling names from a hidden shooter, the template rules, the
  form both ways, `EffectSetter` playing once saved / nothing without a scene, token, valid name or on
  an edit / nothing on a refusal / never failing, a hidden NPC's only for who was sent its token, the
  batch, a failed save inside a committing outer unit playing nothing, hit effects that travel refused
  and skipped, the editor's default for a weapon or implant, whole-word kinds: blowgun, speargun, blasting
  cap, blast grenade, the Hand blaster's "blast"; the batch's one message per character with a token);
  `MapRegionTests.Automatic_TemplateNamesAMapEffect_PlaysAtTheTokenOnceApplied`.

- `MapView.razor` (InteractiveServer) hosts the canvas. It subscribes to the table's
  `MapUpdateMessage`s, asks the server for **its viewer's** view, and pushes the difference to the
  module (`setScene`, `moveToken`, `setFog`, `setDoors`...).
- The module calls back for finished gestures only: `MoveToken(id, path)`, `ToggleDoor(id)`,
  `Ping(x, y)`, `PickTarget(id)`, GM edits. Nothing per mouse-move crosses the circuit.
- Where it shows: a **Map** tab on the Play page; a map panel on the GM table; and a full-window
  route for a second monitor or a table-facing screen (party view, no controls).
- Tools for everyone: ruler (meters and Range value), ping. For the GM: token placement, layer
  list with reveal toggles, wall / door / light / region editors, fog brush, view-as.
- Clicking a token offers the existing actions: attack opens the targeting exchange with that
  target; the GM's click opens the character modal.

**Built (stage 3):**

- Storage (migration 10): `Scenes` (Id, TableId, SourceMapId, Name, Json, TokensLocked, Version,
  CreatedAt, UpdatedAt; by table): the Json is a snapshot of the library map's document
  (`MapDocumentDto`), so editing or deleting the map later doesn't change the scene. `SceneTokens`:
  one row per token, in columns (the Token block above without `LayerId`, `ItemTemplateId` and
  `Light`, which later stages add), one per character per scene (a unique index); a move is one
  `UPDATE`. A table's active scene is `GameTables.ActiveSceneId`, **a column of its own, not part of
  the table's JSON**: table saves never write it, so a GM page holding an older table can't undo
  an activation, and setting it (`ITableDal.SetActiveSceneAsync`) doesn't move the table's version.
  `ISceneDal`; `SceneDto`, `SceneTokenDto` (read with its character's name, owner, NPC flag,
  `VisibleToPlayers` and portrait, joined, not stored) in `Threa.Dal/Dto/SceneDto.cs`.
- Deletes cascade: a table takes its scenes, their tokens and image uses; a character its tokens;
  leaving a table (or being archived, or joining another) takes the character's tokens on that
  table's scenes; deleting an image takes its image uses.
- Commands (`GameMechanics/Map/SceneCommands.cs`), each one unit of work, then a
  `MapUpdateMessage`: `SceneActivator` (table GM: `FromMap` snapshots a map the GM may manage into a
  new scene and puts it up, `Scene` puts one of the table's scenes up again, `None` takes the map
  down), `SceneDeleter`, `TokenPlacer` (table GM: one character in the free square nearest a point,
  or the party, every PC at the table, spread around a point by `TokenLayout.Spread`: nearest
  squares first, off the map and occupied squares skipped; placing a character already on the
  scene moves it), `TokenRemover`, `TokenLockSetter` (the scene's `TokensLocked`), `TokenMover`
  (`TokenMoveRule`: the table's GM any token, a player their own PC's; locked movement refuses
  players with a message, not the GM; a player moves tokens only on the active scene, so its lock
  covers every move; free movement, the token's middle kept within the map),
  `MapPinger` (any table member; nothing stored).
- `SceneView` is fetched **for a viewer**: the table's members only (`TableAccess.Member`,
  `AccessChecks.IsTableMemberAsync`: its GM, an administrator, a player with a character there, its
  NPC agent; not other GMs). A player's view leaves out NPCs whose `VisibleToPlayers` is false and
  hidden object tokens; the GM's and the agent's have every token (flagged `HiddenFromPlayers`).
  Each token says whether this viewer may move it (`CanMove`) and whether it's theirs (`IsMine`).
  `SceneList`: the table's scenes, for its GM.
- Images: `MapImageUses` (ImageId, MapId or SceneId) is kept by `MapDal.SaveMapAsync` (in the
  save's unit of work) and new scenes, and filled from the existing maps by migration 10, so the
  access check reads an index instead of scanning every document (`IMapImageDal.GetUsesAsync`;
  `GetOwnersOfMapsUsingImageAsync` is gone). `AccessChecks.CanReadMapImageAsync` adds, for a table
  with a scene that places the image: its GM and its NPC agent (every layer of every scene), and a
  player at the table only while the image is on a layer visible to players on the table's
  **active** scene (a GM layer's art, or a scene taken down, isn't theirs to download: ids are
  sequential). Only that player check reads a scene document, the active one. A player's
  `SceneView` takes the background only from a Background layer players see. Putting an image on a
  map stays narrower (`CanUseMapImageAsync`: uploader or owner of a map with it), so seeing an
  image at someone's table doesn't let a GM copy it into their own library.
- Live updates: `IMapUpdateService` (`GameMechanics/Messaging/MapMessages.cs`; in memory over the
  shared `InMemoryMessageBus`, per table). `SceneActivated`, `SceneDeactivated`, `TokensChanged`,
  `LockChanged`: each map view fetches its own `SceneView` again. `TokenMoved` carries the stored
  position and is applied only to a token that viewer was already sent (a hidden NPC's move never
  reaches a player's browser). `Ping` carries the point and who pinged. `NpcVisibilitySetter`,
  `NpcArchiver`/`NpcRestorer`, `TableCharacterDetacher`, `TableCharacterAttacher` (the table left),
  deleting a character (`CharacterEdit`) and the batch visibility and dismiss actions publish
  `TokensChanged` too, so revealing an NPC puts its token on the players' maps and a token that left
  goes; deleting a table publishes `SceneDeactivated`. A map view's first fetch goes through the
  same one-at-a-time reload as updates, and pushes to the canvas whichever finishes last.
- Client: PixiJS 8.23.0 vendored unchanged as `wwwroot/js/map/pixi-8.23.0.min.mjs` (the version in
  the name; README next to it), loaded by `wwwroot/js/map/threa-map.js`, which `MapView.razor`
  imports. Containers per layer (board, background, grid, tokens, ruler, pings); tokens are discs
  in a ring (gold: yours; blue: PCs; NPCs coloured and styled by their disposition —
  design/NPC_DISPOSITION.md "The map"; faded: hidden from players) with the portrait
  masked in, or initials. Pan (drag empty space or right-drag), wheel zoom, token drag (one
  `MoveToken` call on drop; on a square grid the token settles in the middle of its square; a
  refused move puts it back), ruler (meters and Range, `MapRange.RangeValue` mirrored), ping (Ping
  tool or Alt+click). Nothing per mouse move crosses the circuit. `prefers-reduced-motion` turns
  the ping animation into a static marker and token glides into jumps.
- Where: a **Map** tab on the Play page (at a table only); a Battle map panel on the GM table
  (put up a map from the library or an earlier scene, take it down, place a character or the party
  in the middle of the view, remove tokens, lock tokens, delete scenes); `/table/{id}/map`, the map
  alone for a second screen (no token dragging; ruler and ping), any table member.
- A portrait from another site is drawn only if that site allows cross-origin use (CORS);
  otherwise the token shows initials (WebGL can't draw an image the browser won't share). Stage 23:
  Threa stores a copy and the map draws that ("Built (stage 23)").

**Built (stage 4b): walls and doors.**

- Editor: the GM draws on the canvas (`threa-map.js` tools `wall-draw` and `wall-select`, on only
  with `setEditOptions({ editWalls })`): click points of a line, snapped to grid corners by default
  (a checkbox; Shift snaps the other way); Esc, Enter, a second click on the last point or the
  Finish button ends it, a click on the first point closes it, Backspace takes a point back. What a
  line becomes is a **kind**, a preset of the wall's settings (`WallKind`, `MapWallChanges.ApplyKind`
  / `KindOf`): Wall (Move, Sight, Light Normal), Object outline (`IsObject`; cover None until the GM
  sets it), Door, Secret door, Window (Move only). The edit tool selects a wall or door: kind,
  Move (passes / stopped), Sight and Light (none / limited / normal), one-way side, cover (objects),
  door state; Apply or Delete (`WallEditorPanel.razor`). Moving a wall's ends and splitting walls
  aren't there: delete and redraw. Drawn walls go on the Walls layer (made if missing, hidden from
  players like the importer's) and aren't `Imported`, so a re-import keeps them.
- Where: the library map's setup page (`LibraryMapCanvas.razor` over `LibraryMapView`; commands
  `MapWallEditor`, the map's owner or an administrator), and the GM table's map panel on the active
  scene (`MapView` with `EditWalls`; `SceneWallEditor`, the table's GM). Each command reads, changes
  and saves the document in one unit of work with the version it read (`ISceneDal.SaveSceneDocumentAsync`
  for a scene; the client sends a change, never a document). An edit of a wall's settings (`MapWallSettings`) sends
  the door state it started from too, and changes the stored state only if the GM changed it, so
  an edit picked before a player opened the door doesn't shut it again. A scene's edits don't
  touch its library map, nor the map's its scenes. The setup
  page turns the wall tools off while the page's other settings have unsaved changes (the map's
  version moves with each wall edit) and fetches the map again after each.
- What a viewer gets (`SceneView.Walls`, `MapWallList`): the GM, an administrator and the table's
  agent every wall with every setting; **a player only the ordinary doors** (to see and use them),
  a locked one as closed (they learn it's locked by trying it), never a secret door, wall, window or
  object outline. The art shows the walls; stage 5 will send only what the character sees.
- Moves (`TokenMover`, `MapMoves.Check`): a player's move runs from where the token is stored to
  the drop (the canvas has no waypoints yet) against the scene's walls in meters
  (`MapWallMapping.ToGeometry`, the one mapping later stages use), and stops `WallStandoff` short of
  the first wall or closed door; `TokenMover.BlockedReason` says "A wall is in the way." or "The
  door is closed." (a locked door says closed; a secret door is a wall). The stop point isn't
  snapped to a square. The GM's moves aren't checked.
- Doors (`DoorSetter`, any table member, the active scene): the GM sets any door, a secret one too,
  to open, closed or locked; a player opens or closes an ordinary unlocked door when one of their
  tokens can reach it (`DoorSetter.Reach`: its edge within `DoorSetter.ReachMeters`, 1.5 m, of the
  door, and no other wall or closed door between its middle and the door), and not while the GM
  has locked token movement; a secret door is "no longer there" to a player, a locked one refuses
  ("The door is locked."), only the GM locks. The state is set in place
  (`ISceneDal.SetDoorStateAsync`, `json_set` on that wall's entry) without moving the scene's
  version, which is the editor's. A player's click on a door toggles it (not on the bare
  `/table/{id}/map` screen); the GM's opens a menu (only where the GM edits walls) (open, close, lock, and "Reveal to players" for
  a secret door, which makes it an ordinary door and keeps its other settings and state,
  `MapWallChanges.Reveal`, to everyone; a player's character finds one by searching, stage 22, which makes
  it an ordinary door for that player only, or the party with Shared vision: `MapWallList` sends it as
  `MapWallChanges.AsFound`, and `DoorSetter` lets them use it). Drawn: walls light grey, objects orange, windows cyan, doors a bar (open: the leaf
  swung on its first end), locked red with a dot, secret violet (the GM only).
- Every change publishes `MapUpdateKind.WallsChanged`; each map view fetches its view again.

**Built (stage 23): map and table** (Rocky 2026-12-08, "Decisions on #293": questions 11, 12, 13 and 34).

- **Stored portraits.** A character's portrait (`ImageUrl`) that is an absolute http or https URL
  (`PortraitUrls.IsOutside`: another site's; a path on this site, a `data:` URL or none isn't) is
  downloaded once by the server and stored as a map image. `PortraitStore` (scoped,
  `GameMechanics/Map/Portraits.cs`) fetches it with `PortraitFetcher` and stores it with
  `MapImageService.StoreAsync`, the upload's own path (a temporary file, SHA-256, the 30 MB cap counted
  while streaming, the type and size sniffed from the bytes: PNG, JPEG or WebP up to 8192 px), as the
  character's player's image (its uploader). Storage (migration 22; 21 is the reach PR's): `CharacterPortraits` (CharacterId
  key, SourceUrl, ImageId, null for a failed try, AttemptedAt; indexed by ImageId), read and written
  through `IMapImageDal.GetPortraitAsync`/`SetPortraitAsync` (written only while the character's
  `ImageUrl` is still that URL, so a download that finishes after the portrait changed is dropped, and
  only while its image is still stored: a copy shared with a character deleted meanwhile may be gone, and
  then the try is recorded as a failure; review of #328); a character's row goes with it. The token's
  reader joins it for the character's current URL while its image is still stored
  (`SceneTokenCharacterDto.PortraitImageId`; a missing image is "not stored": the URL is drawn and the
  portrait asked for again), and `SceneTokenInfo.ImageUrl` is the copy's
  `/maps/images/{id}` once there is one, else the URL as before (a failed download: initials, as
  before). The character keeps its URL: other pages show it in an `<img>`, which needs no CORS.
- **Copies aren't left behind** (review of #328). A downloaded image is marked `MapImages.PortraitCopy`
  (migration 22; an upload of the same bytes by the same player clears it: it is that GM's map art
  then). A copy is deleted once no character's current portrait and no map or scene uses it. **The rule
  is GameMechanics'** (`PortraitCopies.DeleteIfUnusedAsync`; review of #328, CLAUDE.md "Rules stay out of
  the DAL"): it reads the image and its uses, then asks the DAL for a guarded delete by id
  (`IMapImageDal.DeleteUnreferencedAsync`: deleted only while no `MapImageUses` or `CharacterPortraits` row
  refers to it, and with the flag only a copy; the check and the delete are one statement, so a use that
  starts in between keeps it; the DAL decides nothing). It runs when `PortraitStore` replaces a row (a new
  URL's copy or failure), when the portrait is no longer another site's (`PortraitStore` deletes the old
  row, `IMapImageDal.DeletePortraitAsync`, guarded by its URL; `CharacterEdit`'s save asks for that too),
  when the character is deleted (`CharacterEdit`'s delete; `Threa.Admin`'s own delete leaves the copy),
  and for the copy just stored when the portrait changed while it downloaded. Two characters of one player
  with the same picture share one copy, kept while either uses it. **Caps per player** (for Rocky):
  `PortraitStore.MaxCopiesPerPlayer` 200 copies and `MaxCopyBytesPerPlayer` 200 MB, counting the copies
  of every character the player owns (a GM's NPCs are the GM's), leaving out the copy a new download
  would replace. One copy per character by construction, so the caps bound a player with many
  characters; past them the download isn't made (or the new copy is deleted) and it's recorded as a
  failure (`PortraitStoreResult.OverLimit`; tried again after 24 hours, the token keeps its initials).
- **When it's downloaded.** `CharacterEdit`'s save (insert or update) asks once the save is in, when
  the portrait changed to or from another site's. Characters that had one before stage 23 are asked for
  **lazily, when a scene with their token is viewed** (`SceneView`): only characters on a map need a
  copy, a migration can't download, fetching every character's URL at start would reach out to sites
  for characters never put on a map, and "on the next save" would leave them as initials until someone
  edits them. The asks go to `IPortraitDownloads` (`PortraitDownloadQueue`, a singleton: one download
  at a time, each in a scope of its own, started without the first caller's execution context (its user,
  an ambient unit of work); a queue of 256 that drops what doesn't fit, since the next view asks again
  (a dropped ask isn't remembered as asked); the same character and URL asked again within 10 minutes
  ignored, except from a save that changed the portrait (review of #328: one set back to a URL asked for
  minutes ago is asked for again, so its row and copy follow it)). Once a copy is stored,
  the character's tables get `TokensChanged` and their maps draw it. A failed try is recorded and that
  URL tried again only after `PortraitStore.RetryAfter` (24 hours); a new URL is tried at once.
- **The download is safe** (`PortraitFetcher`, `PublicAddresses`; the server fetches a URL a user
  typed): http or https only, on ports 80 and 443 only, no user name or password in the URL; the host
  is resolved by the server and refused unless **every** address is public unicast: never loopback,
  private (10/8, 172.16/12, 192.168/16, fc00::/7), link-local (169.254/16 with the cloud metadata
  address 169.254.169.254, fe80::/10, fec0::/10), carrier-grade NAT 100.64/10 (Tailscale's addresses),
  multicast, unspecified, broadcast and the reserved, documentation and benchmarking ranges, IPv6
  outside 2000::/3, Teredo and the IETF's 2001::/23, and an IPv6 address that carries an IPv4 one
  (IPv4-mapped, IPv4-compatible, NAT64 64:ff9b::/96, 6to4 2002::/16) unless that IPv4 address is public.
  The check runs before each request (a clear refusal before anything is sent) and again in the socket
  handler's `ConnectCallback`, which resolves the host once and connects to the very address it checked
  (no lookup in between, so a name that answers differently the second time, DNS rebinding, still
  can't reach inside). No proxy (it would be what the check checked), cookies, credentials or
  decompression; redirects followed by hand, at most 3, each checked the same way; at most 30 MB read,
  counted while streaming (a declared length over it refused before reading); 15 s for the whole
  download, 5 s to connect; the bytes sniffed as an image the store accepts. Anything refused or failed
  is logged (information) and recorded as a failure: **every** failure of a download, not only the
  fetcher's refusals (a body cut off mid-stream, a resolver's error, the store's own; review of #328), so
  a failing URL is never asked for again every few minutes.
- **Who may see a stored portrait.** `IMapImageDal.GetUsesAsync` adds `PortraitCharacterIds` (the
  characters whose current portrait it is, from `CharacterPortraits`), and
  `AccessChecks.CanReadMapImageAsync` lets see it whoever may read the character (its player, game
  masters and administrators, the table's NPC agent for a character at its table: who may read its
  URL today) and a player at a table whose **active** scene has that character's token where players
  may see it (`SceneView.PlayersSee`: not an NPC the GM hides) **and that player is shown it there**
  (review of #328; for Rocky): with the whole map on, by `SceneView.WholeMapShows`, the one rule the map
  sends tokens by (an invisible token only to a viewer one of whose characters sees invisible or sees it
  now, or whose own or shared party token it is); otherwise a party member's token with shared sight, or
  one that one of the player's characters (the party's, with shared sight) has a last-seen marker for on
  the scene (what they see now or saw: the record vision keeps). A token in their fog they never saw
  isn't theirs to fetch (image ids are sequential). The check reads only what it needs: the scene's vision
  mode and switch (`ISceneDal.GetViewSettingsAsync`), the tokens of that character and the viewer's
  (`GetCharacterTokensAsync`) and the markers for that one token
  (`ISceneExplorationDal.GetLastSeenOfTokenAsync`); never the scene document, every token or the fog
  masks. Its uploader (the character's player) always. Nobody else: a portrait the character no longer
  uses isn't a use, and a scene taken down shows it to nobody new.
- **The full-window map's theme.** `/table/{id}/map` (`TableMap.razor`) fetches the table (`TableEdit`,
  as the Play page does) and applies its theme with `threaTheme.apply`, as the GM table and the Play page
  do, and follows the GM's changes (`TableUpdateMessage` "ThemeChanged").
- **Drag from the roster.** On the GM table the character cards (player characters, the NPC groups and
  the hidden NPCs) are draggable (`data-threa-character`). `threa-map.js`, created with
  `characterDrops`, puts the id in the drag (`application/x-threa-character`) and takes a drop on the
  canvas (a dashed outline while over it), calling `MapView.CharacterDropped(id, x, y)` in squares;
  `GmMapPanel` places the token in the square it was dropped on through `TokenPlacer` (the nearest free
  square, as placing always did). **A character already on the scene moves there** (what
  `TokenPlacer` already does: one token per character per scene). The "Place a character" list and
  "Place the party here" stay.
- **Players see the whole map.** `Scenes.PlayersSeeAll` (migration 22; a column of its own, like the
  vision mode; off by default, per scene), set by the GM's `PlayersSeeAllSetter` (the table's GM, the
  active scene, `ISceneDal.SetPlayersSeeAllAsync`), which publishes `VisionChanged` (only when it
  changes). With it on, a player's `SceneView`, and the GM's "See as" the party (which the table-facing
  screen starts on) or a character (what that player is shown; review of #328), has no `Fog`, every
  token players may see whoever sees it (never an NPC the GM hides, a hidden object, an object on a
  layer out of play; never the GM layer) and every door players may see; players with no token there
  see the map too. **Glows** (review of #328; for Rocky; `SceneFogs.WholeMapGlows`): the document's own
  lights in play that aren't on a GM layer, the lights of the tokens the viewer is sent, and, as without
  the switch, any light whose area meets what their eyes see now. Never a token-borne glow elsewhere on
  the map from a token they aren't sent (a hidden NPC's torch, an invisible one's, a GM-layer object's):
  it would show where the token is. Rocky's 2026-12-07 "a hidden carrier's glow shows" was about what
  players see; it still holds where they see the light, not across the whole map. **Invisibility isn't fog** (review of #328): it is the token's own
  state (stage 15), so an invisible token is left out unless one of the viewer's eyes sees invisible
  (or sees it now), or it is their own; magical darkness, which works like fog, doesn't hide what is in
  it from the whole map. **It changes what players are shown, not the rules**: what each character sees
  is still computed and recorded (exploration, last-seen), so turning it off brings back the fog as
  they saw it; attacks, refusals and light (`MapQueries`), noticing and NPCs' sight still go by each
  character's own sight. `SceneView.PlayersSeeAll`
  tells every viewer: the map shows a "Whole map shown" badge, and the GM's vision bar has a "Whole map"
  switch next to Shared / Per character. NPC agents are unchanged (they never had fog).
- Choices made (defaults; for Rocky): existing characters' portraits are copied lazily when a scene
  with their token is viewed (above), and a changed portrait on the save; a failed URL is tried again
  after 24 hours; only ports 80 and 443; a name with any non-public address is refused whole; at most 3
  redirects; 15 s; the uploads' 30 MB cap; the copy is the character's player's image (a GM may use a
  copy of their own NPC's portrait on their own maps, as an upload); an absolute URL to Threa's own site
  is treated as another site's; the per-player caps (200 copies, 200 MB); a player may fetch the portrait
  of a token only once shown or seen (above). The GM's own view keeps the party's fog as a tint while
  players see the whole map; "See as" follows the switch. A hidden NPC's carried light still
  lights (as before), so with the whole map shown its glow is drawn wherever it is. A drop beyond the
  map's edge places in the nearest edge square.
- Known limits: one download at a time, and the queue is in memory (a restart forgets it; the next view
  asks again). **The map images' 8192 px cap refuses very large portraits** (for Rocky): the browser check
  found Ligo's Pinterest "originals" link is 8228 × 7558 px, so it is refused and the token keeps its
  initials; Pinterest's own smaller copy of the same picture (the `736x` link) is stored and drawn. Shrinking
  a large portrait on the server would need an image library Threa doesn't have; raising the cap for
  portraits would send textures some GPUs can't draw.

## Server shape

Following the repo's rules (changes through business objects and commands, authorization in them,
read-modify-write in one unit of work):

| Piece | Kind | Who |
|-------|------|-----|
| `MapEdit`, `MapList`, `MapImporter` (Universal VTT, Foundry, image) | BO / command | The owning GM |
| `SceneEdit`, `SceneActivator` | BO / command | The table's GM |
| `TokenPlacer`, `TokenRemover`, `TokenSizer` (built, stage 20) | commands | The table's GM |
| `TokenPostureSetter` (built, stage 21) | command | Who may move the token (rules apply; standing up from prone in combat is an action), or the GM (free) |
| `TokenMover` (built), `TokenSprintRecorder` (built) | commands | The token's player or, for an NPC's token, the table's NPC agent (rules apply), or the GM (free); the recorder whoever may change the character |
| `MapWallEditor`, `SceneWallEditor` (built) | commands | The owning GM; the table's GM |
| `MapRegionEditor`, `SceneRegionEditor` (built) | commands | The owning GM; the table's GM |
| `MapLightEditor`, `SceneLightEditor` (built, stage 12) | commands | The owning GM; the table's GM |
| `DoorSetter`, `LightSetter`, `VisionModeSetter`, `PlayersSeeAllSetter` (stage 23), `FogEditor`, `TriggerResolver`, `TriggerFirer`, `LayerRevealer` (built) | commands | GM; `DoorSetter` also a player whose token is at an unlocked door or shutters (or a secret door their character found, stage 22) |
| `PortraitStore`, `PortraitFetcher`, `PortraitDownloadQueue` (built, stage 23) | services | The server: a character's portrait from another site, downloaded safely in the background and stored as a map image |
| `TokenNoticeSetter` (built, stage 22) | command | The table's GM: a hidden token's notice TV |
| `MapSearch` (built, stage 22) | service | Search: a player character's player, or the table's GM for it (never an NPC) |
| `SceneView` | read-only, fetched **for a viewer** | Filtered: a player's fetch holds only what they may see |
| `MapQueries`, `SceneVisibility`, `SceneTriggers` (built) | services | Called by `AttackOptions`/`DefenseOptions` builders, `TokenMover`, `TableTimeService` |
| `NpcMapQueries` (built) | service | `NpcAgentActions` (the table's NPC agent, or its GM): an NPC's sight, surroundings and moves |
| `IMapDal`, `ISceneDal`, `IMapImageDal` | DAL + migrations | |

`SceneVisibility` caches each scene's computed polygons in memory and recomputes on a token move,
door change or layer reveal (built in stage 5: when a viewer fetches a scene whose state changed).

## Rules gaps

The map made these questions unavoidable. All are decided now (Rocky; the last five 2026-12-08 on
issue #293); until a decision is built the map reports the fact and applies nothing.

1. **Light and darkness.** *Decided (Rocky 2026-12-07)*: GAME_RULES_SPECIFICATION.md "Light and
   Darkness" (levels, modifiers, unseen attackers and targets, senses, fuel); the map's side is
   "Lighting" below, built in stages 12-16 (stage 16 applies the modifiers: "Built (stage 16)").
2. **Cover from people.** *Decided (Rocky 2026-12-08)*: another character in the line of fire gives
   the target ½ cover (+1 TV); a miss past someone in the way is the GM's call, nothing rolled.
   "Decisions on #293"; built in stage 18 ("Built (stage 18)").
3. **Token size.** *Decided (Rocky 2026-12-08)*: the footprint follows the species' size (Tiny 0.5 m,
   Small 0.75 m, Medium 1 m, Large 2 m, Huge 3 m), and so does the target's size modifier; the GM can
   still size one token. Stage 20.
4. **Reach.** *Decided (Rocky 2026-12-08)*: a melee weapon's **Reach** setting, Range 1 or 2
   (polearms and spears 2); reach is measured edge to edge, squares don't matter. Built in stage 17
   ("Built (stage 17)").
5. **Prone and crouching.** *Decided (Rocky 2026-12-08)*: token states; dropping prone or crouching
   is free, standing up from prone is an action, a prone token crawls 1 m a round; the state fills in
   the defense's +2 TV. Built in stage 21 ("Prone and crouching (stage 21)").
6. **Noticing hidden things.** *Decided (Rocky 2026-12-08)*: secret doors, traps and hidden tokens get
   a notice TV; searching is an action, a check against it. Stage 22 (built: "Built (stage 22)").
7. **Facing.** *Decided (Rocky 2026-12-07)*: no effect on attacks or defense (no flanking or rear
   arcs); it only aims carried directional lights. Turned by hand, free (MOVEMENT.md "Free
   Positioning"): "Lighting", Facing.

## Decisions on #293

Rocky's answers of 2026-12-08 to the questions and choices on issue #293 (numbers are the issue's).
Each says which stage builds it ("Stages"). What isn't listed here stays as built.

**Rules**

- **Cover from people (gap 2).** A standing character (any side; not the attacker or the target,
  not a prone one, not a token on a hidden layer) whose footprint the line of fire crosses gives the
  target ½ cover against a ranged attack, the higher of it and the walls' cover (they don't add). The
  suggestion names who: "½ cover (Bram in the way)". On a miss with someone in the way the GM gets a
  GM-only line naming them ("Alia's shot missed; Bram was in the line of fire: your call"), and
  nothing is rolled or applied. NPC agents get the same facts. Built in stage 18 ("Cover", "Built (stage 18)").
- **Token size (gap 3).** A species has a size (`TargetSize`, Medium by default, set in the species
  editor). A token's footprint is its species' (0.5 / 0.75 / 1 / 2 / 3 m) unless the GM has sized
  that token, and the defender's `Size` is filled in from it (with a map or without). Stage 20 (built:
  "Tokens", "Built (stage 20)"; "unset" is a stored size of 0, the GM's sizes are 0.2 m and up).
- **Reach (gap 4, question 18).** A melee weapon template has a **Reach**, a range value: 1 (1 m) or
  2 (4 m, COMBAT_SYSTEM.md's "extended melee"); unarmed is 1. A migration sets polearm and spear
  templates to 2 (the PR lists which). Reach is distance only, edge to edge with the 0.25 m tolerance:
  the "squares that touch are always in reach" rule goes (on 3 m squares a neighbour 2 m away is out
  of a Range 1 reach; on a 1.5 m grid a diagonal neighbour, 1.12 m away, is still within 1 m and the
  tolerance). Every reach reads the weapon's: the melee refusal, the NPC
  agent's move into reach, "leaves X's reach" (the longest reach of the hostile's equipped weapons).
  Built in stage 17.
- **Medical reach (question 20).** A medical action on someone else is refused unless the patient is
  within the healer's Range 1 reach; the GM can allow it anyway, as for attacks. Built in stage 17.
- **Map facts at resolution (question 21).** The map's facts are taken again when the exchange
  resolves. Rocky: *"the important thing is that there are AV and TV changes if the attacker or
  defender moves during a ranged attack."* So at resolution: an attacker who moved since the attack
  was built is moving (-2 AV), a defender who moved is moving (+2 TV), the range category (base TV)
  and the suggested cover come from where the tokens are now. A value a side changed by hand stays
  theirs; one the map filled in follows the map. A target now out of reach, beyond Extreme range or
  out of sight (unless the GM allowed it) calls the exchange off and refunds it, with the reason. The
  resolution's breakdown says what changed ("Bram moved: +2 TV"). Built in stage 19 ("Movement", "Map facts at
  resolution (stage 19)").
- **Prone and crouching (gap 5).** A token's posture: Standing, Crouching or Prone (who may move it
  may set it; the NPC agent too). Going down is free; crouching back up is free; standing up from
  prone is an action (paid through `CombatService`, 1 AP + 1 FAT or 2 AP, ends concentration). A prone
  token's round limit is 1 m (crawling; no sprint). Prone or crouching fills in the defense's
  `IsProne`/`IsCrouching` (+2 TV, ranged), still changeable on the exchange. The canvas shows it.
  Stage 21 (built: "Prone and crouching (stage 21)").
- **Noticing (gap 6).** A secret door, a trap region and a token the GM hides can have a **notice
  TV** (none: only the GM reveals it). **Search** is an action: one noticing check (the standard
  Awareness skill, as its tile checks it, with the light and range modifiers stage 16 applies to noticing)
  against each hidden thing with a notice TV within 4 m (Range 2) and in the searcher's sight. A
  success reveals that thing to the searcher's player (and the party in Shared vision): a secret door
  becomes an ordinary door for them, a trap region shows its outline, a hidden token is shown. The GM
  sees each result and can still reveal to everyone. A passive check on approach is left to the GM.
  Stage 22 (built, below).

  **Built (stage 22): noticing.**
  - **Notice TVs**: `MapWallDto.NoticeTV` (a secret door's, kept only while it is secret: `MapWallChanges.Update`),
    `MapRegionDto.NoticeTV` (any region; `MapRegionChanges.Update`) and `SceneTokenDto.NoticeTV` (the `SceneTokens.NoticeTV`
    column, migration 23; set by the table GM's `TokenNoticeSetter`, `GameMechanics/Map/MapSearch.cs`). Null is none: only
    the GM reveals it. `MapSearch.CleanNoticeTV` keeps a TV within `GameRules.MinNoticeTV` 1 and `MaxNoticeTV` 30
    (*default; for Rocky*). The GM sets them in the wall editor (a secret door's "Notice TV"), the region editor and, for
    a token players don't see (a hidden NPC, a hidden object), the eye button on the GM map panel's token list; the
    GM's `SceneView` carries them (`MapWallInfo.NoticeTV`, `SceneTokenInfo.NoticeTV`), a player's never does.
  - **Search** (`MapSearch.SearchAsync(tableId, characterId, cost)`, a scoped service; the Actions tab's Search tile,
    `CombatOtherGroup` and `SearchPanel`, through the page's owner, `CharacterSaving.RunCommandAsync`; the tile shows for
    a player character at a table with a map up, `MapSearch.MapUpAsync`, never for an NPC): the character's
    player or the table's GM; refused (nothing paid) when the character isn't at the table, no map is up, it has no
    token on it, it is an NPC (`MapSearch.NpcsDontSearch`), or it can't act or pay (`CombatService.SearchRefusal`). In
    one unit of work on the stored character: `CombatService.Search` pays (1 AP + 1 FAT or 2 AP, an action, in or out of
    combat; ends concentration) and makes ONE roll of the standard Awareness skill as its tile checks it
    (`StandardSkills.Awareness`: AS + 4dF+ with the multiple-action penalty; the skill's own pre-use concentration and
    "takes" settings don't apply, a search is rolled now, *default; for Rocky*); then each hidden thing
    (`MapSearch.Candidates`, pure) gets AV = the roll's total + its own light and range modifier, found when AV >= its TV.
  - **What a search can find** (`MapSearch.Candidates`): a secret door with a notice TV on a layer players may see, a
    region with a notice TV in play, and a token with a notice TV that players don't see (`MapSearch.HiddenInPlay`: an NPC
    hidden from players, a hidden object on a layer players may be shown); not one the searcher (with Shared vision, the
    party) already found (skipped, not compared again). Within `GameRules.SearchMeters` 4 m of the searcher's token's
    **edge** (a door: any point of it; a region: any part of it; a token: footprint edge to edge) and **in its sight**: a
    point of it inside the searcher's own sight polygon (`SceneRulesSight`, its piercing sight too; a door is tested 5 cm
    off it on the searcher's side every 0.25 m along it and at its point nearest the searcher, a region on a 0.25 m grid
    over the reach) (*default; for Rocky*). The light modifier is
    stage 16's for noticing (`LightRules.ForCheck` with the Awareness skill's sight setting): the light on the spot as
    the searcher sees it (for a token `SceneRulesSight.LightOn`) plus `MapNoticing`'s range modifier (always 0 within
    4 m unless magnified).
  - **Who sees a find** (`SceneFinds`, stored in the `SceneFinds` table, migration 23: scene, character, kind Door / Region
    / Token, thing id, game time; `ISceneExplorationDal.GetFindsAsync`/`AddFindsAsync`, INSERT OR IGNORE; deleted with the
    scene, the table, the character, and the character leaving the table, as exploration is; the GM's fog reset of a
    character, or the party, forgets their finds with what they have seen, `ISceneExplorationDal.DeleteFindsAsync`):
    per-character vision, the finder's player; Shared vision, every player (finds are the party's). **Hidden again,
    forgotten** (review round 1): when the GM hides a revealed NPC again (`NpcVisibilitySetter`, the GM table's batch
    hide), hides an object token again (`ObjectTokenEditor`) or makes a door secret again (`SceneWallEditor`), every
    character's finds of it on that scene are deleted (`SceneFinds.ForgetAsync`/`ForgetCharacterAsync`,
    `ISceneExplorationDal.DeleteFindsOfAsync`, by scene: scenes made from one library map share wall and region ids, so
    a door made secret again on one leaves the other scenes' finds alone; review round 2): a search must find it anew.
    The GM's "Reveal to players" (`MapWallChanges.Reveal`) clears a door's notice TV as an edit to an ordinary door does.
    `SceneVisibility` keeps a scene's finds with its cached vision (`SceneVisionCache`, read again once a find is added
    or forgotten, `SceneVisionCache.FindsChanged` after the commit, or the party on the scene changes; review round 2),
    puts only the found tokens into the scene's vision state key (`SceneFinds.KeyFor`; a found door or region changes
    what a player's view adds, not what is seen, so nothing is computed again for it) and lets the finders' eyes see a
    found hidden token; `SceneView` for a player sends a found secret door as an ordinary door
    (`MapWallList`, `MapWallChanges.AsFound`; the stored wall stays secret, the GM still sees it so), a found token
    (`SceneTokenInfo.Found`, not marked hidden; a found hidden token leaves no last-seen marker when it goes out of
    sight) and a found region's outline (`SceneView.FoundRegions`: id, shape, points, radius; never its name, notes or
    triggers), drawn amber on the canvas (`threa-map.js`; a player's map fetches its view again when the GM edits
    regions, so the outlines follow). `DoorSetter` lets a player open and close a secret door their character (Shared:
    the party) found, with the usual reach and lock rules. The GM's "Reveal to players" still reveals a secret door to
    everyone. **A found token is shown everywhere a shown token is** (one rule, `SceneFinds.FoundTokens` and
    `SceneView.ShownTo`): in the view, its art (`AccessChecks.CanReadMapImageAsync`: a found hidden object's picture),
    and in the map's facts (`MapQueries.GetFactsAsync`, `GetCheckLightAsync`, `LastSeenSpotAsync`): the finder's side
    may target it with full facts like any other character (the Play page's targets add
    `MapQueries.FoundCharacterIdsAsync`, which only the character's own player, the GM or the agent may ask; an attack
    on it isn't called off as on a hidden NPC), and in the line of fire (stage 18): a found hidden NPC counts in the way and
    is named as any shown token, in the facts of an attack by the finder's side whoever builds it (`MapCover.CountsInTheWay`
    with the attacker's side's finds; merge of #330). With the whole map shown (stage 23, `PlayersSeeAllSetter`) a found
    hidden token, secret door and region are shown just the same (`SceneView.WholeMapShows` takes the finds), and a
    found hidden NPC's stored portrait is the finder's side's to fetch (`AccessChecks.CanReadMapImageAsync`).
  - **The log**: the table's log gets the player line ("Alia searches and finds a secret door and a trap.", "... finds
    Guard.", "... finds nothing."; to every player at the table, also with per-character vision, *default; for Rocky*)
    and the GM a GM-only line with the roll and each comparison ("Alia searches: Awareness AS 9 + 4dF+ (+1) = 10; Secret
    door at (5, 3) TV 10: AV 10, found; Pit TV 12: AV 8 (-2 AS (dim light on Pit)), missed."). A find publishes
    `VisionChanged`, so map views fetch again; the searcher's AP and FAT a `CharacterUpdateMessage`.
  - **NPCs don't search**: they are the GM's, who knows what is hidden; the NPC agent has no search tool
    (NPC_AGENT_MCP.md) and `MapSearch` refuses an NPC.
  - *Defaults; for Rocky*, besides those above: the Search tile is on the Actions tab with the other standard actions (it
    shows at a table with a map up), not on the Map tab; no boost on the search; log lines about a found hidden NPC
    (an attack on it) stay GM-only as for any hidden NPC (`ActivityLogVisibility`); there is no "reveal to players" for a region or a hidden object token (there
    was none before); a found closed secret door is still "a wall in the way" in a move's refusal wording (players open
    it first); a region trigger's log line that names tokens through the party's eyes may name a found hidden NPC.
  - Tests: `MapNoticingTests` (notice TV bounds and the editors keeping them, `TokenNoticeSetter` GM-only, success and
    failure, out of reach, behind a wall, no TV, already found, door / trap region / hidden NPC finds shown per
    character and to the party with Shared vision, dim light's -2, one roll against several things, paying either way,
    every refusal, `DoorSetter` on a found secret door, the stored finds and their cascades; review round 1: a long
    door found at its nearest point, a found hidden object's art readable by the finder only, full map facts and check
    light for the finder's side only, the tile's map check, finds forgotten when the GM hides an NPC (one and batch) or
    an object again or makes a door secret again, and by the fog reset of a character or the party; review round 2: a
    door made secret again on one of two scenes from one map, `Reveal` clearing the TV, a search at a table that's
    gone, `FoundCharacterIdsAsync` refused to another player, the cached finds (a found door keeps the computed state,
    read again once changed), finds with the whole map shown; `MapPortraitTests`: a found hidden NPC's portrait).
    The Actions tab's Search tile reads whether a map is up for each table and again when the GM puts a scene up or
    takes it down (the table's map updates).
- **Range (question 8).** The live rule stands: the range category gives the base TV (Short 6,
  Medium 8, Long 10, Extreme 12); COMBAT_SYSTEM.md is fixed to say so. Done with this decision.
- **Sprints (questions 9, 10, 24).** The full-round sprint costs 1 AP + 1 FAT (or 2 AP) and holds the
  rest of the round; sprints don't add up, the highest sprint taken sets the round's limit. As built.

**Map and table**

- **Portraits (question 11).** When a character's portrait is set to a URL on another site, Threa
  downloads it once and stores it as an image (`MapImages`, the same streams and caps), and the map
  draws the stored copy. The download is the server fetching a URL a user typed, so it must be
  safe: http/https only, public addresses only (no loopback, private, link-local or metadata
  addresses, checked after DNS and on every redirect), a size cap, a timeout, and the bytes sniffed
  as an image. A failed download keeps the URL and shows initials, as now. Stage 23.
- **Full-window map theme (question 12).** `/table/{id}/map` uses the table's theme. Stage 23.
- **Drag from the roster (question 13).** The GM drags a character from the table's roster onto the
  map to place its token there. Stage 23.
- **Players see the whole map (question 34).** A per-scene switch, off by default: no fog for
  players, every token the GM hasn't hidden is shown. It changes what players are shown, not the
  rules: an attack still uses its character's own sight and light. Stage 23.
- **Trigger actions (question 40).** *Stairs*: move the token to a spot on another scene of the table
  (always a GM prompt, never automatic, since players see only the active scene; the GM can make that
  scene active with it). *Damage*: a fixed SV and damage type through the damage path (armor
  absorbs; triggers still never roll). Stage 24 (built).
- **Trigger log (question 39).** The wording stays; door and layer changes from triggers are now
  logged to the table when players can see them ("A door opens.", "The scene changes."; never a
  region's or layer's name). Stage 24 (built).
- **Default effects (question 46).** A ranged weapon or round with no effect settings gets a default
  by weapon type (arrow for bows, bolt for crossbows, tracer for firearms, beam for energy weapons, a
  thrown object for thrown weapons) instead of the one plain shot. Stage 25 (built: "Effects",
  "Built (stage 25)").
- **Effect templates name a map effect (question 47).** An effect template can name a map effect and
  colour, played at the token when the template is applied to a character on the active scene, and
  by an area template's "Play effect". Stage 25 (built).

## Stages

One PR each; each leaves the app working.

1. **Geometry** (built): `GameMechanics/Map` queries and their tests. No UI, no storage.
2. **Maps** (built): storage and migrations, image upload and endpoint, the GM's map list, grid and
   scale setup on a plain image.
3. **Scenes and tokens** (built): activate a scene at a table; the canvas module; place, drag and
   remove tokens; everyone sees everything; ruler and ping; live updates.
4. **Universal VTT import, walls and doors** (built): importer; wall/door editor; moves stop at
   walls; doors open and close.
5. **Vision** (built): sight, lights, fog and exploration, last-seen markers, shared / per-character
   switch, hidden tokens, view-as, the fog brush.
6. **Layers** (built): overlay / object / GM layers, reveal, object tokens, GM notes.
7. **Combat** (built): range, line of sight and cover into the targeted exchange; pick targets on
   the map; area templates.
8. **Movement** (built): `CombatService.Sprint` (built ahead of the map: the Play page's Sprint, see
   MOVEMENT.md "Implementation Notes"), per-round metering, terrain, moving flags.
9. **Regions and triggers** (built): traps, GM prompts, automatic triggers.
10. **NPC agents** (built): NPCs' own sight, `get_surroundings`, `move`, attacks on what the NPC sees.
11. **Effects** (built): the effects layer, `MapEffectMessage`, effect names on item templates, effect
    templates and triggers; a first set (shot, impact, explosion, heal).
12. **Light editing and windows** (built; "Lighting"): the Light tool (library map and scene),
    `LightSetter`, trigger "turn a light on / off", cones on object tokens, frosted and shuttered
    windows.
13. **Facing** (built): `TokenTurner`, the turn handle and keys, the facing notch, the agent's facing.
14. **Carried lights** (built): `EffectState.Light` and the effect form / item effect dialog fields, item
    lights through toggleable item effects, character tokens' lights from effects, hidden carriers'
    glow, fuel.
15. **Darkness, invisibility and senses** (built): darkness regions and effects (blocking sight through),
    the invisibility effect, low-light vision, darkvision and thermal sight in vision.
    15b. **Far sight** (built; "Far sight"): binoculars, spyglasses, scopes and far-sight spells as a sense
    (magnification, cone by facing, fog reach, sees through fog, light gathering), in vision for players and
    NPCs; the templates; the noticing-at-range rule (`MapNoticing`) for stage 16.
16. **Light in the rules** (built): light in the map facts, suggested modifiers, firing blind, passive-only
    defense against unseen attackers, the skills' sight setting and its suggestion in skill checks,
    stealth while carrying a light, noticing at range (`MapNoticing`); NPC agents too.
17. **Reach** (built): the melee weapon's Reach setting and its migration, reach by distance only, every
    reach reading the weapon's, the medical action's reach ("Decisions on #293").
18. **Cover from people** (built): characters in the line of fire give ½ cover, named as the attacker's side may know
    them, the GM's line on a miss.
19. **Map facts at resolution** (built): facts taken again when the exchange resolves; moving during a
    ranged attack changes AV and TV; out of reach or sight calls it off.
20. **Token size** (built): species size, footprints and the target's size from it; the GM's `TokenSizer`.
21. **Prone and crouching** (built; "Prone and crouching (stage 21)"): token posture, standing up as an action, crawling,
    the defense filled in, the canvas badge and keys, the agent's `set_posture`.
22. **Noticing** (built; "Built (stage 22)" under "Decisions on #293"): notice TVs, the Search action, reveals per player.
23. **Map and table** (built): stored portraits (a safe server-side download), the full-window map's theme,
    dragging from the roster, the per-scene "players see the whole map".
24. **Triggers** (built; "Built (stage 24)"): stairs to another scene, damage, door and layer changes in the table's log.
25. **Effects** (built; "Built (stage 25)"): default effects by weapon type, effect templates naming a map effect.
26. **Later**: Universal VTT export, hex grids, spell locations on regions,
    per-player image cropping, a dropped lit torch as an object token, batteries as ammunition, remote
    viewing (clairvoyance, scrying sensors, drone cameras: seeing from somewhere else; Rocky 2026-12-07: not
    far sight).

Stages 1-3 give a usable shared map; 4-6 make it a VTT; 7-10 are what the other VTTs don't do,
because they don't know the rules.

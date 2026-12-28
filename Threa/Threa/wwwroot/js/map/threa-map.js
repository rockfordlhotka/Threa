// Threa's battle map canvas (design/BATTLE_MAP.md "Client"): one ES module, loaded by MapView.razor
// with import(). It draws what the server sends (the viewer's SceneView) with PixiJS and calls back
// to .NET for finished gestures only: a token dropped (MoveToken), a point pinged (Ping). Panning,
// zooming, dragging and the ruler happen here; nothing per mouse move crosses the Blazor circuit.
// Positions from and to .NET are in grid squares (the token's middle); one square is BASE pixels
// in the world container at zoom 1.
// Walls and doors (stage 4): setWalls draws what the viewer was sent (every wall for the GM, only
// ordinary doors for a player). A click on a door calls DoorClicked; with editWalls on, the
// 'wall-draw' tool collects a line (WallsDrawn, once it ends) and 'wall-select' picks a wall
// (WallClicked).
// Regions (stage 9): setRegions draws the GM's regions (players are sent only the outlines of traps they
// found by searching, stage 22); with
// setRegionOptions({ editRegions }) the 'region-draw' tool draws one (RegionDrawn) and
// 'region-select' picks one (RegionClicked).
// Places (powers stage 7): setPlaces draws the powers cast on places the viewer is sent (shape and label only, just under the fog, which covers any part not seen now; a darkness place as an outline).
// Vision (stage 5): setVision draws the viewer's fog of war over the map (black where never
// explored, dimmed where explored, clear where a character of theirs sees now; the GM's as a tint),
// last-seen markers as ghosts, and the lights as glows. With editFog on, the 'fog-brush' tool paints
// a stroke that goes to .NET once, when the press ends (FogBrushed).
// Layers (stage 6): setOverlays draws the art placed on the scene's other layers over the
// background (under the fog; the GM's view fades what players aren't shown) and setNotes the GM's
// pins. With editLayers on, the 'layer-edit' tool drags art (OverlayMoved, or OverlayClicked without
// a drag) and pins (NoteMoved / NoteClicked), and a click on empty map calls PlaceAt (the page
// decides what goes there: a note, a picture, an object token).
// Effects (stage 11): playEffect draws a named, transient animation (shot, impact, explosion...)
// the server sent this viewer; nothing persists after it ends. Stage 25 added the weapon kinds'
// defaults (arrow, bolt, tracer, thrown) and aura (an effect template put on someone).

import { Application, Container, Graphics, Sprite, Text, Texture } from './pixi-8.23.0.min.mjs';

const BASE = 64;
const MIN_ZOOM = 0.05;
const MAX_ZOOM = 8;
const DRAG_THRESHOLD = 4; // screen pixels before a press becomes a drag
const PING_MS = 1600;
const DOOR_PREFER_PX = 4; // a click this close to a door's line under a token is the door's

const COLORS = {
    background: 0x1b1d23,
    board: 0x2b2f38,
    grid: 0x000000,
    pc: 0x4aa3ff,
    npc: 0xd55e00,          // a hostile NPC's ring (Okabe-Ito vermilion, the colour-blind-safe default - Rocky to confirm)
    npcNeutral: 0xb8b8b8,   // a neutral NPC's ring (grey, default - Rocky to confirm)
    npcFriendly: 0x009e73,  // a friendly NPC's ring (Okabe-Ito bluish green, default - Rocky to confirm)
    object: 0xb0a080,
    mine: 0xffcc33,
    ruler: 0xffeb3b,
    label: 0xffffff
};

const WALL_COLORS = {
    outline: 0x000000,
    wall: 0xf2f2f2,
    object: 0xffa726,
    window: 0x4dd0e1,
    frosted: 0xd7f3f7,   // stage 12: lets light through, not sight
    shutter: 0x7e9aa6,   // stage 12: a shuttered window's shutters
    door: 0xa1887f,
    locked: 0xe53935,
    secret: 0xce93d8,
    selected: 0xffeb3b,
    draft: 0x76ff03
};
// A region's color by its terrain (normal ground: the plain blue)
const TERRAIN_COLORS = {
    Difficult: 0x8d6e63,
    Impassable: 0x455a64,
    Clear: 0x66bb6a
};
const WALL_HIT_PX = 8; // how near (screen pixels) a click must be to pick a wall or door
const LIGHT_HIT_PX = 12; // how near (screen pixels) a click must be to a light's marker or cone handle (stage 12)
/** What opens and closes: a door, a secret door, a shuttered window's shutters (stage 12). */
const isDoorKind = kind => kind === 'Door' || kind === 'SecretDoor' || kind === 'ShutteredWindow';
const NOTE_COLOR = 0xffd166;
const HIDDEN_ART_COLOR = 0xb07cff; // the frame of art players aren't shown (the GM's view)
const NOTE_HIT_PX = 14; // how near (screen pixels) a click must be to a note's pin

const PING_COLORS = [0xff5252, 0x40c4ff, 0x69f0ae, 0xffd740, 0xe040fb, 0xff6e40, 0x18ffff, 0xeeff41];

function reducedMotion() {
    return !!window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
}

/** A disc color from a token's id, so tokens without art are told apart. */
function colorFor(text) {
    let hash = 0;
    for (let i = 0; i < text.length; i++)
        hash = (hash * 31 + text.charCodeAt(i)) | 0;
    const hue = Math.abs(hash) % 360;
    return hslToHex(hue, 0.45, 0.42);
}

/** A #rrggbb hex string as a number, or null (an invalid or missing colour is ignored). */
function parseHexColor(value) {
    return typeof value === 'string' && /^#[0-9a-fA-F]{6}$/.test(value.trim())
        ? parseInt(value.trim().substring(1), 16)
        : null;
}

/** Lays a circle's path down as `dashes` arc segments: the dashed look of a neutral NPC's ring
 * and of a last-seen ghost marker (design/NPC_DISPOSITION.md "The map"). */
function dashedCirclePath(g, r, dashes = 12, on = 0.5) {
    for (let i = 0; i < dashes; i++) {
        const a0 = (i / dashes) * Math.PI * 2, a1 = a0 + (Math.PI * 2 / dashes) * on;
        g.moveTo(Math.cos(a0) * r, Math.sin(a0) * r).arc(0, 0, r, a0, a1);
    }
}

function hslToHex(h, s, l) {
    const k = n => (n + h / 30) % 12;
    const a = s * Math.min(l, 1 - l);
    const f = n => l - a * Math.max(-1, Math.min(k(n) - 3, Math.min(9 - k(n), 1)));
    return (Math.round(f(0) * 255) << 16) | (Math.round(f(8) * 255) << 8) | Math.round(f(4) * 255);
}

function initials(name) {
    const words = (name || '?').trim().split(/\s+/).filter(w => w.length > 0);
    if (words.length === 0) return '?';
    if (words.length === 1) return words[0].substring(0, 2).toUpperCase();
    return (words[0][0] + words[words.length - 1][0]).toUpperCase();
}

/** A label that fits about a square: a long name's first word, cut short if need be. */
function shortName(name) {
    const full = (name || '').trim();
    if (full.length <= 10) return full;
    const first = full.split(/\s+/)[0];
    return first.length <= 10 ? first : first.substring(0, 9) + '…';
}

/** Degrees in [0, 360), as GameMechanics' MapFacing.Normalize. */
function normalizeDegrees(degrees) {
    if (!Number.isFinite(degrees)) return 0;
    const d = ((degrees % 360) + 360) % 360;
    return d >= 360 - 1e-9 ? 0 : d;
}

/** √meters rounded up, as GameMechanics' MapRange.RangeValue (Distance = Range²). */
export function rangeValue(meters) {
    if (!(meters > 1e-9)) return 0;
    return Math.ceil(Math.sqrt(meters) - 1e-9);
}

/** The distance from (px, py) to the segment (ax, ay)-(bx, by). */
function distanceToSegment(px, py, ax, ay, bx, by) {
    const dx = bx - ax, dy = by - ay;
    const lengthSquared = dx * dx + dy * dy;
    let t = lengthSquared > 1e-12 ? ((px - ax) * dx + (py - ay) * dy) / lengthSquared : 0;
    t = Math.max(0, Math.min(1, t));
    return Math.hypot(px - (ax + t * dx), py - (ay + t * dy));
}

// Stage 23: a character dragged from the GM table's roster (an element with data-threa-character) carries
// its id in the drag under this type; a map created with characterDrops takes it
const CHARACTER_DRAG_TYPE = 'application/x-threa-character';
let characterDragSource = false;

/** Makes elements with data-threa-character (and draggable) carry their character's id when dragged. */
function installCharacterDragSource() {
    if (characterDragSource) return;
    characterDragSource = true;
    document.addEventListener('dragstart', e => {
        const el = e.target && e.target.closest ? e.target.closest('[data-threa-character]') : null;
        if (!el || !e.dataTransfer) return;
        e.dataTransfer.setData(CHARACTER_DRAG_TYPE, el.getAttribute('data-threa-character'));
        e.dataTransfer.setData('text/plain', el.getAttribute('data-threa-character-name') || '');
        e.dataTransfer.effectAllowed = 'copyMove';
    });
}

function carriesCharacter(e) {
    return !!e.dataTransfer && Array.from(e.dataTransfer.types || []).includes(CHARACTER_DRAG_TYPE);
}

/** Loads an image as a texture; null when it can't be loaded (or, cross-origin, used by WebGL). */
function loadTexture(url) {
    return new Promise(resolve => {
        const img = new Image();
        let sameOrigin = true;
        try {
            sameOrigin = new URL(url, window.location.href).origin === window.location.origin;
        } catch {
            resolve(null);
            return;
        }
        // A portrait from another site can only be drawn if that site allows it (CORS)
        if (!sameOrigin) img.crossOrigin = 'anonymous';
        img.onload = () => {
            try {
                resolve(Texture.from(img));
            } catch {
                resolve(null);
            }
        };
        img.onerror = () => resolve(null);
        img.src = url;
    });
}

/**
 * Creates the map in `host` (an empty element that sets its size). `dotnet` is a
 * DotNetObjectReference with MoveToken(id, x, y) and Ping(x, y); TokenClicked(id) and
 * TemplatePlaced(x, y, towardX, towardY) (stage 7); CharacterDropped(characterId, x, y) (stage 23).
 * Options: { allowDrag, tokenClicks, characterDrops, colors }, colors being the viewer's own
 * { pc, mine, hostile, neutral, friendly } (#rrggbb; anything missing or invalid keeps the default).
 */
export async function create(host, dotnet, options) {
    const map = new ThreaMap(host, dotnet, options || {});
    await map.init();
    return map;
}

class ThreaMap {
    constructor(host, dotnet, options) {
        this.host = host;
        this.dotnet = dotnet;
        this.allowDrag = options.allowDrag !== false;
        // The host takes token clicks (TokenClicked: the Play page's attack card); without it a
        // click on a token isn't the token's, so a door under it still opens
        this.tokenClicks = !!options.tokenClicks;
        // Stage 23: characters dragged from the GM table's roster are dropped here (CharacterDropped)
        this.characterDrops = !!options.characterDrops;
        // The viewer's own colours for their own view (design/NPC_DISPOSITION.md "The map"): any
        // #rrggbb override of the defaults above; an invalid one is ignored
        this.colors = { ...COLORS };
        const given = options.colors || {};
        for (const [key, value] of [['pc', given.pc], ['mine', given.mine], ['npc', given.hostile],
            ['npcNeutral', given.neutral], ['npcFriendly', given.friendly]]) {
            const color = parseHexColor(value);
            if (color != null) this.colors[key] = color;
        }
        this.tool = 'select';
        this.scene = null;
        this.sceneKey = null;
        this.tokens = new Map();       // id -> { data, view, ring, disc, label, art, artUrl }
        this.textures = new Map();     // url -> Promise<Texture|null>
        this.gesture = null;
        this.destroyed = false;
        this.walls = [];               // as sent: { id, ax, ay, bx, by, kind, doorState, direction, ... }
        this.editWalls = false;        // the GM's wall editor tools
        this.snap = true;              // drawn points go to grid corners
        this.drawing = null;           // the line being drawn: { points: [{x, y}], cursor }
        this.selectedWallId = null;
        this.vision = null;            // { fog, lights } as sent
        this.editFog = false;          // the GM's fog brush
        this.brushRadius = 1;          // squares
        this.brushMode = 'reveal';
        this.stroke = null;            // the brush stroke being painted: [{x, y}]
        this.overlays = [];            // stage 6, as sent: { id, url, x, y, width, height, rotation, hiddenFromPlayers }
        this.notes = [];               // the GM's pins, as sent: { id, x, y, text, inPlay }
        this.editLayers = false;       // the GM's layer tool
        this.selectedOverlayId = null;
        this.selectedNoteId = null;
        this.placeMode = 'pick';      // the layer tool: 'pick', or a mode in which a click places something
        this.mapLights = [];           // stage 12, the GM's lights as sent: { id, name, x, y, brightRadius, dimRadius, color, angle, rotation, on, flicker, inPlay }
        this.editLights = false;       // the GM's Light tool
        this.selectedLightId = null;
    }

    async init() {
        this.app = new Application();
        await this.app.init({
            resizeTo: this.host,
            background: COLORS.background,
            antialias: true,
            autoDensity: true,
            resolution: window.devicePixelRatio || 1
        });
        if (this.destroyed) {
            this.app.destroy(true);
            return;
        }
        this.app.canvas.style.display = 'block';
        this.app.canvas.style.touchAction = 'none';
        this.host.appendChild(this.app.canvas);
        // For browser tests: the map behind its host element (it holds only what this viewer was sent)
        this.host.threaMap = this;

        this.world = new Container();
        this.layers = {
            board: new Container(),
            background: new Container(),
            overlays: new Container(),
            lights: new Container(),
            grid: new Container(),
            walls: new Container(),
            fog: new Container(),
            beacons: new Container(),
            ghosts: new Container(),
            tokens: new Container(),
            notes: new Container(),
            brush: new Container(),
            editor: new Container(),
            ruler: new Container(),
            pings: new Container()
        };
        for (const layer of Object.values(this.layers))
            this.world.addChild(layer);
        this.app.stage.addChild(this.world);

        const stage = this.app.stage;
        stage.eventMode = 'static';
        stage.hitArea = this.app.screen;
        stage.on('pointerdown', e => this.onPointerDown(e));
        stage.on('globalpointermove', e => this.onPointerMove(e));
        stage.on('pointerup', e => this.onPointerUp(e));
        stage.on('pointerupoutside', e => this.onPointerUp(e));

        this.onWheel = e => this.wheel(e);
        this.app.canvas.addEventListener('wheel', this.onWheel, { passive: false });
        this.onContextMenu = e => e.preventDefault();
        this.app.canvas.addEventListener('contextmenu', this.onContextMenu);
        this.onKeyDown = e => this.keyDown(e);
        window.addEventListener('keydown', this.onKeyDown);
        if (this.characterDrops) {
            installCharacterDragSource();
            this.onDragOver = e => {
                if (!this.scene || !carriesCharacter(e)) return;
                e.preventDefault();
                e.dataTransfer.dropEffect = 'copy';
                this.host.style.outline = '3px dashed #0d6efd';
            };
            this.onDragLeave = () => this.host.style.outline = '';
            this.onDrop = e => {
                this.host.style.outline = '';
                if (!this.scene || !carriesCharacter(e)) return;
                e.preventDefault();
                const id = parseInt(e.dataTransfer.getData(CHARACTER_DRAG_TYPE), 10);
                if (!Number.isFinite(id)) return;
                const at = this.dropPoint(e.clientX, e.clientY);
                this.dotnet?.invokeMethodAsync('CharacterDropped', id, at.x, at.y).catch(() => { });
            };
            this.host.addEventListener('dragover', this.onDragOver);
            this.host.addEventListener('dragleave', this.onDragLeave);
            this.host.addEventListener('drop', this.onDrop);
        }
        // The host's size follows the page's layout, not only the window's
        this.resizeObserver = new ResizeObserver(() => {
            if (!this.app || this.destroyed) return;
            this.app.resize();
            // A scene set while the host was hidden is fitted once it has a size, and the view
            // keeps fitting the host's size until the viewer pans or zooms
            if (this.needsFit || !this.userMoved) this.fit();
        });
        this.resizeObserver.observe(this.host);
    }

    // ----- What .NET calls -----

    /** The scene's grid, scale and background; null for none. Fits the view to a new scene. */
    setScene(scene) {
        if (this.destroyed || !this.app) return;
        this.scene = scene;
        const key = scene ? String(scene.sceneId) : null;
        this.drawBoard();
        this.drawGrid();
        this.drawBackground();
        this.drawOverlays();
        this.layoutTokens();
        this.drawWalls();
        this.drawNotes();
        this.drawVision();
        // Places sent before the scene was are drawn now
        this.drawPlaces();
        // Stage 12: lights sent before the scene was are drawn now
        this.drawLightMarkers();
        if (key !== this.sceneKey) {
            this.sceneKey = key;
            this.clearRuler();
            this.cancelWall();
            this.cancelRegion();
            this.fit();
        }
    }

    /** The tokens the viewer may see (all of them, each time): adds, updates and removes. */
    setTokens(tokens) {
        if (this.destroyed || !this.app) return;
        const seen = new Set();
        for (const data of tokens || []) {
            seen.add(data.id);
            let token = this.tokens.get(data.id);
            if (!token) {
                token = this.createToken(data);
                this.tokens.set(data.id, token);
            }
            this.updateToken(token, data);
        }
        for (const [id, token] of this.tokens) {
            if (!seen.has(id)) {
                if (this.gesture && this.gesture.token === token) this.gesture = null;
                if (this.selectedTokenId === id) this.selectedTokenId = null;
                if (token.turnTimer) clearTimeout(token.turnTimer);
                token.view.destroy({ children: true });
                this.tokens.delete(id);
            }
        }
    }

    /** A token moved (by anyone, as stored): put it there, unless this viewer is dragging it. */
    moveToken(id, x, y) {
        const token = this.tokens.get(id);
        if (!token) return;
        token.data.x = x;
        token.data.y = y;
        if (this.gesture && this.gesture.kind === 'token' && this.gesture.token === token) return;
        this.slideTo(token, x * BASE, y * BASE);
    }

    /** Shows a ping at (x, y) squares, labeled with who pinged. */
    ping(x, y, by, playerId) {
        if (this.destroyed || !this.app) return;
        const color = PING_COLORS[Math.abs(playerId | 0) % PING_COLORS.length];
        const marker = new Container();
        marker.position.set(x * BASE, y * BASE);
        const ring = new Graphics();
        const label = new Text({
            text: by || '',
            style: { fontFamily: 'sans-serif', fontSize: 14, fill: 0xffffff, stroke: { color: 0x000000, width: 3 }, fontWeight: 'bold' }
        });
        label.anchor.set(0.5, 0);
        label.position.set(0, BASE * 0.6);
        marker.addChild(ring, label);
        this.layers.pings.addChild(marker);
        // Readable at any zoom
        marker.scale.set(1 / this.world.scale.x);

        const draw = t => {
            ring.clear();
            for (let i = 0; i < 3; i++) {
                const phase = (t + i / 3) % 1;
                ring.circle(0, 0, BASE * (0.2 + phase * 0.9)).stroke({ width: 4, color, alpha: 1 - phase });
            }
            ring.circle(0, 0, 6).fill({ color });
        };

        if (reducedMotion()) {
            // A brief static marker instead of the animation
            ring.circle(0, 0, BASE * 0.5).stroke({ width: 4, color });
            ring.circle(0, 0, 6).fill({ color });
            setTimeout(() => marker.destroy({ children: true }), PING_MS + 400);
            return;
        }
        const start = performance.now();
        const tick = () => {
            if (marker.destroyed) {
                this.app?.ticker?.remove(tick);
                return;
            }
            const elapsed = performance.now() - start;
            if (elapsed > PING_MS) {
                this.app.ticker.remove(tick);
                marker.destroy({ children: true });
                return;
            }
            draw((elapsed / 700) % 1);
        };
        this.app.ticker.add(tick);
    }

    /** select (move tokens, pan), ruler, or ping. */
    setTool(tool) {
        this.tool = tool;
        if (tool !== 'ruler') this.clearRuler();
        if (tool !== 'wall-draw') this.cancelWall();
        if (tool !== 'region-draw') this.cancelRegion();
        if (tool !== 'fog-brush') this.clearBrush();
        // Stage 13: turning is the select tool's; another tool lets go of the token (and its handle)
        if (tool !== 'select') this.selectToken(null);
        this.updateCursor();
    }

    setOptions(options) {
        if (options && 'allowDrag' in options) this.allowDrag = !!options.allowDrag;
        if (options && 'tokenClicks' in options) this.tokenClicks = !!options.tokenClicks;
        this.updateCursor();
    }

    /** The middle of what's on screen, in squares (where the GM places new tokens). */
    getViewCenter() {
        if (!this.app) return { x: 0, y: 0 };
        const p = this.world.toLocal({ x: this.app.screen.width / 2, y: this.app.screen.height / 2 });
        return { x: p.x / BASE, y: p.y / BASE };
    }

    /** The map point (squares) under a point of the window (CSS pixels: a drop's clientX, clientY). */
    dropPoint(clientX, clientY) {
        const rect = this.app.canvas.getBoundingClientRect();
        const p = this.world.toLocal({ x: clientX - rect.left, y: clientY - rect.top });
        return { x: p.x / BASE, y: p.y / BASE };
    }

    /** Where a token's middle is on the canvas, in CSS pixels (for browser tests); null if not shown. */
    screenPointOf(id) {
        const token = this.tokens.get(id);
        if (!token) return null;
        const p = this.world.toGlobal(token.view.position);
        return { x: p.x, y: p.y };
    }

    /** The tokens shown, as the server sent them (for browser tests). */
    shownTokens() {
        return [...this.tokens.values()].map(t => ({ ...t.data, px: t.view.x / BASE, py: t.view.y / BASE }));
    }

    // ----- Facing (stage 13) -----
    // A token's rotation is the way it faces (degrees clockwise from up the map). Character tokens
    // show it as a notch on the ring. Clicking a token the viewer may move selects it; the selected
    // token gets a turn handle (drag it round; Shift snaps to 45°) and Q / E turn it 45° left / right
    // (Shift: 15°). The turn goes to .NET once it ends (TurnToken; keys after a short pause), never
    // per mouse move; the server's TokenTurned turns everyone's (turnToken).

    /** A token turned (by anyone, as stored): face it that way, unless this viewer is turning it. */
    turnToken(id, rotation) {
        const token = this.tokens.get(id);
        if (!token) return;
        token.data.rotation = rotation;
        if (this.turningToken(token)) return;
        this.applyFacing(token);
    }

    /** How a shown token stands as drawn (stage 21; for browser tests): 'Standing', 'Crouching' or 'Prone'; null if not shown. */
    postureOf(id) {
        const token = this.tokens.get(id);
        if (!token) return null;
        return token.drawnPosture || 'Standing';
    }

    // ----- Posture (stage 21) -----
    // A character token that crouches or lies prone gets a badge on its lower edge ("CROUCH", "PRONE"), and a prone
    // one is drawn a little flattened, so it reads as lying down at a glance; standing shows nothing.

    drawPosture(token) {
        const data = token.data;
        const posture = data.kind === 'Object' ? 'Standing' : (data.posture || 'Standing');
        const r = token.radius;
        if (token.drawnPosture === posture && token.postureRadius === r) return;
        token.drawnPosture = posture;
        token.postureRadius = r;
        token.posture.removeChildren().forEach(c => c.destroy());
        // Prone: the disc, art and ring squashed top to bottom (the facing notch and handle stay round)
        const flat = posture === 'Prone' ? 0.72 : 1;
        for (const part of [token.disc, token.art, token.ring, token.text]) part.scale.y = flat;
        if (posture === 'Standing') return;
        const label = new Text({
            text: posture === 'Prone' ? 'PRONE' : 'CROUCH',
            style: { fontFamily: 'sans-serif', fontSize: Math.max(8, r * 0.34), fill: 0xffffff, fontWeight: 'bold' }
        });
        label.anchor.set(0.5);
        const w = label.width + Math.max(6, r * 0.2), h = label.height + Math.max(2, r * 0.08);
        const pill = new Graphics().roundRect(-w / 2, -h / 2, w, h, h / 2)
            .fill({ color: posture === 'Prone' ? 0x8b1a1a : 0x6b4f00, alpha: 0.92 })
            .stroke({ width: Math.max(1, r * 0.04), color: 0x000000, alpha: 0.8 });
        token.posture.addChild(pill, label);
        token.posture.position.set(0, r * flat * 0.78);
    }

    /** The way a shown token faces now, as drawn (for browser tests); null if not shown. */
    facingOf(id) {
        const token = this.tokens.get(id);
        if (!token) return null;
        return normalizeDegrees(token.facing.rotation * 180 / Math.PI);
    }

    /** The selected token's id, or null (for browser tests). */
    selectedToken() {
        return this.selectedTokenId || null;
    }

    /** Where the selected token's turn handle is on the canvas, in CSS pixels (for browser tests); null without one. */
    screenPointOfTurnHandle() {
        const token = this.selectedTokenId ? this.tokens.get(this.selectedTokenId) : null;
        if (!token || !token.handle.visible) return null;
        const p = this.turnHandleAt(token);
        const g = this.world.toGlobal({ x: p.x, y: p.y });
        return { x: g.x, y: g.y };
    }

    turningToken(token) {
        return (this.gesture && this.gesture.kind === 'turn' && this.gesture.token === token) || token.pendingRotation != null;
    }

    /** Selects a token the viewer may turn (null: none), showing its handle. */
    selectToken(token) {
        const id = token ? token.data.id : null;
        if (this.selectedTokenId === id) return;
        const old = this.selectedTokenId ? this.tokens.get(this.selectedTokenId) : null;
        this.selectedTokenId = id;
        if (old) this.drawFacing(old, true);
        if (token) this.drawFacing(token, true);
    }

    canTurn(token) {
        return !!(token && token.data && token.data.canMove && this.allowDrag);
    }

    /** The handle's distance from the token's middle (world pixels) and its knob's radius. */
    turnHandleSize(token) {
        const r = token.radius;
        return { reach: r + Math.max(14, r * 0.45), knob: Math.max(6, r * 0.16) };
    }

    /** Where the handle's knob is, in world pixels, for the way the token faces as drawn. */
    turnHandleAt(token) {
        const a = token.facing.rotation;
        const { reach } = this.turnHandleSize(token);
        return { x: token.view.x + Math.sin(a) * reach, y: token.view.y - Math.cos(a) * reach };
    }

    /** Draws the notch (character tokens) and the handle (the selected token), then faces it. */
    drawFacing(token, shape) {
        const data = token.data;
        if (shape) {
            const r = token.radius;
            const ringColor = data.isMine ? this.colors.mine : data.kind === 'Object' ? this.colors.object : data.isNpc ? this.npcColor(data) : this.colors.pc;
            const ringWidth = Math.max(2, r * 0.1);
            // A small arrowhead on the ring, pointing out the way it faces (up, before turning)
            token.notch.clear();
            if (data.kind !== 'Object') {
                const w = Math.max(5, r * 0.3), h = Math.max(6, r * 0.42), base = -r + ringWidth;
                token.notch.poly([-w, base, w, base, 0, base - h]).fill({ color: ringColor })
                    .stroke({ width: Math.max(1, ringWidth * 0.35), color: 0x000000, alpha: 0.7 });
            }
            token.handle.clear();
            const selected = this.selectedTokenId === data.id && this.canTurn(token);
            token.handle.visible = selected;
            if (selected) {
                const { reach, knob } = this.turnHandleSize(token);
                token.handle.moveTo(0, -r).lineTo(0, -reach + knob)
                    .stroke({ width: Math.max(2, ringWidth * 0.5), color: 0xffffff, alpha: 0.9 });
                token.handle.circle(0, -reach, knob).fill({ color: 0xffffff })
                    .stroke({ width: Math.max(1.5, ringWidth * 0.4), color: ringColor });
            }
        }
        if (!this.turningToken(token)) this.applyFacing(token);
    }

    applyFacing(token, degrees) {
        const d = degrees != null ? degrees : (token.pendingRotation != null ? token.pendingRotation : token.data.rotation || 0);
        token.facing.rotation = normalizeDegrees(d) * Math.PI / 180;
    }

    /**
     * A press on the selected token's knob starts turning it. A token under the pointer (`under`,
     * another than the selected one: a neighbour to target or move) has the press instead.
     */
    turnPointerDown(global, under) {
        if (this.tool !== 'select' || !this.selectedTokenId) return false;
        const token = this.tokens.get(this.selectedTokenId);
        if (!this.canTurn(token) || !token.handle.visible) return false;
        if (under && under !== token) return false;
        const knob = this.turnHandleAt(token);
        const at = this.world.toGlobal({ x: knob.x, y: knob.y });
        const { knob: knobRadius } = this.turnHandleSize(token);
        const hit = Math.max(10, knobRadius * this.world.scale.x + 4);
        if (Math.hypot(global.x - at.x, global.y - at.y) > hit) return false;
        // The handle isn't the token: no TokenClicked
        this.press = null;
        if (token.turnTimer) {
            clearTimeout(token.turnTimer);
            token.turnTimer = null;
        }
        const from = token.pendingRotation != null ? token.pendingRotation : token.data.rotation || 0;
        this.gesture = { kind: 'turn', token, from, to: from };
        return true;
    }

    turnPointerMove(g, global, snap) {
        const token = g.token;
        if (token.view.destroyed) return;
        const p = this.world.toLocal(global);
        const dx = p.x - token.view.x, dy = p.y - token.view.y;
        if (Math.hypot(dx, dy) < 1) return;
        let degrees = Math.atan2(dx, -dy) * 180 / Math.PI;
        degrees = snap ? Math.round(degrees / 45) * 45 : Math.round(degrees);
        g.to = normalizeDegrees(degrees);
        this.applyFacing(token, g.to);
    }

    turnPointerUp(g) {
        const token = g.token;
        if (token.view.destroyed) return;
        if (Math.abs(normalizeDegrees(g.to) - normalizeDegrees(g.from)) < 1e-6) {
            this.applyFacing(token);
            return;
        }
        this.sendTurn(token, g.to);
    }

    /** Q / E turn the selected token 45° (Shift: 15°) left / right; Escape lets go of it. */
    turnKeyDown(e) {
        if (!this.selectedTokenId || e.ctrlKey || e.metaKey || e.altKey) return false;
        // Only with the select tool, and not while a wall or region is being drawn
        if (this.tool !== 'select' || this.drawing || this.regionDraft) return false;
        const token = this.tokens.get(this.selectedTokenId);
        if (!this.canTurn(token)) return false;
        // Only a map on screen (a hidden tab's map keeps its keys to itself), with nothing else
        // taking keys: focus on the page itself or the map, and no dialog open
        if (!this.host || this.host.offsetParent === null) return false;
        if (!this.keysAreTheMaps()) return false;
        if (e.key === 'Escape') {
            this.selectToken(null);
            return true;
        }
        const key = (e.key || '').toLowerCase();
        // Stage 21: C crouches (again: stands), Z drops prone (again: stands up), a character token only
        if ((key === 'c' || key === 'z') && !e.shiftKey && token.data.kind !== 'Object') {
            e.preventDefault();
            // A held key repeats: one press is one change (else holding it flips the posture back and forth)
            if (e.repeat) return true;
            const now = token.data.posture || 'Standing';
            const want = key === 'c' ? (now === 'Crouching' ? 'Standing' : 'Crouching') : (now === 'Prone' ? 'Standing' : 'Prone');
            this.dotnet?.invokeMethodAsync('SetPosture', token.data.id, want).catch(() => { });
            return true;
        }
        if (key !== 'q' && key !== 'e') return false;
        e.preventDefault();
        const step = e.shiftKey ? 15 : 45;
        const current = token.pendingRotation != null ? token.pendingRotation : token.data.rotation || 0;
        // To the next multiple of the step that way (a token at 10° goes to 45° or 0°)
        const next = key === 'e'
            ? Math.floor(current / step + 1e-6) * step + step
            : Math.ceil(current / step - 1e-6) * step - step;
        token.pendingRotation = normalizeDegrees(next);
        this.applyFacing(token);
        // Several presses in a row are one turn for the server
        if (token.turnTimer) clearTimeout(token.turnTimer);
        token.turnTimer = setTimeout(() => {
            token.turnTimer = null;
            if (this.destroyed || token.view.destroyed || token.pendingRotation == null) return;
            this.sendTurn(token, token.pendingRotation);
        }, 300);
        return true;
    }

    /**
     * Whether a key press is the map's: focus is on the page's body or inside the map's host (a
     * dropdown, a dialog's div or any other focused control keeps its keys), and no dialog is open.
     */
    keysAreTheMaps() {
        const active = document.activeElement;
        if (active && active !== document.body && active !== document.documentElement && !this.host.contains(active))
            return false;
        // A dialog that is on screen (a hidden one doesn't count)
        return ![...document.querySelectorAll('.rz-dialog-wrapper, .rz-dialog, .modal.show, dialog[open], [role=dialog], [aria-modal=true]')]
            .some(el => el.getClientRects().length > 0);
    }

    /** The turn goes to .NET; it's shown at once, and put back (the view comes again) if refused. */
    sendTurn(token, degrees) {
        const rotation = normalizeDegrees(degrees);
        token.pendingRotation = null;
        token.data.rotation = rotation;
        this.applyFacing(token);
        this.dotnet?.invokeMethodAsync('TurnToken', token.data.id, rotation).catch(() => { });
    }

    /** Fits the whole map on screen. */
    fit() {
        if (!this.app || !this.scene) return;
        const w = Math.max(1, this.scene.widthSquares) * BASE;
        const h = Math.max(1, this.scene.heightSquares) * BASE;
        const sw = this.app.screen.width, sh = this.app.screen.height;
        this.needsFit = sw <= 1 || sh <= 1;
        if (this.needsFit) return;
        this.userMoved = false;
        const scale = Math.max(MIN_ZOOM, Math.min(MAX_ZOOM, Math.min(sw / w, sh / h) * 0.95));
        this.world.scale.set(scale);
        this.world.position.set((sw - w * scale) / 2, (sh - h * scale) / 2);
        this.rescaleOverlays();
    }

    destroy() {
        if (this.destroyed) return;
        this.destroyed = true;
        this.resizeObserver?.disconnect();
        window.removeEventListener('keydown', this.onKeyDown);
        if (this.onDrop && this.host) {
            this.host.removeEventListener('dragover', this.onDragOver);
            this.host.removeEventListener('dragleave', this.onDragLeave);
            this.host.removeEventListener('drop', this.onDrop);
        }
        if (this.wallRedraw) clearTimeout(this.wallRedraw);
        if (this.host) delete this.host.threaMap;
        if (this.app) {
            this.app.canvas?.removeEventListener('wheel', this.onWheel);
            this.app.canvas?.removeEventListener('contextmenu', this.onContextMenu);
            if (this.app.renderer) this.app.destroy(true, { children: true, texture: true, textureSource: true });
        }
        this.tokens.clear();
        this.textures.clear();
        for (const texture of (this.glows || new Map()).values()) texture.destroy(true);
        this.glows = null;
        this.dotnet = null;
    }

    // ----- Drawing -----

    drawBoard() {
        const layer = this.layers.board;
        layer.removeChildren().forEach(c => c.destroy());
        if (!this.scene) return;
        const g = new Graphics();
        g.rect(0, 0, this.scene.widthSquares * BASE, this.scene.heightSquares * BASE).fill({ color: COLORS.board });
        layer.addChild(g);
    }

    drawGrid() {
        const layer = this.layers.grid;
        layer.removeChildren().forEach(c => c.destroy());
        if (!this.scene || this.scene.gridKind !== 'Square') return;
        const w = this.scene.widthSquares, h = this.scene.heightSquares;
        const g = new Graphics();
        for (let x = 0; x <= w; x++) g.moveTo(x * BASE, 0).lineTo(x * BASE, h * BASE);
        for (let y = 0; y <= h; y++) g.moveTo(0, y * BASE).lineTo(w * BASE, y * BASE);
        g.stroke({ width: 1, color: COLORS.grid, alpha: 0.35, pixelLine: true });
        layer.addChild(g);
    }

    async drawBackground() {
        const layer = this.layers.background;
        const scene = this.scene;
        const url = scene && scene.backgroundUrl;
        if (layer.currentUrl === url) {
            this.placeBackground();
            return;
        }
        layer.currentUrl = url;
        layer.removeChildren().forEach(c => c.destroy());
        if (!url) return;
        const texture = await this.texture(url);
        if (this.destroyed || layer.currentUrl !== url || !texture) return;
        const sprite = new Sprite(texture);
        layer.addChild(sprite);
        this.placeBackground();
    }

    placeBackground() {
        const sprite = this.layers.background.children[0];
        if (!sprite || !this.scene) return;
        sprite.position.set(this.scene.backgroundX * BASE, this.scene.backgroundY * BASE);
        sprite.width = this.scene.backgroundWidth * BASE;
        sprite.height = this.scene.backgroundHeight * BASE;
    }

    texture(url) {
        if (!this.textures.has(url)) this.textures.set(url, loadTexture(url));
        return this.textures.get(url);
    }

    radiusOf(data) {
        const mps = this.scene && this.scene.metersPerSquare > 0 ? this.scene.metersPerSquare : 1.5;
        return Math.max(0.15, (data.sizeMeters || 1) / mps / 2) * BASE;
    }

    /** An NPC token's ring colour by its disposition (design/NPC_DISPOSITION.md): the viewer's own
     * colours (this.colors, the Okabe-Ito defaults). Anything else (a player character's, an object's,
     * a last-seen marker without a disposition) keeps the hostile colour. */
    npcColor(data) {
        return data.disposition === 'Friendly' ? this.colors.npcFriendly
            : data.disposition === 'Neutral' ? this.colors.npcNeutral
            : this.colors.npc;
    }

    /** Draws a token's ring; an NPC character token's ring also carries its disposition's style, a
     * cue that isn't colour (design/NPC_DISPOSITION.md "The map"): hostile solid, neutral dashed,
     * friendly a double ring. PCs, objects and the viewer's own ("mine") stay a plain solid ring. */
    drawTokenRing(token, data, r) {
        const ringColor = data.isMine ? this.colors.mine : data.kind === 'Object' ? this.colors.object : data.isNpc ? this.npcColor(data) : this.colors.pc;
        const width = Math.max(2, r * 0.1);
        const ring = token.ring;
        ring.clear();
        const styled = data.isNpc && !data.isMine && data.kind !== 'Object';
        if (styled && data.disposition === 'Neutral') {
            // Many short dashes (dotted): not the 12 long dashes of a last-seen marker
            dashedCirclePath(ring, r, 24, 0.3);
            ring.stroke({ width, color: ringColor });
            return;
        }
        ring.circle(0, 0, r).stroke({ width, color: ringColor });
        if (styled && data.disposition === 'Friendly') {
            // The double ring: a thinner second ring inside the normal one, with a clear gap
            // (at least 3 px) between them so it doesn't read as one thick ring
            const inner = Math.max(1, width * 0.6);
            const gap = Math.max(3, width * 1.2);
            ring.circle(0, 0, Math.max(1, r - width / 2 - gap - inner / 2)).stroke({ width: inner, color: ringColor });
        }
    }

    createToken(data) {
        const view = new Container();
        view.eventMode = 'static';
        const disc = new Graphics();
        const art = new Container();
        const ring = new Graphics();
        const text = new Text({ text: '', style: { fontFamily: 'sans-serif', fontSize: 28, fill: 0xffffff, fontWeight: 'bold' } });
        text.anchor.set(0.5);
        const label = new Text({
            text: '',
            style: { fontFamily: 'sans-serif', fontSize: 13, fill: COLORS.label, stroke: { color: 0x000000, width: 4 } }
        });
        label.anchor.set(0.5, 0);
        // Stage 13: the facing notch on the ring and the selected token's turn handle, turned together
        // (over the name, so a token facing south still shows both)
        const facing = new Container();
        const notch = new Graphics();
        const handle = new Graphics();
        facing.addChild(notch, handle);
        // Stage 21: the posture badge (crouching, prone), over the ring
        const posture = new Container();
        view.addChild(disc, text, art, ring, posture, label, facing);
        this.layers.tokens.addChild(view);
        const token = { data: null, view, disc, art, ring, text, label, artUrl: null, radius: 0, facing, notch, handle, posture, drawnPosture: null };
        view.threaToken = token;
        return token;
    }

    updateToken(token, data) {
        const old = token.data;
        token.data = { ...data };
        const r = this.radiusOf(data);
        const shape = !old || old.name !== data.name || old.sizeMeters !== data.sizeMeters || old.isMine !== data.isMine
            || old.isNpc !== data.isNpc || old.disposition !== data.disposition || old.kind !== data.kind
            || old.hiddenFromPlayers !== data.hiddenFromPlayers
            || old.invisible !== data.invisible || old.onlySensed !== data.onlySensed
            || old.canMove !== data.canMove || token.radius !== r;
        if (shape) {
            token.radius = r;
            token.disc.clear().circle(0, 0, r).fill({ color: colorFor(data.id) });
            this.drawTokenRing(token, data, r);
            token.text.text = initials(data.name);
            token.text.style.fontSize = Math.max(8, r * 0.8);
            token.label.text = shortName(data.name);
            token.label.position.set(0, r + 2);
            // Hidden from the players or invisible (stage 15): the GM sees it faded; a token a player only
            // senses near them in the dark (stage 15) is faded too
            token.view.alpha = data.hiddenFromPlayers || data.invisible ? 0.5 : data.onlySensed ? 0.6 : 1;
            token.view.cursor = data.canMove && this.allowDrag ? 'grab' : 'default';
            token.view.hitArea = { contains: (x, y) => x * x + y * y <= r * r };
        }
        // Stage 13: the notch and handle follow the token's shape, selection and facing
        this.drawFacing(token, shape);
        // Stage 21: how it stands
        this.drawPosture(token);
        if (token.artUrl !== (data.imageUrl || null) || shape) this.updateArt(token, data.imageUrl || null);
        // Only this viewer's drag holds the position (a turn doesn't: a move during it still shows)
        if (!(this.gesture && this.gesture.kind === 'token' && this.gesture.token === token)) {
            if (old) this.slideTo(token, data.x * BASE, data.y * BASE);
            else token.view.position.set(data.x * BASE, data.y * BASE);
        }
    }

    async updateArt(token, url) {
        token.artUrl = url;
        token.art.removeChildren().forEach(c => c.destroy());
        token.text.visible = true;
        if (!url) return;
        const texture = await this.texture(url);
        if (this.destroyed || token.view.destroyed || token.artUrl !== url || !texture) return;
        const r = token.radius;
        const sprite = new Sprite(texture);
        // Cover the disc, keeping the portrait's proportions
        const scale = (2 * r) / Math.min(texture.width, texture.height);
        sprite.scale.set(scale);
        sprite.anchor.set(0.5);
        const mask = new Graphics().circle(0, 0, r * 0.94).fill({ color: 0xffffff });
        token.art.addChild(sprite, mask);
        sprite.mask = mask;
        token.text.visible = false;
    }

    /** Glides a token to a spot (or jumps, with reduced motion). */
    slideTo(token, px, py) {
        const view = token.view;
        if (reducedMotion() || !this.app) {
            view.position.set(px, py);
            return;
        }
        const fromX = view.position.x, fromY = view.position.y;
        // A glide still going (to where an older update put it) stops: this one is where it is now
        if (token.slide) {
            this.app.ticker.remove(token.slide);
            token.slide = null;
        }
        if (Math.abs(fromX - px) < 0.5 && Math.abs(fromY - py) < 0.5) {
            view.position.set(px, py);
            return;
        }
        const start = performance.now();
        const duration = 180;
        token.slide = () => {
            if (view.destroyed) {
                this.app.ticker.remove(token.slide);
                return;
            }
            const t = Math.min(1, (performance.now() - start) / duration);
            const e = 1 - (1 - t) * (1 - t);
            view.position.set(fromX + (px - fromX) * e, fromY + (py - fromY) * e);
            if (t >= 1) {
                this.app.ticker.remove(token.slide);
                token.slide = null;
            }
        };
        this.app.ticker.add(token.slide);
    }

    layoutTokens() {
        for (const token of this.tokens.values()) this.updateToken(token, token.data);
    }

    /** Pings and the ruler label stay the same size on screen. */
    rescaleOverlays() {
        const s = 1 / this.world.scale.x;
        for (const marker of this.layers.pings.children) marker.scale.set(s);
        // The GM's note pins too (stage 6)
        for (const marker of this.layers.notes.children) marker.scale.set(s);
        if (this.ruler) this.drawRuler();
        // Wall lines keep their width on screen: redrawn once the zoom settles (a map can have
        // thousands), the line being drawn at once
        this.scheduleWallRedraw();
        this.drawDraft();
    }

    scheduleWallRedraw() {
        if (this.wallRedraw) clearTimeout(this.wallRedraw);
        this.wallRedraw = setTimeout(() => {
            this.wallRedraw = null;
            if (this.destroyed) return;
            this.drawWalls();
            // Stage 12: the Light tool's markers keep their size on screen
            this.drawLightMarkers();
            // Stage 6: the frames around art (picked, or hidden from players) keep their width on screen too
            if (this.overlays.some(o => o.hiddenFromPlayers || o.id === this.selectedOverlayId)) this.drawOverlays();
        }, 120);
    }

    updateCursor() {
        if (!this.app) return;
        this.app.canvas.style.cursor = this.tool === 'ruler' || this.tool === 'ping' || this.tool === 'wall-draw' || this.tool === 'template'
            || this.tool === 'region-draw' || this.tool === 'fog-brush' ? 'crosshair' : 'default';
        for (const token of this.tokens.values())
            token.view.cursor = token.data.canMove && this.allowDrag && this.tool === 'select' ? 'grab' : this.app.canvas.style.cursor;
    }

    // ----- Gestures -----

    toSquares(global) {
        const p = this.world.toLocal(global);
        return { x: p.x / BASE, y: p.y / BASE };
    }

    tokenAt(target) {
        let node = target;
        while (node && !node.threaToken) node = node.parent;
        return node ? node.threaToken : null;
    }

    /** The topmost token the viewer may move whose disc covers `at` (squares). */
    movableTokenAt(at) {
        const children = this.layers.tokens.children;
        for (let i = children.length - 1; i >= 0; i--) {
            const token = children[i].threaToken;
            if (!token || !token.data.canMove) continue;
            const r = token.radius / BASE;
            const dx = at.x - token.view.x / BASE, dy = at.y - token.view.y / BASE;
            if (dx * dx + dy * dy <= r * r) return token;
        }
        return null;
    }

    onPointerDown(e) {
        if (!this.scene) return;
        const global = { x: e.global.x, y: e.global.y };
        const at = this.toSquares(global);
        // A press that ends without a drag on a token is a click: .NET hears TokenClicked (stage 7:
        // pick a target on the map)
        this.press = !this.tokenClicks || e.button === 2 || e.altKey || this.tool !== 'select' ? null : { token: this.tokenAt(e.target), at: global };
        if (this.tool === 'template' && e.button !== 2 && !e.altKey) {
            this.gesture = { kind: 'template', from: at, to: at };
            this.markedIds = [];
            this.drawTemplate(at, at);
            return;
        }
        if (e.button === 2) {
            this.gesture = { kind: 'pan', start: global, origin: { x: this.world.x, y: this.world.y } };
            return;
        }
        if (this.editFog && this.tool === 'fog-brush' && !e.altKey) {
            this.stroke = [at];
            this.gesture = { kind: 'brush' };
            this.drawBrush();
            return;
        }
        if (e.altKey || this.tool === 'ping') {
            this.dotnet?.invokeMethodAsync('Ping', at.x, at.y).catch(() => { });
            return;
        }
        if (this.tool === 'ruler') {
            this.ruler = { from: at, to: at };
            this.gesture = { kind: 'ruler' };
            this.drawRuler();
            return;
        }
        // Regions (stage 9): the GM's region tools; lights (stage 12): the GM's Light tool
        if (this.regionPointerDown(at, e, global)) return;
        if (this.lightPointerDown(at, e, global)) return;
        if (this.editWalls && this.tool === 'wall-draw') {
            this.addWallPoint(at, e.shiftKey);
            return;
        }
        if (this.editWalls && this.tool === 'wall-select') {
            const wall = this.wallAt(at, () => true);
            this.selectWall(wall ? wall.id : null);
            this.dotnet?.invokeMethodAsync('WallClicked', wall ? wall.id : null).catch(() => { });
            if (!wall) this.gesture = { kind: 'pan', start: global, origin: { x: this.world.x, y: this.world.y } };
            return;
        }
        if (this.editLayers && this.tool === 'layer-edit') {
            // Stage 6: picking (the page's 'pick' mode), a note's pin or a picture is dragged (or picked,
            // without a drag); otherwise, or on the empty map, a click places what the page has ready
            // there (PlaceAt): a note or picture goes on top of a roof as anywhere else
            const picking = !this.placeMode || this.placeMode === 'pick';
            const note = picking ? this.noteAt(global) : null;
            if (note) {
                this.gesture = { kind: 'note', note, start: global, moved: false, to: { x: note.x, y: note.y } };
                return;
            }
            const overlay = picking ? this.overlayAt(at) : null;
            if (overlay) {
                this.gesture = {
                    kind: 'overlay', overlay, start: global, moved: false,
                    offset: { x: overlay.x - at.x, y: overlay.y - at.y }, to: { x: overlay.x, y: overlay.y }
                };
                return;
            }
            this.gesture = { kind: 'pan', start: global, origin: { x: this.world.x, y: this.world.y }, place: at };
            return;
        }
        // Stage 13: the selected token's turn handle (another token under the pointer comes first)
        if (this.turnPointerDown(global, this.tokenAt(e.target))) return;
        this.clearRuler();
        let token = this.tokenAt(e.target);
        // Under a token the viewer can't move (a guard standing on them), one they can
        if (!(token && token.data.canMove)) token = this.movableTokenAt(at) || token;
        this.selectToken(token && token.data.canMove && this.allowDrag ? token : null);
        if (token && token.data.canMove && this.allowDrag) {
            const local = this.world.toLocal(global);
            this.gesture = {
                kind: 'token', token, start: global, moved: false,
                offset: { x: token.view.x - local.x, y: token.view.y - local.y },
                from: { x: token.view.x, y: token.view.y }
            };
            if (token.slide) {
                this.app.ticker.remove(token.slide);
                token.slide = null;
            }
            token.view.cursor = 'grabbing';
            // On top while it moves
            this.layers.tokens.addChild(token.view);
            return;
        }
        // A door under the pointer is clicked if the press doesn't become a pan
        const door = this.tool === 'select' ? this.wallAt(at, w => isDoorKind(w.kind)) : null;
        this.gesture = { kind: 'pan', start: global, origin: { x: this.world.x, y: this.world.y }, door: door ? door.id : null };
    }

    onPointerMove(e) {
        if (this.press && Math.hypot(e.global.x - this.press.at.x, e.global.y - this.press.at.y) >= DRAG_THRESHOLD)
            this.press = null;
        if (this.gesture && this.gesture.kind === 'template') {
            this.gesture.to = this.toSquares({ x: e.global.x, y: e.global.y });
            this.drawTemplate(this.gesture.from, this.gesture.to);
            return;
        }
        if (this.gesture && this.gesture.kind === 'brush') {
            const at = this.toSquares({ x: e.global.x, y: e.global.y });
            const last = this.stroke[this.stroke.length - 1];
            // Points about a third of the brush apart: a stroke stays a few hundred points at most
            if (Math.hypot(at.x - last.x, at.y - last.y) >= Math.max(0.1, this.brushRadius / 3) && this.stroke.length < 2000) {
                this.stroke.push(at);
                this.drawBrush();
            }
            return;
        }
        if (this.drawing && !this.gesture) {
            this.drawing.cursor = this.snapPoint(this.toSquares({ x: e.global.x, y: e.global.y }), e.shiftKey);
            this.drawDraft();
        }
        if (this.regionPointerMove(e)) return;
        if (this.lightPointerMove(e)) return;
        const g = this.gesture;
        if (!g) return;
        const global = { x: e.global.x, y: e.global.y };
        if (g.kind === 'turn') {
            this.turnPointerMove(g, global, e.shiftKey);
            return;
        }
        if (g.kind === 'pan') {
            if (!g.moved && Math.hypot(global.x - g.start.x, global.y - g.start.y) < DRAG_THRESHOLD) return;
            g.moved = true;
            this.userMoved = true;
            this.world.position.set(g.origin.x + global.x - g.start.x, g.origin.y + global.y - g.start.y);
        } else if (g.kind === 'ruler') {
            this.ruler.to = this.toSquares(global);
            this.drawRuler();
        } else if (g.kind === 'token') {
            if (!g.moved && Math.hypot(global.x - g.start.x, global.y - g.start.y) < DRAG_THRESHOLD) return;
            g.moved = true;
            const local = this.world.toLocal(global);
            g.token.view.position.set(local.x + g.offset.x, local.y + g.offset.y);
        } else if (g.kind === 'overlay' || g.kind === 'note') {
            if (!g.moved && Math.hypot(global.x - g.start.x, global.y - g.start.y) < DRAG_THRESHOLD) return;
            g.moved = true;
            const at = this.toSquares(global);
            const round = v => Math.round(v * 100) / 100;
            if (g.kind === 'overlay') {
                g.to = { x: round(at.x + g.offset.x), y: round(at.y + g.offset.y) };
                const view = this.layers.overlays.children.find(c => c.threaOverlay && c.threaOverlay.id === g.overlay.id);
                if (view) view.position.set((g.to.x + g.overlay.width / 2) * BASE, (g.to.y + g.overlay.height / 2) * BASE);
            } else {
                g.to = { x: round(at.x), y: round(at.y) };
                const view = this.layers.notes.children.find(c => c.threaNote && c.threaNote.id === g.note.id);
                if (view) view.position.set(g.to.x * BASE, g.to.y * BASE);
            }
        }
    }

    onPointerUp() {
        const press = this.press;
        this.press = null;
        // A click on a token is the token's (picking a target), unless it is right on the line of a
        // door under the token: then the door's (both stay usable)
        const pending = this.gesture;
        const onDoorLine = !!(pending && pending.kind === 'pan' && !pending.moved && pending.door
            && this.nearWall(pending.door, pending.start, DOOR_PREFER_PX));
        const clickedToken = !onDoorLine && press && press.token && press.token.data && !press.token.view.destroyed ? press.token : null;
        if (clickedToken)
            this.dotnet?.invokeMethodAsync('TokenClicked', clickedToken.data.id).catch(() => { });
        if (this.gesture && this.gesture.kind === 'region') {
            this.regionPointerUp();
            return;
        }
        if (this.gesture && (this.gesture.kind === 'light' || this.gesture.placeLight)) {
            this.lightPointerUp();
            return;
        }
        if (this.gesture && this.gesture.kind === 'brush') {
            this.gesture = null;
            const flat = [];
            for (const p of this.stroke || []) flat.push(p.x, p.y);
            // Once per stroke; the painted area stays shown until the fog comes back
            if (flat.length >= 2) this.dotnet?.invokeMethodAsync('FogBrushed', flat, this.brushRadius).catch(() => this.clearBrush());
            return;
        }
        if (this.gesture && this.gesture.kind === 'template') {
            const t = this.gesture;
            this.gesture = null;
            // .NET lists who is inside (TemplatePlaced, in squares); the template stays drawn
            this.dotnet?.invokeMethodAsync('TemplatePlaced', t.from.x, t.from.y, t.to.x, t.to.y).catch(() => { });
            return;
        }
        const g = this.gesture;
        this.gesture = null;
        if (!g) return;
        if (g.kind === 'turn') {
            this.turnPointerUp(g);
            return;
        }
        // Stage 6: the GM's layer tool; .NET stores the change and the view comes back with it
        if (g.kind === 'overlay') {
            if (g.moved) this.dotnet?.invokeMethodAsync('OverlayMoved', g.overlay.id, g.to.x, g.to.y).catch(() => this.drawOverlays());
            else this.dotnet?.invokeMethodAsync('OverlayClicked', g.overlay.id).catch(() => { });
            return;
        }
        if (g.kind === 'note') {
            if (g.moved) this.dotnet?.invokeMethodAsync('NoteMoved', g.note.id, g.to.x, g.to.y).catch(() => this.drawNotes());
            else this.dotnet?.invokeMethodAsync('NoteClicked', g.note.id).catch(() => { });
            return;
        }
        if (g.kind === 'pan' && !g.moved && g.place) {
            this.dotnet?.invokeMethodAsync('PlaceAt', g.place.x, g.place.y).catch(() => { });
            return;
        }
        if (g.kind === 'ruler') {
            // The measurement stays until the next press
            return;
        }
        if (g.kind === 'pan' && !g.moved && g.door && !clickedToken) {
            // Where on the host, for the page's door menu
            this.dotnet?.invokeMethodAsync('DoorClicked', g.door, g.start.x, g.start.y).catch(() => { });
            return;
        }
        if (g.kind === 'token') {
            const token = g.token;
            token.view.cursor = 'grab';
            if (!g.moved || token.view.destroyed) return;
            let x = token.view.x / BASE, y = token.view.y / BASE;
            if (this.scene) {
                x = Math.min(Math.max(x, 0), this.scene.widthSquares);
                y = Math.min(Math.max(y, 0), this.scene.heightSquares);
                // On a square grid of small squares a dropped token settles in the middle of its
                // square (the scene's snapTokens: SceneView.SnapTokens; on bigger squares two
                // neighbours' middles are out of melee reach, so it stays where it's dropped); a
                // prone one doesn't (stage 21: crawling is 1 m a round, less than a usual 1.5 m square)
                if (this.scene.snapTokens && token.data.posture !== 'Prone') {
                    x = Math.min(Math.floor(x), this.scene.widthSquares - 1) + 0.5;
                    y = Math.min(Math.floor(y), this.scene.heightSquares - 1) + 0.5;
                }
            }
            token.view.position.set(x * BASE, y * BASE);
            const id = token.data.id;
            // The server says where it ended up (moveToken), or puts it back (setTokens) if refused
            this.dotnet?.invokeMethodAsync('MoveToken', id, x, y).catch(() => {
                if (!token.view.destroyed) this.slideTo(token, g.from.x, g.from.y);
            });
        }
    }

    wheel(e) {
        e.preventDefault();
        if (!this.app) return;
        const rect = this.app.canvas.getBoundingClientRect();
        const point = { x: e.clientX - rect.left, y: e.clientY - rect.top };
        const before = this.world.toLocal(point);
        const factor = Math.exp(-e.deltaY * 0.0015);
        const scale = Math.max(MIN_ZOOM, Math.min(MAX_ZOOM, this.world.scale.x * factor));
        this.userMoved = true;
        this.world.scale.set(scale);
        this.world.position.set(point.x - before.x * scale, point.y - before.y * scale);
        this.rescaleOverlays();
    }

    // ----- Walls and doors -----

    /** The walls and doors the viewer may see (all of them, each time; squares). */
    setWalls(walls) {
        if (this.destroyed || !this.app) return;
        this.walls = (walls || []).map(w => ({ ...w }));
        if (this.selectedWallId && !this.walls.some(w => w.id === this.selectedWallId)) this.selectedWallId = null;
        this.drawWalls();
    }

    /** { editWalls, snap }: the GM's wall editor tools and snapping drawn points to grid corners. */
    setEditOptions(options) {
        if (!options) return;
        if ('editWalls' in options) this.editWalls = !!options.editWalls;
        if ('snap' in options) this.snap = !!options.snap;
        if (!this.editWalls) this.cancelWall();
        this.drawDraft();
    }

    /** Highlights a wall (null for none). */
    selectWall(id) {
        this.selectedWallId = id || null;
        this.drawWalls();
    }

    /** Ends the line being drawn: two points or more go to .NET (WallsDrawn), fewer are dropped. */
    finishWall() {
        const drawing = this.drawing;
        this.drawing = null;
        this.drawDraft();
        if (!drawing || drawing.points.length < 2) return;
        const flat = [];
        for (const p of drawing.points) flat.push(p.x, p.y);
        this.dotnet?.invokeMethodAsync('WallsDrawn', flat).catch(() => { });
    }

    /** Drops the line being drawn. */
    cancelWall() {
        if (!this.drawing) return;
        this.drawing = null;
        this.drawDraft();
    }

    /** The walls shown, as the server sent them (for browser tests). */
    shownWalls() {
        return this.walls.map(w => ({ ...w }));
    }

    /** Where a wall's middle is on the canvas, in CSS pixels (for browser tests); null if not shown. */
    screenPointOfWall(id) {
        const w = this.walls.find(x => x.id === id);
        if (!w) return null;
        const p = this.world.toGlobal({ x: (w.ax + w.bx) / 2 * BASE, y: (w.ay + w.by) / 2 * BASE });
        return { x: p.x, y: p.y };
    }

    /** A point on the map, at the nearest grid corner when snapping (Shift does the opposite). */
    snapPoint(at, invert) {
        let { x, y } = at;
        const snap = this.snap !== !!invert && this.scene && this.scene.gridKind === 'Square';
        if (snap) {
            x = Math.round(x);
            y = Math.round(y);
        }
        return this.freePoint({ x, y });
    }

    /** A point on the map, kept within it and rounded as positions are stored. */
    freePoint({ x, y }) {
        if (this.scene) {
            x = Math.min(Math.max(x, 0), this.scene.widthSquares);
            y = Math.min(Math.max(y, 0), this.scene.heightSquares);
        }
        return { x: Math.round(x * 1000) / 1000, y: Math.round(y * 1000) / 1000 };
    }

    /** Whether a point (squares) is on the line of a wall that stops light (as MapWallLights has it). */
    onWall(p) {
        return this.walls.some(w => {
            if (w.light === 'None' || w.inPlay === false) return false;
            const dx = w.bx - w.ax, dy = w.by - w.ay, length = dx * dx + dy * dy;
            const t = length > 0 ? Math.min(1, Math.max(0, ((p.x - w.ax) * dx + (p.y - w.ay) * dy) / length)) : 0;
            return Math.hypot(p.x - w.ax - t * dx, p.y - w.ay - t * dy) <= 0.002;
        });
    }

    addWallPoint(at, invert) {
        const p = this.snapPoint(at, invert);
        if (!this.drawing) this.drawing = { points: [], cursor: p };
        const points = this.drawing.points;
        const same = (a, b) => Math.abs(a.x - b.x) < 1e-6 && Math.abs(a.y - b.y) < 1e-6;
        if (points.length > 0 && same(points[points.length - 1], p)) {
            // The last point again (a double click) ends the line
            this.finishWall();
            return;
        }
        points.push(p);
        // Back to the first point closes the shape and ends it
        if (points.length > 2 && same(points[0], p)) {
            this.finishWall();
            return;
        }
        this.drawing.cursor = p;
        this.drawDraft();
    }

    keyDown(e) {
        if (this.destroyed) return;
        const target = e.target;
        if (target && (target.isContentEditable || /^(INPUT|SELECT|TEXTAREA|BUTTON)$/.test(target.tagName))) return;
        if (this.regionKeyDown(e)) return;
        if (!this.drawing && this.turnKeyDown(e)) return;
        if (!this.drawing) return;
        if (e.key === 'Escape' || e.key === 'Enter') {
            e.preventDefault();
            this.finishWall();
        } else if (e.key === 'Backspace') {
            e.preventDefault();
            this.drawing.points.pop();
            if (this.drawing.points.length === 0) this.drawing = null;
            this.drawDraft();
        }
    }

    /** The nearest wall that `filter` accepts within a few screen pixels of `at` (squares). */
    /** Whether a screen point (CSS pixels on the canvas) is within px of a wall's line. */
    nearWall(id, global, px) {
        const w = (this.walls || []).find(x => x.id === id);
        if (!w || !this.world) return false;
        const at = this.toSquares(global);
        return distanceToSegment(at.x, at.y, w.ax, w.ay, w.bx, w.by) <= px / (BASE * this.world.scale.x);
    }

    wallAt(at, filter) {
        if (!this.walls.length) return null;
        const tolerance = WALL_HIT_PX / (BASE * this.world.scale.x);
        let best = null, bestDistance = tolerance;
        for (const w of this.walls) {
            if (!filter(w)) continue;
            const d = distanceToSegment(at.x, at.y, w.ax, w.ay, w.bx, w.by);
            if (d <= bestDistance) {
                best = w;
                bestDistance = d;
            }
        }
        return best;
    }

    drawWalls() {
        const layer = this.layers && this.layers.walls;
        if (!layer) return;
        layer.removeChildren().forEach(c => c.destroy());
        if (!this.scene || this.walls.length === 0) return;
        const s = 1 / this.world.scale.x;
        const selected = this.walls.find(w => w.id === this.selectedWallId);
        if (selected) {
            const g = new Graphics();
            g.moveTo(selected.ax * BASE, selected.ay * BASE).lineTo(selected.bx * BASE, selected.by * BASE)
                .stroke({ width: 12 * s, color: WALL_COLORS.selected, alpha: 0.6, cap: 'round' });
            layer.addChild(g);
        }
        // Walls on a layer out of play (stage 6: a hidden overlay's) faded, under the rest
        const outOfPlay = this.walls.filter(w => w.inPlay === false);
        const inPlay = outOfPlay.length ? this.walls.filter(w => w.inPlay !== false) : this.walls;
        for (const [walls, alpha] of [[outOfPlay, 0.35], [inPlay, 1]]) {
            if (!walls.length) continue;
            const g = new Graphics();
            g.alpha = alpha;
            // Outlines first, so lines that meet look joined
            for (const w of walls) {
                if (isDoorKind(w.kind)) continue;
                g.moveTo(w.ax * BASE, w.ay * BASE).lineTo(w.bx * BASE, w.by * BASE);
            }
            g.stroke({ width: 6 * s, color: WALL_COLORS.outline, alpha: 0.7, cap: 'round' });
            for (const w of walls) {
                if (isDoorKind(w.kind)) continue;
                const color = w.kind === 'Object' ? WALL_COLORS.object : w.kind === 'Window' ? WALL_COLORS.window
                    : w.kind === 'FrostedWindow' ? WALL_COLORS.frosted : WALL_COLORS.wall;
                g.moveTo(w.ax * BASE, w.ay * BASE).lineTo(w.bx * BASE, w.by * BASE)
                    .stroke({ width: (w.kind === 'Window' || w.kind === 'FrostedWindow' ? 2.5 : 3.5) * s, color, cap: 'round' });
                if (w.direction && w.direction !== 'Both') this.drawOneWay(g, w, s, color);
            }
            for (const w of walls) {
                if (w.kind === 'ShutteredWindow') this.drawShutters(g, w, s);
                else if (isDoorKind(w.kind)) this.drawDoor(g, w, s);
            }
            layer.addChild(g);
        }
    }

    // A one-way wall: a tick on the side it restricts from
    drawOneWay(g, w, s, color) {
        const dx = w.bx - w.ax, dy = w.by - w.ay;
        const length = Math.hypot(dx, dy);
        if (length < 1e-9) return;
        // Y grows downwards: (-dy, dx) points to the right of A -> B
        const side = w.direction === 'Right' ? 1 : -1;
        const nx = -dy / length * side, ny = dx / length * side;
        const mx = (w.ax + w.bx) / 2 * BASE, my = (w.ay + w.by) / 2 * BASE;
        g.moveTo(mx, my).lineTo(mx + nx * 10 * s, my + ny * 10 * s).stroke({ width: 3 * s, color });
    }

    // Closed: a bar; open: the frame's ends and the door swung on its hinge (A); locked: red with a
    // dot; secret (the GM only ever gets them): violet
    drawDoor(g, w, s) {
        const ax = w.ax * BASE, ay = w.ay * BASE, bx = w.bx * BASE, by = w.by * BASE;
        const color = w.doorState === 'Locked' ? WALL_COLORS.locked : w.kind === 'SecretDoor' ? WALL_COLORS.secret : WALL_COLORS.door;
        if (w.doorState === 'Open') {
            const dx = bx - ax, dy = by - ay;
            const angle = Math.atan2(dy, dx) - Math.PI * 0.4;
            const length = Math.hypot(dx, dy);
            const tx = -dy / (length || 1) * 5 * s, ty = dx / (length || 1) * 5 * s;
            g.moveTo(ax - tx, ay - ty).lineTo(ax + tx, ay + ty).moveTo(bx - tx, by - ty).lineTo(bx + tx, by + ty)
                .stroke({ width: 3 * s, color: WALL_COLORS.outline, alpha: 0.8 });
            const ex = ax + Math.cos(angle) * length, ey = ay + Math.sin(angle) * length;
            g.moveTo(ax, ay).lineTo(ex, ey).stroke({ width: 7 * s, color: WALL_COLORS.outline, alpha: 0.8, cap: 'round' });
            g.moveTo(ax, ay).lineTo(ex, ey).stroke({ width: 4 * s, color, cap: 'round' });
            return;
        }
        g.moveTo(ax, ay).lineTo(bx, by).stroke({ width: 10 * s, color: WALL_COLORS.outline, alpha: 0.8 });
        g.moveTo(ax, ay).lineTo(bx, by).stroke({ width: 7 * s, color });
        if (w.doorState === 'Locked') g.circle((ax + bx) / 2, (ay + by) / 2, 4 * s).fill({ color: 0xffffff });
    }

    // A shuttered window (stage 12): the window's line; closed, the shutters over it as a slatted bar;
    // open, folded back at both ends; barred (locked): red with a dot
    drawShutters(g, w, s) {
        const ax = w.ax * BASE, ay = w.ay * BASE, bx = w.bx * BASE, by = w.by * BASE;
        const dx = bx - ax, dy = by - ay;
        const length = Math.hypot(dx, dy) || 1;
        const ux = dx / length, uy = dy / length;
        const color = w.doorState === 'Locked' ? WALL_COLORS.locked : WALL_COLORS.shutter;
        g.moveTo(ax, ay).lineTo(bx, by).stroke({ width: 6 * s, color: WALL_COLORS.outline, alpha: 0.7, cap: 'round' });
        g.moveTo(ax, ay).lineTo(bx, by).stroke({ width: 2.5 * s, color: WALL_COLORS.window, cap: 'round' });
        if (w.doorState === 'Open') {
            // Each leaf swung out from its end, a third of the window long
            const leaf = length / 3, nx = -uy, ny = ux;
            g.moveTo(ax, ay).lineTo(ax + (nx * 0.8 + ux * 0.6) * leaf, ay + (ny * 0.8 + uy * 0.6) * leaf)
                .moveTo(bx, by).lineTo(bx + (nx * 0.8 - ux * 0.6) * leaf, by + (ny * 0.8 - uy * 0.6) * leaf)
                .stroke({ width: 4 * s, color, cap: 'round' });
            return;
        }
        g.moveTo(ax, ay).lineTo(bx, by).stroke({ width: 8 * s, color: WALL_COLORS.outline, alpha: 0.8 });
        g.moveTo(ax, ay).lineTo(bx, by).stroke({ width: 5.5 * s, color });
        // Slats across the bar
        const slats = Math.max(2, Math.floor(length / (8 * s)));
        const tx = -uy * 3 * s, ty = ux * 3 * s;
        for (let i = 1; i < slats; i++) {
            const px = ax + dx * i / slats, py = ay + dy * i / slats;
            g.moveTo(px - tx, py - ty).lineTo(px + tx, py + ty);
        }
        g.stroke({ width: 1 * s, color: WALL_COLORS.outline, alpha: 0.6 });
        if (w.doorState === 'Locked') g.circle((ax + bx) / 2, (ay + by) / 2, 4 * s).fill({ color: 0xffffff });
    }

    // The line being drawn, and where the next point would go
    drawDraft() {
        const layer = this.layers && this.layers.editor;
        if (!layer) return;
        layer.removeChildren().forEach(c => c.destroy());
        const d = this.drawing;
        if (!d || !this.scene) return;
        const s = 1 / this.world.scale.x;
        const g = new Graphics();
        const pts = d.points;
        if (pts.length > 0) {
            g.moveTo(pts[0].x * BASE, pts[0].y * BASE);
            for (let i = 1; i < pts.length; i++) g.lineTo(pts[i].x * BASE, pts[i].y * BASE);
            if (d.cursor) g.lineTo(d.cursor.x * BASE, d.cursor.y * BASE);
            g.stroke({ width: 3 * s, color: WALL_COLORS.draft, alpha: 0.9 });
        }
        for (const p of pts) g.circle(p.x * BASE, p.y * BASE, 4 * s).fill({ color: WALL_COLORS.draft });
        if (d.cursor) g.circle(d.cursor.x * BASE, d.cursor.y * BASE, 3 * s).stroke({ width: 2 * s, color: WALL_COLORS.draft });
        layer.addChild(g);
    }

    // ----- Layers (stage 6) -----

    /** The art on the scene's other layers, bottom first: [{ id, url, x, y, width, height, rotation, hiddenFromPlayers }] (squares). */
    setOverlays(overlays) {
        if (this.destroyed || !this.app) return;
        this.overlays = (overlays || []).map(o => ({ ...o }));
        this.drawOverlays();
    }

    /** The GM's notes: [{ id, x, y, text, inPlay }] (squares); none for anyone else. */
    setNotes(notes) {
        if (this.destroyed || !this.app) return;
        this.notes = (notes || []).map(n => ({ ...n }));
        this.drawNotes();
    }

    /** { editLayers, selectedOverlayId, selectedNoteId, placeMode }: the GM's layer tool, what it has picked and what a click does. */
    setLayerOptions(options) {
        if (!options || this.destroyed || !this.app) return;
        if ('editLayers' in options) this.editLayers = !!options.editLayers;
        if ('selectedOverlayId' in options) this.selectedOverlayId = options.selectedOverlayId || null;
        if ('selectedNoteId' in options) this.selectedNoteId = options.selectedNoteId || null;
        // What a click does in the layer tool: 'pick' (drag and pick art and notes) or a place mode
        if ('placeMode' in options) this.placeMode = options.placeMode || 'pick';
        this.drawOverlays();
        this.drawNotes();
    }

    /** The art shown, as the server sent it (for browser tests). */
    shownOverlays() {
        return this.overlays.map(o => ({ ...o }));
    }

    /** The notes shown (for browser tests). */
    shownNotes() {
        return this.notes.map(n => ({ ...n }));
    }

    /** Where a point of the map (squares) is on the canvas, in CSS pixels (for browser tests). */
    screenPoint(x, y) {
        if (!this.world) return null;
        const p = this.world.toGlobal({ x: x * BASE, y: y * BASE });
        return { x: p.x, y: p.y };
    }

    // Each picture once its texture is loaded (all at once, so a redraw doesn't flicker); the GM's
    // view fades and frames what players aren't shown, and frames the picked one
    async drawOverlays() {
        const layer = this.layers && this.layers.overlays;
        if (!layer) return;
        const generation = this.overlayGeneration = (this.overlayGeneration || 0) + 1;
        const items = this.scene ? this.overlays : [];
        const textures = await Promise.all(items.map(o => this.texture(o.url)));
        if (this.destroyed || generation !== this.overlayGeneration) return;
        layer.removeChildren().forEach(c => c.destroy({ children: true }));
        const s = 1 / this.world.scale.x;
        items.forEach((o, i) => {
            const view = new Container();
            view.position.set((o.x + o.width / 2) * BASE, (o.y + o.height / 2) * BASE);
            view.rotation = (o.rotation || 0) * Math.PI / 180;
            const w = o.width * BASE, h = o.height * BASE;
            if (textures[i]) {
                const sprite = new Sprite(textures[i]);
                sprite.anchor.set(0.5);
                sprite.width = w;
                sprite.height = h;
                sprite.alpha = o.hiddenFromPlayers ? 0.45 : 1;
                view.addChild(sprite);
            }
            const picked = o.id === this.selectedOverlayId;
            if (picked || o.hiddenFromPlayers) {
                const frame = new Graphics();
                frame.rect(-w / 2, -h / 2, w, h).stroke({ width: (picked ? 3 : 2) * s, color: picked ? WALL_COLORS.selected : HIDDEN_ART_COLOR });
                view.addChild(frame);
            }
            view.threaOverlay = o;
            layer.addChild(view);
        });
    }

    // A pin and the start of the note's text, the same size on screen at any zoom
    drawNotes() {
        const layer = this.layers && this.layers.notes;
        if (!layer) return;
        layer.removeChildren().forEach(c => c.destroy({ children: true }));
        if (!this.scene) return;
        const s = 1 / this.world.scale.x;
        for (const n of this.notes) {
            const marker = new Container();
            marker.position.set(n.x * BASE, n.y * BASE);
            const picked = n.id === this.selectedNoteId;
            const pin = new Graphics();
            pin.moveTo(0, -6).lineTo(0, 0).stroke({ width: 3, color: 0x000000 });
            pin.circle(0, -14, 9).fill({ color: picked ? WALL_COLORS.selected : NOTE_COLOR }).stroke({ width: 2, color: 0x000000 });
            const text = String(n.text || '');
            const label = new Text({
                text: text.length > 60 ? text.slice(0, 57) + '...' : text,
                style: { fontFamily: 'sans-serif', fontSize: 12, fill: 0xffffff, stroke: { color: 0x000000, width: 3 }, wordWrap: true, wordWrapWidth: 200 }
            });
            label.anchor.set(0, 0.5);
            label.position.set(13, -14);
            marker.addChild(pin, label);
            marker.alpha = n.inPlay === false ? 0.5 : 1;
            marker.scale.set(s);
            marker.threaNote = n;
            layer.addChild(marker);
        }
    }

    /** The note whose pin is under a screen point (CSS pixels), topmost first. */
    noteAt(global) {
        for (let i = this.notes.length - 1; i >= 0; i--) {
            const n = this.notes[i];
            const p = this.world.toGlobal({ x: n.x * BASE, y: n.y * BASE });
            if (Math.hypot(global.x - p.x, global.y - (p.y - 14)) <= NOTE_HIT_PX) return n;
        }
        return null;
    }

    /** The topmost picture covering a point of the map (squares), its rotation counted. */
    overlayAt(at) {
        for (let i = this.overlays.length - 1; i >= 0; i--) {
            const o = this.overlays[i];
            const cx = o.x + o.width / 2, cy = o.y + o.height / 2;
            const r = -(o.rotation || 0) * Math.PI / 180;
            const dx = at.x - cx, dy = at.y - cy;
            const lx = dx * Math.cos(r) - dy * Math.sin(r), ly = dx * Math.sin(r) + dy * Math.cos(r);
            if (Math.abs(lx) <= o.width / 2 && Math.abs(ly) <= o.height / 2) return o;
        }
        return null;
    }

    // ----- Ruler -----

    drawRuler() {
        const layer = this.layers.ruler;
        if (!this.ruler || !this.scene) return;
        if (!this.rulerLine) {
            this.rulerLine = new Graphics();
            this.rulerLabel = new Text({
                text: '',
                style: { fontFamily: 'sans-serif', fontSize: 16, fill: 0x111111, fontWeight: 'bold' }
            });
            this.rulerBox = new Graphics();
            this.rulerTag = new Container();
            this.rulerTag.addChild(this.rulerBox, this.rulerLabel);
            layer.addChild(this.rulerLine, this.rulerTag);
        }
        const { from, to } = this.ruler;
        const s = 1 / this.world.scale.x;
        const meters = Math.hypot(to.x - from.x, to.y - from.y) * (this.scene.metersPerSquare || 1.5);
        this.rulerLine.clear()
            .moveTo(from.x * BASE, from.y * BASE).lineTo(to.x * BASE, to.y * BASE)
            .stroke({ width: 3 * s, color: COLORS.ruler })
            .circle(from.x * BASE, from.y * BASE, 5 * s).fill({ color: COLORS.ruler })
            .circle(to.x * BASE, to.y * BASE, 5 * s).fill({ color: COLORS.ruler });
        this.rulerLabel.text = `${meters.toFixed(1)} m · Range ${rangeValue(meters)}`;
        this.rulerLabel.scale.set(1);
        const pad = 5;
        this.rulerBox.clear().roundRect(-pad, -pad, this.rulerLabel.width + 2 * pad, this.rulerLabel.height + 2 * pad, 4)
            .fill({ color: COLORS.ruler, alpha: 0.92 });
        this.rulerTag.scale.set(s);
        this.rulerTag.position.set(to.x * BASE + 12 * s, to.y * BASE + 12 * s);
        // For the page (and tests) to read without the canvas
        this.host.dataset.ruler = this.rulerLabel.text;
    }

    clearRuler() {
        this.ruler = null;
        if (this.rulerLine) {
            this.rulerLine.destroy();
            this.rulerTag.destroy({ children: true });
            this.rulerLine = this.rulerLabel = this.rulerBox = this.rulerTag = null;
        }
        if (this.host) delete this.host.dataset.ruler;
    }

    // ----- Area templates (stage 7) -----
    // The 'template' tool: press where the area starts (a circle's middle) and drag the way a cone
    // or line points. Drawn here only (templates aren't stored or shared); .NET hears TemplatePlaced
    // with the two points in squares and works out who is inside.

    /** The template to place: { kind: 'Circle'|'Cone'|'Line', sizeMeters, widthMeters, angleDegrees }. */
    setTemplate(spec) {
        this.templateSpec = spec || null;
        if (this.template) this.drawTemplate(this.template.from, this.template.to);
    }

    /** Takes the placed template (and its marks) off the map. */
    clearTemplate() {
        this.template = null;
        this.markedIds = [];
        if (this.templateLayer) this.templateLayer.removeChildren().forEach(c => c.destroy());
        if (this.host) delete this.host.dataset.template;
    }

    /** Rings the tokens .NET found inside the template. */
    markTokens(ids) {
        this.markedIds = ids || [];
        if (this.template) this.drawTemplate(this.template.from, this.template.to);
    }

    ensureTemplateLayer() {
        if (this.templateLayer) return this.templateLayer;
        // Over the tokens, under the ruler and pings
        this.templateLayer = new Container();
        this.world.addChildAt(this.templateLayer, this.world.getChildIndex(this.layers.ruler));
        return this.templateLayer;
    }

    drawTemplate(from, to) {
        if (!this.scene || !this.app) return;
        const spec = this.templateSpec || { kind: 'Circle', sizeMeters: 3 };
        this.template = { from, to };
        const layer = this.ensureTemplateLayer();
        layer.removeChildren().forEach(c => c.destroy());
        // 1.5: GameRules.DefaultMetersPerSquare
        const mps = this.scene.metersPerSquare > 0 ? this.scene.metersPerSquare : 1.5;
        const size = Math.max(0, spec.sizeMeters || 0) / mps * BASE;
        const ox = from.x * BASE, oy = from.y * BASE;
        const dx = to.x - from.x, dy = to.y - from.y;
        const dir = Math.hypot(dx, dy) < 1e-9 ? 0 : Math.atan2(dy, dx);
        const g = new Graphics();
        const style = { color: 0xff7043, alpha: 0.28 };
        const edge = { width: 2 / this.world.scale.x, color: 0xff7043 };
        if (spec.kind === 'Cone') {
            const half = (spec.angleDegrees || 60) * Math.PI / 360;
            const steps = 16;
            g.moveTo(ox, oy);
            for (let i = 0; i <= steps; i++) {
                const a = dir - half + (2 * half * i) / steps;
                g.lineTo(ox + Math.cos(a) * size, oy + Math.sin(a) * size);
            }
            g.closePath().fill(style).stroke(edge);
        } else if (spec.kind === 'Line') {
            const w = Math.max(0, spec.widthMeters || 1) / mps * BASE / 2;
            const ux = Math.cos(dir), uy = Math.sin(dir), nx = -uy, ny = ux;
            g.poly([ox + nx * w, oy + ny * w, ox + ux * size + nx * w, oy + uy * size + ny * w,
                ox + ux * size - nx * w, oy + uy * size - ny * w, ox - nx * w, oy - ny * w]).fill(style).stroke(edge);
        } else {
            g.circle(ox, oy, size).fill(style).stroke(edge);
        }
        layer.addChild(g);
        const marks = new Graphics();
        for (const id of this.markedIds || []) {
            const token = this.tokens.get(id);
            if (!token) continue;
            // Where the token is (or is sliding to), not where it is mid-slide
            marks.circle(token.data.x * BASE, token.data.y * BASE, token.radius + 4 / this.world.scale.x)
                .stroke({ width: 3 / this.world.scale.x, color: 0xffeb3b });
        }
        layer.addChild(marks);
        // For tests and the page: where the template is, in squares
        if (this.host) this.host.dataset.template = `${spec.kind} ${from.x.toFixed(2)},${from.y.toFixed(2)}`;
    }

    // ----- Regions (stage 9) -----
    // The GM's regions (players are never sent any): drawn under the tokens, filled faintly, red when
    // a trigger is armed, deep violet for magical darkness (stage 15), by terrain (TERRAIN_COLORS). With
    // editRegions on, the 'region-draw' tool draws a rectangle (press and drag from corner to corner), a circle (press at the middle, drag
    // out the radius) or a polygon (click its corners: a click on the first or last point, Enter or
    // Finish ends it; Esc drops it; Backspace takes a point back) and calls RegionDrawn(shape, points,
    // radius) in squares; 'region-select' picks the smallest region under a click (RegionClicked).

    /** The regions to draw: [{ id, name, shape, points: [{x, y}], radius, terrain, armed, found }] (squares; found: a trap a player found, stage 22). */
    setRegions(regions) {
        if (this.destroyed || !this.app) return;
        this.regions = (regions || []).map(r => ({ ...r, points: (r.points || []).map(p => ({ x: p.x, y: p.y })) }));
        if (this.selectedRegionId && !this.regions.some(r => r.id === this.selectedRegionId)) this.selectedRegionId = null;
        this.drawRegions();
    }

    /** { editRegions, shape: 'Rectangle'|'Circle'|'Polygon' }: the GM's region tools. */
    setRegionOptions(options) {
        if (!options) return;
        if ('editRegions' in options) this.editRegions = !!options.editRegions;
        if ('shape' in options && options.shape !== this.regionShape) {
            this.regionShape = options.shape;
            this.cancelRegion();
        }
        if (!this.editRegions) this.cancelRegion();
    }

    /** Highlights a region (null for none). */
    selectRegion(id) {
        this.selectedRegionId = id || null;
        this.drawRegions();
    }

    /** Ends the polygon being drawn: three corners or more go to .NET (RegionDrawn), fewer are dropped. */
    finishRegion() {
        const draft = this.regionDraft;
        this.regionDraft = null;
        this.drawRegionDraft();
        if (!draft || draft.shape !== 'Polygon' || draft.points.length < 3) return;
        const flat = [];
        for (const p of draft.points) flat.push(p.x, p.y);
        this.dotnet?.invokeMethodAsync('RegionDrawn', 'Polygon', flat, 0).catch(() => { });
    }

    /** Drops the region being drawn. */
    cancelRegion() {
        if (!this.regionDraft && !(this.gesture && this.gesture.kind === 'region')) return;
        this.regionDraft = null;
        if (this.gesture && this.gesture.kind === 'region') this.gesture = null;
        this.drawRegionDraft();
    }

    /** The regions shown (for browser tests). */
    shownRegions() {
        return (this.regions || []).map(r => ({ ...r }));
    }

    /** Where a region's middle is on the canvas, in CSS pixels (for browser tests); null if not shown. */
    screenPointOfRegion(id) {
        const r = (this.regions || []).find(x => x.id === id);
        if (!r || !this.world) return null;
        const m = this.regionMiddle(r);
        const p = this.world.toGlobal({ x: m.x * BASE, y: m.y * BASE });
        return { x: p.x, y: p.y };
    }

    ensureRegionLayer() {
        if (this.regionLayer) return this.regionLayer;
        // Under the tokens, over the walls
        this.regionLayer = new Container();
        this.regionShapes = new Container();
        this.regionDraftLayer = new Container();
        this.regionLayer.addChild(this.regionShapes, this.regionDraftLayer);
        this.world.addChildAt(this.regionLayer, this.world.getChildIndex(this.layers.tokens));
        return this.regionLayer;
    }

    regionMiddle(r) {
        const p = r.points || [];
        if (p.length === 0) return { x: 0, y: 0 };
        if (r.shape === 'Circle' || p.length === 1) return { x: p[0].x, y: p[0].y };
        if (r.shape === 'Rectangle') return { x: (p[0].x + p[1].x) / 2, y: (p[0].y + p[1].y) / 2 };
        let x = 0, y = 0;
        for (const q of p) { x += q.x; y += q.y; }
        return { x: x / p.length, y: y / p.length };
    }

    regionArea(r) {
        const p = r.points || [];
        if (r.shape === 'Circle') return Math.PI * (r.radius || 0) * (r.radius || 0);
        if (r.shape === 'Rectangle' && p.length >= 2) return Math.abs((p[1].x - p[0].x) * (p[1].y - p[0].y));
        let sum = 0;
        for (let i = 0, j = p.length - 1; i < p.length; j = i++) sum += (p[j].x + p[i].x) * (p[j].y - p[i].y);
        return Math.abs(sum / 2);
    }

    regionContains(r, at) {
        const p = r.points || [];
        if (r.shape === 'Circle') return p.length > 0 && Math.hypot(at.x - p[0].x, at.y - p[0].y) <= (r.radius || 0);
        if (r.shape === 'Rectangle') {
            if (p.length < 2) return false;
            return at.x >= Math.min(p[0].x, p[1].x) && at.x <= Math.max(p[0].x, p[1].x)
                && at.y >= Math.min(p[0].y, p[1].y) && at.y <= Math.max(p[0].y, p[1].y);
        }
        let inside = false;
        for (let i = 0, j = p.length - 1; i < p.length; j = i++) {
            if ((p[i].y > at.y) !== (p[j].y > at.y) && at.x < (p[j].x - p[i].x) * (at.y - p[i].y) / (p[j].y - p[i].y) + p[i].x)
                inside = !inside;
        }
        return inside;
    }

    regionAt(at) {
        let best = null;
        for (const r of this.regions || []) {
            if (!this.regionContains(r, at)) continue;
            if (!best || this.regionArea(r) < this.regionArea(best)) best = r;
        }
        return best;
    }

    tracePath(g, r) {
        const p = r.points || [];
        if (r.shape === 'Circle') {
            if (p.length > 0) g.circle(p[0].x * BASE, p[0].y * BASE, (r.radius || 0) * BASE);
        } else if (r.shape === 'Rectangle') {
            if (p.length >= 2) g.rect(Math.min(p[0].x, p[1].x) * BASE, Math.min(p[0].y, p[1].y) * BASE,
                Math.abs(p[1].x - p[0].x) * BASE, Math.abs(p[1].y - p[0].y) * BASE);
        } else if (p.length >= 3) {
            g.poly(p.flatMap(q => [q.x * BASE, q.y * BASE]));
        }
    }

    drawRegions() {
        if (!this.world) return;
        const layer = this.ensureRegionLayer();
        this.regionShapes.removeChildren().forEach(c => c.destroy());
        if (!this.scene) return;
        for (const r of this.regions || []) {
            // Stage 22: a trap a player found by searching: an amber outline, nothing more
            const color = r.found ? 0xffb300 : r.armed > 0 ? 0xe53935 : r.darkness ? 0x311b92 : TERRAIN_COLORS[r.terrain] ?? 0x42a5f5;
            const selected = r.id === this.selectedRegionId;
            const g = new Graphics();
            this.tracePath(g, r);
            g.fill({ color, alpha: r.darkness ? (selected ? 0.5 : 0.38) : selected ? 0.28 : 0.14 });
            this.tracePath(g, r);
            g.stroke({ width: (selected ? 0.08 : 0.04) * BASE, color: selected ? WALL_COLORS.selected : color, alpha: 0.9 });
            const label = new Text({
                text: r.name || '',
                style: { fontFamily: 'sans-serif', fontSize: 14, fill: 0xffffff, stroke: { color: 0x000000, width: 3 } }
            });
            label.anchor.set(0.5);
            const m = this.regionMiddle(r);
            label.position.set(m.x * BASE, m.y * BASE);
            this.regionShapes.addChild(g, label);
        }
        layer.visible = true;
    }

    // The region being drawn: a rectangle or circle being dragged, or a polygon's corners so far
    drawRegionDraft() {
        if (!this.world) return;
        this.ensureRegionLayer();
        this.regionDraftLayer.removeChildren().forEach(c => c.destroy());
        if (!this.scene) return;
        const s = 1 / this.world.scale.x;
        const g = new Graphics();
        const color = WALL_COLORS.draft;
        const gesture = this.gesture && this.gesture.kind === 'region' ? this.gesture : null;
        if (gesture && gesture.shape === 'Rectangle') {
            const a = gesture.from, b = gesture.to;
            g.rect(Math.min(a.x, b.x) * BASE, Math.min(a.y, b.y) * BASE, Math.abs(b.x - a.x) * BASE, Math.abs(b.y - a.y) * BASE)
                .fill({ color, alpha: 0.15 }).stroke({ width: 3 * s, color });
        } else if (gesture && gesture.shape === 'Circle') {
            const r = Math.hypot(gesture.to.x - gesture.from.x, gesture.to.y - gesture.from.y);
            g.circle(gesture.from.x * BASE, gesture.from.y * BASE, r * BASE).fill({ color, alpha: 0.15 }).stroke({ width: 3 * s, color });
            g.circle(gesture.from.x * BASE, gesture.from.y * BASE, 4 * s).fill({ color });
        } else if (this.regionDraft && this.regionDraft.points.length > 0) {
            const pts = this.regionDraft.points;
            g.moveTo(pts[0].x * BASE, pts[0].y * BASE);
            for (let i = 1; i < pts.length; i++) g.lineTo(pts[i].x * BASE, pts[i].y * BASE);
            const cursor = this.regionDraft.cursor;
            if (cursor) g.lineTo(cursor.x * BASE, cursor.y * BASE);
            g.stroke({ width: 3 * s, color, alpha: 0.9 });
            for (const p of pts) g.circle(p.x * BASE, p.y * BASE, 4 * s).fill({ color });
        }
        this.regionDraftLayer.addChild(g);
    }

    // A press with a region tool: true when it was the region tool's
    regionPointerDown(at, e, global) {
        if (!this.editRegions || !this.tool || !this.tool.startsWith('region-')) return false;
        if (this.tool === 'region-select') {
            const region = this.regionAt(at);
            this.selectRegion(region ? region.id : null);
            this.dotnet?.invokeMethodAsync('RegionClicked', region ? region.id : null).catch(() => { });
            if (!region) this.gesture = { kind: 'pan', start: global, origin: { x: this.world.x, y: this.world.y } };
            return true;
        }
        if (this.tool !== 'region-draw') return false;
        const p = this.snapPoint(at, e.shiftKey);
        const shape = this.regionShape || 'Rectangle';
        if (shape === 'Polygon') {
            if (!this.regionDraft) this.regionDraft = { shape: 'Polygon', points: [], cursor: p };
            const points = this.regionDraft.points;
            const same = (a, b) => Math.abs(a.x - b.x) < 1e-6 && Math.abs(a.y - b.y) < 1e-6;
            if (points.length > 0 && same(points[points.length - 1], p)) {
                // The last corner again (a double click) ends a polygon that has an area; before
                // that it's just a repeated click
                if (points.length >= 3) this.finishRegion();
                return true;
            }
            if (points.length > 2 && same(points[0], p)) {
                this.finishRegion();
                return true;
            }
            points.push(p);
            this.regionDraft.cursor = p;
            this.drawRegionDraft();
            return true;
        }
        this.gesture = { kind: 'region', shape, from: p, to: p };
        this.drawRegionDraft();
        return true;
    }

    // Moving with a region tool: true when a rectangle or circle is being dragged
    regionPointerMove(e) {
        if (this.regionDraft && !this.gesture) {
            this.regionDraft.cursor = this.snapPoint(this.toSquares({ x: e.global.x, y: e.global.y }), e.shiftKey);
            this.drawRegionDraft();
            return false;
        }
        if (!this.gesture || this.gesture.kind !== 'region') return false;
        const at = this.toSquares({ x: e.global.x, y: e.global.y });
        // A circle's radius follows the pointer; snapping makes it whole squares' worth of corners
        this.gesture.to = this.gesture.shape === 'Circle' && !(this.snap !== !!e.shiftKey) ? at : this.snapPoint(at, e.shiftKey);
        this.drawRegionDraft();
        return true;
    }

    regionPointerUp() {
        const g = this.gesture;
        this.gesture = null;
        this.drawRegionDraft();
        if (!g) return;
        if (g.shape === 'Rectangle') {
            if (Math.abs(g.to.x - g.from.x) < 0.01 || Math.abs(g.to.y - g.from.y) < 0.01) return;
            this.dotnet?.invokeMethodAsync('RegionDrawn', 'Rectangle', [g.from.x, g.from.y, g.to.x, g.to.y], 0).catch(() => { });
        } else if (g.shape === 'Circle') {
            const r = Math.round(Math.hypot(g.to.x - g.from.x, g.to.y - g.from.y) * 1000) / 1000;
            if (r < 0.05) return;
            this.dotnet?.invokeMethodAsync('RegionDrawn', 'Circle', [g.from.x, g.from.y], r).catch(() => { });
        }
    }

    // Enter, Esc and Backspace while a polygon is drawn: true when it was the polygon's
    regionKeyDown(e) {
        if (!this.regionDraft) return false;
        if (e.key === 'Enter') {
            e.preventDefault();
            this.finishRegion();
        } else if (e.key === 'Escape') {
            e.preventDefault();
            this.cancelRegion();
        } else if (e.key === 'Backspace') {
            e.preventDefault();
            this.regionDraft.points.pop();
            if (this.regionDraft.points.length === 0) this.regionDraft = null;
            this.drawRegionDraft();
        } else {
            return false;
        }
        return true;
    }

    // ----- Places (powers stage 7) -----
    // The powers cast on a place (a Wall of Fire, a Web, a cloud of darkness), as the viewer is sent
    // them: the shape and its label only, drawn over the background and the walls, just under the fog
    // (so what the viewer doesn't see now of it stays hidden). The layer takes no pointer events, so a place never blocks a click on a token, a door or
    // the map. A darkness place gets no fill (the fog and vision already darken it), only an outline.

    /** The powers cast on places: [{ id, shape: 'Circle'|'Rectangle'|'Polygon', points: [{x, y}], radius, label, darkness }] (squares; the points as a region's). */
    setPlaces(places) {
        if (this.destroyed || !this.app) return;
        this.places = places || [];
        this.drawPlaces();
    }

    ensurePlaceLayer() {
        if (this.placeLayer) return this.placeLayer;
        // Just under the fog (so the fog covers any part the viewer doesn't see now: a place is sent whole
        // when some part of it is seen), over the background and the walls; never takes pointer events
        this.placeLayer = new Container();
        this.placeLayer.eventMode = 'none';
        this.world.addChildAt(this.placeLayer, this.world.getChildIndex(this.layers.fog));
        return this.placeLayer;
    }

    drawPlaces() {
        if (this.destroyed || !this.world) return;
        const layer = this.ensurePlaceLayer();
        layer.removeChildren().forEach(c => c.destroy());
        if (!this.scene) return;
        for (const p of this.places || []) {
            const dark = !!p.darkness;
            const color = dark ? 0x7e57c2 : 0xff7043;
            const g = new Graphics();
            if (!dark) {
                this.tracePath(g, p);
                g.fill({ color, alpha: 0.22 });
            }
            this.tracePath(g, p);
            g.stroke({ width: 0.05 * BASE, color, alpha: dark ? 0.9 : 0.8 });
            layer.addChild(g);
            const label = (p.label || '').trim();
            if (!label) continue;
            const text = new Text({
                text: label,
                style: { fontFamily: 'sans-serif', fontSize: 14, fill: 0xffffff, stroke: { color: 0x000000, width: 3 } }
            });
            text.anchor.set(0.5);
            const m = this.regionMiddle(p);
            text.position.set(m.x * BASE, m.y * BASE);
            layer.addChild(text);
        }
        layer.visible = true;
    }

    // ----- Lights (stage 12) -----
    // The GM's Light tool: each document light is a marker (its color; hollow when off, faded when its
    // layer is out of play), a cone's line ends in a handle. A click on the map places a light
    // (LightPlaced), a marker is picked (LightClicked) or dragged (LightMoved), a handle dragged aims the
    // cone (LightAimed, degrees clockwise from up; 15° steps, Shift for any). Drawn in the tool only.

    /** The GM's document lights: [{ id, name, x, y, brightRadius, dimRadius, color, angle, rotation, on, flicker, blockedByWalls, inPlay }] (squares). */
    setLights(lights) {
        if (this.destroyed || !this.app) return;
        this.mapLights = (lights || []).map(l => ({ ...l }));
        if (this.selectedLightId && !this.mapLights.some(l => l.id === this.selectedLightId)) this.selectedLightId = null;
        // A light being dragged keeps where the drag has it: the gesture follows the new copy
        const g = this.gesture;
        if (g && g.kind === 'light') {
            const fresh = this.mapLights.find(l => l.id === g.light.id);
            if (fresh) {
                if (g.moved) {
                    fresh.x = g.light.x;
                    fresh.y = g.light.y;
                    fresh.rotation = g.light.rotation;
                }
                g.light = fresh;
            } else {
                this.gesture = null;
            }
        }
        this.drawLightMarkers();
    }

    /** { editLights, selectedLightId }: the GM's Light tool and the light picked. */
    setLightOptions(options) {
        if (!options || this.destroyed || !this.app) return;
        if ('editLights' in options) this.editLights = !!options.editLights;
        if ('selectedLightId' in options) this.selectedLightId = options.selectedLightId || null;
        this.drawLightMarkers();
    }

    /** The lights the Light tool shows (for browser tests). */
    shownLights() {
        return this.editLights ? this.mapLights.map(l => ({ ...l })) : [];
    }

    /** The glows drawn now (for browser tests): { x, y, dimRadius, flicker, lit }. */
    shownGlows() {
        return ((this.vision && this.vision.lights) || []).map(l => ({ x: l.x, y: l.y, dimRadius: l.dimRadius, flicker: !!l.flicker, lit: l.lit || null }));
    }

    /** Where a light's marker (or, with `handle`, its cone's handle) is on the canvas, in CSS pixels (for browser tests). */
    screenPointOfLight(id, handle) {
        const l = this.mapLights.find(x => x.id === id);
        if (!l || !this.world) return null;
        const p = handle ? this.lightHandle(l) : { x: l.x, y: l.y };
        const g = this.world.toGlobal({ x: p.x * BASE, y: p.y * BASE });
        return { x: g.x, y: g.y };
    }

    // The end of a cone's aiming line (squares): a short way along where it points
    lightHandle(l) {
        const a = ((l.rotation || 0) - 90) * Math.PI / 180;
        const d = Math.min(3, Math.max(1.2, l.brightRadius || 0));
        return { x: l.x + Math.cos(a) * d, y: l.y + Math.sin(a) * d };
    }

    // The marker or cone handle under a screen point: { light, handle }
    lightAt(global) {
        if (!this.world) return null;
        const px = LIGHT_HIT_PX / (BASE * this.world.scale.x);
        const at = this.toSquares(global);
        let best = null, bestDistance = px;
        for (const l of this.mapLights) {
            if (l.angle < 360) {
                const h = this.lightHandle(l);
                const d = Math.hypot(at.x - h.x, at.y - h.y);
                if (d <= bestDistance) { best = { light: l, handle: true }; bestDistance = d; }
            }
            const d = Math.hypot(at.x - l.x, at.y - l.y);
            if (d <= bestDistance) { best = { light: l, handle: false }; bestDistance = d; }
        }
        return best;
    }

    ensureLightLayer() {
        if (this.lightMarkers) return this.lightMarkers;
        // Over the tokens and notes, under the editor's draft and the ruler
        this.lightMarkers = new Container();
        this.world.addChildAt(this.lightMarkers, this.world.getChildIndex(this.layers.editor));
        return this.lightMarkers;
    }

    drawLightMarkers() {
        if (!this.world) return;
        const layer = this.ensureLightLayer();
        layer.removeChildren().forEach(c => c.destroy());
        if (!this.scene || !this.editLights) return;
        const s = 1 / this.world.scale.x;
        const r = 9 * s;
        const g = new Graphics();
        const selected = this.mapLights.find(l => l.id === this.selectedLightId);
        if (selected) {
            // Its reach: dim and bright radii, and a cone's wedge
            const cx = selected.x * BASE, cy = selected.y * BASE;
            const dim = Math.max(selected.dimRadius, selected.brightRadius) * BASE;
            if (selected.angle < 360) {
                const a = ((selected.rotation || 0) - 90) * Math.PI / 180, half = selected.angle / 2 * Math.PI / 180;
                g.moveTo(cx, cy).arc(cx, cy, dim, a - half, a + half).closePath().fill({ color: WALL_COLORS.selected, alpha: 0.08 })
                    .stroke({ width: 1.5 * s, color: WALL_COLORS.selected, alpha: 0.8 });
            } else {
                g.circle(cx, cy, dim).stroke({ width: 1.5 * s, color: WALL_COLORS.selected, alpha: 0.8 });
            }
            if (selected.brightRadius > 0) g.circle(cx, cy, selected.brightRadius * BASE).stroke({ width: 1 * s, color: WALL_COLORS.selected, alpha: 0.5 });
        }
        for (const l of this.mapLights) {
            const cx = l.x * BASE, cy = l.y * BASE;
            const color = parseColor(l.color, 0xffffff);
            const alpha = l.inPlay === false ? 0.45 : 1;
            if (l.angle < 360) {
                const h = this.lightHandle(l);
                g.moveTo(cx, cy).lineTo(h.x * BASE, h.y * BASE).stroke({ width: 2 * s, color: 0x000000, alpha: 0.6 * alpha });
                g.circle(h.x * BASE, h.y * BASE, 5 * s).fill({ color: WALL_COLORS.selected, alpha }).stroke({ width: 1.5 * s, color: 0x000000, alpha });
            }
            g.circle(cx, cy, r + 2 * s).fill({ color: 0x000000, alpha: 0.55 * alpha });
            if (l.on) g.circle(cx, cy, r).fill({ color, alpha });
            g.circle(cx, cy, r).stroke({ width: 2 * s, color: l.id === this.selectedLightId ? WALL_COLORS.selected : (l.on ? 0xffffff : color), alpha });
            // A bulb's base, so it reads as a light, not a token
            g.rect(cx - r * 0.35, cy + r * 0.45, r * 0.7, r * 0.35).fill({ color: 0x000000, alpha: 0.6 * alpha });
        }
        layer.addChild(g);
    }

    // A press with the Light tool: true when it was the tool's
    lightPointerDown(at, e, global) {
        if (!this.editLights || this.tool !== 'light-edit') return false;
        const hit = this.lightAt(global);
        if (hit) {
            this.gesture = { kind: 'light', light: hit.light, aim: hit.handle, start: global, moved: false, offset: { x: hit.light.x - at.x, y: hit.light.y - at.y } };
            return true;
        }
        // The empty map: a click places a light, a drag pans
        this.gesture = { kind: 'pan', start: global, origin: { x: this.world.x, y: this.world.y }, placeLight: at };
        return true;
    }

    // Dragging a light or its handle: true when it was
    lightPointerMove(e) {
        const g = this.gesture;
        if (!g || g.kind !== 'light') return false;
        const global = { x: e.global.x, y: e.global.y };
        if (!g.moved && Math.hypot(global.x - g.start.x, global.y - g.start.y) < DRAG_THRESHOLD) return true;
        g.moved = true;
        const at = this.toSquares(global);
        const l = g.light;
        if (g.aim) {
            let deg = Math.atan2(at.y - l.y, at.x - l.x) * 180 / Math.PI + 90;
            if (!e.shiftKey) deg = Math.round(deg / 15) * 15;
            l.rotation = ((deg % 360) + 360) % 360;
        } else {
            const to = { x: at.x + g.offset.x, y: at.y + g.offset.y };
            let p = this.snapPoint(to, e.shiftKey);
            // Never snapped onto a wall: it stays on the side of it where it is dropped
            if (l.blockedByWalls !== false && this.onWall(p)) p = this.freePoint(to);
            l.x = p.x;
            l.y = p.y;
        }
        this.drawLightMarkers();
        return true;
    }

    lightPointerUp() {
        const g = this.gesture;
        this.gesture = null;
        if (!g) return;
        if (g.kind === 'pan') {
            if (!g.moved) this.dotnet?.invokeMethodAsync('LightPlaced', g.placeLight.x, g.placeLight.y).catch(() => { });
            return;
        }
        const l = g.light;
        if (!g.moved) {
            this.selectedLightId = l.id;
            this.drawLightMarkers();
            this.dotnet?.invokeMethodAsync('LightClicked', l.id).catch(() => { });
        } else if (g.aim) {
            this.dotnet?.invokeMethodAsync('LightAimed', l.id, l.rotation).catch(() => { });
        } else {
            this.dotnet?.invokeMethodAsync('LightMoved', l.id, l.x, l.y).catch(() => { });
        }
    }

    // ----- Effects (stage 11) -----
    // Named, transient animations the server sends (MapEffectMessage, already filtered for this
    // viewer): drawn with Graphics on a layer over the tokens, each for its duration, then gone.
    // EFFECTS below is the set; a name it doesn't have gets a plain marker.

    /**
     * Plays an effect: { effect, from?: {x, y}, to?: {x, y} (squares), radius? (meters), color? ('#rrggbb') }.
     * A hit's impact waits for a shot still flying to the same point. With reduced motion, a brief
     * static marker instead.
     */
    playEffect(spec) {
        if (this.destroyed || !this.app || !this.scene || !spec) return;
        const name = String(spec.effect || '');
        // Own names only ('constructor' and the like aren't effects)
        const def = Object.hasOwn(EFFECTS, name) ? EFFECTS[name] : EFFECTS.generic;
        const from = spec.from ? { x: spec.from.x * BASE, y: spec.from.y * BASE } : null;
        const to = spec.to ? { x: spec.to.x * BASE, y: spec.to.y * BASE } : null;
        const at = to || from;
        if (!at) return;
        const mps = this.scene.metersPerSquare > 0 ? this.scene.metersPerSquare : 1.5;
        const fx = {
            name, def, from, to, at,
            radius: spec.radius > 0 ? spec.radius / mps * BASE : null,
            color: parseColor(spec.color, def.color),
            seed: Array.from({ length: 24 }, () => Math.random())
        };
        const layer = this.ensureEffectsLayer();
        const g = new Graphics();
        g.threaEffect = name;
        layer.addChild(g);
        this.effectLog = [...(this.effectLog || []).slice(-19), name];
        if (this.host) this.host.dataset.lastEffect = name;

        const reduced = reducedMotion();
        if (reduced) {
            // A brief static marker where it happens (a shot: a line to the target)
            g.threaReduced = true;
            if (def.travels && from && to) {
                // A shot or beam: a still line to the target
                const s = 1 / this.world.scale.x;
                g.moveTo(from.x, from.y).lineTo(to.x, to.y).stroke({ width: Math.max(3 * s, BASE * 0.05), color: fx.color, alpha: 0.85 })
                    .circle(to.x, to.y, Math.max(4 * s, BASE * 0.08)).fill({ color: fx.color });
            } else {
                this.drawEffectFrame(g, fx, def.still ?? 0.5);
            }
            setTimeout(() => { if (!g.destroyed) g.destroy(); }, Math.max(900, def.ms));
            return;
        }
        // An impact on a point a shot is still flying to starts when it arrives
        const now = performance.now();
        let delay = 0;
        if (!def.travels && to) {
            for (const f of this.inFlight || [])
                if (f.end > now && Math.abs(f.x - to.x) < 1 && Math.abs(f.y - to.y) < 1) delay = Math.max(delay, f.end - now);
        }
        if (def.travels && to) {
            this.inFlight = (this.inFlight || []).filter(f => f.end > now);
            this.inFlight.push({ x: to.x, y: to.y, end: now + def.ms });
        }
        const start = now + delay;
        g.visible = delay <= 0;
        const tick = () => {
            if (g.destroyed || this.destroyed) {
                this.app?.ticker?.remove(tick);
                return;
            }
            const elapsed = performance.now() - start;
            if (elapsed < 0) return;
            if (elapsed >= def.ms) {
                this.app.ticker.remove(tick);
                g.destroy();
                return;
            }
            g.visible = true;
            this.drawEffectFrame(g, fx, elapsed / def.ms);
        };
        this.app.ticker.add(tick);
    }

    /** The effects on the map now (for browser tests): { name, reduced, visible } (an impact waiting for its shot isn't visible yet). */
    shownEffects() {
        if (!this.effectsLayer) return [];
        return this.effectsLayer.children.map(c => ({ name: c.threaEffect, reduced: !!c.threaReduced, visible: c.visible }));
    }

    // The effects go over the tokens, templates and ruler, under the pings, for everyone; a fogged
    // player's are masked to what they see now (maskEffects)
    ensureEffectsLayer() {
        if (!this.effectsRoot) {
            this.effectsRoot = new Container();
            this.effectsLayer = new Container();
            this.effectsRoot.addChild(this.effectsLayer);
        }
        const pings = this.world.getChildIndex(this.layers.pings);
        if (this.effectsRoot.parent !== this.world || this.world.getChildIndex(this.effectsRoot) !== pings - 1) {
            // Not placed yet, or a layer made since (a template's) went in above it
            if (this.effectsRoot.parent) this.effectsRoot.parent.removeChild(this.effectsRoot);
            this.world.addChildAt(this.effectsRoot, this.world.getChildIndex(this.layers.pings));
        }
        this.maskEffects();
        return this.effectsLayer;
    }

    // A fogged player sees an effect only where they see the map now: the effects are masked with
    // the fog's "seen now" area (each eye's sight polygon, where it is lit or within its darkness
    // radius, as drawFog clears it), so nothing draws over the fog while effects stay above the
    // tokens. The GM's tint and views without fog aren't masked. Made again when the fog changes
    maskEffects() {
        const fog = this.vision && this.vision.fog;
        const want = fog && !fog.tint && this.scene ? fog : null;
        if (this.effectsMaskOf === want && (want === null || this.effectsMask)) return;
        if (this.effectsMask) {
            this.effectsLayer.mask = null;
            this.effectsMask.destroy({ texture: true, textureSource: true });
            this.effectsMask = null;
        }
        this.effectsMaskOf = want;
        if (!want) return;

        const w = Math.max(1, this.scene.widthSquares), h = Math.max(1, this.scene.heightSquares);
        const pps = Math.max(4, Math.min(32, Math.floor(4096 / Math.max(w, h))));
        const canvas = document.createElement('canvas');
        canvas.width = Math.ceil(w * pps);
        canvas.height = Math.ceil(h * pps);
        const ctx = canvas.getContext('2d');
        // The lit cells in sight now, scaled up as the fog draws them
        let lit = null;
        if (!want.allLit && want.litNow) {
            const cells = document.createElement('canvas');
            cells.width = Math.max(1, want.columns);
            cells.height = Math.max(1, want.rows);
            const cctx = cells.getContext('2d');
            const image = cctx.createImageData(cells.width, cells.height);
            const bits = atob(want.litNow);
            for (let i = 0; i < want.columns * want.rows; i++)
                if ((bits.charCodeAt(i >> 3) & (1 << (i & 7))) !== 0) image.data[i * 4 + 3] = 255;
            cctx.putImageData(image, 0, 0);
            lit = cells;
        }
        ctx.fillStyle = '#ffffff';
        for (const eye of want.eyes || []) {
            ctx.save();
            ctx.beginPath();
            const flat = eye.polygon || [];
            for (let i = 0; i + 1 < flat.length; i += 2) {
                if (i === 0) ctx.moveTo(flat[i] * pps, flat[i + 1] * pps);
                else ctx.lineTo(flat[i] * pps, flat[i + 1] * pps);
            }
            ctx.closePath();
            ctx.clip();
            if (want.allLit) {
                ctx.fillRect(0, 0, canvas.width, canvas.height);
            } else {
                if (lit) {
                    ctx.imageSmoothingEnabled = true;
                    ctx.drawImage(lit, 0, 0, want.columns * want.cellSize * pps, want.rows * want.cellSize * pps);
                }
                ctx.beginPath();
                ctx.arc(eye.x * pps, eye.y * pps, eye.darkRadius * pps, 0, Math.PI * 2);
                ctx.fill();
            }
            ctx.restore();
        }
        const mask = new Sprite(Texture.from(canvas));
        mask.width = w * BASE;
        mask.height = h * BASE;
        this.effectsRoot.addChildAt(mask, 0);
        this.effectsLayer.mask = mask;
        this.effectsMask = mask;
    }

    /** Whether the effects are masked to what the viewer sees now (for browser tests). */
    effectsMasked() {
        return !!(this.effectsLayer && this.effectsLayer.mask);
    }

    // One frame of an effect at t (0 to 1 through its duration)
    drawEffectFrame(g, fx, t) {
        g.clear();
        const s = 1 / this.world.scale.x; // one screen pixel
        const draw = fx.def.draw || EFFECTS.generic.draw;
        draw(g, fx, Math.min(1, Math.max(0, t)), s);
    }

    // ----- Vision (stage 5) -----

    /** The viewer's fog, last-seen markers, light glows and beacons: { fog, lights, beacons } (null: none, all clear). */
    setVision(vision) {
        if (this.destroyed || !this.app) return;
        this.vision = vision || null;
        this.clearBrush();
        this.drawVision();
    }

    /** { editFog, brushRadius (squares), brushMode: 'reveal'|'hide' }: the GM's fog brush. */
    setFogOptions(options) {
        if (!options) return;
        if ('editFog' in options) this.editFog = !!options.editFog;
        if ('brushRadius' in options && options.brushRadius > 0) this.brushRadius = options.brushRadius;
        if ('brushMode' in options) this.brushMode = options.brushMode === 'hide' ? 'hide' : 'reveal';
        if (!this.editFog) this.clearBrush();
    }

    /** What the fog holds (for browser tests): the markers, the eyes, whether it's a tint. */
    fogState() {
        const fog = this.vision && this.vision.fog;
        if (!fog) return null;
        return {
            tint: fog.tint,
            eyes: fog.eyes.length,
            allLit: fog.allLit,
            litCells: fog.litNow ? [...atob(fog.litNow)].reduce((n, ch) => { let b = ch.charCodeAt(0), k = 0; while (b) { k += b & 1; b >>= 1; } return n + k; }, 0) : 0,
            lastSeen: fog.lastSeen.map(g => ({ ...g })),
            lights: (this.vision.lights || []).length,
            explored: (x, y) => this.isExplored(x, y)
        };
    }

    /** How opaque the drawn fog is at (x, y) squares, 0 (clear) to 255 (black); null without fog (for browser tests). */
    fogAlphaAt(x, y) {
        if (!this.fogCanvas || !(this.vision && this.vision.fog)) return null;
        const px = Math.floor(x * this.fogPps), py = Math.floor(y * this.fogPps);
        if (px < 0 || py < 0 || px >= this.fogCanvas.width || py >= this.fogCanvas.height) return null;
        return this.fogCanvas.getContext('2d').getImageData(px, py, 1, 1).data[3];
    }

    /** Whether the cell holding (x, y) squares is explored in the fog this viewer was sent. */
    isExplored(x, y) {
        const fog = this.vision && this.vision.fog;
        if (!fog || x < 0 || y < 0) return false;
        const c = Math.floor(x / fog.cellSize), r = Math.floor(y / fog.cellSize);
        if (c >= fog.columns || r >= fog.rows) return false;
        const i = r * fog.columns + c;
        if (!this.fogBits || this.fogBitsOf !== fog.explored) {
            this.fogBits = atob(fog.explored || '');
            this.fogBitsOf = fog.explored;
        }
        return (this.fogBits.charCodeAt(i >> 3) & (1 << (i & 7))) !== 0;
    }

    drawVision() {
        if (!this.layers) return;
        this.drawFog();
        this.drawGhosts();
        this.drawLights();
        this.drawBeacons();
    }

    // The fog: an offscreen canvas the size of the grid, a few pixels a square. Explored cells are
    // drawn from the mask (scaled up smoothly, so its edges are soft), then what an eye sees now is
    // cut out: inside its sight polygon, where it is lit (or everywhere when all is lit) or within
    // its darkness radius. Outside the grid is as dark as unexplored
    drawFog() {
        const layer = this.layers.fog;
        for (const child of layer.removeChildren()) child.destroy({ children: true, texture: true, textureSource: true });
        const fog = this.vision && this.vision.fog;
        if (!fog || !this.scene) return;
        const w = Math.max(1, this.scene.widthSquares), h = Math.max(1, this.scene.heightSquares);
        const pps = Math.max(4, Math.min(32, Math.floor(4096 / Math.max(w, h))));
        const canvas = document.createElement('canvas');
        canvas.width = Math.ceil(w * pps);
        canvas.height = Math.ceil(h * pps);
        const ctx = canvas.getContext('2d');
        const dark = fog.tint ? 0.45 : 1, dim = fog.tint ? 0.18 : 0.6;

        const cells = document.createElement('canvas');
        cells.width = Math.max(1, fog.columns);
        cells.height = Math.max(1, fog.rows);
        const cctx = cells.getContext('2d');
        const image = cctx.createImageData(cells.width, cells.height);
        const bits = atob(fog.explored || '');
        for (let i = 0; i < fog.columns * fog.rows; i++) {
            const set = (bits.charCodeAt(i >> 3) & (1 << (i & 7))) !== 0;
            image.data[i * 4 + 3] = Math.round(255 * (set ? dim : dark));
        }
        cctx.putImageData(image, 0, 0);
        ctx.imageSmoothingEnabled = true;
        ctx.drawImage(cells, 0, 0, fog.columns * fog.cellSize * pps, fog.rows * fog.cellSize * pps);

        // The lit cells in sight now (only those are sent), as a mask drawn the same way
        let litCanvas = null;
        if (!fog.allLit && fog.litNow) {
            litCanvas = document.createElement('canvas');
            litCanvas.width = cells.width;
            litCanvas.height = cells.height;
            const lctx = litCanvas.getContext('2d');
            const litImage = lctx.createImageData(cells.width, cells.height);
            const litBits = atob(fog.litNow);
            for (let i = 0; i < fog.columns * fog.rows; i++)
                if ((litBits.charCodeAt(i >> 3) & (1 << (i & 7))) !== 0) litImage.data[i * 4 + 3] = 255;
            lctx.putImageData(litImage, 0, 0);
            // At full size, its outer edge cut to the glows' circles (or wedges) where they are sent
            const full = document.createElement('canvas');
            full.width = canvas.width;
            full.height = canvas.height;
            const fctx = full.getContext('2d');
            fctx.imageSmoothingEnabled = true;
            fctx.drawImage(litCanvas, 0, 0, fog.columns * fog.cellSize * pps, fog.rows * fog.cellSize * pps);
            const glows = (this.vision && this.vision.lights) || [];
            if (glows.length > 0) {
                fctx.globalCompositeOperation = 'destination-in';
                fctx.beginPath();
                for (const light of glows) {
                    const cx = light.x * pps, cy = light.y * pps, r = Math.max(light.dimRadius, light.brightRadius) * pps;
                    fctx.moveTo(cx, cy);
                    if (light.angleDegrees < 360) {
                        const a0 = (light.rotationDegrees - light.angleDegrees / 2) * Math.PI / 180;
                        fctx.arc(cx, cy, r, a0, a0 + light.angleDegrees * Math.PI / 180);
                    } else {
                        fctx.moveTo(cx + r, cy);
                        fctx.arc(cx, cy, r, 0, Math.PI * 2);
                    }
                    fctx.closePath();
                }
                fctx.fill();
                // Stage 15: cells not lit by a light (the ambient light around magical darkness, what
                // darkvision sees) are drawn whole, not cut to the glows
                if (fog.litWhole) {
                    const wholeCells = document.createElement('canvas');
                    wholeCells.width = cells.width;
                    wholeCells.height = cells.height;
                    const wctx = wholeCells.getContext('2d');
                    const wholeImage = wctx.createImageData(cells.width, cells.height);
                    const wholeBits = atob(fog.litWhole);
                    for (let i = 0; i < fog.columns * fog.rows; i++)
                        if ((wholeBits.charCodeAt(i >> 3) & (1 << (i & 7))) !== 0) wholeImage.data[i * 4 + 3] = 255;
                    wctx.putImageData(wholeImage, 0, 0);
                    fctx.globalCompositeOperation = 'source-over';
                    fctx.drawImage(wholeCells, 0, 0, fog.columns * fog.cellSize * pps, fog.rows * fog.cellSize * pps);
                }
            }
            litCanvas = full;
        }

        ctx.globalCompositeOperation = 'destination-out';
        const path = flat => {
            ctx.beginPath();
            for (let i = 0; i + 1 < flat.length; i += 2) {
                if (i === 0) ctx.moveTo(flat[i] * pps, flat[i + 1] * pps);
                else ctx.lineTo(flat[i] * pps, flat[i + 1] * pps);
            }
            ctx.closePath();
        };
        for (const eye of fog.eyes || []) {
            ctx.save();
            path(eye.polygon);
            ctx.clip();
            if (fog.allLit) {
                ctx.fillRect(0, 0, canvas.width, canvas.height);
            } else {
                if (litCanvas) ctx.drawImage(litCanvas, 0, 0);
                ctx.beginPath();
                ctx.arc(eye.x * pps, eye.y * pps, eye.darkRadius * pps, 0, Math.PI * 2);
                ctx.fill();
            }
            ctx.restore();
        }

        const sprite = new Sprite(Texture.from(canvas));
        sprite.width = w * BASE;
        sprite.height = h * BASE;
        layer.addChild(sprite);
        this.fogCanvas = canvas;
        this.fogPps = pps;
        // Beyond the grid (a background larger than it)
        const far = 2000 * BASE;
        const frame = new Graphics()
            .rect(-far, -far, w * BASE + 2 * far, far)
            .rect(-far, h * BASE, w * BASE + 2 * far, far)
            .rect(-far, 0, far, h * BASE)
            .rect(w * BASE, 0, far, h * BASE)
            .fill({ color: 0x000000, alpha: dark });
        layer.addChild(frame);
        if (this.host) this.host.dataset.fog = fog.tint ? 'tint' : 'fog';
    }

    // Where tokens were last seen: a faded disc with a dashed look, its name and how long ago
    drawGhosts() {
        const layer = this.layers.ghosts;
        layer.removeChildren().forEach(c => c.destroy({ children: true }));
        const fog = this.vision && this.vision.fog;
        if (!fog || !fog.lastSeen) return;
        const mps = this.scene && this.scene.metersPerSquare > 0 ? this.scene.metersPerSquare : 1.5;
        for (const g of fog.lastSeen) {
            const r = Math.max(0.15, (g.sizeMeters || 1) / mps / 2) * BASE;
            const view = new Container();
            view.position.set(g.x * BASE, g.y * BASE);
            const color = g.isNpc ? this.npcColor(g) : g.kind === 'Object' ? this.colors.object : this.colors.pc;
            const disc = new Graphics().circle(0, 0, r).fill({ color: 0x000000, alpha: 0.35 });
            // Always dashed (a last-seen marker), whatever the disposition; only the colour follows it
            const ring = new Graphics();
            dashedCirclePath(ring, r);
            ring.stroke({ width: Math.max(2, r * 0.08), color, alpha: 0.8 });
            const text = new Text({ text: initials(g.name), style: { fontFamily: 'sans-serif', fontSize: Math.max(8, r * 0.7), fill: 0xffffff, fontWeight: 'bold' } });
            text.anchor.set(0.5);
            text.alpha = 0.6;
            const label = new Text({
                text: `${shortName(g.name)}\n${g.ago}`,
                style: { fontFamily: 'sans-serif', fontSize: 11, fill: 0xdddddd, stroke: { color: 0x000000, width: 3 }, align: 'center', fontStyle: 'italic' }
            });
            label.anchor.set(0.5, 0);
            label.position.set(0, r + 2);
            view.addChild(disc, ring, text, label);
            view.alpha = 0.85;
            layer.addChild(view);
        }
    }

    /** The last-seen markers shown (for browser tests). */
    shownGhosts() {
        const fog = this.vision && this.vision.fog;
        return fog && fog.lastSeen ? fog.lastSeen.map(g => ({ ...g })) : [];
    }

    // Lights as soft glows: a radial gradient out to the dim radius (brighter inside the bright
    // radius), added onto the art; cut to what it lights where walls stop it (`lit`: polygons in squares),
    // else a cone light's to its wedge. Fire flickers (stage 12, cosmetic:
    // its glow's strength and size waver a little; still with reduced motion)
    drawLights() {
        const layer = this.layers.lights;
        layer.removeChildren().forEach(c => c.destroy({ children: true }));
        this.flickering = [];
        const lights = this.vision && this.vision.lights;
        if (!lights || lights.length === 0 || !this.scene) {
            this.stopFlicker();
            return;
        }
        for (const light of lights) {
            const color = String(light.color || '#ffffff').replace('#', '').substring(0, 6);
            const dim = Math.max(light.dimRadius, light.brightRadius);
            if (!(dim > 0) || (light.lit && light.lit.length === 0)) continue;
            const ratio = Math.round(Math.min(1, Math.max(0, light.brightRadius / dim)) * 20) / 20;
            const sprite = new Sprite(this.glowTexture(color, ratio));
            sprite.anchor.set(0.5);
            sprite.position.set(light.x * BASE, light.y * BASE);
            sprite.width = sprite.height = 2 * dim * BASE;
            sprite.blendMode = 'add';
            const glow = new Container();
            glow.addChild(sprite);
            if (light.lit) {
                const lit = new Graphics();
                for (const piece of light.lit) lit.poly(piece.map(v => v * BASE)).fill({ color: 0xffffff });
                glow.addChild(lit);
                sprite.mask = lit;
            } else if (light.angleDegrees < 360) {
                const start = (light.rotationDegrees - light.angleDegrees / 2) * Math.PI / 180;
                const end = (light.rotationDegrees + light.angleDegrees / 2) * Math.PI / 180;
                const cx = light.x * BASE, cy = light.y * BASE;
                const wedge = new Graphics().moveTo(cx, cy).arc(cx, cy, dim * BASE, start, end).closePath().fill({ color: 0xffffff });
                glow.addChild(wedge);
                sprite.mask = wedge;
            }
            layer.addChild(glow);
            if (light.flicker) this.flickering.push({ sprite, size: sprite.width, seed: Math.random() * 1000 });
        }
        if (this.flickering.length && !reducedMotion()) this.startFlicker();
        else this.stopFlicker();
    }

    // Rocky 2026-12-07 (Allard's law): lights whose source the viewer sees though not what they light (a lamp
    // through fog, a candle far off in the dark), drawn over the fog as small points of light in their color;
    // what is round them stays fogged
    drawBeacons() {
        const layer = this.layers.beacons;
        layer.removeChildren().forEach(c => c.destroy({ children: true }));
        const beacons = this.vision && this.vision.beacons;
        if (!beacons || beacons.length === 0 || !this.scene) return;
        for (const b of beacons) {
            const color = String(b.color || '#ffffff').replace('#', '').substring(0, 6);
            const sprite = new Sprite(this.glowTexture(color, 0.35));
            sprite.anchor.set(0.5);
            sprite.position.set(b.x * BASE, b.y * BASE);
            sprite.width = sprite.height = 0.7 * BASE;
            sprite.blendMode = 'add';
            const core = new Graphics().circle(b.x * BASE, b.y * BASE, 0.07 * BASE).fill({ color: parseInt(color, 16) || 0xffffff });
            layer.addChild(sprite);
            layer.addChild(core);
        }
    }

    /** The beacons drawn (for browser tests): [{ x, y }] in squares. */
    beaconPoints() {
        return ((this.vision && this.vision.beacons) || []).map(b => ({ x: b.x, y: b.y }));
    }

    startFlicker() {
        if (this.flickerTick || !this.app) return;
        this.flickerTick = () => {
            if (this.destroyed) return;
            const t = performance.now() / 1000;
            for (const f of this.flickering || []) {
                if (f.sprite.destroyed) continue;
                // A few unrelated sines: an uneven, fire-like waver
                const n = Math.sin(t * 7.3 + f.seed) * 0.5 + Math.sin(t * 13.1 + f.seed * 1.7) * 0.3 + Math.sin(t * 23.7 + f.seed * 2.3) * 0.2;
                f.sprite.alpha = 0.86 + 0.14 * n;
                f.sprite.width = f.sprite.height = f.size * (1 + 0.035 * n);
            }
        };
        this.app.ticker.add(this.flickerTick);
    }

    stopFlicker() {
        if (this.flickerTick && this.app?.ticker) this.app.ticker.remove(this.flickerTick);
        this.flickerTick = null;
    }

    // One gradient texture per color and bright/dim ratio, kept for the map's life
    glowTexture(color, ratio) {
        this.glows = this.glows || new Map();
        const key = `${color}:${ratio}`;
        if (this.glows.has(key)) return this.glows.get(key);
        const size = 256, c = size / 2;
        const canvas = document.createElement('canvas');
        canvas.width = canvas.height = size;
        const ctx = canvas.getContext('2d');
        const channel = i => { const v = parseInt(color.substring(i, i + 2), 16); return Number.isFinite(v) ? v : 255; };
        const r = channel(0), g = channel(2), b = channel(4);
        const gradient = ctx.createRadialGradient(c, c, 0, c, c, c);
        gradient.addColorStop(0, `rgba(${r},${g},${b},0.45)`);
        gradient.addColorStop(Math.max(0.05, ratio), `rgba(${r},${g},${b},0.28)`);
        gradient.addColorStop(1, `rgba(${r},${g},${b},0)`);
        ctx.fillStyle = gradient;
        ctx.fillRect(0, 0, size, size);
        const texture = Texture.from(canvas);
        this.glows.set(key, texture);
        return texture;
    }

    // The brush stroke being painted (squares), drawn here only
    drawBrush() {
        const layer = this.layers.brush;
        layer.removeChildren().forEach(c => c.destroy());
        if (!this.stroke || this.stroke.length === 0) return;
        const g = new Graphics();
        const r = this.brushRadius * BASE;
        const color = this.brushMode === 'hide' ? 0x000000 : 0xffffff;
        for (const p of this.stroke) g.circle(p.x * BASE, p.y * BASE, r);
        g.fill({ color, alpha: 0.25 });
        layer.addChild(g);
    }

    clearBrush() {
        this.stroke = null;
        if (this.layers) this.layers.brush.removeChildren().forEach(c => c.destroy());
    }
}

/** '#rgb' / '#rrggbb' to a number; the fallback for anything else. */
function parseColor(text, fallback) {
    if (typeof text !== 'string') return fallback;
    let hex = text.trim().replace(/^#/, '');
    if (/^[0-9a-f]{3}$/i.test(hex)) hex = hex.split('').map(c => c + c).join('');
    return /^[0-9a-f]{6}$/i.test(hex) ? parseInt(hex, 16) : fallback;
}

const ease = t => 1 - (1 - t) * (1 - t);

/** A burst of sparks around (x, y) out to r, fading with t. */
function sparks(g, fx, x, y, r, t, s, count) {
    for (let i = 0; i < count; i++) {
        const a = fx.seed[i % fx.seed.length] * Math.PI * 2 + i;
        const reach = r * (0.5 + 0.5 * fx.seed[(i + 7) % fx.seed.length]) * ease(t);
        const tail = reach * 0.6;
        g.moveTo(x + Math.cos(a) * tail, y + Math.sin(a) * tail).lineTo(x + Math.cos(a) * reach, y + Math.sin(a) * reach);
    }
    g.stroke({ width: Math.max(2 * s, BASE * 0.04), color: fx.color, alpha: 1 - t, cap: 'round' });
}

// Where something flying from fx.from to fx.to is at k (0 to 1), lifted into an arc of height
// lift × the distance (drawn sideways on the map: up the screen), and the way it points
function flight(fx, k, lift) {
    const dx = fx.to.x - fx.from.x, dy = fx.to.y - fx.from.y;
    const length = Math.hypot(dx, dy) || 1;
    const h = lift * length;
    const x = fx.from.x + dx * k, y = fx.from.y + dy * k - 4 * h * k * (1 - k);
    // The slope of the arc: the straight line's, bent by the arc's rise or fall
    const angle = Math.atan2(dy - 4 * h * (1 - 2 * k), dx);
    return { x, y, angle };
}

// An arrow or bolt at (x, y) pointing along angle: a shaft of length, a head, maybe fletching
function projectile(g, x, y, angle, length, s, color, { head = 0.15, width = 0.035, fletch = false } = {}) {
    const c = Math.cos(angle), n = Math.sin(angle);
    const tx = x - c * length, ty = y - n * length;
    g.moveTo(tx, ty).lineTo(x, y).stroke({ width: Math.max(2 * s, BASE * width), color, alpha: 0.95, cap: 'round' });
    const hl = BASE * head, hw = hl * 0.55;
    g.poly([x + c * hl, y + n * hl, x - n * hw, y + c * hw, x + n * hw, y - c * hw]).fill({ color: 0xeceff1 });
    if (fletch) {
        const f = BASE * 0.12;
        for (const side of [-1, 1])
            g.moveTo(tx + c * f, ty + n * f).lineTo(tx - c * f * 0.3 - n * f * side, ty - n * f * 0.3 + c * f * side);
        g.stroke({ width: Math.max(2 * s, BASE * 0.03), color: 0xef5350, alpha: 0.9, cap: 'round' });
    }
}

// The effects: duration (ms), default color, whether it travels to its end (an impact there
// waits for it), how far through a reduced-motion marker is drawn (still), and a frame
const EFFECTS = {
    shot: {
        ms: 380, color: 0xffd54f, travels: true,
        draw(g, fx, t, s) {
            // Never without its start: the server sends none (its impact or miss plays alone)
            if (!fx.from || !fx.to) return;
            const dx = fx.to.x - fx.from.x, dy = fx.to.y - fx.from.y;
            const length = Math.hypot(dx, dy) || 1;
            const head = Math.min(1, t * 1.15);
            const tail = Math.max(0, head - Math.min(1, BASE * 1.2 / length));
            const hx = fx.from.x + dx * head, hy = fx.from.y + dy * head;
            // A faint line the whole way, and the bright tracer on it
            g.moveTo(fx.from.x, fx.from.y).lineTo(fx.to.x, fx.to.y)
                .stroke({ width: Math.max(1 * s, BASE * 0.02), color: fx.color, alpha: 0.25 * (1 - t) });
            g.moveTo(fx.from.x + dx * tail, fx.from.y + dy * tail).lineTo(hx, hy)
                .stroke({ width: Math.max(3 * s, BASE * 0.06), color: fx.color, alpha: 0.95, cap: 'round' });
            g.circle(hx, hy, Math.max(3 * s, BASE * 0.07)).fill({ color: 0xffffff, alpha: 0.9 });
            // The muzzle flash at the start
            if (t < 0.3) EFFECTS['muzzle-flash'].draw(g, fx, t / 0.3, s);
        }
    },
    beam: {
        ms: 650, color: 0xff1744, travels: true,
        draw(g, fx, t, s) {
            // Never without its start: the server sends none (its impact or miss plays alone)
            if (!fx.from || !fx.to) return;
            const grow = Math.min(1, t * 4);
            const x = fx.from.x + (fx.to.x - fx.from.x) * grow, y = fx.from.y + (fx.to.y - fx.from.y) * grow;
            const alpha = t < 0.7 ? 1 : (1 - t) / 0.3;
            const pulse = 1 + 0.25 * Math.sin(t * 40);
            g.moveTo(fx.from.x, fx.from.y).lineTo(x, y)
                .stroke({ width: Math.max(8 * s, BASE * 0.2) * pulse, color: fx.color, alpha: 0.35 * alpha, cap: 'round' });
            g.moveTo(fx.from.x, fx.from.y).lineTo(x, y)
                .stroke({ width: Math.max(3 * s, BASE * 0.06), color: 0xffffff, alpha: 0.9 * alpha, cap: 'round' });
        }
    },
    // Stage 25: the defaults by weapon kind (an arrow, a bolt, a firearm's tracer, a thrown object)
    arrow: {
        ms: 480, color: 0xd7ccc8, travels: true,
        draw(g, fx, t, s) {
            if (!fx.from || !fx.to) return;
            // A slight arc (an arrow's flight), the arrow pointing along it
            const p = flight(fx, Math.min(1, t * 1.1), 0.08);
            projectile(g, p.x, p.y, p.angle, BASE * 0.55, s, fx.color, { head: 0.16, fletch: true });
        }
    },
    bolt: {
        ms: 300, color: 0xb0bec5, travels: true,
        draw(g, fx, t, s) {
            if (!fx.from || !fx.to) return;
            // Flat and fast: short, heavy, a square-ish head
            const p = flight(fx, Math.min(1, t * 1.1), 0.02);
            projectile(g, p.x, p.y, p.angle, BASE * 0.35, s, fx.color, { head: 0.12, width: 0.05 });
        }
    },
    tracer: {
        ms: 220, color: 0xffb300, travels: true,
        draw(g, fx, t, s) {
            if (!fx.from || !fx.to) return;
            const dx = fx.to.x - fx.from.x, dy = fx.to.y - fx.from.y;
            const length = Math.hypot(dx, dy) || 1;
            const head = Math.min(1, t * 1.25);
            const tail = Math.max(0, head - Math.min(1, BASE * 2 / length));
            // A thin, bright streak
            g.moveTo(fx.from.x + dx * tail, fx.from.y + dy * tail).lineTo(fx.from.x + dx * head, fx.from.y + dy * head)
                .stroke({ width: Math.max(2 * s, BASE * 0.035), color: fx.color, alpha: 0.95, cap: 'round' });
            g.circle(fx.from.x + dx * head, fx.from.y + dy * head, Math.max(2 * s, BASE * 0.04)).fill({ color: 0xffffff, alpha: 0.95 });
            // The muzzle flash, then a wisp of smoke at the muzzle
            if (t < 0.35) EFFECTS['muzzle-flash'].draw(g, fx, t / 0.35, s);
            const back = Math.atan2(dy, dx);
            g.circle(fx.from.x + Math.cos(back) * BASE * 0.25, fx.from.y + Math.sin(back) * BASE * 0.25 - BASE * 0.2 * t,
                BASE * (0.08 + 0.12 * t)).fill({ color: 0x9e9e9e, alpha: 0.4 * (1 - t) });
        }
    },
    thrown: {
        ms: 600, color: 0xcfd8dc, travels: true,
        draw(g, fx, t, s) {
            if (!fx.from || !fx.to) return;
            // A higher arc, spinning end over end
            const p = flight(fx, Math.min(1, t * 1.05), 0.22);
            const spin = t * Math.PI * 6;
            const r = BASE * 0.2;
            g.moveTo(p.x - Math.cos(spin) * r, p.y - Math.sin(spin) * r).lineTo(p.x + Math.cos(spin) * r, p.y + Math.sin(spin) * r)
                .stroke({ width: Math.max(3 * s, BASE * 0.06), color: fx.color, alpha: 0.95, cap: 'round' });
            g.circle(p.x, p.y, Math.max(2 * s, BASE * 0.04)).fill({ color: 0xffffff, alpha: 0.9 });
            // Its shadow on the straight line below it
            const gx = fx.from.x + (fx.to.x - fx.from.x) * Math.min(1, t * 1.05), gy = fx.from.y + (fx.to.y - fx.from.y) * Math.min(1, t * 1.05);
            g.ellipse(gx, gy, BASE * 0.12, BASE * 0.06).fill({ color: 0x000000, alpha: 0.25 });
        }
    },
    // Stage 25: an effect put on someone (a buff, a spell): a shimmering ring and rising sparkles
    aura: {
        ms: 1300, color: 0xb388ff, still: 0.35,
        draw(g, fx, t, s) {
            const p = fx.from || fx.at;
            const R = fx.radius || BASE * 0.65;
            const alpha = t < 0.15 ? t / 0.15 : 1 - (t - 0.15) / 0.85;
            const pulse = 1 + 0.08 * Math.sin(t * 30);
            g.circle(p.x, p.y, R * pulse).fill({ color: fx.color, alpha: 0.18 * alpha })
                .stroke({ width: Math.max(3 * s, BASE * 0.06), color: fx.color, alpha: 0.9 * alpha });
            g.circle(p.x, p.y, R * 0.7 * pulse).stroke({ width: Math.max(1 * s, BASE * 0.02), color: 0xffffff, alpha: 0.6 * alpha });
            for (let i = 0; i < 8; i++) {
                const phase = (t * 1.2 + fx.seed[i]) % 1;
                const a = fx.seed[i + 8] * Math.PI * 2;
                const x = p.x + Math.cos(a) * R * 0.8 * fx.seed[i + 16];
                const y = p.y + Math.sin(a) * R * 0.8 * fx.seed[i + 16] - phase * BASE * 0.8;
                g.circle(x, y, Math.max(1.5 * s, BASE * 0.03)).fill({ color: 0xffffff, alpha: alpha * (1 - phase) });
            }
        }
    },
    'muzzle-flash': {
        ms: 200, color: 0xfff59d, still: 0.2,
        draw(g, fx, t, s) {
            const p = fx.from || fx.at;
            const toward = fx.to && fx.from ? Math.atan2(fx.to.y - fx.from.y, fx.to.x - fx.from.x) : -Math.PI / 2;
            const r = BASE * 0.45 * (1 - t * 0.5);
            const points = [];
            for (let i = 0; i < 10; i++) {
                const a = toward + (i / 10) * Math.PI * 2;
                const facing = Math.max(0, Math.cos(a - toward));
                const len = (i % 2 === 0 ? r * (0.5 + facing) : r * 0.25);
                points.push(p.x + Math.cos(a) * len, p.y + Math.sin(a) * len);
            }
            g.poly(points).fill({ color: fx.color, alpha: 0.9 * (1 - t) });
            g.circle(p.x, p.y, r * 0.25).fill({ color: 0xffffff, alpha: 1 - t });
        }
    },
    impact: {
        ms: 700, color: 0xffab40, still: 0.35,
        draw(g, fx, t, s) {
            const p = fx.at;
            const r = BASE * 0.55;
            g.circle(p.x, p.y, r * (0.2 + 0.8 * ease(t))).fill({ color: fx.color, alpha: 0.45 * (1 - t) })
                .stroke({ width: Math.max(2 * s, BASE * 0.05), color: 0xffffff, alpha: 0.8 * (1 - t) });
            sparks(g, fx, p.x, p.y, r * 1.2, t, s, 10);
        }
    },
    miss: {
        ms: 700, color: 0xb0bec5, still: 0.4,
        draw(g, fx, t, s) {
            // Beside the target, past it on the shot's line
            const p = fx.at;
            let ox = 0.45, oy = -0.45;
            if (fx.from && fx.to) {
                const dx = fx.to.x - fx.from.x, dy = fx.to.y - fx.from.y, l = Math.hypot(dx, dy) || 1;
                ox = (dx / l) * 0.6 - (dy / l) * 0.35;
                oy = (dy / l) * 0.6 + (dx / l) * 0.35;
            }
            const x = p.x + ox * BASE, y = p.y + oy * BASE;
            for (let i = 0; i < 3; i++) {
                const a = fx.seed[i] * Math.PI * 2;
                g.circle(x + Math.cos(a) * BASE * 0.12 * ease(t), y + Math.sin(a) * BASE * 0.12 * ease(t) - BASE * 0.2 * t,
                    BASE * (0.1 + 0.15 * ease(t))).fill({ color: fx.color, alpha: 0.6 * (1 - t) });
            }
            g.circle(x, y, Math.max(2 * s, BASE * 0.04)).fill({ color: 0xffffff, alpha: 1 - t });
        }
    },
    explosion: {
        ms: 1100, color: 0xff6d00, still: 0.45,
        draw(g, fx, t, s) {
            const p = fx.at;
            const R = fx.radius || BASE;
            const grow = ease(Math.min(1, t * 1.6));
            // The flash fills the area, then fades; the ring runs out to the edge
            g.circle(p.x, p.y, R * grow).fill({ color: fx.color, alpha: 0.4 * (1 - t) });
            g.circle(p.x, p.y, R * grow * 0.55).fill({ color: 0xffeb3b, alpha: 0.5 * Math.max(0, 1 - t * 1.8) });
            g.circle(p.x, p.y, R * grow).stroke({ width: Math.max(3 * s, R * 0.06), color: 0xffffff, alpha: 0.8 * (1 - t) });
            sparks(g, fx, p.x, p.y, R * 1.05, t, s, 24);
        }
    },
    heal: {
        ms: 1300, color: 0x69f0ae, still: 0.3,
        draw(g, fx, t, s) {
            const p = fx.from || fx.at;
            const r = BASE * 0.6;
            const alpha = t < 0.2 ? t / 0.2 : 1 - (t - 0.2) / 0.8;
            g.circle(p.x, p.y, r).fill({ color: fx.color, alpha: 0.25 * alpha })
                .stroke({ width: Math.max(2 * s, BASE * 0.04), color: fx.color, alpha: 0.8 * alpha });
            // Little crosses rising from the token
            for (let i = 0; i < 6; i++) {
                const phase = (t * 1.4 + fx.seed[i]) % 1;
                const x = p.x + (fx.seed[i + 6] - 0.5) * r * 1.4;
                const y = p.y + r * 0.4 - phase * BASE * 1.1;
                const k = BASE * 0.08;
                g.moveTo(x - k, y).lineTo(x + k, y).moveTo(x, y - k).lineTo(x, y + k);
            }
            g.stroke({ width: Math.max(2 * s, BASE * 0.04), color: 0xffffff, alpha: alpha, cap: 'round' });
        }
    },
    generic: {
        ms: 1200, color: 0xffffff, still: 0.5,
        draw(g, fx, t, s) {
            const p = fx.at;
            for (let i = 0; i < 2; i++) {
                const phase = (t * 1.5 + i / 2) % 1;
                g.circle(p.x, p.y, BASE * (0.2 + phase * 0.6)).stroke({ width: Math.max(3 * s, BASE * 0.05), color: fx.color, alpha: 1 - phase });
            }
            g.circle(p.x, p.y, Math.max(4 * s, BASE * 0.06)).fill({ color: fx.color });
        }
    }
};

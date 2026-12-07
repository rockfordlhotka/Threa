// Threa's battle map canvas (design/BATTLE_MAP.md "Client"): one ES module, loaded by MapView.razor
// with import(). It draws what the server sends (the viewer's SceneView) with PixiJS and calls back
// to .NET for finished gestures only: a token dropped (MoveToken), a point pinged (Ping). Panning,
// zooming, dragging and the ruler happen here; nothing per mouse move crosses the Blazor circuit.
// Positions from and to .NET are in grid squares (the token's middle); one square is BASE pixels
// in the world container at zoom 1.

import { Application, Container, Graphics, Sprite, Text, Texture } from './pixi-8.23.0.min.mjs';

const BASE = 64;
const MIN_ZOOM = 0.05;
const MAX_ZOOM = 8;
const DRAG_THRESHOLD = 4; // screen pixels before a press becomes a drag
const PING_MS = 1600;

const COLORS = {
    background: 0x1b1d23,
    board: 0x2b2f38,
    grid: 0x000000,
    pc: 0x4aa3ff,
    npc: 0xd9534f,
    object: 0xb0a080,
    mine: 0xffcc33,
    ruler: 0xffeb3b,
    label: 0xffffff
};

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

/** √meters rounded up, as GameMechanics' MapRange.RangeValue (Distance = Range²). */
export function rangeValue(meters) {
    if (!(meters > 1e-9)) return 0;
    return Math.ceil(Math.sqrt(meters) - 1e-9);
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
 * TemplatePlaced(x, y, towardX, towardY) (stage 7). Options: { allowDrag }.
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
        this.tool = 'select';
        this.scene = null;
        this.sceneKey = null;
        this.tokens = new Map();       // id -> { data, view, ring, disc, label, art, artUrl }
        this.textures = new Map();     // url -> Promise<Texture|null>
        this.gesture = null;
        this.destroyed = false;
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
            grid: new Container(),
            tokens: new Container(),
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
        this.layoutTokens();
        if (key !== this.sceneKey) {
            this.sceneKey = key;
            this.clearRuler();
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
        this.updateCursor();
    }

    setOptions(options) {
        if (options && 'allowDrag' in options) this.allowDrag = !!options.allowDrag;
        this.updateCursor();
    }

    /** The middle of what's on screen, in squares (where the GM places new tokens). */
    getViewCenter() {
        if (!this.app) return { x: 0, y: 0 };
        const p = this.world.toLocal({ x: this.app.screen.width / 2, y: this.app.screen.height / 2 });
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
        if (this.host) delete this.host.threaMap;
        if (this.app) {
            this.app.canvas?.removeEventListener('wheel', this.onWheel);
            this.app.canvas?.removeEventListener('contextmenu', this.onContextMenu);
            if (this.app.renderer) this.app.destroy(true, { children: true, texture: true, textureSource: true });
        }
        this.tokens.clear();
        this.textures.clear();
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
        view.addChild(disc, text, art, ring, label);
        this.layers.tokens.addChild(view);
        const token = { data: null, view, disc, art, ring, text, label, artUrl: null, radius: 0 };
        view.threaToken = token;
        return token;
    }

    updateToken(token, data) {
        const old = token.data;
        token.data = { ...data };
        const r = this.radiusOf(data);
        const shape = !old || old.name !== data.name || old.sizeMeters !== data.sizeMeters || old.isMine !== data.isMine
            || old.isNpc !== data.isNpc || old.kind !== data.kind || old.hiddenFromPlayers !== data.hiddenFromPlayers
            || old.canMove !== data.canMove || token.radius !== r;
        if (shape) {
            token.radius = r;
            token.disc.clear().circle(0, 0, r).fill({ color: colorFor(data.id) });
            const ringColor = data.isMine ? COLORS.mine : data.kind === 'Object' ? COLORS.object : data.isNpc ? COLORS.npc : COLORS.pc;
            token.ring.clear().circle(0, 0, r).stroke({ width: Math.max(2, r * 0.1), color: ringColor });
            token.text.text = initials(data.name);
            token.text.style.fontSize = Math.max(8, r * 0.8);
            token.label.text = shortName(data.name);
            token.label.position.set(0, r + 2);
            // Hidden from the players: the GM sees it faded
            token.view.alpha = data.hiddenFromPlayers ? 0.5 : 1;
            token.view.cursor = data.canMove && this.allowDrag ? 'grab' : 'default';
            token.view.hitArea = { contains: (x, y) => x * x + y * y <= r * r };
        }
        if (token.artUrl !== (data.imageUrl || null) || shape) this.updateArt(token, data.imageUrl || null);
        if (!(this.gesture && this.gesture.token === token)) {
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
        if (Math.abs(fromX - px) < 0.5 && Math.abs(fromY - py) < 0.5) {
            view.position.set(px, py);
            return;
        }
        if (token.slide) this.app.ticker.remove(token.slide);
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
        if (this.ruler) this.drawRuler();
    }

    updateCursor() {
        if (!this.app) return;
        this.app.canvas.style.cursor = this.tool === 'ruler' || this.tool === 'ping' || this.tool === 'template' ? 'crosshair' : 'default';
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
        this.press = e.button === 2 || e.altKey || this.tool !== 'select' ? null : { token: this.tokenAt(e.target), at: global };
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
        this.clearRuler();
        let token = this.tokenAt(e.target);
        // Under a token the viewer can't move (a guard standing on them), one they can
        if (!(token && token.data.canMove)) token = this.movableTokenAt(at) || token;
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
        this.gesture = { kind: 'pan', start: global, origin: { x: this.world.x, y: this.world.y } };
    }

    onPointerMove(e) {
        if (this.press && Math.hypot(e.global.x - this.press.at.x, e.global.y - this.press.at.y) >= DRAG_THRESHOLD)
            this.press = null;
        if (this.gesture && this.gesture.kind === 'template') {
            this.gesture.to = this.toSquares({ x: e.global.x, y: e.global.y });
            this.drawTemplate(this.gesture.from, this.gesture.to);
            return;
        }
        const g = this.gesture;
        if (!g) return;
        const global = { x: e.global.x, y: e.global.y };
        if (g.kind === 'pan') {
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
        }
    }

    onPointerUp() {
        const press = this.press;
        this.press = null;
        if (press && press.token && press.token.data && !press.token.view.destroyed)
            this.dotnet?.invokeMethodAsync('TokenClicked', press.token.data.id).catch(() => { });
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
        if (g.kind === 'ruler') {
            // The measurement stays until the next press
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
                // On a square grid a dropped token settles in the middle of its square
                if (this.scene.gridKind === 'Square') {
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
}

'use strict';

const crypto = require('crypto');
const { EventEmitter } = require('events');
const fs = require('fs');
const path = require('path');
const SkillID = require('tera-data-parser/lib/protocol/types/skillid');
const { createClock } = require('./clock.cjs');
const { inventory } = require('../p71/coverage.cjs');

const root = path.resolve(__dirname, '..');
const scriptPath = path.join(root, 'mods', 'tera-guide', 'guides', '9739.js');
const names = ['command', 'tera-game-state', 'library', 'tera-guide-core', 'tera-guide'];
const definitions = require('../data/data.json');
const radians = raw => ((raw > 32767 ? raw - 65536 : raw) * Math.PI) / 32768;

const manifest = new Map(inventory().map(entry => [entry.guide, entry]));

async function openGuideHost({ ShinraGuideAdapter, semantic: sink, virtual = false,
    retain = false, server = null, navigation = null, status = () => {}, onError = () => {} } = {}) {
    if (typeof ShinraGuideAdapter !== 'function') throw new Error('D4 adapter is required');
    const previousProxy = global.TeraProxy;
    global.TeraProxy = { DevMode: false, GUIMode: false };
    const voicePath = require.resolve('../mods/tera-guide-core/lib/voice');
    const previousVoice = require.cache[voicePath];
    require.cache[voicePath] = { exports: class {
        async init() {}
        async getVoices() { return []; }
        stop() {}
    } };

    const Dispatch = require('tera-network-proxy/lib/connection/dispatch');
    const ModManager = require('../bin/mod-manager');
    const { loadModuleInfo } = require('tera-mod-management');
    const client = new EventEmitter();
    client.info = { majorPatchVersion: 100, minorPatchVersion: 2 };
    client.queryData = async () => [];
    const dispatch = new Dispatch({
        clientInterfaceConnection: client,
        // Dispatch serializes and reads its own local events, so no integrity padding is needed.
        session: { hasPadding: () => false },
        metadata: { dataFolder: path.join(root, 'data'), protocolVersion: 376012,
            majorPatchVersion: 100, minorPatchVersion: 2, platform: 'pc', language: 'eur',
            maps: { protocol: definitions.maps[376012], sysmsg: {} },
            serverId: server ? 1 : undefined, serverList: server ? { 1: { name: server } } : {} }
    });
    const supported = new Set(['S_LOAD_TOPO', 'S_SPAWN_NPC', 'S_ACTION_STAGE',
        'S_DUNGEON_EVENT_MESSAGE', 'S_QUEST_BALLOON', '*']);
    const hook = dispatch.hook.bind(dispatch);
    dispatch.hook = (moduleName, packet, ...args) =>
        supported.has(packet) ? hook(moduleName, packet, ...args) : null;

    const modRoot = path.join(root, 'mods');
    const manager = new ModManager(modRoot);
    const loaded = [];
    const out = [];
    const skipped = [];
    let clock;
    let base = 0;
    let sessionId;
    let detachSemantic;
    let activeEpoch, failed = false, closed = false, guide;
    const semantic = sink ? require('../p71/semantic.cjs').createSemanticOutput(sink, () => clock.now - base) : null;

    dispatch.write = (outgoing, name, version, data) => {
        if (outgoing) throw new Error('Offline replay cannot send to server');
        if (semantic) semantic.observePacket(name, data);
        if (!retain) return true;
        const atMs = clock.now - base;
        if (name === 'S_SPAWN_COLLECTION') {
            out.push({ type: 'spawn', packet: name, version, sessionId, atMs,
                gameId: String(data.gameId), resource: data.id,
                position: { X: data.loc.x, Y: data.loc.y, Z: data.loc.z }, orientationRadians: data.w });
        } else if (name === 'S_DESPAWN_COLLECTION') {
            out.push({ type: 'despawn', packet: name, version, sessionId, atMs,
                gameId: String(data.gameId) });
        } else if (typeof data?.message === 'string') {
            out.push({ type: 'alert', sessionId, atMs, text: data.message.replace(/<[^>]*>/g, '').replace(/&gt;/g, '>').replace(/&lt;/g, '<').replace(/&amp;/g, '&') });
        }
        return true;
    };

    try {
        for (const name of names) {
            const info = loadModuleInfo(modRoot, name);
            info.options.settingsAutosaveOnClose = false;
            manager.installedMods.set(name, info);
        }
        for (const name of names) {
            const mod = manager.load(name, false);
            if (!mod) throw new Error('Unable to load ' + name);
            loaded.push(mod);
            manager.loadClient(mod, client, false);
            if (!manager.loadNetwork(mod, dispatch, false)) throw new Error('Unable to instantiate ' + name);
        }
        guide = manager.get('tera-guide').getNetworkInstance(dispatch);
        const game = guide.game;
        const library = guide.require.library;
        const zone = guide.instance.deps.zone;
        const adapter = new ShinraGuideAdapter();
        clock = createClock(guide, semantic, { virtual, onError(error) {
            failed = true;
            invalidate();
            onError(error);
        } });
        if (semantic) detachSemantic = semantic.attach(guide.instance.deps.handlers, guide.instance.deps);


        guide.settings.enabled = true;
        guide.settings.stream = false;
        guide.settings.spawnObject = true;
        guide.settings.speech.enabled = false;
        game.emit('enter_game');

        const skip = reason => { if (retain) skipped.push(reason); };
        const deliver = (name, version, data, event) => clock.withTimers(() => {
            const invoke = () => dispatch.handle(dispatch.toRaw(name, version, data), true);
            return semantic ? semantic.input(event, invoke) : invoke();
        });
        function resetZone() {
            clock.withTimers(() => zone.unload());
            clock.clear();
            library.entity.resetCache();
            adapter.clear();
        }

        function invalidate() {
            resetZone();
            if (semantic && activeEpoch) semantic.reset(activeEpoch, 'invalidated');
            activeEpoch = null;
            navigation?.clear();
            game.me.reset();
        }

        function changeZone(event) {
            resetZone();
            const first = !activeEpoch;
            activeEpoch = event;
            if (semantic) {
                semantic.reset(event, first ? 'initial' : 'zone');

            }
            const entry = manifest.get(String(event.areaId));
            const selector = Boolean(entry?.variants.length);
            const variant = selector && server ? entry.variants.find(name =>
                name.endsWith(server.includes('Asura') ? '_asura' : '_vanilla')) : null;
            const coverage = variant ? manifest.get(variant) : entry;
            const ableToLoad = Boolean(entry && (!selector || variant));
            if (ableToLoad) {
                const key = String(event.areaId);
                guide.settings.dungeons[key] = { verbose: true, ...guide.settings.dungeons[key], spawnObject: true };
            }
            guide.settings.enabled = ableToLoad;
            try {
                clock.withTimers(() => {
                    if (game.me.zone === event.areaId)
                        game.me.emit('change_zone', event.areaId, event.quick);
                    else game.me.setZone(event.areaId, event.quick);
                });
            } finally { guide.settings.enabled = true; }
            const notice = navigation?.observe(event, true);
            if (notice && semantic) {
                notice.text = `Zone charg?e ? ${notice.dungeonName}\n${zone.guide ? 'Guide charg?' : 'Guide indisponible'}`;
                semantic.navigation(notice);
            }
            const missingInputs = coverage?.missingInputs || [];
            status({ areaId: event.areaId, zoneEpoch: event.zoneEpoch, variant,
                directHooks: coverage?.direct || [], missingInputs,
                status: !entry ? 'no-guide' : !ableToLoad ? 'variant-unknown' :
                    !zone.guide ? 'load-failed' : missingInputs.length || coverage?.unresolvedDirectHooks ?
                        'partial' : 'available' });
        }

        function push(event) {
            if (closed || failed) throw new Error('Guide host unavailable');
            if (sessionId !== event.sessionId) {
                sessionId = event.sessionId;
                base = clock.now - (virtual ? 0 : event.atMs);
            }
            clock.advance(base + event.atMs);
            if (event.type === 'S_LOAD_TOPO') { changeZone(event); return; }
            if (event.type === 'zone-clear' || event.type === 'disconnect') {
                resetZone();
                if (semantic) semantic.reset(event, event.type);
                activeEpoch = null;
                navigation?.clear();
                if (event.type === 'disconnect') game.me.reset();
                return;
            }
            if (!activeEpoch || activeEpoch.sessionId !== event.sessionId ||
                activeEpoch.zoneEpoch !== event.zoneEpoch || activeEpoch.areaId !== event.areaId)
                throw new Error('Guide event outside active epoch');
            if (!zone.guide) return;
            if (event.type === 'S_DUNGEON_EVENT_MESSAGE' || event.type === 'S_QUEST_BALLOON') {
                const balloon = event.type === 'S_QUEST_BALLOON';
                const data = { message: '@dungeon:' + event.messageId };
                if (balloon) data.source = BigInt(event.source);
                deliver(event.type, balloon ? 1 : 2, data, event);
                return;
            }
        if (event.type === 'S_SPAWN_NPC' && library.entity.entities[event.gameId])
            library.entity.despawnEntity({ gameId: BigInt(event.gameId) });
        if (event.headingRaw === null) {
            skip('unknown-orientation');
            return;
        }
        const source = { Position: event.position, Heading: { Raw: event.headingRaw } };
        if (event.type === 'S_SPAWN_NPC') {
            if (!event.npcFlags) {
                skip('unknown-npc-classification');
                return;
            }
            const converted = adapter.convert(event.type, { ...source, Id: event.gameId,
                NpcArea: event.npcArea, NpcId: event.npcId }).event;
            deliver(event.type, 11, { ...converted, ...event.npcFlags,
                gameId: BigInt(converted.gameId), w: radians(converted.w) }, event);
        } else {
            if (event.animation === null) {
                skip('unknown-animation');
                return;
            }
            const converted = adapter.convert(event.type, { ...source, Entity: event.gameId,
                SkillId: event.skillId, Stage: event.stage });
            const mob = library.entity.mobs[event.gameId];
            if (!converted || !mob) {
                skip(library.entity.npcs[event.gameId] ? 'npc-classified-villager' :
                    library.entity.unknown[event.gameId] ? 'npc-classification-unknown' : 'npc-not-observed');
                return;
            }
            const data = converted.event;
            if (event.skillRaw == null && event.skillId > 0xffff) {
                skip('unknown-skill-encoding');
                return;
            }
            const skill = event.skillRaw == null ? data.skill : SkillID.fromUint64(BigInt(event.skillRaw));
            if (!skill.npc || (skill.type === 1 && skill.huntingZoneId !== mob.huntingZoneId)) {
                skip('skill-npc-mismatch');
                return;
            }
            deliver(event.type, 9, { ...data, skill, gameId: BigInt(data.gameId), w: radians(data.w),
                animSeq: event.animation }, event);
        }
        }

        return {
            push, invalidate,
            get pendingTimers() { return clock.size; },
            result() {
                return { out, skipped, pendingTimers: clock.size, modules: [...names],
                    scriptSha256: retain ? crypto.createHash('sha256').update(fs.readFileSync(scriptPath)).digest('hex').toUpperCase() : undefined };
            },
            close() {
                if (closed) return;
                closed = true;
                try { invalidate(); } finally { cleanup(); }
            }
        };
    } catch (error) {
        cleanup();
        throw error;
    }

    function cleanup() {
        if (detachSemantic) detachSemantic();
        if (clock) clock.clear();
        for (const mod of [...loaded].reverse()) manager.unloadNetwork(mod, dispatch, false);
        manager.destructor();
        if (previousVoice) require.cache[voicePath] = previousVoice;
        else delete require.cache[voicePath];
        if (previousProxy === undefined) delete global.TeraProxy;
        else global.TeraProxy = previousProxy;
    }
}

module.exports = { openGuideHost };

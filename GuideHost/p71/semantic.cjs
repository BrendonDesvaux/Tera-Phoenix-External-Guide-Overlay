'use strict';

const { randomUUID } = require('crypto');

const SPAWN = /^S_SPAWN_(COLLECTION|DROPITEM|BONFIRE|BUILD_OBJECT)$/;
const DESPAWN = /^S_DESPAWN_(COLLECTION|DROPITEM|BONFIRE|BUILD_OBJECT)$/;
const MAX_ACTIVE_OBJECTS = 8192;
const PRIMITIVES = new Set(['point', 'circle', 'semicircle', 'vector', 'marker']);
const VISUAL_TEXT = new Set(['message', 'alert', 'warning', 'notification', 'speech']);

function createSemanticOutput(sink, now) {
    const streamId = randomUUID();
    let seq = 0, serial = 0, epoch, scope, enabled = true;
    const members = new Map(), markers = new Set();

    function send(type, body) {
        if (!enabled || !epoch) return;
        try { sink({ v: 1, streamId, ...epoch, seq: ++seq, atMs: now(), type, ...body }); }
        catch (_) { enabled = false; members.clear(); markers.clear(); }
    }

    function within(value, callback) {
        const previous = scope;
        scope = value;
        try { return callback(); }
        finally { scope = previous; }
    }

    function context() {
        return { actionId: scope?.actionId ?? null, key: scope?.key ?? null, phase: scope?.phase ?? null };
    }

    function observePacket(name, data) {
        if (!epoch || !enabled || scope?.stale) return;
        if (scope?.text) {
            if (name === 'S_CHAT') scope.text.channels.add('chat');
            if (name === 'S_DUNGEON_EVENT_MESSAGE') scope.text.channels.add('popup');
        }
        if (name === 'S_PARTY_MARKER') {
            const next = new Set((data.markers || []).map(marker => String(marker.gameId || marker.target)));
            for (const id of markers) if (!next.has(id)) { markers.delete(id); send('remove', { id: 'party:' + id }); }
            for (const id of next) if (!markers.has(id)) {
                markers.add(id);
                send('shape', { id: 'party:' + id, origin: 'geometry', kind: 'party-marker', ...context() });
            }
        }
        if (SPAWN.test(name)) {
            const key = name.slice(8) + ':' + data.gameId;
            const group = scope?.shape || { id: 'shape:' + ++serial, kind: 'object', count: 0 };
            if (members.has(key)) return;
            if (members.size >= MAX_ACTIVE_OBJECTS) {
                send('reset', { reason: 'invalidated' });
                epoch = null;
                members.clear();
                markers.clear();
                return;
            }
            members.set(key, group);
            if (++group.count === 1 && !group.published) {
                group.published = true;
                const loc = data.loc;
                send('shape', { id: group.id, kind: group.kind, origin: 'geometry',
                    parameters: group.parameters ?? null, resource: data.id ?? data.item ?? data.itemId ?? null,
                    objectLifetimeMs: group.objectLifetimeMs ?? null,
                    anchor: group.anchor ?? (loc ? { X: loc.x, Y: loc.y, Z: loc.z } : null), ...context() });
            }
        }
        if (DESPAWN.test(name)) {
            const key = name.slice(10) + ':' + data.gameId;
            const group = members.get(key);
            if (!group) return;
            members.delete(key);
            if (--group.count === 0) send('remove', { id: group.id, ...context() });
        }
    }

    function attach(handlers, deps) {
        const original = handlers.emit;
        const sender = handlers.send;
        const proxy = sender.proxy;
        const voice = sender.voice;
        sender.proxy = function (...args) {
            if (scope?.text) scope.text.channels.add('other');
            return proxy.apply(this, args);
        };
        sender.voice = function (...args) {
            if (scope?.text) scope.text.channels.add('voice');
            return voice.apply(this, args);
        };
        handlers.emit = function (type, event, ent, key) {
            const run = () => original.apply(this, arguments);
            if (!epoch || !enabled || scope?.stale || !event || (type !== 'text' && type !== 'spawn' && type !== 'spawn_func'))
                return run();
            const parent = scope;
            const current = { ...parent, key: parent?.key ?? key ?? event._key ?? null };
            if (type !== 'text') {
                if (PRIMITIVES.has(event.func) && Array.isArray(event.args)) {
                    const loc = ent?.loc;
                    current.shape = {
                        id: 'shape:' + ++serial, kind: event.func, count: 0,
                        objectLifetimeMs: event.func === 'circle' ? Number(event.args[7]) : null,
                        parameters: event.args.map(x => typeof x === 'number' && Number.isFinite(x) ||
                            typeof x === 'boolean' ? x : null),
                        anchor: loc ? { X: loc.x, Y: loc.y, Z: loc.z } : null
                    };
                }
                return within(current, run);
            }
            const text = deps.lang.getEventText(event);
            if (typeof text !== 'string' || !text || !event.sub_type) return run();
            current.text = { channels: new Set() };
            const result = within(current, run);
            if (deps.mod.settings.stream && VISUAL_TEXT.has(event.sub_type) &&
                event.sub_type !== 'speech' && (!deps.zone.loaded || deps.zone.settings.verbose))
                current.text.channels.add('other');
            if (current.text.channels.size) {
                const signature = JSON.stringify([now(), current.key, current.phase, event.sub_type, text]);
                if (!current.seen?.has(signature)) {
                    current.seen?.add(signature);
                    send('alert', { id: 'alert:' + ++serial, actionId: current.actionId ?? null,
                        phase: current.phase ?? null, key: current.key, origin: 'explicit',
                        category: event.sub_type, channels: [...current.text.channels], text,
                        sourceText: event.message ?? event.text ?? null,
                        displayUntilMs: null });
                }
            }
            return result;
        };
        return () => { handlers.emit = original; sender.proxy = proxy; sender.voice = voice; };
    }

    return {
        attach,
        navigation(notice) { if (notice) send('alert', notice); },
        reset(event, reason) {
            members.clear();
            markers.clear();
            epoch = { sessionId: event.sessionId, zoneEpoch: event.zoneEpoch, areaId: event.areaId };
            send('reset', { reason });
            if (reason === 'disconnect' || reason === 'zone-clear' || reason === 'invalidated') epoch = null;
        },
        input(event, callback) {
            return within({ actionId: event.sessionId + ':' + event.zoneEpoch + ':' + event.seq,
                phase: event.type === 'S_ACTION_STAGE' ? event.stage : null, seen: new Set() }, callback);
        },
        timer(callback) {
            const captured = scope, origin = epoch;
            return (...args) => within(origin === epoch ? captured : { stale: true }, () => callback(...args));
        },
        observePacket
    };
}

function createSemanticReader(capacity) {
    if (!Number.isSafeInteger(capacity) || capacity < 1) throw new RangeError('Invalid queue capacity');
    const queue = [];
    let last = null, synced = false;

    function invalidate(reason) {
        queue.length = 0;
        queue.push({ type: 'reset', reason, local: true });
        synced = false;
    }

    return {
        get size() { return queue.length; },
        shift() { return queue.shift(); },
        invalidate,
        push(event) {
            if (!event || event.v !== 1 || !Number.isSafeInteger(event.seq) || event.seq < 1 ||
                typeof event.streamId !== 'string' || typeof event.sessionId !== 'string' ||
                !Number.isSafeInteger(event.zoneEpoch) || event.zoneEpoch < 1 ||
                !Number.isFinite(event.atMs) || event.atMs < 0 ||
                !['reset', 'alert', 'shape', 'remove'].includes(event.type)) return false;
            const sameStream = last?.streamId === event.streamId;
            if (sameStream && event.seq <= last.seq) return false;
            if (event.type === 'reset') {
                if (sameStream && event.sessionId === last.sessionId &&
                    (event.zoneEpoch < last.zoneEpoch || event.atMs < last.atMs)) return false;
                if (queue.length === capacity || !sameStream) queue.length = 0;
                last = event;
                synced = !['disconnect', 'zone-clear', 'invalidated'].includes(event.reason);
                queue.push(event);
                return true;
            }
            if (!synced || !sameStream) return false;
            if (event.seq !== last.seq + 1) { invalidate('sequence-gap'); return false; }
            if (event.sessionId !== last.sessionId || event.zoneEpoch !== last.zoneEpoch ||
                event.atMs < last.atMs) { invalidate('stale-context'); return false; }
            last = event;
            if (queue.length === capacity) { invalidate('overflow'); return false; }
            queue.push(event);
            return true;
        }
    };
}

module.exports = { createSemanticOutput, createSemanticReader };

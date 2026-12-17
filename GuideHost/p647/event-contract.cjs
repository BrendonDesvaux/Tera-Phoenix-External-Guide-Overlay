'use strict';

const { TextDecoder } = require('util');

const MAX_LINE = 16 * 1024;
const MAX_RECORDING = 4 * 1024 * 1024;
const MAX_UINT64 = (1n << 64n) - 1n;
const envelope = ['v', 'type', 'sessionId', 'seq', 'atMs', 'areaId', 'zoneEpoch'];
const payloads = new Map([
    ['S_LOAD_TOPO', ['position', 'quick']],
    ['S_SPAWN_NPC', ['gameId', 'npcArea', 'npcId', 'position', 'headingRaw']],
    ['S_ACTION_STAGE', ['gameId', 'skillId', 'stage', 'position', 'headingRaw', 'animation']],
    ['S_DUNGEON_EVENT_MESSAGE', ['messageId']],
    ['S_QUEST_BALLOON', ['messageId', 'source']],
    ['zone-clear', []],
    ['disconnect', []]
]);

function check(condition, message) {
    if (!condition) throw new Error(message);
}

function fields(value, expected, label) {
    check(value && typeof value === 'object' && !Array.isArray(value), 'Invalid ' + label);
    check(Object.keys(value).length === expected.length &&
        expected.every(key => Object.prototype.hasOwnProperty.call(value, key)), 'Unexpected fields in ' + label);
}

function integer(value, label, min = 0, max = Number.MAX_SAFE_INTEGER) {
    check(Number.isSafeInteger(value) && value >= min && value <= max, 'Invalid ' + label);
}

function position(value) {
    fields(value, ['X', 'Y', 'Z'], 'position');
    for (const axis of ['X', 'Y', 'Z'])
        check(Number.isFinite(value[axis]) && Number.isFinite(Math.fround(value[axis])), 'Invalid position');
}

function validate(event) {
    check(event && payloads.has(event.type), 'Unknown event type');
    const allowed = envelope.concat(payloads.get(event.type));
    if (event.type === 'S_SPAWN_NPC' && Object.prototype.hasOwnProperty.call(event, 'npcFlags'))
        allowed.push('npcFlags');
    if (event.type === 'S_ACTION_STAGE' && Object.prototype.hasOwnProperty.call(event, 'model'))
        allowed.push('model');
    if (event.type === 'S_ACTION_STAGE' && Object.prototype.hasOwnProperty.call(event, 'skillRaw'))
        allowed.push('skillRaw');
    fields(event, allowed, 'event');
    check(event.v === 1, 'Unsupported event version');
    check(typeof event.sessionId === 'string' && /^[A-Za-z0-9_-]{1,48}$/.test(event.sessionId), 'Invalid session ID');
    integer(event.seq, 'sequence', 1);
    integer(event.atMs, 'atMs');
    integer(event.areaId, 'areaId', 0, 0x7fffffff);
    integer(event.zoneEpoch, 'zone epoch', 1);

    if (event.type === 'S_DUNGEON_EVENT_MESSAGE' || event.type === 'S_QUEST_BALLOON') {
        check(event.areaId === 9935, 'Unexpected RK-9 zone');
        if (event.type === 'S_QUEST_BALLOON') {
            check([935301, 935302, 935303].includes(event.messageId), 'Unknown RK-9 balloon');
            check(typeof event.source === 'string' && /^[1-9][0-9]{0,19}$/.test(event.source) &&
                BigInt(event.source) <= MAX_UINT64, 'Invalid balloon source');
        } else {
            check([9935302, 9935303, 9935304, 9935311, 9935312].includes(event.messageId), 'Unknown RK-9 message');
        }
    } else if (event.type === 'S_LOAD_TOPO') {
        position(event.position);
        check(event.quick === null || typeof event.quick === 'boolean', 'Invalid quick');
    } else if (event.type === 'S_SPAWN_NPC' || event.type === 'S_ACTION_STAGE') {
        check(typeof event.gameId === 'string' && /^[1-9][0-9]{0,19}$/.test(event.gameId) &&
            BigInt(event.gameId) <= MAX_UINT64, 'Invalid UInt64 gameId');
        position(event.position);
        if (event.headingRaw !== null) integer(event.headingRaw, 'headingRaw', -32768, 65535);
        if (event.type === 'S_SPAWN_NPC') {
            integer(event.npcArea, 'npcArea', 0, 0xffff);
            integer(event.npcId, 'npcId', 0, 0xffffffff);
            if (Object.prototype.hasOwnProperty.call(event, 'npcFlags') && event.npcFlags !== null) {
                const flags = event.npcFlags;
                fields(flags, ['aggressive', 'villager', 'relation', 'spawnType'], 'npcFlags');
                check(typeof flags.aggressive === 'boolean' && typeof flags.villager === 'boolean', 'Invalid npcFlags');
                integer(flags.relation, 'relation', -0x80000000, 0x7fffffff);
                integer(flags.spawnType, 'spawnType', -0x80000000, 0x7fffffff);
            }
        } else {
            integer(event.skillId, 'skillId', 0, 0x0fffffff);
            if (Object.prototype.hasOwnProperty.call(event, 'model')) integer(event.model, 'model', 0, 0xffffffff);
            if (event.skillRaw !== undefined && event.skillRaw !== null) {
                check(typeof event.skillRaw === 'string' && /^(?:0|[1-9][0-9]{0,19})$/.test(event.skillRaw) &&
                    BigInt(event.skillRaw) <= MAX_UINT64, 'Invalid UInt64 skillRaw');
                check(Number(BigInt(event.skillRaw) & 0x0fffffffn) === event.skillId, 'Inconsistent skillRaw');
            }
            integer(event.stage, 'stage', 0, 0x7fffffff);
            if (event.animation !== null) {
                check(Array.isArray(event.animation) && event.animation.length <= 64, 'Invalid animation');
                for (const entry of event.animation) {
                    const extended = Object.keys(entry || {}).length !== 1;
                    fields(entry, extended ? ['distance', 'duration', 'xyRate', 'zRate'] : ['distance'], 'animation entry');
                    if (extended) {
                        integer(entry.duration, 'animation duration', 0, 0x7fffffff);
                        for (const rate of [entry.xyRate, entry.zRate])
                            check(Number.isFinite(rate) && Number.isFinite(Math.fround(rate)), 'Invalid animation rate');
                    }
                    check(Number.isFinite(entry.distance) && Number.isFinite(Math.fround(entry.distance)), 'Invalid distance');
                }
            }
        }
    }
}

function createState() {
    return { current: null, used: new Set() };
}

function accept(state, event) {
    validate(event);
    const previous = state.current;
    const topo = event.type === 'S_LOAD_TOPO';
    if (!previous) {
        check(!state.used.has(event.sessionId), 'Reused session ID');
        check(topo && event.zoneEpoch === 1, 'Session must start with zone epoch 1');
    } else {
        check(event.sessionId === previous.sessionId, 'Unexpected session');
        check(event.seq > previous.seq, 'Non-increasing sequence');
        check(event.atMs >= previous.atMs, 'Non-monotone event time');
        check(event.zoneEpoch === previous.zoneEpoch + (topo ? 1 : 0), 'Unexpected zone epoch');
        if (!topo) check(event.areaId === previous.areaId, 'Unexpected areaId');
        check(topo || previous.active || event.type === 'disconnect', 'No active zone');
    }
    state.used.add(event.sessionId);
    state.current = event.type === 'disconnect' ? null : {
        sessionId: event.sessionId, seq: event.seq, atMs: event.atMs,
        areaId: event.areaId, zoneEpoch: event.zoneEpoch, active: event.type !== 'zone-clear'
    };
}

function encode(event) {
    validate(event);
    const bytes = Buffer.from(JSON.stringify(event));
    check(bytes.length <= MAX_LINE, 'NDJSON line limit exceeded');
    return Buffer.concat([bytes, Buffer.from('\n')]);
}

function decode(bytes) {
    check(Buffer.isBuffer(bytes), 'Expected bytes');
    check(bytes.length <= MAX_RECORDING, 'NDJSON recording limit exceeded');
    const utf8 = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });
    const state = createState();
    const events = [];
    let offset = 0;
    while (offset < bytes.length) {
        const end = bytes.indexOf(10, offset);
        check((end < 0 ? bytes.length : end) - offset <= MAX_LINE, 'NDJSON line limit exceeded');
        check(end >= 0, 'NDJSON incomplete line');
        let line;
        try { line = utf8.decode(bytes.subarray(offset, end)); }
        catch (_) { throw new Error('Invalid NDJSON UTF-8'); }
        let event;
        try { event = JSON.parse(line); }
        catch (_) { throw new Error('Invalid NDJSON JSON'); }
        accept(state, event);
        events.push(event);
        offset = end + 1;
    }
    check(events.length && !state.current, 'Recording must end with disconnect');
    return events;
}

module.exports = { encode, decode, createState, accept, MAX_RECORDING };

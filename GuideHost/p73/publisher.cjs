'use strict';
const net = require('net');
const { randomUUID } = require('crypto');

function createPublisher(name, { connect = endpoint => net.createConnection(endpoint),
    now = Date.now, capacity = 64, displayMs = 3000, dungeonMs = 4000 } = {}) {
    if (!/^[A-Za-z0-9-]{1,80}$/.test(name)) throw new Error('Invalid overlay pipe name');
    const endpoint = '\\\\.\\pipe\\' + name;
    const queue = [];
    let socket, connected = false, closed = false, pending = false;
    let context, streamId, seq = 0, resetDue = false, overflow = false;
    let nextConnect = 0;
    let retry;
    const stats = { connectionErrors: 0, lastConnectionError: null, sent: 0, dropped: 0, overflows: 0, highWater: 0 };

    function kick() {
        if (closed || pending) return;
        pending = true;
        setImmediate(drain);
    }

    function disconnect() {
        const old = socket;
        socket = null;
        connected = false;
        resetDue = false;
        stats.dropped += queue.length;
        queue.length = 0;
        old?.destroy();
    }

    function drain() {
        pending = false;
        if (closed) return;
        if (overflow) { overflow = false; disconnect(); return; }
        if (!socket && context && now() < nextConnect && queue.length) {
            retry ??= setTimeout(() => { retry = null; kick(); }, nextConnect - now());
            return;
        }
        if (!socket && context && now() >= nextConnect) {
            nextConnect = now() + 500;
            const candidate = connect(endpoint);
            socket = candidate;
            candidate.on('error', error => { if (socket === candidate) { stats.connectionErrors++; stats.lastConnectionError = error.code; disconnect(); } });
            candidate.on('close', () => { if (socket === candidate) disconnect(); });
            candidate.once('connect', () => {
                if (socket !== candidate || closed) return;
                connected = true;
                streamId = randomUUID();
                seq = 0;
                resetDue = true;
                kick();
            });
            return;
        }
        if (!connected) return;
        if (resetDue) {
            resetDue = false;
            if (!write({ type: 'reset', ...context })) return;
        }
        for (let i = 0; i < 16 && queue.length; i++) {
            const row = queue.shift();
            if (row.expiresUtcMs <= now()) { stats.dropped++; continue; }
            if (!write(row)) return;
        }
        if (queue.length) kick();
    }

    function write(row) {
        const frame = JSON.stringify({ v: 1, streamId, seq: ++seq, ...row }) + '\n';
        if (Buffer.byteLength(frame) > 16384 || !socket.write(frame)) {
            stats.overflows++;
            disconnect();
            return false;
        }
        stats.sent++;
        return true;
    }

    return {
        stats,
        offer(event) {
            if (closed) return;
            if (event.type === 'reset') {
                queue.length = 0;
                context = { sessionId: event.sessionId, zoneEpoch: event.zoneEpoch, areaId: event.areaId,
                    reason: event.reason };
                resetDue = true;
                kick();
                return;
            }
            if (event.type !== 'alert' || event.origin !== 'explicit' || !context ||
                typeof event.text !== 'string' || event.text.length > 4096 ||
                context.sessionId !== event.sessionId || context.zoneEpoch !== event.zoneEpoch ||
                ['disconnect','zone-clear','invalidated'].includes(context.reason)) return;
            if (queue.length >= capacity) {
                if (!overflow) stats.overflows++;
                overflow = true;
                kick();
                return;
            }
            const createdUtcMs = now();
            const navigation = event.category === "dungeon-enter" || event.category === "dungeon-present";
            queue.push({ type: 'alert', sessionId: event.sessionId, zoneEpoch: event.zoneEpoch,
                areaId: event.areaId, id: event.id, actionId: event.actionId, phase: event.phase,
                category: event.category, text: event.text, createdUtcMs,
                expiresUtcMs: createdUtcMs + (navigation ? dungeonMs : displayMs),
                ...(navigation ? { dungeonName: event.dungeonName, locale: event.locale } : {}) });
            stats.highWater = Math.max(queue.length, stats.highWater);
            kick();
        },
        close() { closed = true; if (retry) clearTimeout(retry); disconnect(); }
    };
}

module.exports = { createPublisher };

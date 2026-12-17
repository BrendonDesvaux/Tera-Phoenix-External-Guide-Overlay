'use strict';
const { TextDecoder } = require('util');
const { createState, accept } = require('../p647/event-contract.cjs');
const MAX_LINE = 16 * 1024;
const RESET = ['nextSeq', 'sessionId', 'streamId', 'type', 'v', 'zoneEpoch'];

async function readPipe(stream, host) {
    const utf8 = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });
    const chunks = [];
    let length = 0, opening = null, streamId = null, state = createState();
    let last = null, expected = 0, needsTopo = true, epochOffset = 0;
    function consume(row) {
        if (row?.type === 'reset') {
            if (Object.keys(row).sort().join() !== RESET.join() || row.v !== 1 ||
                typeof row.streamId !== 'string' || typeof row.sessionId !== 'string' ||
                !/^[A-Za-z0-9_-]{1,48}$/.test(row.streamId) || !/^[A-Za-z0-9_-]{1,48}$/.test(row.sessionId) ||
                !Number.isSafeInteger(row.zoneEpoch) || row.zoneEpoch < 1 ||
                !Number.isSafeInteger(row.nextSeq) || row.nextSeq < 1 ||
                (streamId && streamId !== row.streamId) || opening || state.current)
                throw new Error('Invalid pipe reset');
            opening = row;
            streamId = row.streamId;
            expected = row.nextSeq;
            epochOffset = row.zoneEpoch - 1;
            needsTopo = true;
            return;
        }

        if (last && row.sessionId === last.sessionId && row.seq === last.seq && JSON.stringify(row) === JSON.stringify(last))
            return;
        if (!opening && needsTopo) throw new Error('Pipe reset required');
        if (row.seq !== expected) throw new Error('Pipe sequence gap or conflicting duplicate');
        if (needsTopo && (row.type !== 'S_LOAD_TOPO' || row.zoneEpoch !== opening.zoneEpoch ||
            row.sessionId !== opening.sessionId)) throw new Error('Expected topo matching the pipe reset');
        accept(state, { ...row, zoneEpoch: row.zoneEpoch - epochOffset });
        host.push(row);
        expected++;
        // Keep only the preceding event for duplicates. Reset history is in accept().
        last = row;

        opening = null;
        needsTopo = row.type === 'disconnect';
    }
    try {
        for await (const chunk of stream) {
            if (!Buffer.isBuffer(chunk)) throw new Error('Pipe expects bytes');
            let start = 0;
            while (start < chunk.length) {
                const end = chunk.indexOf(10, start);
                const part = chunk.subarray(start, end === -1 ? chunk.length : end);
                length += part.length;
                if (length > MAX_LINE) throw new Error('Pipe line limit exceeded');
                chunks.push(part);
                if (end === -1) break;
                consume(JSON.parse(utf8.decode(Buffer.concat(chunks, length))));
                chunks.length = 0;
                length = 0;
                start = end + 1;
            }
        }
        if (length || opening || state.current) throw new Error('Pipe truncated or disconnected without session close');
    } finally { host.invalidate(); }
}

module.exports = { readPipe };

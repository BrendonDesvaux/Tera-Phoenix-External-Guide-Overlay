'use strict';
const net = require('net');
const path = require('path');
const { openGuideHost } = require('./guide-host.cjs');
const { readPipe } = require('./reader.cjs');

async function main() {
    const args = process.argv.slice(2);
    const metrics = args.indexOf('--metrics');
    if (metrics >= 0) args.splice(metrics, 1);
    const cpu = metrics >= 0 ? process.cpuUsage() : null;
    const overlayIndex = args.indexOf('--overlay-pipe');
    const overlayName = overlayIndex >= 0 ? args.splice(overlayIndex, 2)[1] : null;
    if (overlayIndex >= 0 && !overlayName) throw new Error('Missing overlay pipe name');
    function option(flag, fallback) {
        const at = args.indexOf(flag);
        if (at < 0) return fallback;
        const value = args.splice(at, 2)[1];
        if (!value) throw new Error('Missing option value');
        return value;
    }
    const dungeonData = option('--dungeon-data', 'G:/Phoenix/Phoenix-Launcher/data/live/mods/external/phoenix.shinra/resources/data');
    const locale = option('--dungeon-locale', 'EU-EN');
    const dungeonMs = Number(option('--dungeon-ms', '4000'));
    if (!Number.isInteger(dungeonMs) || dungeonMs < 500 || dungeonMs > 10000)
        throw new Error('Invalid dungeon notification duration');
    const [name, adapter, server] = args;
    if (!/^[A-Za-z0-9-]{1,80}$/.test(name || '') || !adapter)
        throw new Error('Expected local pipe name and verified D4 adapter path');
    const { ShinraGuideAdapter } = require(path.resolve(adapter));
    // Keep diagnostic output separate from the event stream.
    const write = process.stdout.write.bind(process.stdout);
    console.log = console.info = console.warn = () => {};
    let pipe;
    const publisher = overlayName ? require("../p73/publisher.cjs").createPublisher(overlayName, { dungeonMs }) : null;
    const counts = { actions: 0, announcements: 0, alerts: 0 };
    const host = await openGuideHost({ ShinraGuideAdapter, server,
        status: state => console.error(JSON.stringify({ type: "guide-status", ...state })),
        semantic: event => {
            if (event.type === "alert") counts.alerts++;
            if (publisher) { publisher.offer(event); return; }
            if (!write(JSON.stringify(event) + '\n')) pipe?.destroy(new Error('Semantic output saturated'));
        },
        onError: error => pipe?.destroy(error)
    });
    try {
        pipe = net.createConnection('\\\\.\\pipe\\' + name);
        pipe.once('connect', () => console.error(JSON.stringify({ type: 'guide-ready' })));
        await readPipe(pipe, {
            invalidate: host.invalidate,
            push(event) {
                if (event.type === 'S_ACTION_STAGE') counts.actions++;
                if (event.type === 'S_DUNGEON_EVENT_MESSAGE' || event.type === 'S_QUEST_BALLOON') counts.announcements++;
                host.push(event);
            }
        });
    } finally {
        pipe?.destroy();
        host.close();
        publisher?.close();
        if (cpu) {
            const elapsed = process.cpuUsage(cpu);
            console.error(JSON.stringify({ type: 'guide-metrics', cpuMs: (elapsed.user + elapsed.system) / 1000,
                heapBytes: process.memoryUsage().heapUsed, rssBytes: process.memoryUsage().rss,
                events: counts, pipe: publisher?.stats || null }));
        }
    }
}

main().catch(error => {
    console.error('Guide stream aborted: ' + error.name);
    process.exitCode = 1;
});

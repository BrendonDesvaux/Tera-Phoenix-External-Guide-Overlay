'use strict';
const { performance } = require('perf_hooks');
const native = { setTimeout, clearTimeout, setInterval, clearInterval };

function createClock(guide, semantic, { virtual, onError }) {
    let time = 0, wake = null;
    const pending = new Map();
    const now = () => virtual ? time : performance.now();

    function arm() {
        if (virtual) return;
        if (wake) native.clearTimeout(wake);
        wake = null;
        let earliest = Infinity;
        for (const task of pending.values()) earliest = Math.min(earliest, task.due);
        if (earliest !== Infinity) wake = native.setTimeout(() => {
            wake = null;
            try { advance(now()); } catch (error) { clear(); onError(error); }
        }, Math.max(1, earliest - now()));
    }

    function advance(to) {
        for (;;) {
            let first;
            for (const [handle, task] of pending)
                if (task.due <= to && (!first || task.due < first.task.due)) first = { handle, task };
            if (!first) break;
            const { handle, task } = first;
            if (task.interval) task.due = (virtual ? task.due : now()) + task.interval;
            else pending.delete(handle);
            if (virtual) time = task.at;
            withTimers(() => task.fn(...task.args));
            if (task.interval) task.at = task.due;
        }
        if (virtual) time = to;
        arm();
    }

    function add(fn, delay, interval, args) {
        const handle = {};
        const ms = Math.min(2147483647, Math.max(1, Number(delay) || 1));
        const due = now() + ms;
        pending.set(handle, { due, at: due, interval: interval ? ms : 0,
            fn: semantic ? semantic.timer(fn) : fn, args });
        arm();
        return handle;
    }

    const cancel = handle => { pending.delete(handle); arm(); };
    const cancelKind = repeating => {
        for (const [handle, task] of pending) if (Boolean(task.interval) === repeating) pending.delete(handle);
        arm();
    };
    const clear = () => { pending.clear(); arm(); };
    guide.setTimeout = (fn, delay, ...args) => add(fn, delay, false, args);
    guide.setInterval = (fn, delay, ...args) => add(fn, delay, true, args);
    guide.clearTimeout = guide.clearInterval = cancel;
    guide.clearAllTimeouts = () => cancelKind(false);
    guide.clearAllIntervals = () => cancelKind(true);

    // Some original scripts use bare timer calls. Limit redirection to the
    // synchronous Guide invocation and to callbacks already owned by this clock.
    function withTimers(fn) {
        const saved = {};
        for (const key of Object.keys(native)) { saved[key] = global[key]; global[key] = guide[key]; }
        try { return fn(); }
        finally { Object.assign(global, saved); }
    }

    return { get now() { return now(); }, get size() { return pending.size; },
        advance: virtual ? advance : () => advance(now()), clear, withTimers };
}

module.exports = { createClock };

const fs = require('fs');
const path = require('path');
const root = process.argv[2];

function edit(relative, transform) {
    const file = path.join(root, relative);
    const original = fs.readFileSync(file, 'utf8').replace(/\r\n/g, '\n');
    const changed = transform(original);
    if (changed === original) throw new Error('Unsupported upstream source: ' + relative);
    fs.writeFileSync(file, changed);
}

edit('mods/tera-guide/index.js', text =>
    text.replace('mod.require["tera-guide-core"].load(mod, {',
        'return mod.require["tera-guide-core"].load(mod, {'));

edit('mods/tera-guide-core/index.js', text =>
    text.replace(/\t\tmod\.destructor = \(\) => \{[\s\S]*?\n\t\t\};/, '\t\tthis.deps = deps;')
        .replace('\n}\n\nclass Loader', [
            '',
            '\tdestructor() {',
            '\t\tfor (const [name, component] of Object.entries(this.deps)) {',
            '\t\t\tif (name !== "mod" && typeof component.destructor === "function") component.destructor();',
            '\t\t}',
            '\t}',
            '}',
            '',
            'class Loader'
        ].join('\n')));

edit('mods/tera-guide-core/lib/core/events.js', text =>
    text.replace('this.__deps = deps;', 'this.__deps = deps;\n\t\tthis.__listeners = [];')
        .replace('game.on(event[event.length - 1], callback.bind(null, this.__deps));', [
            'const name = event[event.length - 1];',
            'const listener = callback.bind(null, this.__deps);',
            'game.on(name, listener);',
            'this.__listeners.push({ game, name, listener });'
        ].join('\n\t\t\t\t'))
        .replace('\n}\n\nmodule.exports', [
            '',
            '\tdestructor() {',
            '\t\tfor (const { game, name, listener } of this.__listeners) game.removeListener(name, listener);',
            '\t\tthis.__listeners.length = 0;',
            '\t}',
            '}',
            '',
            'module.exports'
        ].join('\n')));

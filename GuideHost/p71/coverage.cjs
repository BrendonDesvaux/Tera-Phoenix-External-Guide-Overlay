'use strict';
const fs = require('fs');
const path = require('path');
const root = path.join(__dirname, '..', 'mods');
const guides = path.join(root, 'tera-guide', 'guides');
const registry = fs.readFileSync(path.join(root, 'tera-guide-core', 'lib', 'core', 'hooks.js'), 'utf8');
const families = new Map();
for (const [, packet, keys] of registry.matchAll(/"(S_\w+)":\s*\{[^}]*?"keys":\s*(\[[^\]]+\])/g)) {
    for (const key of JSON.parse(keys)) {
        if (!families.has(key)) families.set(key, []);
        families.get(key).push(packet);
    }
}
const captured = new Set(['S_LOAD_TOPO', 'S_SPAWN_NPC', 'S_ACTION_STAGE']);

function inventory() {
    return fs.readdirSync(guides).filter(name => name.endsWith('.js')).sort().map(file => {
        const source = fs.readFileSync(path.join(guides, file), 'utf8');
        const direct = [...source.matchAll(/\bdispatch\.hook\(\s*(['"])([CS]_\w+)\1/g)].map(match => match[2]);
        const totalHooks = [...source.matchAll(/\bdispatch\.hook\(/g)].length;
        const keys = new Set([...source.matchAll(/['"]([a-z]+)-\d/g)].map(match => match[1]));
        const variants = [...new Set([...source.matchAll(/['"]\.\/(\d+_(?:asura|vanilla))['"]/g)].map(match => match[1]))];
        const inputs = new Set([...direct, ...[...keys].flatMap(key => families.get(key) || [])]);
        return { guide: path.basename(file, '.js'), variants, direct: [...new Set(direct)].sort(),
            unresolvedDirectHooks: totalHooks - direct.length,
            missingInputs: [...inputs].filter(packet => !captured.has(packet)).sort(),
            hostValidated: file === '9739.js' };
    });
}
if (require.main === module) console.log(JSON.stringify(inventory(), null, 2));
module.exports = { inventory };

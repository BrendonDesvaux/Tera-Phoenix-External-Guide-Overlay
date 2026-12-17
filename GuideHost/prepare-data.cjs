'use strict';

const fs = require('fs');
const [definitionsPath, opcodesPath] = process.argv.slice(2);
const definitions = JSON.parse(fs.readFileSync(definitionsPath, 'utf8'));
const opcodes = {};
for (const line of fs.readFileSync(opcodesPath, 'utf8').split(/\r?\n/)) {
    const match = /^([A-Z][A-Z0-9_]+)\s+(\d+)$/.exec(line.trim());
    if (match) opcodes[match[1]] = Number(match[2]);
}
for (const name of ['S_LOAD_TOPO', 'S_SPAWN_NPC', 'S_ACTION_STAGE', 'S_DUNGEON_EVENT_MESSAGE', 'S_QUEST_BALLOON']) {
    if (!Number.isInteger(opcodes[name])) throw new Error('Missing Phoenix opcode ' + name);
}
definitions.maps[376012] = opcodes;

// This local schema is used only for re-encoding already decoded NPC events.
definitions.protocol['S_SPAWN_NPC.11.def'] = Buffer.from([
    'uint64 gameId', 'vec3 loc', 'angle w', 'int32 relation',
    'uint32 templateId', 'uint16 huntingZoneId', 'bool villager',
    'int32 spawnType', 'uint64 replaceId', 'bool aggressive'
].join('\n')).toString('base64');
fs.writeFileSync(definitionsPath, JSON.stringify(definitions));

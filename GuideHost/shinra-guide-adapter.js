'use strict';

class ShinraGuideAdapter {
    constructor() {
        this.npcs = new Set();
    }

    clear() {
        this.npcs.clear();
    }

    convert(name, event) {
        const { X, Y, Z } = event.Position;
        const w = event.Heading.Raw;
        const loc = { x: X, y: Y, z: Z, w };
        if (name === 'S_SPAWN_NPC') {
            const gameId = event.Id;
            this.npcs.add(gameId);
            return { name, event: {
                gameId, loc, w, huntingZoneId: event.NpcArea, templateId: event.NpcId
            } };
        }
        if (name === 'S_ACTION_STAGE' && this.npcs.has(event.Entity)) {
            return { name, event: {
                gameId: event.Entity, loc, w, stage: event.Stage,
                skill: { id: event.SkillId, npc: true }
            } };
        }
        return null;
    }
}

module.exports = { ShinraGuideAdapter };

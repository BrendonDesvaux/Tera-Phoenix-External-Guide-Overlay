const assert=require('assert');
const {openGuideHost}=require('./p72/guide-host.cjs');
const {ShinraGuideAdapter}=require('./shinra-guide-adapter.js');
const {encode}=require('./p647/event-contract.cjs');
(async()=>{for(const reverse of [false,true]){
const alerts=[];const h=await openGuideHost({ShinraGuideAdapter,virtual:true,server:'Elinu',semantic:e=>{if(e.type==='alert')alerts.push(e.text)}});
let seq=0; const position={X:0,Y:0,Z:0}; const source='9007199254740993';
const send=(type,data)=>{const e={v:1,type,areaId:9935,zoneEpoch:1,sessionId:'fixture',seq:++seq,atMs:seq,...data};encode(e);h.push(e)};
try{send('S_LOAD_TOPO',{position,quick:false});
send('S_SPAWN_NPC',{gameId:source,npcArea:935,npcId:3000,position,headingRaw:0,npcFlags:{aggressive:true,villager:false,relation:0,spawnType:7}});
send('S_DUNGEON_EVENT_MESSAGE',{messageId:reverse?9935312:9935311});
send('S_DUNGEON_EVENT_MESSAGE',{messageId:9935303});
send('S_QUEST_BALLOON',{messageId:935303,source});
assert(alerts.includes(reverse?'Wave + In':'In + Wave'),JSON.stringify(alerts)); console.log('PASS',alerts);
}finally{h.close()}
}})().catch(e=>{console.error(e);process.exitCode=1});

// Run against a freshly exported SwingLab Web game with Node 22 or newer.
// This exercises the exported .NET WebAssembly runtime and Scripts.dll, without a graphics device.
import {strict as assert} from "node:assert";
import {readFileSync} from "node:fs";
import {pathToFileURL} from "node:url";
import {resolve} from "node:path";

const folder=process.argv[2];
if(!folder) throw Error("Usage: node tools/Test-WebControls.mjs <SwingLab Web directory>");
const file=name=>pathToFileURL(resolve(folder,name));
const {dotnet}=await import(file("_framework/dotnet.js"));
const runtime=await dotnet.create();
const {WebPlayer}=await runtime.getAssemblyExports("CuiGuang.WebPlayer.dll");
runtime.setModuleImports("gameData",await import(file("game-data.js")));
const archive=readFileSync(file("game.cgdata"));
assert(!archive.includes("Assets/") && !archive.includes("Scripts.dll") && !archive.includes("Game.cgs"));
archive[archive.length-1]^=1;
await assert.rejects(()=>WebPlayer.Prepare(new Uint8Array(archive)),/校验失败/);
archive[archive.length-1]^=1;
const settings=JSON.parse(await WebPlayer.Prepare(new Uint8Array(archive)));
assert.equal(settings.ApplicationIdentifier,"com.cuiguang.swinglab");
assert.equal(settings.VirtualStick,true);
assert.deepEqual(settings.Actions.map(a=>a.Name),["Jump","Attach","Release","Launch","Reset"]);

// Emulate the WKWebView message contract and verify a close/reopen without a real user profile.
const {openSaves}=await import(file("saves.js"));
let data="[]";
globalThis.window={webkit:{messageHandlers:{cuiguangSlots:{postMessage:async payload=>{
    if(payload) data=payload;
    return data;
}}}}};
globalThis.document={body:{dataset:{}}};
const initial=await openSaves(settings.ApplicationIdentifier);
initial.write("test","original",false);
initial.write("test","revised",true);
const reopened=await openSaves(settings.ApplicationIdentifier);
assert.equal(reopened.read("test"),"revised");
assert.equal(reopened.read("test.bak"),"original");
runtime.setModuleImports("saves",reopened);
assert.equal(WebPlayer.Start(),"摆荡工坊");

// Check standard pad slot identities, A / X, Y-axis inversion and trigger granularity.
const {gamepads,setupControls}=await import(file("controls.js"));
const physical={connected:true,index:2,mapping:"standard",axes:[0,-1,0,0],
    buttons:[{pressed:true},{},{pressed:true},{},{},{},{value:0},{value:.5}]};
Object.defineProperty(globalThis,"navigator",{value:{getGamepads:()=>[null,null,physical]}});
const raw=gamepads();
assert.equal(raw[26],1);
assert.equal(raw[28],0x50);
assert.equal(raw[32],127);
assert.equal(raw[38],128);
physical.connected=false;
assert(gamepads().every(b=>b===0));

// Drive the actual touch handlers. The virtual stick is displaced upwards, while a
// second pointer taps two jumps, attaches to the hook and launches towards the target.
const controls={replaceChildren:(...children)=>controls.children=children};
document.querySelector=()=>controls;
document.createElement=()=>({
    style:{setProperty(){}},dataset:{},children:[],
    getBoundingClientRect:()=>({left:0,top:0,width:100,height:100}),
    setPointerCapture(){},append(child){this.children.push(child);}
});
window.addEventListener=()=>{};
const held=new Map();
setupControls(settings,(id,value)=>held.set(id,value),id=>held.delete(id));
const [stick,buttons]=controls.children;
const tap={pointerId:2,preventDefault(){}};
const frame=()=>Buffer.from(WebPlayer.Frame(1/60,800,480,[...held.values()].join(" "),0,0,0,"",0,gamepads()));
const action=name=>buttons.children.find(child=>child.dataset.action===name);
for(let i=0;i<12;i++) frame();
action("Reset").onpointerdown(tap);
frame();
action("Reset").onlostpointercapture(tap);
frame();
stick.onpointerdown({pointerId:1,clientX:50,clientY:10,preventDefault(){}});
const events=new Map([[32,"Jump"],[81,"Jump"],[136,"Attach"],[161,"Launch"]]);
let attached=false, launched=false, won=false;
for(let tick=0;tick<300;tick++){
    if(tick===113) stick.onlostpointercapture({pointerId:1});
    const button=action(events.get(tick));
    if(button) button.onpointerdown(tap);
    const response=frame();
    if(button) button.onlostpointercapture(tap);
    attached ||= response.includes("摆荡工坊    /    03");
    launched ||= response.includes("飞向红白靶心");
    won ||= response.includes("着陆成功");
    if(won) break;
}
assert(attached && launched && won,"SwingLab did not complete the touch-only route.");
console.log("PASS WebAssembly SwingLab / encrypted package and tamper rejection / virtual stick / touch landing / gamepad mapping / save bridge");

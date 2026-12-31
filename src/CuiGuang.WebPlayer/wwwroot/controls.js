// Standard browser gamepads are packed into the same four slots as the desktop player.
const masks = [4096,8192,16384,32768,256,512,0,0,32,16,64,128,1,2,4,8];
const samples = new Uint8Array(4 * 13);
const view = new DataView(samples.buffer);
let stickX=0, stickY=0;
function axis(n){return Math.round(Math.max(-1,Math.min(1,n||0))*32767);}
export function gamepads(){
    samples.fill(0);
    if(document.hidden) return samples;
    let devices;
    try { devices=navigator.getGamepads?.() || []; }
    catch { devices=[]; } // Embedded pages may lack the gamepad permission.
    for(const pad of devices){
        if(!pad?.connected || pad.mapping!=="standard" || pad.index>=4) continue;
        const base=pad.index*13;
        samples[base]=1;
        let pressed=0;
        for(let i=0;i<masks.length;i++) if(pad.buttons[i]?.pressed) pressed|=masks[i];
        view.setUint16(base+1,pressed,true);
        for(let i=0;i<4;i++) view.setInt16(base+3+2*i,axis(pad.axes[i])*(i%2?-1:1),true);
        samples[base+11]=Math.round(255*(pad.buttons[6]?.value||0));
        samples[base+12]=Math.round(255*(pad.buttons[7]?.value||0));
    }
    if(stickX || stickY){
        let base=0;
        while(base<39 && samples[base]) base+=13;
        samples[base]=1;
        view.setInt16(base+3,axis(stickX),true);
        view.setInt16(base+5,axis(-stickY),true);
    }
    return samples;
}

export function setupControls(options,down,release){
    const controls=document.querySelector("#controls");
    function button(parent,name,caption){
        const el=document.createElement("button");
        el.type="button";
        el.dataset.action=name;
        el.textContent=caption;
        if(caption.length>4) el.style.fontSize="10px";
        el.onpointerdown=e=>{
            e.preventDefault();
            el.setPointerCapture(e.pointerId);
            down("touch"+e.pointerId,"$touch/"+name);
        };
        el.onlostpointercapture=e=>release("touch"+e.pointerId);
        parent.append(el);
    }
    const movement=document.createElement("div");
    if(options.VirtualStick){
        movement.id="stick";
        const thumb=document.createElement("span");
        movement.append(thumb);
        let pointer=null;
        const reset=()=>{
            pointer=null;
            stickX=stickY=0;
            thumb.style.transform="";
        };
        const move=e=>{
            if(e.pointerId!==pointer) return;
            const box=movement.getBoundingClientRect(), radius=box.width*.32;
            const dx=e.clientX-box.left-box.width/2,dy=e.clientY-box.top-box.height/2;
            const length=Math.max(radius,Math.hypot(dx,dy));
            stickX=dx/length;
            stickY=dy/length;
            thumb.style.transform="translate("+stickX*radius+"px,"+stickY*radius+"px)";
        };
        movement.onpointerdown=e=>{
            if(pointer!==null) return;
            e.preventDefault();
            pointer=e.pointerId;
            movement.setPointerCapture(pointer);
            move(e);
        };
        movement.onpointermove=move;
        movement.onlostpointercapture=e=>{if(e.pointerId===pointer) reset();};
        window.addEventListener("blur",reset);
    }else{
        movement.id="dpad";
        for(const [name,label] of [["MoveForward","↑"],["MoveLeft","←"],["MoveBack","↓"],["MoveRight","→"]])
            button(movement,name,label);
    }
    const actions=document.createElement("div");
    actions.id="actions";
    actions.style.setProperty("--columns",Math.min(3,Math.ceil(Math.sqrt(options.Actions.length))));
    for(const action of options.Actions) button(actions,action.Name,action.Touch);
    controls.replaceChildren(movement,actions);
}

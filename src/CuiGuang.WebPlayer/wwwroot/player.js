import {gamepads,setupControls} from "./controls.js";
import {openSaves} from "./saves.js";
const scene = document.querySelector("#scene"), hud = document.querySelector("#hud");
const state = document.querySelector("#state"), ctx = hud.getContext("2d");
const gl = scene.getContext("webgl2", {alpha:false, antialias:true});
const held = new Map(), pressed = new Set();
let x=0, y=0, wheel=0, wheelX=0, input="", lock=false;
const names = {Enter:"Return", Backspace:"Back", ShiftLeft:"LeftShift", ShiftRight:"RightShift",
    AltLeft:"LeftAlt", AltRight:"RightAlt", ControlLeft:"LeftCtrl", ControlRight:"RightCtrl"};
function key(code) {return names[code] || code.replace(/^Key|^Arrow/,"").replace(/^Digit/,"D");}
function down(id,value){held.set(id,value);pressed.add(value);}
window.addEventListener("keydown", e=>{
    if (!e.metaKey && !e.ctrlKey && !e.isComposing) {
        if (e.key.length===1) input+=e.key;
        if (/^(Arrow|Space|Tab)/.test(e.code)) e.preventDefault();
    }
    down(e.code,key(e.code));
});
window.addEventListener("keyup", e=>held.delete(e.code));
window.addEventListener("compositionend",e=>input+=e.data);
window.addEventListener("blur",()=>{held.clear();pressed.clear();input="";wheel=wheelX=0;});
function move(e) {
    if(document.pointerLockElement===scene) { x+=e.movementX; y+=e.movementY; }
    else { x=e.clientX; y=e.clientY; }
}
const mouse=["Mouse0","Mouse2","Mouse1"];
scene.addEventListener("pointermove",move);
scene.addEventListener("pointerdown",e=>{
    move(e); scene.setPointerCapture(e.pointerId);
    if (mouse[e.button]) down("p"+e.pointerId+":"+e.button,mouse[e.button]);
    if (lock && !document.pointerLockElement) scene.requestPointerLock?.();
});
window.addEventListener("pointerup",e=>held.delete("p"+e.pointerId+":"+e.button));
window.addEventListener("pointercancel",e=>{
    for(const k of held.keys()) if(k.startsWith("p"+e.pointerId+":"))held.delete(k);
});
scene.addEventListener("contextmenu",e=>e.preventDefault());
scene.addEventListener("wheel",e=>{
    e.preventDefault();
    if(document.pointerLockElement!==scene) move(e);
    const unit=e.deltaMode===0?100:e.deltaMode===1?3:1;
    wheel-=e.deltaY/unit;
    wheelX+=e.deltaX/unit;
},{passive:false});

function renderer(){
    if(!gl) throw Error("请启用 WebGL 2。");
    const prog=gl.createProgram();
    function shader(stage,source) {
        const sh=gl.createShader(stage);
        gl.shaderSource(sh,source); gl.compileShader(sh);
        if(!gl.getShaderParameter(sh,gl.COMPILE_STATUS)) throw Error(gl.getShaderInfoLog(sh));
        gl.attachShader(prog,sh);
    }
    shader(gl.VERTEX_SHADER,`#version 300 es
        layout(location=0) in vec3 pos;
        layout(location=1) in vec3 normal;
        layout(location=2) in vec4 color;
        layout(location=3) in vec2 uv;
        uniform mat4 viewProjection,world;
        uniform vec4 tint,uvTransform;
        uniform float emission;
        out vec4 shade; out vec2 tex;
        void main(){
            gl_Position=viewProjection*world*vec4(pos,1.);
            gl_Position.z=gl_Position.z*2.-gl_Position.w;
            vec3 n=normalize(transpose(inverse(mat3(world)))*normal);
            float brightness=emission<0.?1.:.32+max(0.,dot(n,normalize(vec3(.5,1.,.45))))*.8+emission;
            shade=color*tint; shade.rgb*=brightness;
            tex=uv*uvTransform.xy+uvTransform.zw;
        }`);
    shader(gl.FRAGMENT_SHADER,`#version 300 es
        precision highp float;
        in vec4 shade; in vec2 tex;
        uniform sampler2D albedo;
        uniform bool useTexture;
        out vec4 frag;
        void main(){
            vec4 surface=useTexture?texture(albedo,tex):vec4(1.);
            frag=surface*vec4(pow(max(shade.rgb,vec3(0.)),vec3(.454545)),shade.a);
            if(frag.a<.01)discard;
        }`);
    gl.linkProgram(prog);
    if(!gl.getProgramParameter(prog,gl.LINK_STATUS)) throw Error(gl.getProgramInfoLog(prog));
    gl.useProgram(prog);gl.enable(gl.DEPTH_TEST);gl.depthFunc(gl.LEQUAL);
    gl.enable(gl.BLEND);gl.blendFunc(gl.SRC_ALPHA,gl.ONE_MINUS_SRC_ALPHA);
    const uniform = name=>gl.getUniformLocation(prog,name);
    const vp=uniform("viewProjection"),world=uniform("world"),tint=uniform("tint"),uv=uniform("uvTransform");
    const emission=uniform("emission"),use=uniform("useTexture");
    const objects=new Map(), live=new Set(), decoder=new TextDecoder();
    const stage=document.createElement("canvas"), raster=stage.getContext("2d");
    const playing=new Map(), gains=[1,1,1,1];
    return bytes=>{
        const data=new DataView(bytes.buffer,bytes.byteOffset,bytes.byteLength);
        let i=0;
        function integer(){const n=data.getInt32(i,true);i+=4;return n;}
        function number(){const n=data.getFloat32(i,true);i+=4;return n;}
        function vec(n){const a=new Float32Array(n); for(let j=0;j<n;j++)a[j]=number();return a;}
        function take(n){const v=bytes.subarray(i,i+n);i+=n;return v;}
        const blob=()=>take(integer()), text=()=>decoder.decode(blob());
        live.clear();
        gl.viewport(0,0,scene.width,scene.height);
        gl.uniformMatrix4fv(vp,false,vec(16));
        gl.clearColor(...vec(4)); gl.clear(gl.COLOR_BUFFER_BIT|gl.DEPTH_BUFFER_BIT);
        ctx.clearRect(0,0,hud.width,hud.height);
        lock=!!integer();
        if(!lock && document.pointerLockElement===scene)document.exitPointerLock();
        for(let cmd=integer();cmd!==0;cmd=integer()){
            if(cmd===1){
                let id=integer();
                if(id<0){
                    id=-id;
                    const vertices=integer(), count=integer();
                    const vao=gl.createVertexArray(), vb=gl.createBuffer(), ib=gl.createBuffer();
                    gl.bindVertexArray(vao);gl.bindBuffer(gl.ARRAY_BUFFER,vb);
                    gl.bufferData(gl.ARRAY_BUFFER,take(vertices*48),gl.STATIC_DRAW);
                    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER,ib);
                    gl.bufferData(gl.ELEMENT_ARRAY_BUFFER,take(count*4),gl.STATIC_DRAW);
                    [3,3,4,2].forEach((size,idx)=>{
                        gl.enableVertexAttribArray(idx);
                        gl.vertexAttribPointer(idx,size,gl.FLOAT,false,48,[0,12,24,40][idx]);
                    });
                    objects.set(id,{vao,count,vb,ib});
                }
                live.add(id);
                const mesh=objects.get(id);
                gl.bindVertexArray(mesh.vao);
                let tid=integer();
                if(tid<0){
                    tid=-tid;
                    const w=integer(),h=integer(),pixels=blob(), texture=gl.createTexture();
                    gl.bindTexture(gl.TEXTURE_2D,texture);
                    gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,gl.LINEAR);
                    if(w>0){
                        for(let p=0;p<pixels.length;p+=4){let b=pixels[p];pixels[p]=pixels[p+2];pixels[p+2]=b;}
                        gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,w,h,0,gl.RGBA,gl.UNSIGNED_BYTE,pixels);
                    } else {
                        gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,1,1,0,gl.RGBA,gl.UNSIGNED_BYTE,new Uint8Array(4));
                        createImageBitmap(new Blob([pixels])).then(image=>{
                            if(objects.has(tid)){
                                gl.bindTexture(gl.TEXTURE_2D,texture);
                                gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,gl.RGBA,gl.UNSIGNED_BYTE,image);
                            }
                            image.close();
                        }).catch(console.error);
                    }
                    objects.set(tid,{texture});
                }
                if(tid){live.add(tid);gl.bindTexture(gl.TEXTURE_2D,objects.get(tid).texture);}
                gl.uniform1i(use,tid!==0);gl.uniformMatrix4fv(world,false,vec(16));
                gl.uniform4fv(tint,vec(4));gl.uniform4fv(uv,vec(4));gl.uniform1f(emission,number());
                gl.drawElements(gl.TRIANGLES,mesh.count,gl.UNSIGNED_INT,0);
            }else if(cmd===2){
                const w=integer(),h=integer(),pixels=take(w*h*4);
                stage.width=w;stage.height=h;
                const image=raster.createImageData(w,h);
                for(let p=0;p<pixels.length;p+=4){
                    image.data[p]=pixels[p+2];image.data[p+1]=pixels[p+1];image.data[p+2]=pixels[p];image.data[p+3]=255;
                }
                raster.putImageData(image,0,0);
                ctx.imageSmoothingEnabled=false;ctx.drawImage(stage,0,0,hud.width,hud.height);
            }else if(cmd===3){
                const [a,b,r,alpha]=vec(4);
                ctx.globalAlpha=alpha;ctx.fillStyle=text();ctx.beginPath();ctx.arc(a,b,r,0,Math.PI*2);ctx.fill();ctx.globalAlpha=1;
            }else if(cmd===4){
                const [a,b,w,h]=vec(4),size=number(),flags=integer(),button=flags&1;
                if(flags&2){
                    const [left,top,right,bottom]=vec(4);
                    ctx.save();ctx.beginPath();ctx.rect(left,top,right-left,bottom-top);ctx.clip();
                }
                const color=text(),label=text();
                if(button){ctx.fillStyle="#142736dd";ctx.fillRect(a,b,w,h);}
                if(flags&4){
                    ctx.fillStyle=color.length===9?"#"+color.slice(3)+color.slice(1,3):color;
                    ctx.fillRect(a,b,w,h);
                }
                ctx.fillStyle=color;ctx.font=size+"px system-ui";ctx.textBaseline="middle";
                ctx.textAlign=button?"center":"left";
                ctx.fillText(label,button?a+w/2:a,b+h/2);
                if(flags&2)ctx.restore();
            }else if(cmd===5){
                const id=integer(),bus=integer(),volume=number(),loop=integer();
                const clip=new Audio(URL.createObjectURL(new Blob([blob()])));
                const retry=()=>{if(playing.has(id)) clip.play().catch(close);};
                const close=()=>{
                    if(!playing.delete(id)) return;
                    window.removeEventListener("pointerdown",retry);
                    clip.pause();
                    URL.revokeObjectURL(clip.src);
                };
                const mix=()=>{clip.volume=Math.min(1,Math.max(0,volume*gains[bus]));};
                playing.set(id,{close,mix});clip.loop=!!loop;mix();
                clip.onended=close;clip.onerror=close;
                clip.play().catch(()=>{if(playing.has(id))window.addEventListener("pointerdown",retry,{once:true});});
            }else if(cmd===6){
                playing.get(integer())?.close();
            }else if(cmd===7){
                for(const voice of playing.values()) voice.close();
            }else if(cmd===8){
                for(let j=0;j<3;j++) gains[j]=number();
                for(const voice of playing.values()) voice.mix();
            }else throw Error("无效的绘图指令 "+cmd);
        }
        for(const [id,item] of objects) if(!live.has(id)){
            if(item.texture)gl.deleteTexture(item.texture);
            else{gl.deleteVertexArray(item.vao);gl.deleteBuffer(item.vb);gl.deleteBuffer(item.ib);}
            objects.delete(id);
        }
    };
}
function fail(error){
    state.hidden=false;
    state.textContent="运行失败\n"+(error.stack||error);
    document.body.dataset.status="error";
    console.error(error);
}
async function boot(){
    const draw=renderer();
    const {dotnet}=await import("./_framework/dotnet.js");
    const runtime=await dotnet.create();
    const {WebPlayer}=await runtime.getAssemblyExports("CuiGuang.WebPlayer.dll");
    const archive=await fetch("game.zip");
    if(!archive.ok) throw Error("找不到游戏数据");
    const options=JSON.parse(WebPlayer.Prepare(new Uint8Array(await archive.arrayBuffer())));
    runtime.setModuleImports("saves",await openSaves(options.ApplicationIdentifier));
    setupControls(options,down,id=>held.delete(id));
    document.title=WebPlayer.Start();
    let last=performance.now(),frames=0;
    function tick(now){
        try{
            if(scene.width!==innerWidth || scene.height!==innerHeight){
                scene.width=hud.width=innerWidth;scene.height=hud.height=innerHeight;
            }
            for(const value of held.values())pressed.add(value);
            draw(WebPlayer.Frame(Math.min(.1,(now-last)/1000),scene.width,scene.height,[...pressed].join(" "),x,y,wheel,input,wheelX,gamepads()));
            last=now;pressed.clear();wheel=wheelX=0;input="";
            if(++frames===2){state.hidden=true;document.body.dataset.status="running";}
            requestAnimationFrame(tick);
        }catch(e){fail(e);}
    }
    requestAnimationFrame(tick);
}
boot().catch(fail);

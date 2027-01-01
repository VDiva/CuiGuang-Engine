// One instanced draw per ordered particle output. The pass reads scene depth
// through the fixed-function depth test without writing over opaque geometry.
export function createParticlePass(gl) {
    const program=gl.createProgram();
    function shader(stage,source) {
        const sh=gl.createShader(stage);
        gl.shaderSource(sh,source);gl.compileShader(sh);
        if(!gl.getShaderParameter(sh,gl.COMPILE_STATUS))throw Error(gl.getShaderInfoLog(sh));
        gl.attachShader(program,sh);gl.deleteShader(sh);
    }
    shader(gl.VERTEX_SHADER,`#version 300 es
        precision highp float;
        layout(location=0) in vec4 head;
        layout(location=1) in vec4 tint;
        layout(location=2) in vec4 tail;
        layout(location=3) in vec4 state;
        layout(location=4) in vec3 vertex;
        uniform vec4 detail;
        uniform vec3 geometry;
        out vec3 meshPosition;
        uniform mat4 vp;
        uniform int style;
        uniform vec2 pixel;
        uniform vec4 atlas;
        uniform vec3 axisX,axisZ;
        out vec2 uv;
        flat out vec4 shade,life;
        flat out vec2 lineData;
        const vec2 corners[6]=vec2[6](vec2(-1,-1),vec2(1,-1),vec2(-1,1),vec2(1,-1),vec2(1,1),vec2(-1,1));
        const vec3 rim[4]=vec3[4](vec3(1,0,0),vec3(0,0,1),vec3(-1,0,0),vec3(0,0,-1));
        void main(){
            int id=gl_VertexID;
            vec2 c=corners[id%6];
            uv=c;shade=tint;life=state;lineData=vec2(0.);
            vec4 pos=vp*vec4(head.xyz,1.);
            if(head.w<=0. || tint.a<=0.){gl_Position=vec4(0,0,-2,1);return;}
            meshPosition=vec3(0.);
            if(style==14){
                pos=vec4(c,0,1);
            }else if(style==10){
                int side=(id/3)%4;
                vec3 a=rim[side],b=rim[(side+1)%4],pole=vec3(0,id<12?1.55:-1.55,0);
                vec3 local=id%3==0?pole:(id%3==1?a:b);
                float turn=state.x*geometry.x+state.w;
                if(geometry.z>0.)local=vertex;
                mat2 spin=mat2(cos(turn),sin(turn),-sin(turn),cos(turn));
                vec3 n=normalize(cross(b-pole,a-pole))*(id<12?1.:-1.);
                n.xz=spin*n.xz;local.xz=spin*local.xz;
                meshPosition=local;
                if(geometry.z>0.)uv=vec2(vertex.x,-vertex.y);
                else{
                    shade.rgb*=.46+.92*max(0.,dot(n,normalize(vec3(-.5,.7,.45))));
                    uv=vec2(id%3==0?0.:(id%3==1?-1.:1.),-local.y/1.55);
                }
                pos=vp*vec4(head.xyz+local*head.w,1.);
            }else if(style==4 || style==5){
                float angle=geometry.x*state.x;
                if(style==4)c=mat2(cos(angle),sin(angle),-sin(angle),cos(angle))*c;
                pos=vp*vec4(head.xyz+head.w*(axisX*c.x+axisZ*c.y),1.);
            }else if(tail.w>0. || style==3){
                vec4 endPos=vp*vec4(tail.xyz,1.);
                if(pos.z<0. && endPos.z<0.){gl_Position=vec4(0,0,-2,1);return;}
                if(pos.z<0.)pos=mix(pos,endPos,pos.z/(pos.z-endPos.z));
                if(endPos.z<0.)endPos=mix(endPos,pos,endPos.z/(endPos.z-pos.z));
                vec3 p=pos.xyz/max(.0001,pos.w),q=endPos.xyz/max(.0001,endPos.w);
                vec2 diff=(p.xy-q.xy)/pixel;
                float len=length(diff),r=max(.5,.5*atlas.z*head.w/(pixel.y*max(.0001,pos.w)));
                vec2 axis=len>.0001?diff/len:vec2(1,0);
                float jitter=style==8?min(24.,len*.16):0.;
                lineData=vec2(len,r);
                float bound=r*max(1.,detail.x)+.5;
                uv=c*vec2(bound,bound+jitter);
                if(c.x>0.)uv.x+=len;
                pos=vec4(q.xy+(axis*uv.x+vec2(-axis.y,axis.x)*uv.y)*pixel,c.x>0.?p.z:q.z,1.);
            }else{
                if(pos.w<=.01){gl_Position=vec4(0,0,-2,1);return;}
                float radius=style<0?head.w*clamp(2./(1500.*pixel.x),.4,1.8):head.w*atlas.z/(pos.w*pixel.y);
                if(style==7 && atlas.w==0.)radius*=2.;
                pos.xy+=c*max(.5,radius)*pixel*pos.w;
            }
            pos.z=pos.z*2.-pos.w;
            gl_Position=pos;
        }`);
    shader(gl.FRAGMENT_SHADER,`#version 300 es
        precision highp float;
        precision highp int;
        in vec2 uv;
        flat in vec4 shade,life;
        flat in vec2 lineData;
        in vec3 meshPosition;
        uniform vec4 detail;
        uniform vec3 geometry;
        uniform vec4 atlas;
        uniform vec2 pixel;
        uniform int style;
        uniform sampler2D image;
        out vec4 frag;
        float hash(vec2 p){
            vec3 h=fract(p.xyx*vec3(.1031,.1030,.0973));
            h+=dot(h,h.yzx+33.33);
            return fract((h.x+h.y)*h.z);
        }
        void main(){
            vec3 rgb=shade.rgb;
            float opacity=shade.a;
            vec2 tex=uv;
            float d=length(uv),aa=max(.001,fwidth(d));
            if(lineData.y>0.){
                float along=clamp(uv.x,0.,lineData.x), t=along/max(.0001,lineData.x),off=uv.y;
                if(style==8){
                    vec2 cell=vec2(floor(t*9.),floor(life.x*17.)+life.w*37.);
                    float jitter=mix(hash(cell),hash(cell+vec2(1,0)),fract(t*9.))*2.-1.;
                    off-=jitter*min(24.,lineData.x*.16)*sin(t*3.14159);
                    rgb+=.55*max(0.,1.-abs(off)/max(.6,lineData.y*.5));
                }
                float dist=length(vec2(uv.x-along,off)),radius=lineData.y*mix(detail.x,1.,t);
                opacity*=clamp(radius+.5-dist,0.,1.);
                if(style==11){
                    float r=dist/max(1.,radius);
                    opacity*=1.-smoothstep(.15,1.,r);
                    rgb+=.85*(1.-smoothstep(.02,.42,r));
                }
                float u=detail.y==1. && detail.z==0.?t:fract(t*detail.y+geometry.y*detail.z);
                tex=vec2(u*2.-1.,off/max(.01,radius));
            }else if(style==10 && geometry.z>0.){
                vec3 n=normalize(cross(dFdx(meshPosition),dFdy(meshPosition)));
                rgb*=.46+.92*max(0.,dot(n,normalize(vec3(-.5,.7,.45))));
            }else if(style==14){
                if(atlas.w==0.)opacity*=smoothstep(.14,1.,d)*(.55+.35*cos(6.*life.x));
            }else if(style==12){
                float h=sqrt(max(0.,1.-d*d)),stepSize=h*.25,tau=0.;
                for(int j=0;j<8;j++){
                    vec3 p=vec3(uv,(float(j)+.5)*stepSize-h);
                    vec3 q=p*5.+vec3(life.w,life.x,life.x*.45);
                    float noise=.5+.34*sin(q.x+sin(q.y))*sin(q.z+cos(q.x))+.16*cos(q.y*2.+q.z);
                    tau+=max(0.,1.-dot(p,p))*noise*stepSize;
                }
                opacity*=1.-exp(-tau*detail.w);
                rgb*=(.9-.3*uv.y)*exp(-.4*tau);
            }else if(style==13){
                vec3 n=vec3(uv,sqrt(max(0.,1.-d*d)));
                float spec=pow(max(0.,dot(n,normalize(vec3(-.4,.55,1.)))),36.);
                rgb=rgb*(.5+.5*n.z)+.6*spec+.32*pow(1.-n.z,3.);
                opacity*=1.-exp(-2.*n.z*detail.w);
            }else if(atlas.w==0. && style!=10){
                float mask=clamp((1.-d)/aa,0.,1.);
                if(style==0 || style==1){
                    float halo=1.-smoothstep(.04,1.,d);
                    mask*=style==0?min(1.,.55*halo+.8*(1.-smoothstep(.03,.43,d))):halo;
                }else if(style==4 || style==5){
                    float ring=min(abs(d-.96),abs(d-.82));
                    mask=1.-smoothstep(.008,.008+aa,ring);
                    if(style==4){
                        float angle=atan(uv.y,uv.x+.000001);
                        float tick=abs(fract(angle*3.819719+.5)-.5);
                        float tri=abs(fract(angle*.477465+.5)-.5)*2.094395;
                        float star=min(abs(d*cos(tri)-.393),abs(d*cos(1.047198-tri)-.393));
                        mask=max(mask,1.-smoothstep(.007,.007+aa,star));
                        if(d>.84 && d<.95 && tick<.06)mask=1.;
                    }
                }else if(style==6){
                    vec2 cell=round(uv*14.);
                    float density=hash(cell)*.46+(.5-cell.y/28.)*.54;
                    if(abs(cell.x)+abs(cell.y)>14. || density<life.y)discard;
                    if(density-life.y<.08)rgb=vec3(1.,.96,.85);
                }else if(style==7){
                    vec2 arms=1.-smoothstep(vec2(0.),vec2(aa*1.2),abs(uv));
                    mask*=min(1.,max(arms.x,arms.y)+.52*(1.-smoothstep(0.,1.,d)));
                }else if(style==9){
                    vec2 offset=uv*(1.-d)*(.5+.5*sin(18.*d-7.*life.x))*36.;
                    rgb=texture(image,(gl_FragCoord.xy+offset)*pixel*.5).rgb;
                    mask*=1.-smoothstep(.7,1.,d);
                }
                opacity*=mask;
            }
            if(atlas.w>0.){
                vec2 tile=vec2(mod(life.z,atlas.x),floor(life.z/atlas.x));
                vec2 padding=min(.5/vec2(textureSize(image,0)),.5/atlas.xy);
                vec2 st=(tile+vec2(tex.x*.5+.5,.5-tex.y*.5))/atlas.xy;
                vec4 sampleColor=texture(image,clamp(st,tile/atlas.xy+padding,(tile+1.)/atlas.xy-padding));
                rgb*=sampleColor.rgb;
                opacity*=sampleColor.a;
            }
            frag=vec4(rgb*opacity,opacity);
        }`);
    gl.linkProgram(program);
    if(!gl.getProgramParameter(program,gl.LINK_STATUS))throw Error(gl.getProgramInfoLog(program));
    const uniform=name=>gl.getUniformLocation(program,name);
    const vp=uniform("vp"),style=uniform("style"),pixel=uniform("pixel"),atlas=uniform("atlas");
    const axisX=uniform("axisX"),axisZ=uniform("axisZ");
    const detail=uniform("detail"),geometry=uniform("geometry"),meshBuffer=gl.createBuffer();
    const vao=gl.createVertexArray(),buffer=gl.createBuffer();
    gl.bindVertexArray(vao);gl.bindBuffer(gl.ARRAY_BUFFER,buffer);
    for(let i=0;i<4;i++){
        gl.enableVertexAttribArray(i);
        gl.vertexAttribPointer(i,4,gl.FLOAT,false,64,i*16);
        gl.vertexAttribDivisor(i,1);
    }
    const background=gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D,background);
    gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_S,gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_T,gl.CLAMP_TO_EDGE);
    gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,1,1,0,gl.RGBA,gl.UNSIGNED_BYTE,new Uint8Array(4));
    return (camera,kind,blend,grid,x,z,texture,count,data,settings=[1,1,0,1.5],clock=[2.3,0],mesh=null)=>{
        gl.useProgram(program);gl.bindVertexArray(vao);
        gl.bindBuffer(gl.ARRAY_BUFFER,buffer);gl.bufferData(gl.ARRAY_BUFFER,data,gl.STREAM_DRAW);
        gl.uniformMatrix4fv(vp,false,camera);gl.uniform1i(style,kind);
        gl.uniform2f(pixel,2/gl.drawingBufferWidth,2/gl.drawingBufferHeight);
        grid[3]=texture?1:0;
        gl.uniform4fv(atlas,grid);gl.uniform3fv(axisX,x);gl.uniform3fv(axisZ,z);
        gl.uniform4fv(detail,settings);gl.uniform3f(geometry,clock[0],clock[1],mesh?1:0);
        if(mesh){
            gl.bindBuffer(gl.ARRAY_BUFFER,meshBuffer);gl.bufferData(gl.ARRAY_BUFFER,mesh,gl.STREAM_DRAW);
            gl.enableVertexAttribArray(4);gl.vertexAttribPointer(4,3,gl.FLOAT,false,12,0);
        }else gl.disableVertexAttribArray(4);
        gl.bindTexture(gl.TEXTURE_2D,texture||background);
        if(kind===9 && !texture)
            gl.copyTexImage2D(gl.TEXTURE_2D,0,gl.RGB,0,0,gl.drawingBufferWidth,gl.drawingBufferHeight,0);
        gl.blendFunc(blend===2?gl.DST_COLOR:gl.ONE,blend===1?gl.ONE:gl.ONE_MINUS_SRC_ALPHA);
        gl.depthMask(false);
        gl.drawArraysInstanced(gl.TRIANGLES,0,mesh?mesh.length/3:kind===10?24:6,count);
        gl.depthMask(true);
        gl.blendFunc(gl.SRC_ALPHA,gl.ONE_MINUS_SRC_ALPHA);
    };
}

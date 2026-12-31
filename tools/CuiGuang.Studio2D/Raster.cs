using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CuiGuang.Studio2D;

// Everything except the editor chrome is drawn in integer world pixels.
internal sealed class Raster
{
    internal int W { get; private set; }
    internal int H { get; private set; }
    internal int[] Pixels { get; private set; } = [];
    internal WriteableBitmap Image { get; private set; } = null!;
    readonly List<(int x, int y, int radius, int color)> lights = [];
    internal int OriginX, OriginY;
    const int Ink=0x191831;

    internal void Resize(int w, int h)
    {
        if (W==w && H==h) return;
        W=w; H=h;
        Pixels = new int[w*h];
        Image = new WriteableBitmap(w,h,96,96,PixelFormats.Bgr32,null);
    }

    void Present() => Image.WritePixels(new Int32Rect(0,0,W,H),Pixels,W*4,0);

    static int Blend(int a,int b,int weight)
    {
        int inverse=256-weight;
        return (int)((((uint)(a&0xff00ff)*inverse+(uint)(b&0xff00ff)*weight)>>8)&0xff00ff)
            | ((((a&0xff00)*inverse+(b&0xff00)*weight)>>8)&0xff00);
    }

    void Dot(int x, int y, int c)
    {
        if((uint)x<W && (uint)y<H) Pixels[y*W+x] = c;
    }

    void Box(int x,int y,int w,int h,int c)
    {
        int x0=Math.Max(0,x), count=Math.Min(W,x+w)-x0;
        if(count<=0) return;
        for(int row=Math.Max(y,0);row<Math.Min(H,y+h);row++)
            Array.Fill(Pixels,c,row*W+x0,count);
    }

    void Segment(int x,int y,int xx,int yy,int c,int width=1)
    {
        int n=Math.Max(1,Math.Max(Math.Abs(xx-x),Math.Abs(yy-y)));
        for(int i=0;i<=n;i++)
            Box(x+(xx-x)*i/n-width/2,y+(yy-y)*i/n-width/2,width,width,c);
    }

    void Disc(int x,int y,int radius,int c)
    {
        for(int dy=-radius;dy<=radius;dy++)
        {
            int dx=(int)Math.Sqrt(radius*radius-dy*dy);
            Box(x-dx,y+dy,2*dx+1,1,c);
        }
    }

    void Sprite(Picture p,int x,int bottom,int size,bool flip=false)
    {
        float ratio=Math.Min(1f, (float)size/Math.Max(p.Width,p.Height));
        int w=Math.Max(1,(int)Math.Round(p.Width*ratio)), h=Math.Max(1,(int)Math.Round(p.Height*ratio));
        x-=w/2;
        for(int j=0;j<h;j++)
        {
            int y=bottom-h+j;
            if((uint)y>=H) continue;
            for(int i=0;i<w;i++)
            {
                int xx=x+i;
                if((uint)xx>=W) continue;
                int color=p.Pixels[j*p.Height/h*p.Width+(flip ? w-1-i : i)*p.Width/w];
                int alpha=color>>>24;
                if(alpha==255) Pixels[y*W+xx]=color&0xffffff;
                else if(alpha>0) Pixels[y*W+xx]=Blend(Pixels[y*W+xx],color,alpha+1);
            }
        }
    }

    static int Noise(int n)
    {
        uint k=(uint)n;
        k=(k^(k>>16))*0x7feb352d;
        k=(k^(k>>15))*0x846ca68b;
        return (int)((k^(k>>16))&0x7fffffff);
    }

    void Sky(bool parallax, double time)
    {
        for(int i=0;i<H;i++)
        {
            int y=i+OriginY;
            int c=y<146 ? Blend(0x101938,0x60579b,Math.Clamp(y*256/146,0,256)) :
                Blend(0x60579b,0xf2998f, Math.Clamp((y-146)*256/76,0,256));
            Array.Fill(Pixels,c,W*i,W);
        }

        int far=parallax ? OriginX/10 : 0;
        for(int i=0;i<230;i++)
        {
            int x=Noise(i+127)%1060-far,y=Noise(i+1621)%146-OriginY;
            Dot(x,y,i%5==0 ? 0xffe5b5 : 0x9a9bda);
            if(i%17==0)
            {
                Segment(x-1,y,x+1,y,0xf5bfa2);
                Segment(x,y-2,x,y+2,0xe2e3ff);
                Dot(x,y,0xffffff);
            }
        }
        int moonX=232-far, moonY=79-OriginY;
        Disc(moonX,moonY,20,0x9e86b6);
        Disc(moonX,moonY,17,0xffddaa);
        Disc(moonX+3,moonY-2,13,0xffebbc);
        for(int i=0;i<23;i++)
        {
            int x=(int)((Noise(i+54)%1060+time*1.2)%1060)-far-20;
            int y=96+Noise(i+321)%52-OriginY;
            Box(x,y,34,1,0xbb85a6);
            Box(x+5,y-2,19,2,0x956ea8);
            Box(x+20,y+3,22,1,0xcf90a2);
        }

        for(int layer=0;layer<3;layer++)
        {
            int shift=parallax ? OriginX*(2+layer*2)/10 : 0;
            int baseline=179+layer*22-OriginY;
            int color=layer switch { 0=>0x574684, 1=>0x383465, _=>0x20234b };
            for(int x=0;x<W;x++)
            {
                int u=x+shift+layer*163;
                int p=u/53;
                int height=((Noise(p+1)%55)*(53-u%53)+Noise(p+2)%55*(u%53))/53;
                int y=baseline-height-Noise(u/3)%3;
                Box(x,y,1,H-y,color);
                if(layer==2 && u%11==0)
                {
                    int tree=7+Noise(u)%25;
                    Box(x,y-tree,1,tree+6,color);
                    for(int d=1;d<5;d++)
                    {
                        int half=d*tree/15;
                        for(int a=0;a<half;a++) Box(x-a,y-tree+d*tree/6+a,a*2+1,2,color);
                    }
                }
            }

            if(layer!=1) continue;
            for(int i=0;i<10;i++)
            {
                int x=110+113*i-shift;
                int y=baseline-69-Noise(i+42)%24;
                Box(x-7,y,15,96,color);
                for(int level=0;level<3;level++)
                {
                    int yy=y+level*12;
                    int span=11+level*2;
                    for(int a=0;a<span;a++) Box(x-a, yy-6+a/2,a*2+1,2,color);
                    Box(x-span-1,yy-2,2*span+3,2,color);
                    Dot(x-span-1,yy-3,color); Dot(x+span+1,yy-3,color);
                    for(int j=-1;j<=1;j++)
                        Box(x-1+j*4,yy+3,2,3,j==0 ? 0xffc582 : 0xbd778b);
                }
                Segment(x,y-15,x,y,color);
                Dot(x,y-16,0xffdd99);
            }
        }
    }

    void Terrain(int x,int y,int mask,int seed,bool moss)
    {
        Box(x,y,16,16,moss ? 0x352949 : 0x232038);
        for(int i=0;i<9;i++)
        {
            var r=Noise(seed*31+i);
            int xx=x+1+r%11, yy=y+1+(r/11)%12;
            int c=moss ? (i%2==0 ? 0x5c3856 : 0x443050) : (i%2==0 ? 0x382e50 : 0x2d2845);
            Box(xx,yy,4,2,c); Dot(xx,yy-1,c);
        }
        if((mask&8)==0) Box(x,y,2,16,0x705073);
        if((mask&2)==0) Box(x+14,y,2,16,Ink);
        if((mask&4)==0) Box(x,y+13,16,3,Ink);
        if((mask&1)!=0) return;
        Box(x,y,16,4,moss ? 0x186575 : 0x5d577e);
        Box(x,y,16,2,moss ? 0x36c69b : 0x9b90b4);
        if(!moss) return;
        for(int i=0;i<16;i++)
        {
            int r=Noise(seed*917+i);
            if(r%3==0) Box(x+i,y+3,1,1+r%4,0x186575);
            if(r%5<=1) Box(x+i,y-1-r%2,1,2,0x3cc493);
            if(r%4==2) Dot(x+i,y,0x98ffbc);
        }
    }

    void Lantern(int x,int y,int radius)
    {
        Box(x-2,y-5,5,5,Ink);
        Box(x-1,y-21,2,17,0x703755);
        Box(x-4,y-18,9,9,Ink);
        Box(x-3,y-17,7,7,0xf86641);
        Box(x-2,y-17,5,6,0xffa338);
        Box(x-1,y-17,3,5,0xfff5a2);
        Box(x-5,y-19,11,2,Ink);
        Box(x-3,y-21,7,2,0x412643);
        Dot(x,y-22,0xffb23e);
        lights.Add((x,y-14,radius,0xff822c));
    }

    void Crystal(int x,int y,double t)
    {
        y+=(int)Math.Round(Math.Sin(t*3+x*.4)*2);
        for(int k=-5;k<=5;k++)
        {
            int width=(5-Math.Abs(k))*2/3;
            Box(x-width,y+k,2*width+1,1,k>=0 ? 0xff9037 : 0xffdb59);
            Box(x-width,y+k,width,1,k>=0 ? 0xffcf48 : 0xfff3a3);
        }
        Segment(x+5,y-6,x+5,y-4,0xffdc90);
        Segment(x+4,y-5,x+6,y-5,0xffdc90);
        lights.Add((x,y,24,0xffba41));
    }

    internal static (int x,int y)[] Bones(int x,int y,int[] a,int[] b,float mix,bool flip)
    {
        int side=flip ? -1 : 1;
        var points=new (int x,int y)[8];
        points[0]=(x,y-5);
        Span<float> angles=stackalloc float[7];
        ReadOnlySpan<int> parents=[0,1,2,1,4,0,0];
        ReadOnlySpan<int> lengths=[4,5,4,5,4,5,5];
        for(int i=0;i<7;i++)
        {
            var start=points[parents[i]];
            float angle=(a[i]+(b[i]-a[i])*mix)*MathF.PI/180;
            if(i==0) angle+=MathF.PI;
            if(i is 2 or 4) angle+=angles[i-1];
            if(i is 1 or 3) angle+=angles[0]-MathF.PI;
            angles[i]=angle;
            points[i+1]=(start.x+side*(int)MathF.Round(MathF.Sin(angle)*lengths[i]),
                start.y+(int)MathF.Round(MathF.Cos(angle)*lengths[i]));
        }
        return points;
    }

    void Actor(Stage s,int x,int y,int frame,float phase,bool flip,bool rig)
    {
        var pose=s.Frames[frame];
        var bones=Bones(x,y,pose.Angles,s.Frames[(frame+1)%s.Frames.Count].Angles,phase,flip);
        ReadOnlySpan<int> parents=[0,1,2,1,4,0,0];
        void Limb((int x,int y) a,(int x,int y) b,int c,int width)
            => Segment(a.x,a.y,b.x,b.y,c,width);
        for(int i=0;i<7;i++)
        {
            var p=bones[parents[i]]; var q=bones[i+1];
            Limb(p,q,Ink,4);
            Limb(p,q,i<5 ? 0xfb7944 : 0x5386a3,2);
            if(i is 2 or 4) Box(q.x-1,q.y-1,3,2,0xffbf6d);
        }
        Sprite(s.Library[pose.Sprite],bones[1].x,bones[1].y+5,14,flip);
        if(rig)
        {
            for(int i=0;i<7;i++) Limb(bones[parents[i]],bones[i+1],0x85fbea,1);
            foreach(var p in bones) Dot(p.x,p.y,0xff7a9a);
        }
        lights.Add((x,y-10,45,0x58b8f2));
    }

    internal void Preview(Stage s,int frame,float phase,bool skeleton)
    {
        Resize(60,28);
        for(int y=0;y<H;y++)
            for(int x=0;x<W;x++) Pixels[y*W+x]=((x/4+y/4)%2==0) ? 0x212744 : 0x252c4e;
        lights.Clear();
        Actor(s,30,23,frame,phase,false,skeleton);
        Present();
    }

    internal static bool Blocked(Stage stage,int x,int y,int tx,int ty)
    {
        int dx=tx-x,dy=ty-y,n=Math.Max(Math.Abs(dx),Math.Abs(dy));
        int startX=x>>4,startY=y>>4,endX=tx>>4,endY=ty>>4;
        for(int k=2;k<n;k+=2)
        {
            int a=(x+dx*k/n)>>4, b=(y+dy*k/n)>>4;
            if(a==endX && b==endY) break;
            if((a!=startX || b!=startY) && stage.Solid(a,b)) return true;
        }
        return false;
    }

    void Light(Stage s)
    {
        // Limit lighting cost on densely painted maps. Large lamps have priority over crystals.
        int budget=1_000_000;
        foreach(var (cx,cy,r,c) in lights.OrderByDescending(l=>l.radius))
        {
            int rr=r*r;
            if (budget<rr*4) continue;
            budget-=rr*4;
            for(int y=Math.Max(0,cy-r);y<Math.Min(H,cy+r);y++)
                for(int x=Math.Max(0,cx-r);x<Math.Min(W,cx+r);x++)
                {
                    int d=(x-cx)*(x-cx)+(y-cy)*(y-cy);
                    if (d>=rr) continue;
                    int power=(rr-d)*256/rr;
                    power=power*power/256;
                    if (power<6 || Blocked(s,cx+OriginX,cy+OriginY,x+OriginX,y+OriginY)) continue;
                    int i=y*W+x, old=Pixels[i];
                    int red=Math.Min(255,(old>>16)+(c>>16)*power/620);
                    int green=Math.Min(255,((old>>8)&255)+((c>>8)&255)*power/620);
                    int blue=Math.Min(255,(old&255)+(c&255)*power/620);
                    Pixels[i]=red<<16|green<<8|blue;
                }
        }
    }

    internal void Draw(Stage s,Simulation sim,int cameraX,int cameraY,double time,int frame,float phase,
        bool playing,bool grid,int hoverX=-1,int hoverY=-1)
    {
        OriginX=Math.Clamp(cameraX-W/2,0,Stage.W-W);
        OriginY=Math.Clamp(cameraY-H/2,0,Stage.H-H);
        Sky(s.Parallax,time);
        lights.Clear();
        for(int row=0;row<Stage.Rows;row++)
            for(int col=0;col<Stage.Columns;col++)
            {
                int x=col*16-OriginX,y=row*16-OriginY;
                if(x < -144 || x>W+128 || y < -144 || y>H+150) continue;
                int i=row*Stage.Columns+col;
                var tile=s.At(col,row);
                switch(tile)
                {
                    case Tile.Moss: case Tile.Rock:
                        Terrain(x,y,s.Neighbours(col,row),i,tile==Tile.Moss); break;
                    case Tile.Crystal when !playing || !sim.Collected.Contains(i):
                        Crystal(x+8,y+8,time+OriginX*.4); break;
                    case Tile.Lantern: Lantern(x+8,y+16,s.LampRadius); break;
                    case Tile.Sprite: Sprite(s.Library[s.Decorations[i]],x+8,y+16,16); break;
                }
            }
        int px=playing ? (int)Math.Round(sim.X) : s.SpawnX*16+8;
        int py=playing ? (int)Math.Round(sim.Y) : (s.SpawnY+1)*16;
        Actor(s,px-OriginX,py-OriginY,frame,phase,playing && sim.Left,false);
        if(s.Lighting) Light(s);
        if(!playing)
        {
            if(grid)
                for(int y=0;y<H;y++)
                    for(int x=0;x<W;x++)
                        if(((x+OriginX)&15)==0 || ((y+OriginY)&15)==0)
                            Pixels[y*W+x]=Blend(Pixels[y*W+x],0xc0e7ff,36);
            if(hoverX>=0 && hoverY>=0)
            {
                int xx=hoverX*16-OriginX, yy=hoverY*16-OriginY;
                Box(xx,yy,16,1,0xffffff); Box(xx,yy+15,16,1,0xffffff);
                Box(xx,yy,1,16,0xffffff); Box(xx+15,yy,1,16,0xffffff);
            }
        }
        Present();
    }
}

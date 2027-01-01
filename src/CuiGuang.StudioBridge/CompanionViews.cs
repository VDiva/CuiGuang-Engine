using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    // Editor camera state lives outside scene files. Keeping the complete lens
    // and roll matters when switching between game cameras and orthographic work.
    sealed record CameraMark(float X, float Y, float Z, float Yaw, float Pitch, float Roll,
        bool Orthographic, float Scale, float Fov, float Near, float Far)
    {
        internal static CameraMark From(FlyCamera c) => new(c.Position.X, c.Position.Y, c.Position.Z,
            c.Yaw, c.Pitch, c.Roll, c.Orthographic, c.OrthoHeight, c.FieldOfView, c.NearPlane, c.FarPlane);

        internal FlyCamera Camera()
        {
            if (!(Scale > 0 && Near > 0 && Far > Near && Fov > 0 && Fov < MathF.PI) ||
                !float.IsFinite(X+Y+Z+Yaw+Pitch+Roll+Scale+Fov+Near+Far))
                throw new InvalidDataException("书签中的视角参数无效。");
            return new() { Position = new(X,Y,Z), Yaw = Yaw, Pitch = Pitch, Roll = Roll,
                Orthographic = Orthographic, OrthoHeight = Scale, FieldOfView = Fov, NearPlane = Near, FarPlane = Far };
        }
    }

    static FlyCamera PlanCamera(int plane, Vector3 center, float scale)
    {
        var result = new FlyCamera { Orthographic=true, OrthoHeight=scale, FarPlane=Math.Max(4096,scale*8) };
        result.Look(plane == 2 ? -MathF.PI/2 : 0, plane == 0 ? -MathF.PI/2 : 0);
        result.Position = center - result.Forward * (result.FarPlane/2);
        return result;
    }

    sealed partial class Viewport
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="GetParent")]
        static extern nint ViewParent(nint handle);

        sealed class Auxiliary
        {
            public nint Handle;
            public int Width, Height;
            public bool Preview;
            public bool Pending;
            public Renderer.WindowOutput? Output;
            public FlyCamera View = new();
            public void Release() { Output?.Dispose(); Output=null; Pending=false; }
        }

        readonly Auxiliary[] panes = [new(),new(),new()];
        readonly FlyCamera pipCamera = new();
        Renderer? auxiliaryRenderer;
        bool auxDirty=true, auxPending, auxFailure, previewEnabled=true, planInitialized;
        int readyViews;
        double nextLivePreview;
        GameObject? pinnedCamera;
        int bookmarkMask;
        CameraMark?[] bookmarks=new CameraMark?[10];
        (GameObject? Camera, string? Name, bool Pinned, bool Enabled, int Mask, string[] Titles,
            float Fov, bool CanRestore)? lastViews;

        string? BookmarkFile()
        {
            if (string.IsNullOrEmpty(doc.FilePath)) return null;
            var path=Path.GetFullPath(doc.FilePath).ToUpperInvariant();
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CuiGuang","Studio","ViewBookmarks",key+".json");
        }

        void ResetEditViews()
        {
            ResetViewNavigation();
            pinnedCamera=null;
            auxFailure=planInitialized=false;
            auxDirty=true;
            lastViews=null;
            bookmarks=new CameraMark?[10];
            bookmarkMask=0;
            try
            {
                if (BookmarkFile() is {} path && File.Exists(path) && new FileInfo(path).Length<=32768 &&
                    JsonSerializer.Deserialize<CameraMark?[]>(File.ReadAllBytes(path)) is {Length:10} saved)
                {
                    for(int i=0;i<saved.Length;i++) if (saved[i]!=null)
                    {
                        saved[i]!.Camera();
                        bookmarks[i]=saved[i];
                        bookmarkMask |= 1<<i;
                    }
                }
            }
            catch(Exception e) when (e is JsonException or UnauthorizedAccessException or IOException or InvalidDataException)
            { Reply(new {kind="log",message="读取视角书签失败，"+e.Message}); }
        }

        void SetMark(int slot, CameraMark? value)
        {
            var copy=bookmarks.ToArray();
            copy[slot]=value;
            if(BookmarkFile() is {} path)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try { File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(copy)); File.Move(tmp,path,true); }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
            bookmarks=copy;
            if(value==null) bookmarkMask &= ~(1<<slot);
            else bookmarkMask |= 1<<slot;
        }

        void ArrangeViews(JsonElement data)
        {
            int i=data.GetProperty("slot").GetInt32();
            if ((uint)i>=panes.Length) return;
            var pane=panes[i];
            nint handle=(nint)data.GetProperty("hwnd").GetInt64();
            if (handle!=0 && (handle==hwnd || ViewParent(handle)==0 || ViewParent(handle)!=ViewParent(hwnd)))
                throw new InvalidDataException("辅助视口所属窗口已变化。");
            if(handle!=pane.Handle) pane.Release();
            bool wasReady=readyViews!=0;
            readyViews=0;
            pane.Handle=handle;
            pane.Width=Math.Clamp(data.GetProperty("width").GetInt32(),1,8192);
            pane.Height=Math.Clamp(data.GetProperty("height").GetInt32(),1,8192);
            pane.Preview=data.GetProperty("preview").GetBoolean();
            if (handle==0 && panes.All(p=>p.Handle==0))
            {
                CloseAuxiliary();
                if(wasReady) Reply(new {kind="auxReady",panes=0});
            }
            else if(handle!=0) auxFailure=false;
            dirty=auxDirty=true;
        }

        void CloseAuxiliary()
        {
            readyViews=0;
            auxPending=false;
            foreach(var pane in panes) pane.Release();
            auxiliaryRenderer?.Dispose();
            auxiliaryRenderer=null;
        }

        void CenterCompanions(Vector3 center, float scale)
        {
            for(int i=0;i<panes.Length;i++) panes[i].View=PlanCamera(i,center,scale);
            planInitialized=true;
            auxDirty=true;
        }

        void FrameCompanions(Vector3 center,float scale)
        {
            if(!planInitialized || !panes.Any(p=>p.Handle!=0 && !p.Preview)) return;
            foreach(var pane in panes)
            {
                var c=pane.View;
                c.OrthoHeight=scale;
                c.Position=center-c.Forward*(c.Orthographic? c.FarPlane/2 : Math.Max(1,scale));
            }
            auxDirty=true;
        }

        void EditView(JsonElement data)
        {
            if (scene==null || session!=null || game || brush!=null) return;
            var command=data.GetProperty("action").GetString();
            if (before2D!=null && command is not ("preview" or "pin")) return;
            int slot=data.TryGetProperty("slot",out var id) ? id.GetInt32() : 0;
            // Orthographic zoom changes just one lens. Swaps, picks and other
            // edits can change overlays and the main view, so still redraw all.
            if (command!="zoom") dirty=auxDirty=true;
            if (command is "set" or "go" or "clear")
            {
                if ((uint)slot>=bookmarks.Length) return;
                if (command=="go")
                {
                    if(bookmarks[slot] is not {} mark) throw new InvalidOperationException("当前书签为空，按 Ctrl + 数字键保存视角。");
                    camera=mark.Camera();
                    ResetViewNavigation();
                    CameraChanged();
                }
                else SetMark(slot, command=="set" ? CameraMark.From(camera) : null);
                return;
            }
            if (command=="preview")
            {
                previewEnabled=!previewEnabled;
                if(!previewEnabled) pinnedCamera=null;
                return;
            }
            if(command=="pin")
            {
                if(pinnedCamera!=null) pinnedCamera=null;
                else if(World.IsCamera(doc.Object)) { pinnedCamera=doc.Object; previewEnabled=true; }
                return;
            }
            if (command=="reset")
            {
                CenterCompanions(pivot??SelectionCenter(), Math.Clamp(camera.Orthographic ? camera.OrthoHeight : 14,.1f,65536));
                return;
            }
            if ((uint)slot>=panes.Length) return;
            var panel=panes[slot];
            if(panel.Handle==0 || panel.Preview || !planInitialized) return;
            var view=panel.View;
            if (command=="swap")
            {
                (camera,panel.View)=(view,camera);
                ResetViewNavigation();
                CameraChanged();
            }
            else if(command=="zoom")
            {
                float delta=Math.Clamp(data.GetProperty("delta").GetSingle(),-10,10);
                if(!float.IsFinite(delta)) return;
                if(view.Orthographic) view.OrthoHeight=Math.Clamp(view.OrthoHeight*MathF.Exp(-.2f*delta),.015f,65536);
                else view.Position+=view.Forward*(delta*NavigationScale);
                panel.Pending=auxPending=true;
            }
            else if(command=="pick")
            {
                float x=data.GetProperty("x").GetSingle(),y=data.GetProperty("y").GetSingle();
                if (!(x is >=0 and <=1 && y is >=0 and <=1)) return;
                float aspect=(float)panel.Width/panel.Height;
                var hit=World.Pick(VisibleScene,view.RayOrigin(x,y,aspect),view.Ray(x,y,aspect));
                PickSet(hit==null ? [] : [hit],data);
            }
        }

        void CameraChanged()
        {
            flight.Reset();
            pivot=null;
            handlesDirty=framePending=true;
            Reply(new { kind="projectionChanged",ortho=camera.Orthographic });
        }

        static string ViewTitle(FlyCamera c)
        {
            if(!c.Orthographic) return "透视";
            var d=c.Forward;
            if (d.Y<-.9999f) return "顶视";
            if (d.Y>.9999f) return "底视";
            if (d.Z<-.9999f) return "前视";
            if (d.Z>.9999f) return "后视";
            if (d.X<-.9999f) return "右视";
            return d.X>.9999f ? "左视" : "正交";
        }

        void RefreshEditViews(Scene viewScene, double now)
        {
            if(game || session!=null || brush!=null) { auxDirty=auxPending=false; return; }
            if (pinnedCamera!=null && !scene!.Objects.Contains(pinnedCamera))
            {
                // Undo and region reload can replace object references.
                var id=pinnedCamera.CollaborationId;
                pinnedCamera=id==Guid.Empty ? null : scene.Objects.FirstOrDefault(o=>o.CollaborationId==id);
            }
            if (pinnedCamera!=null && !World.IsCamera(pinnedCamera)) pinnedCamera=null;
            var target=pinnedCamera ?? (World.IsCamera(doc.Object) ? doc.Object : null);
            bool quad=before2D==null && panes.Any(p=>p.Handle!=0 && !p.Preview);
            if (quad && !planInitialized)
                CenterCompanions(pivot??SelectionCenter(),Math.Clamp(camera.Orthographic?camera.OrthoHeight:14,.1f,65536));
            var prev=lastViews;
            if(prev==null || prev.Value.Camera!=target || prev.Value.Name!=target?.Name || prev.Value.Pinned!=(pinnedCamera!=null) ||
                prev.Value.Enabled!=previewEnabled || prev.Value.Mask!=bookmarkMask ||
                prev.Value.Fov!=EditorFov || prev.Value.CanRestore!=CanRestoreCamera ||
                prev.Value.Titles[0]!=ViewTitle(camera) || prev.Value.Titles[1]!=ViewTitle(panes[0].View) ||
                prev.Value.Titles[2]!=ViewTitle(panes[1].View) || prev.Value.Titles[3]!=ViewTitle(panes[2].View))
            {
                string[] titles=[ViewTitle(camera),ViewTitle(panes[0].View),ViewTitle(panes[1].View),ViewTitle(panes[2].View)];
                lastViews=(target,target?.Name,pinnedCamera!=null,previewEnabled,bookmarkMask,titles,EditorFov,CanRestoreCamera);
                Reply(new { kind="viewState", names=titles, camera=target?.Name, pinned=pinnedCamera!=null,
                    preview=previewEnabled, marks=bookmarkMask, fov=EditorFov, canRestore=CanRestoreCamera });
                auxDirty=true;
            }
            // Keep animated skies, water and particles moving in a pinned lens without
            // making the main viewport wait for a second full-rate render.
            bool refreshPreview=(live || previewEmitter!=null) && target!=null && previewEnabled && now>=nextLivePreview &&
                panes.Any(p=>p.Handle!=0 && p.Preview);
            if((!auxDirty && !auxPending && !refreshPreview) || auxFailure) { auxDirty=auxPending=false; return; }
            bool refreshAll=auxDirty;
            auxDirty=auxPending=false;
            try
            {
                int presented=0;
                foreach(var p in panes)
                {
                    if(p.Handle==0 || (!p.Preview && !quad)) continue;
                    if(p.Preview && (!previewEnabled || target==null)) continue;
                    // A retry or a live picture-in-picture frame must not redraw
                    // the other panes, or drop their already-presented ready state.
                    if (!refreshAll && !p.Pending && !(p.Preview && refreshPreview) && p.Output!=null)
                    {
                        presented+=p.Preview ? 8 : 1;
                        continue;
                    }
                    if(p.Preview)
                    {
                        pipCamera.Match(target!,p.Width,p.Height);
                        nextLivePreview=now+1.0/30;
                    }
                    var view=p.Preview?pipCamera:p.View;
                    auxiliaryRenderer ??= new Renderer(renderer.IsSoftware);
                    p.Output ??= new Renderer.WindowOutput(auxiliaryRenderer,p.Handle,p.Width,p.Height) { Auxiliary=true };
                    bool overlays=!p.Preview && !cleanView;
                    var frame=new RenderFrame(p.Width,p.Height,view.View,view.Projection((float)p.Width/p.Height),
                        view.Position,World.Sun(sun),sun.ActiveInHierarchy ? viewScene.SunIntensity : 0,
                        animationTime,p.Preview && viewScene.Shadows,!p.Preview && wire,overlays && grid,
                        !overlays || hidden.Contains(doc.Object) ? null : doc.Object)
                        { Selection=overlays ? multi : null, CameraOverride=p.Preview ? target : null,
                          ViewMode=p.Preview ? SceneViewMode.Lit : sceneViewMode,
                          AssetRoot=doc.ProjectRoot, Pipeline=renderPipeline };
                    // A skipped present or pending geometry needs another draw even if
                    // the main scene is idle. Only acknowledge panes with a real frame.
                    if(!p.Output.Present(viewScene,frame,previewUi:p.Preview && hasRects,
                        particles:p.Preview ? particles : null)) { p.Pending=auxPending=true; continue; }
                    p.Pending=auxiliaryRenderer.HasPendingGeometry;
                    auxPending |= p.Pending;
                    presented+=p.Preview ? 8 : 1;
                }
                if(presented!=readyViews)
                {
                    readyViews=presented;
                    Reply(new {kind="auxReady",panes=presented});
                }
            }
            catch(Exception e)
            {
                CloseAuxiliary();
                auxDirty=false;
                auxFailure=true;
                Reply(new {kind="auxError",message="辅助视口已关闭，"+e.GetBaseException().Message});
            }
        }
    }
}

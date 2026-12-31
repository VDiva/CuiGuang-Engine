using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class ViewHandles
    {
        readonly List<(GameObject Node, Vector2 Point)> sceneMarkers = [];

        // Lamps and cameras have no pickable triangles. Keep the displayed
        // centres for hit testing so clipped or occluded icons are never hit.
        public void Markers(Scene scene, RenderFrame frame, float dpi)
        {
            sceneMarkers.Clear();
            var matrix = frame.View * frame.Projection;
            scale = new(2f / frame.Width, -2f / frame.Height);
            foreach (var item in scene.Objects)
            {
                if (count + 12 * 12 > vertices.Length) break;
                if (item.Meshes.Count > 0 || !item.ActiveInHierarchy) continue;
                bool camera = World.IsCamera(item);
                if (!camera && !World.IsLight(item)) continue;
                var p = Vector4.Transform(new Vector4(item.WorldPosition, 1), matrix);
                if (p.W <= 0 || p.Z <= 0 || p.Z >= p.W || Math.Abs(p.X) > p.W || Math.Abs(p.Y) > p.W) continue;
                var at = new Vector2((p.X / p.W + 1) * frame.Width * .5f, (1 - p.Y / p.W) * frame.Height * .5f);
                if (at.X > frame.Width - 110 * dpi && at.Y < 110 * dpi) continue;
                sceneMarkers.Add((item,at));
                bool selected = frame.Selected == item || frame.Selection?.Contains(item) == true;
                Vector4 ink = selected ? new(1,.57f,.1f,1) : camera ? new(.46f,.78f,1,1) : new(1,.88f,.46f,1);
                void Stroke(float ax, float ay, float bx, float by) =>
                    Line(at + new Vector2(ax,ay) * dpi, at + new Vector2(bx,by) * dpi, 1.8f * dpi, ink, -1);
                if (camera)
                {
                    Stroke(-9,-5,2,-5); Stroke(2,-5,2,5); Stroke(2,5,-9,5); Stroke(-9,5,-9,-5);
                    Stroke(2,-1,8,-5); Stroke(8,-5,8,5); Stroke(8,5,2,1);
                }
                else
                {
                    Stroke(0,-5,5,0); Stroke(5,0,0,5); Stroke(0,5,-5,0); Stroke(-5,0,0,-5);
                    Stroke(0,-10,0,-7); Stroke(0,7,0,10); Stroke(-10,0,-7,0); Stroke(7,0,10,0);
                    Stroke(-7,-7,-5,-5); Stroke(5,5,7,7); Stroke(-7,7,-5,5); Stroke(5,-5,7,-7);
                }
            }
        }

        public GameObject? PickMarker(Vector2 pixel, float dpi)
        {
            float best = 100 * dpi * dpi;
            GameObject? result = null;
            foreach (var (node, at) in sceneMarkers)
            {
                float distance = Vector2.DistanceSquared(pixel, at);
                if (distance >= best) continue;
                best = distance;
                result = node;
            }
            return result;
        }
    }
}

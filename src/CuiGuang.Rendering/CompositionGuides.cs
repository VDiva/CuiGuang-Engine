using System.Numerics;

namespace CuiGuang.Rendering;

public sealed partial class Renderer
{
    public sealed partial class ViewHandles
    {
        /// <summary>Append camera framing guides after Prepare, before scene markers.</summary>
        public void CompositionGuides(int width, int height, float dpi, int grid, bool safe, float aspect)
        {
            int divisions = grid switch { 1 => 3, 2 => 2, 3 => 4, _ => 1 };
            bool framed = aspect > 0 && float.IsFinite(aspect);
            int lines = 2 * (divisions - 1) + (safe ? 4 : 0) + (framed ? 4 : 0);
            // Each stroke takes six position/color pairs. Reserve both passes together.
            if (lines == 0 || count + lines * 24 > vertices.Length || width <= 0 || height <= 0) return;

            float w = framed ? Math.Min(width, height * aspect) : width;
            float h = framed ? Math.Min(height, width / aspect) : height;
            float side = Math.Min(w, h);
            if (side < 8) return;
            float left = (width - w) * .5f, top = (height - h) * .5f;
            float stroke = Math.Clamp(float.IsFinite(dpi) ? MathF.Round(dpi) : 1, 1, Math.Max(1, MathF.Floor(side / 100)));
            float edge = stroke * .5f + 1;
            float Snap(float value) => MathF.Round(value - edge) + edge;
            scale = new(2f / width, -2f / height);

            // Draw all shadows first so bright lines stay continuous at intersections.
            for (int layer = 0; layer < 2; layer++)
            {
                float thickness = layer == 0 ? stroke + 2 : stroke;
                var ink = layer == 0 ? new Vector4(.16f, .19f, .22f, 1) : new Vector4(.83f, .87f, .91f, 1);
                void Border(float x, float y, Vector4 color)
                {
                    float r = width - x, b = height - y;
                    Line(new(x, y), new(r, y), thickness, color, -1);
                    Line(new(x, b), new(r, b), thickness, color, -1);
                    Line(new(x, y), new(x, b), thickness, color, -1);
                    Line(new(r, y), new(r, b), thickness, color, -1);
                }

                for (int i = 1; i < divisions; i++)
                {
                    float x = Snap(left + w * i / divisions), y = Snap(top + h * i / divisions);
                    Line(new(x, top), new(x, top + h), thickness, ink, -1);
                    Line(new(left, y), new(left + w, y), thickness, ink, -1);
                }
                if (framed) Border(Snap(left + edge), Snap(top + edge), ink);
                if (safe) Border(Math.Max(edge, Snap(left + w * .05f)), Math.Max(edge, Snap(top + h * .05f)),
                    layer == 0 ? ink : new(1, .77f, .36f, 1));
            }
        }
    }
}

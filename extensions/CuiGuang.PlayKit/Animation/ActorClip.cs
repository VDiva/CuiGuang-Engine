using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using MeshGeometry3D = System.Windows.Media.Media3D.MeshGeometry3D;
using SharpGLTF.Schema2;

namespace CuiGuang.PlayKit.Animation;

// Bake the same rigid plates used by the preview to standard glTF node animation.
// The player can animate it using AnimatorComponent without loading any editor code.
internal static class ActorClip
{
    sealed class Track(Node node)
    {
        public readonly Node Node = node;
        public readonly Dictionary<float, Vector3> Positions = [], Scales = [];
        public readonly Dictionary<float, Quaternion> Rotations = [];
    }

    public static byte[] Bake(TrainingRig actor, MotionClip? motion)
    {
        var playback = motion == null ? null : new GlbPlayback(motion);
        if (playback is { CanMap: false }) throw new InvalidDataException("此动作不能重定向至预览角色。");
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene(0);
        var tracks = new List<Track>();
        int part = 0;
        float at = 0;
        void Capture(MeshGeometry3D mesh, Matrix4x4 matrix, int color)
        {
            if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var position))
                throw new InvalidDataException("无法烘焙角色姿态。");
            if (at == 0)
            {
                var node = scene.CreateNode("Plate " + part);
                node.LocalTransform = new SharpGLTF.Transforms.AffineTransform(scale, rotation, position);
                node.Mesh = model.CreateMesh(node.Name);
                var primitive = node.Mesh.CreatePrimitive();
                // AvatarStage emits one independent vertex per triangle corner.
                void Attribute(string name, Vector3[] values)
                {
                    var bytes = MemoryMarshal.AsBytes(values.AsSpan()).ToArray();
                    var accessor = model.CreateAccessor();
                    accessor.SetVertexData(model.UseBufferView(new ArraySegment<byte>(bytes)), 0, values.Length,
                        new SharpGLTF.Memory.AttributeFormat(DimensionType.VEC3));
                    primitive.SetVertexAccessor(name, accessor);
                }
                Attribute("POSITION", mesh.Positions.Select(p => new Vector3((float)p.X, (float)p.Y, (float)p.Z)).ToArray());
                Attribute("NORMAL", mesh.Normals.Select(n => new Vector3((float)n.X, (float)n.Y, (float)n.Z)).ToArray());
                static float Linear(int channel) => MathF.Pow((channel & 255) / 255f, 2.2f);
                var tint = new Vector3(Linear(color >> 16), Linear(color >> 8), Linear(color));
                Attribute("COLOR_0", Enumerable.Repeat(tint, mesh.Positions.Count).ToArray());
                tracks.Add(new Track(node));
            }
            var track = tracks[part++];
            track.Positions.Add(at, position);
            track.Rotations.Add(at, Quaternion.Normalize(rotation));
            track.Scales.Add(at, scale);
        }
        var stage = new AvatarStage { SamplePart = Capture };
        float seconds = motion?.Seconds ?? actor.CycleSeconds;
        int intervals = Math.Clamp((int)MathF.Ceiling(seconds * 30), 2, 3600);
        for (int i = 0; i <= intervals; ++i)
        {
            float next = seconds * i / intervals;
            if (playback == null) actor.Advance(next - at);
            else playback.Advance(next - at, actor.Body);
            at = next;
            part = 0;
            stage.Frame(actor, playback);
            if (part != tracks.Count) throw new InvalidDataException("烘焙期间角色部件数量变化。");
        }
        var clip = model.CreateAnimation(motion?.Name ?? actor.State);
        foreach (var track in tracks)
        {
            clip.CreateTranslationChannel(track.Node, track.Positions, true);
            clip.CreateRotationChannel(track.Node, track.Rotations, true);
            clip.CreateScaleChannel(track.Node, track.Scales, true);
        }
        return model.WriteGLB().ToArray();
    }
}

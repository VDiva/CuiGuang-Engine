using CuiGuang.Core;
using System.Reflection;

namespace CuiGuang.StudioBridge;

internal sealed partial class ScriptProperties
{
    static Field[] BuiltinFields(Type? type) =>
        type == typeof(LiveFlowPreset) ? LiveFlowFields.Preset :
        type == typeof(LiveFlowBrush) ? LiveFlowFields.Brush :
        type == typeof(LiveFlowDrift) ? LiveFlowFields.Drift : [];

    // Only these three engine-owned types are instantiated. Never use a type
    // obtained from a project assembly or a scene-provided name as a factory.
    static class LiveFlowFields
    {
        internal static readonly Field[] Preset = Describe(new LiveFlowPreset(), new FluidFieldComponent());
        internal static readonly Field[] Brush = Describe(new LiveFlowBrush(), new FluidEmitterComponent());
        internal static readonly Field[] Drift = Describe(new LiveFlowDrift(), null);

        internal static Dictionary<string,int> Choices(Type type) =>
            Enum.GetNames(type).ToDictionary(name => name, name => Convert.ToInt32(Enum.Parse(type,name)));

        static Field[] Describe(Behaviour defaults, Component? native)
        {
            var fields = new List<Field>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
            foreach (var info in defaults.GetType().GetFields(flags))
            {
                if (info.IsInitOnly) continue;
                SceneComponentField? label = info.Name switch
                {
                    nameof(LiveFlowPreset.Preset) => new("流体预设", "水面和轨迹沿 XZ 平面展开，其他预设沿 XY 平面展开。"),
                    nameof(LiveFlowPreset.DemoBrushes) => new("演示射流", "自动创建三股射流。关闭后可使用同通道的流体笔刷。", Header:"演示"),
                    nameof(LiveFlowPreset.Obstacle) => new("演示障碍", "在射流之间加入移动的圆盘障碍。轨迹预设不创建障碍。"),
                    nameof(LiveFlowPreset.Speed) when defaults is LiveFlowPreset =>
                        new("演示速度", "设为 0 可固定射流位置，流体仍然注入。"),
                    nameof(LiveFlowDrift.FieldOwner) => new("流场物体", "选择已开启异步读回的流场或预设所在物体。"),
                    nameof(LiveFlowDrift.Speed) => new("漂移倍率", "1 为流场原速，负值使物体逆流移动。"),
                    _ => native == null ? null : SceneComponentField.Describe(native, info.Name)
                };
                var type = info.FieldType;
                var initial = info.GetValue(defaults);
                Dictionary<string,int>? choices = null;
                string? target = null;
                if (type.IsEnum)
                {
                    choices = Choices(type);
                    initial = Convert.ToInt32(initial);
                    type = typeof(int);
                }
                else if (type == typeof(GameObject))
                {
                    target = nameof(GameObject);
                    type = typeof(string);
                }
                fields.Add(new(info.Name,type,initial,[],choices,target,label?.Header,label?.Hint,
                    label?.Range is { } limits ? new(limits.Min,limits.Max) : null, Caption:label?.Caption));
            }
            return fields.ToArray();
        }
    }
}

using CuiGuang.Core;

namespace CuiGuang;

// Keep labels, units and slider limits identical in the two inspectors.
internal readonly record struct WaterFlowField(string Caption, string Hint, (float Min, float Max)? Range = null)
{
    public static WaterFlowField? Describe(string name) => name switch
    {
        nameof(WaterFlowComponent.ReflectFog) => new("倒影局部雾", "在主要水位的平面反射中计算雾气。"),
        nameof(WaterFlowComponent.Clarity) => new("海水透明距离 (m)", "数值越大，水下景物越清晰。大于零时启用清澈海水着色，设为零使用原有水面。", (0, 40)),
        nameof(WaterFlowComponent.Caustics) => new("海底焦散", "阳光穿过清澈海水后在水下几何表面形成的聚光纹强度。", (0, 4)),
        nameof(WaterFlowComponent.FluidChannel) => new("LiveFlow 通道", "清澈海水读取同通道水平流场的流速与泡沫。建议将流场显示设为隐藏。-1 断开连接。", (-1, 255)),
        nameof(WaterFlowComponent.Speed) => new("流速 (m/s)", "正值沿局部 +Z 或河流节点顺序，负值反向，0 为无水流。海浪传播速度独立于流速。", (-50, 50)),
        nameof(WaterFlowComponent.Depth) => new("水深 (m)", "从水面向下作用 0.01 至 1000 米。缩放物体不会改变水深。"),
        nameof(WaterFlowComponent.Drag) => new("水阻", "越大，浸水刚体的速度越快接近水流速度。", (0, 100)),
        nameof(WaterFlowComponent.Buoyancy) => new("浮力倍率", "完全浸没时，1 倍浮力抵消竖直重力。设为 0 可关闭浮力。", (0, 20)),
        nameof(WaterFlowComponent.Foam) => new("泡沫", "水面材质上泡沫的强度。", (0, 1)),
        nameof(WaterFlowComponent.Ripples) => new("水纹", "水面材质上波纹的强度。", (0, 1)),
        nameof(WaterFlowComponent.WaveHeight) => new("海浪高度 (m)", "矩形水面的浪峰高出平均水面的距离。设为 0 关闭海浪，实际振幅最多为波长的 9.5%。沿河流动时忽略海浪。", (0, 3)),
        nameof(WaterFlowComponent.WaveLength) => new("波长 (m)", "相邻主浪峰的距离。波长越大，海浪传播越快。", (2, 80)),
        nameof(WaterFlowComponent.WaveDirection) => new("浪向 (°)", "相对于水面局部坐标，0° 朝 +Z，90° 朝 +X。", (-180, 180)),
        nameof(WaterFlowComponent.Breaking) => new("浪花强度", "控制浪峰白沫和撞击岩壁时的飞溅。请开启场景交互、泡沫和海浪，并让浪向朝向岩壁。", (0, 1)),
        nameof(WaterFlowComponent.Interaction) => new("场景交互", "水流绕过实体碰撞体，水面在撞岸、物体入水和移动时产生波纹与尾迹。0 关闭交互，1 为正常强度。", (0, 2)),
        nameof(WaterFlowComponent.FollowRiver) => new("沿河流动", "世界草图河流使用首个网格的 UV 确定流向。矩形水面请关闭此项，用 X、Z 缩放调整宽度和长度。"),
        _ => null
    };
}

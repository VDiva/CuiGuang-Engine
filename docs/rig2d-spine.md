# 在淬光与 Spine 之间交换 2D 骨骼角色

双击项目里的 [2D 骨骼角色](rig2d.md)，从工具栏的「Spine」菜单导入或导出。可以直接交换 Spine 4.2、4.3 的骨架 JSON 和独立 PNG。读写原生 `.spine` 工程还需本机已安装并激活的 Spine 编辑器，Studio 通过其命令行进行转换。

## 导入工程或 JSON

1. 把单个骨架的工程或 JSON 和拆分好的图片放入项目 `Assets/`。保留图片的子目录。若只有 `.atlas` 和一张合图，先在 Spine 解包成单独的 PNG。
2. 在角色编辑器选择「Spine → 导入工程或 JSON…」。JSON 的 `skeleton.images` 相对于 JSON 所在目录解析。若图片路径是绝对路径，或移动过图片目录，改选「导入并指定贴图目录…」并选择项目里的图片目录。
3. 导入结果会替换当前草稿，可撤销。查看转换提示，核对动作、蒙皮和 IK，再另存为 `.cgrig2d`。导入后的资源继续引用这些 PNG，请一起保留。

例如，`Assets/Actors/hero.json` 中的 `skeleton.images` 是 `./images/`，附件的 `path` 是 `left/hand`，则该附件会读取 `Assets/Actors/images/left/hand.png`。未提供 `path` 时，使用附件名称。项目范围外的文件、链接路径和设备名会被拒绝。

## 导出并在 Spine 中打开

- 选择「导出 Spine 4.2 JSON…」或「导出 Spine 4.3 JSON…」，保存到项目内的新路径。导出 `hero.json` 会在同目录创建 `hero.images/`。把两者一起复制给协作者，在对应版本的 Spine 用「导入数据」读取 JSON。选择与接收端一致的版本可保留 IK。4.2 的 IK 存在顶层 `ik` 数组，4.3 存在按求解顺序排列的 `constraints` 数组。
- 选择「导出 Spine 工程…」时，Studio 根据安装的 Spine 版本生成交换文件，再调用本机编辑器生成 `hero.spine` 并回读检查。请保留同目录 PNG。若转换失败时已写出 JSON 和图片，可用它们排查问题。
- 导出不会覆盖同名文件、图片目录或已有的资源元数据。再次导出时请选择新名称。矩形、三角形和椭圆会转换成白色 PNG 和插槽着色，网格轮廓由三角形决定。回读后按图片附件编辑。

## 动画和蒙皮的转换范围

| 内容 | 转换行为 |
| --- | --- |
| 骨骼 | 保留父子层级、局部位置、旋转、缩放和镜像。导出多根骨架时增加公共根骨。零长度骨导入后显示长度为 1。 |
| 图层 | 按绘制次序导入默认皮肤中绑定姿势可见的 region 和 mesh。没有默认皮肤时使用第一套。保留 RGB 着色和 PNG 像素透明度。镜像 region 变为四点网格。 |
| 网格 | 支持普通网格和加权网格，保留 UV、三角形及每根骨骼局部坐标。每个顶点最多 8 根骨，超出时保留最大权重并归一化。导出要求单一、闭合、无孔的 UV 外轮廓。 |
| IK | 支持单骨和连续父子双骨、目标骨、弯曲方向、混合权重及约束顺序。可用目标骨的位移动画控制末端。 |
| 动作 | 合并平移、旋转、缩放及分轴轨道，支持线性、阶梯和缓动。其他贝塞尔曲线或同区间不同轴的混合插值会采样为近似关键帧。导出时补齐首尾姿势，保留动作时长。循环由 Spine 播放端控制，重新导入后在淬光核对循环选项。 |

多皮肤切换、插槽换图与着色动画、独立透明度、特殊混合、变形轨道、绘制顺序动画、事件、剪切、特殊继承、IK 属性动画与伸缩、其他约束及非 region/mesh 附件均有损。保留源工程以便继续编辑这些内容。多骨架工程请先分别导出单骨架 JSON。

单个 JSON 和 `.cgrig2d` 各限 16 MiB。单张 PNG 最长边 4096 像素，至多 32 MiB。角色最多 128 根骨、512 个附件、64 个 IK、32768 个网格顶点和 64 个动作。单网格最多 4096 个顶点、8192 个三角形。每段动作 0.05 至 300 秒，合并与采样后最多 4096 个关键帧。

## 通过 MCP 交换

连接 [Studio MCP](mcp.md#2d-骨骼角色) 后，`rig2d_spine_import` 会创建新的角色文件。以下参数使用项目相对路径，`images` 可省略。

```json
{
  "spine": "Assets/Actors/hero.json",
  "images": "Assets/Actors/images",
  "path": "Assets/Actors/Hero.cgrig2d"
}
```

用 `rig2d_spine_export` 导出已保存的角色，把 `ifVersion` 替换为最新读取的版本。导出 JSON 默认使用 Spine 4.2。若导出原生工程，将 `spine` 改为新的 `.spine` 路径并移除 `spine43`。导入和导出后均应查看返回的 `warnings`。

```json
{
  "path": "Assets/Actors/Hero.cgrig2d",
  "ifVersion": "<当前版本>",
  "spine": "Assets/Actors/hero-edited.json",
  "spine43": true
}
```

格式参考见 [Spine JSON 格式说明](https://esotericsoftware.com/spine-json-format)、[导入数据](https://esotericsoftware.com/spine-import)、[4.2 JSON 示例](https://raw.githubusercontent.com/EsotericSoftware/spine-runtimes/4.2/examples/spineboy/export/spineboy-pro.json) 和 [4.3 JSON 示例](https://raw.githubusercontent.com/EsotericSoftware/spine-runtimes/4.3/examples/spineboy/export/spineboy-pro.json)。

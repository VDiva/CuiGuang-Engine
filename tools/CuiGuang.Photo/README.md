# 淬光引擎 · 黄油滑行

这个独立示例复用 CuiGuang.Core 与 CuiGuang.Rendering。厨房、角色、点光源和飞溅在程序中生成，运行时无需模型文件或视频。默认启动窗口使用 Studio 画质。编辑器仍使用 Standard。厨房用实时单帧渲染，室外画廊示例用多次采样累积静帧。

## 运行

在 Windows x64 安装 .NET 10 SDK，在源代码根目录执行以下命令。需要 Direct3D 11，首次还原 NuGet 包需要网络或本地缓存。

```powershell
dotnet run --project tools/CuiGuang.Photo -c Release
```

左键拖动和滚轮控制镜头。Tab 切换跟拍，空格暂停，R 复位，F11 切换全屏，Esc 退出。数字 1、2、3 分别设置 720p、900p 和 1080p。角色沿预设轨迹运动，画面使用程序化木纹、金属高光和着色器飞溅。

## 复现

```powershell
dotnet run --project tools/CuiGuang.Photo -c Release -- --window-check 1600
dotnet run --project tools/CuiGuang.Photo -c Release -- --kitchen work/frames 1920 240
dotnet run --project tools/CuiGuang.Photo -c Release -- work/gallery 3840 24 stock court lotus moon lake
```

- 第一条会启动一个不抢焦点、位于屏幕边缘的窗口，暖机 1.25 秒后采集约 6.15 秒，写入 window-1600.txt。DXGI Flip 表示开启垂直同步的窗口呈现，Readback 表示 WPF 回退。计时基于成功呈现时对应的渲染循环起点，包含调度波动，不能直接测量显示器实际扫描输出。
- 第二条保存 3 张 PNG 并计时。240 表示测试帧数，设为 0 只导图。此模式使用同步 GPU 回读，不含窗口呈现。
- 第三条渲染园林。stock 为默认引擎单帧，其余四张使用 24 次采样与镜像相机，不能将这些静帧当作实时性能演示。

如已安装带 libx264 编码器的 FFmpeg，可用以下命令将厨房动画逐帧导出为 8 秒、1600×900、30 fps 的无声 MP4。将路径替换为本机路径，使用未被占用的新文件名。

```powershell
dotnet run --project tools/CuiGuang.Photo -c Release -- --clip "C:\ffmpeg\bin\ffmpeg.exe" "kitchen.mp4"
```

## 代码入口

- Feast.cs 负责灯光、摄像机和场景更新。Kitchen、Tabletop、Rider 与 Buddy 通过 CookMesh 生成几何体。
- LiveWindow.cs 负责窗口和输入。WindowOutput.cs 通过 DXGI 交换链呈现，在不支持时由 LiveWindow 回退到 WPF 回读路径。
- RenderProfile.cs 定义可选画质。Scene.hlsl 与 Photo.hlsl 使用条件编译，分别处理室内高光和室外镜面、体积光等效果。

# 淬光引擎 v1.0 Preview 第三方组件声明

Rust Studio 使用 GPUI、gpui_platform 和 Windows 系统接口。解析后的依赖见 `src/CuiGuang.StudioRust/Cargo.lock`，发布目录下的 `licenses/Rust-packages.txt` 记录目标平台的运行时依赖。相关依赖的许可文件随附于 `licenses`。引擎的 `cuiguang_native` 模块使用 Rayon、rayon-core、either 和 Crossbeam 系列库进行并行计算，具体版本见 `src/CuiGuang.Native/Cargo.lock`，随包提供 MIT 许可。

以下声明适用于列出的第三方组件。依赖版本来自 `CuiGuang.Editor` 的 Release 运行时清单。通用 MIT 许可正文见本页末尾。

编辑器及可选的三维物理运行时使用 BepuPhysics 和 BepuUtilities 2.4.0，编辑器在 `AssetEditors/Licenses/`、导出游戏在 `Licenses/` 附带 `Apache-2.0.txt` 和 `README.md`。音频编辑、游戏预览和播放器使用 [NAudio.Core、NAudio.WinMM 和 NAudio.Wasapi 2.2.1](https://github.com/naudio/NAudio)，Copyright (c) Mark Heath 2023。适用下方的 MIT 许可，同一目录另附 `NAudio.txt`。

## 本地立绘识别

编辑器和 StudioBridge 使用 [OpenCV Zoo 的 MediaPipe Pose 模型](https://github.com/opencv/opencv_zoo/tree/main/models/pose_estimation_mediapipe)。仓库中的 `pose_estimation_mediapipe_2023mar.onnx` 是未修改的模型，许可证见 `src/Shared/Portrait/MediaPipe-LICENSE.txt`（Apache 2.0）。推理使用 [Microsoft ONNX Runtime 1.23.2](https://github.com/microsoft/onnxruntime/tree/v1.23.2)（MIT）。发行包的 `Licenses/` 目录附带模型、推理库和第三方声明。游戏播放器读取已生成的角色和 PNG，无需加载这些推理组件。

## 音视频播放

编辑器和播放器通过 [LibVLCSharp 3.10.2](https://code.videolan.org/videolan/LibVLCSharp/-/tree/3082c09ca955131c705fc4767fde03e9c4a14999) 动态加载 [LibVLC 3.0.24](https://code.videolan.org/videolan/vlc/-/tree/3.0.24)。LibVLC 版权所有 © 1996–2026 VideoLAN and VLC Authors。

VideoLAN 在这两个 NuGet 包中均声明采用 LGPL 2.1 或更高版本。Windows x64 发布目录中的 `libvlc/win-x64/` 包含原生动态库、插件和许可正文 `LGPL-2.1.txt`。

## 编译器

编辑器包含 .NET 10 SDK 提供的 Microsoft.CodeAnalysis 与 Microsoft.CodeAnalysis.CSharp。Roslyn 编译器的版权声明为 Copyright (c) .NET Foundation and Contributors。许可正文见下方 MIT 文本以及随包附带的 .NET 声明。

## NuGet 依赖

模型工作台和独立美术工具使用 [Ufbx.NET 0.23.0-alpha.0.4](https://www.nuget.org/packages/Ufbx.NET/0.23.0-alpha.0.4) 导入 FBX。该库是 ufbx 的 C# 移植版，Copyright (c) 2020 Samuli Raivio，采用 MIT 许可。许可全文随组件放在 Licenses/Ufbx.NET.txt。

StudioBridge 的 MCP 服务使用 [ModelContextProtocol.Core 2.5.0](https://www.nuget.org/packages/ModelContextProtocol.Core/2.5.0)，© Model Context Protocol a Series of LF Projects, LLC. 许可见 [Apache 2.0](https://licenses.nuget.org/Apache-2.0) 和发布目录的 `bridge/Licenses/Apache-2.0.txt`。间接依赖 Microsoft.Extensions.AI.Abstractions 11.1.0、Microsoft.Extensions.DependencyInjection.Abstractions、Microsoft.Extensions.Logging.Abstractions 和 System.Diagnostics.DiagnosticSource 11.0.1，© Microsoft Corporation 和 .NET Foundation 贡献者，适用下方 MIT 许可。

| 组件 | 版本 | 引用方式 | 对应版本的许可证 |
| --- | --- | --- | --- |
| Kcp | 2.7.1 | 直接 | [Kcp](https://github.com/KumoKyaku/kcp/blob/b2a967737318aec81c08ba317fd727d5891ed4e8/LICENSE) |
| [LibVLCSharp](https://www.nuget.org/packages/LibVLCSharp/3.10.2) | 3.10.2 | 直接 | [LGPL-2.1-or-later](https://licenses.nuget.org/LGPL-2.1-or-later) |
| [VideoLAN.LibVLC.Windows](https://www.nuget.org/packages/VideoLAN.LibVLC.Windows/3.0.24) | 3.0.24 | 直接 | [LGPL-2.1-or-later](https://licenses.nuget.org/LGPL-2.1-or-later) |
| Steamworks.NET | 2024.8.0 | 直接 | [Steamworks.NET](https://github.com/rlabrecque/Steamworks.NET/blob/2024.8.0/LICENSE.txt) |
| SharpGLTF.Core | 1.0.6 | 直接 | [SharpGLTF](https://github.com/vpenades/SharpGLTF/blob/5153478a209ca2e276d8092f7166ff9d7ae4974f/LICENSE) |
| SharpZipLib | 1.4.2 | 直接 | [SharpZipLib](https://github.com/icsharpcode/SharpZipLib/blob/33f64eb0f28cdd2b084cb822fcc224c7c5aba553/LICENSE.txt) |
| Vortice.Direct3D11 | 3.6.2 | 直接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.MediaFoundation | 3.6.2 | 直接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.Direct3D9 | 3.6.2 | 直接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.D3DCompiler | 3.6.2 | 直接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.DirectX | 3.6.2 | 间接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.DXGI | 3.6.2 | 间接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.Mathematics | 1.9.2 | 间接 | [Vortice.Mathematics](https://github.com/amerkoleci/Vortice.Mathematics/blob/f712049b1c3cd1671240af6a8ae22a635c4c34dd/LICENSE) |
| SharpGen.Runtime | 2.2.0-beta | 间接 | [SharpGenTools](https://github.com/SharpGenTools/SharpGenTools/blob/a22348d2e1ff76dfbdc51d68800ed31e991d8b32/LICENSE.txt) |
| SharpGen.Runtime.COM | 2.2.0-beta | 间接 | [SharpGenTools](https://github.com/SharpGenTools/SharpGenTools/blob/a22348d2e1ff76dfbdc51d68800ed31e991d8b32/LICENSE.txt) |

## 版权声明

上游许可证及 NuGet 元数据中的版权年份有差异时，两份声明均予保留。

### Kcp

Copyright (c) 2019 云却

### Steamworks.NET

Copyright (c) 2013-2022 Riley Labrecque

Steamworks.NET 使用下方的 MIT 许可。引擎不附带 Valve 的 `steam_api64.dll`，Steam 游戏由开发者从自己的 Steamworks SDK 提供该文件。

### SharpGLTF.Core

- Copyright (c) 2019 Vicente Penades
- Copyright (c) 2025 Vicente Penades

### SharpZipLib

- Copyright © 2000-2018 SharpZipLib Contributors
- Copyright © 2000-2022 SharpZipLib Contributors

### Vortice.Direct3D11, Vortice.MediaFoundation, Vortice.Direct3D9, Vortice.D3DCompiler, Vortice.DirectX, Vortice.DXGI, Vortice.Mathematics

Copyright (c) Amer Koleci and Contributors

### SharpGen.Runtime, SharpGen.Runtime.COM

- Copyright (c) 2010-2017 Alexandre Mutel, 2017 Jeremy Koritzinsky
- (c) 2010-2017 Alexandre Mutel, 2017-2023 Jeremy Koritzinsky, 2023-2024 Amer Koleci

### .NET Windows x64 应用程序宿主

[Microsoft.NETCore.App.Host.win-x64](https://www.nuget.org/packages/Microsoft.NETCore.App.Host.win-x64/10.0.16) 10.0.16

Copyright (c) .NET Foundation and Contributors

All rights reserved.

## The MIT License (MIT)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## UnityFrameWork

为源自早期示例的素材与代码保留以下许可。

MIT License

Copyright (c) 2026 VDiva

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

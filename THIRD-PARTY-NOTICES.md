# 淬光引擎 v1.0 Preview 第三方组件声明

Rust Studio 使用 GPUI、gpui_platform 和 Windows 系统接口。解析后的依赖见 `src/CuiGuang.StudioRust/Cargo.lock`，发布目录下的 `licenses/Rust-packages.txt` 记录目标平台的运行时依赖。相关依赖的许可文件随附于 `licenses`。引擎的 `cuiguang_native` 模块使用 Rayon、rayon-core、either 和 Crossbeam 系列库进行并行计算，具体版本见 `src/CuiGuang.Native/Cargo.lock`，随包提供 MIT 许可。

以下声明适用于列出的第三方组件。依赖版本来自 `CuiGuang.Editor` 的 Release 运行时清单。通用 MIT 许可正文见本页末尾。

编辑器的物理场景使用 BepuPhysics 和 BepuUtilities 2.4.0，发布包附带 `AssetEditors/Licenses/Apache-2.0.txt` 和 `README.md`。音频编辑和 Rust Studio 游戏预览使用 [NAudio.Core 和 NAudio.WinMM 2.2.1](https://github.com/naudio/NAudio)，Copyright (c) Mark Heath 2023。适用下方的 MIT 许可，发布包另附 `AssetEditors/Licenses/NAudio.txt`。

## 编译器

编辑器包含 .NET 8 SDK 提供的 Microsoft.CodeAnalysis 与 Microsoft.CodeAnalysis.CSharp。Roslyn 编译器的版权声明为 Copyright (c) .NET Foundation and Contributors。许可正文见下方 MIT 文本以及随包附带的 .NET 声明。

## NuGet 依赖

| 组件 | 版本 | 引用方式 | 对应版本的许可证 |
| --- | --- | --- | --- |
| SharpGLTF.Core | 1.0.6 | 直接 | [SharpGLTF](https://github.com/vpenades/SharpGLTF/blob/5153478a209ca2e276d8092f7166ff9d7ae4974f/LICENSE) |
| Vortice.Direct3D11 | 3.6.2 | 直接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.Direct3D9 | 3.6.2 | 直接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.D3DCompiler | 3.6.2 | 直接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.DirectX | 3.6.2 | 间接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.DXGI | 3.6.2 | 间接 | [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows/blob/cd916a03f206165bec67982ed501e88820d4182b/LICENSE) |
| Vortice.Mathematics | 1.9.2 | 间接 | [Vortice.Mathematics](https://github.com/amerkoleci/Vortice.Mathematics/blob/f712049b1c3cd1671240af6a8ae22a635c4c34dd/LICENSE) |
| SharpGen.Runtime | 2.2.0-beta | 间接 | [SharpGenTools](https://github.com/SharpGenTools/SharpGenTools/blob/a22348d2e1ff76dfbdc51d68800ed31e991d8b32/LICENSE.txt) |
| SharpGen.Runtime.COM | 2.2.0-beta | 间接 | [SharpGenTools](https://github.com/SharpGenTools/SharpGenTools/blob/a22348d2e1ff76dfbdc51d68800ed31e991d8b32/LICENSE.txt) |

## 版权声明

上游许可证及 NuGet 元数据中的版权年份有差异时，两份声明均予保留。

### SharpGLTF.Core

- Copyright (c) 2019 Vicente Penades
- Copyright (c) 2025 Vicente Penades

### Vortice.Direct3D11, Vortice.Direct3D9, Vortice.D3DCompiler, Vortice.DirectX, Vortice.DXGI, Vortice.Mathematics

Copyright (c) Amer Koleci and Contributors

### SharpGen.Runtime, SharpGen.Runtime.COM

- Copyright (c) 2010-2017 Alexandre Mutel, 2017 Jeremy Koritzinsky
- (c) 2010-2017 Alexandre Mutel, 2017-2023 Jeremy Koritzinsky, 2023-2024 Amer Koleci

### .NET Windows x64 应用程序宿主

[Microsoft.NETCore.App.Host.win-x64](https://www.nuget.org/packages/Microsoft.NETCore.App.Host.win-x64/8.0.28) 8.0.28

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

适用于移植的框架接口及运行时实现。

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

# APN 0.1.0 · 运行依赖和授权边界

源码和界面独立实现。版本与完整性记录见各项目 packages.lock.json、web/package-lock.json 和 global.json。下列是本地开发预览的依赖审查索引，非对第三方内容的再许可。未执行公开发布。对外分发前须核对各原生二进制和运行库随附的完整第三方声明。

- .NET 10 / WPF / Microsoft.Data.Sqlite：MIT；.NET 发布目录含对应第三方声明。https://github.com/dotnet/runtime
- SQLite：公有领域；SQLitePCLRaw：Apache-2.0。https://sqlite.org/copyright.html 和 https://github.com/ericsink/SQLitePCL.raw
- Vortice.Windows：MIT。https://github.com/amerkoleci/Vortice.Windows
- OpenCvSharp4 4.14.0.20261127 和 runtime.win.slim：Apache-2.0。使用 slim 原生库，不捆绑 FFmpeg。https://github.com/shimat/opencvsharp
- OpenCV：Apache-2.0。https://opencv.org/license/
- ONNX Runtime 1.32.0：MIT。https://github.com/microsoft/onnxruntime
- Edge WebView2 SDK 1.0.4402.50：受 Microsoft SDK 单独许可约束，不视为宽松开源包。系统 WebView2 Runtime 并未包含在 ZIP。https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50/License
- React / React DOM 19.3.1、Scheduler：MIT；Leaflet 1.9.4：BSD-2-Clause。打包脚本复制其原始 LICENSE 至 licenses。
- TypeScript 6.0.3、Vite 8.4.4 等构建工具仅在开发时使用。
- 工程规则见原立项报告。未将 APAP、ok-ap、ODZZZ 或 MaaFramework 的源代码、地图、图像或模型复制到 APN。游戏名仅用于标识适配目标。

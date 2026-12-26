# KouAppleManager

基于 **.NET 8 / WPF** 的设备管理工具：Apple / Android 设备服务、设备目录与颜色维护、Plist 解析、缩略图生成。

## 解决方案结构

| 工程 | 说明 |
| --- | --- |
| `KouAppleManager` | WPF 桌面应用：视图模型、视图、设备服务、模型、转换器、原生工具封装 |
| `KouAppleManager.Tests` | 单元测试 |

主要服务：Apple 设备服务、Android 设备服务（ADB）、Plist 解析、缩略图与设备目录/颜色目录。

## 环境要求

- Windows 10 / 11（x64）
- .NET 8 SDK

## 构建与运行

```powershell
dotnet restore
dotnet build
dotnet run --project KouAppleManager
```

## 第三方组件

Android 调试使用 ADB 工具（二进制随安装包分发，未纳入版本库）。

## 许可

Copyright © 2026 Kou Shigehiro. 保留所有权利。

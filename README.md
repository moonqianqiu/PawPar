# PawPar 🐾

PawPar 是一个面向 Windows 的现代化 PAR2 恢复工具图形界面，基于 **WPF + .NET 10**，使用系统内置的 Win11 Fluent 主题，并通过捆绑的 [par2cmdline-turbo](https://github.com/animetosho/par2cmdline-turbo) 提供创建、校验与修复能力。

## 功能

- **创建恢复卷**：拖拽或选择文件/文件夹，设置冗余率、块大小、恢复文件数和输出位置，生成标准 PAR2 恢复卷
- **校验文件**：检查数据文件是否完好，明确提示“完好 / 可修复 / 无法修复”
- **修复文件**：依据 `.par2` 恢复卷重建损坏或缺失的源文件
- **现代界面**：Win11 Fluent 风格、浅色 / 深色 / 跟随系统主题、拖拽支持、实时进度与运行日志
- **轻量**：框架依赖发布（需要 .NET 10 Desktop Runtime），应用本体只有几 MB
- **便携**：配置保存在 `PawPar.exe` 同目录的 `settings.json`，不写注册表；仅当程序目录只读（如安装在 Program Files）时才回退到 `%APPDATA%\PawPar`

## 系统要求

- Windows 10 / 11（x64）
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)

## 构建

```powershell
dotnet build PawPar.slnx -c Release
```

## 发布（框架依赖，体积最小）

```powershell
dotnet publish src\PawPar\PawPar.csproj -c Release -r win-x64 --self-contained false -o publish
```

发布目录中会包含 `PawPar.exe` 以及 `backend\par2.exe`（par2cmdline-turbo 1.5.0）。

## 命令行参数

可以把文件或文件夹路径作为参数直接传给 `PawPar.exe`，启动后会自动加入创建列表：

```powershell
PawPar.exe "D:\data\project"
```

## 目录结构

```
assets/backend/       捆绑的 par2cmdline-turbo 后端（GPLv2）与许可证
src/PawPar/           WPF 应用源码
  Assets/             应用图标
  Models/             数据模型
  Services/           主题、设置、DWM 外观、par2 进程执行与输出解析
  Themes/             浅色 / 深色配色与控件样式
  MainWindow.xaml     主界面
```

## 第三方组件

本程序捆绑 [par2cmdline-turbo](https://github.com/animetosho/par2cmdline-turbo) v1.5.0（GPL-2.0），详见 `THIRD-PARTY-NOTICES.md` 与 `assets/backend/COPYING`。
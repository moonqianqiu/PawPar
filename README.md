# PawPar 🐾

[![Release](https://img.shields.io/github/v/release/moonqianqiu/PawPar?display_name=tag&style=flat-square)](https://github.com/moonqianqiu/PawPar/releases)
[![CI](https://img.shields.io/github/actions/workflow/status/moonqianqiu/PawPar/ci.yml?branch=master&style=flat-square)](https://github.com/moonqianqiu/PawPar/actions/workflows/ci.yml)
[![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square&logo=windows11&logoColor=white)](#下载与运行)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white)](#下载与运行)
[![License](https://img.shields.io/github/license/moonqianqiu/PawPar?style=flat-square)](LICENSE)

PawPar 是一个面向 Windows 的现代化 PAR2 恢复工具图形界面，基于 **WPF + .NET 10** 与系统内置的 Win11 Fluent 主题，调用捆绑的 [par2cmdline](https://github.com/Parchive/par2cmdline) 完成创建恢复卷、校验与修复。

![PawPar 创建恢复卷（浅色主题）](doc/images/create-light.png)

## 功能亮点

- **创建恢复卷**：拖拽或选择文件 / 文件夹，支持按冗余率或恢复块数生成，自动按基准粒度选择块大小，默认采用统一分卷并自动决定恢复文件数，也可切换可变 / 限制单卷（可自定义单卷大小上限，留空按最大源文件限制块数）方案与配置内存 / 线程 / 并行哈希 / 自定义基准目录等高级选项，并实时预估块大小、源块、恢复块、恢复占比、恢复数据、恢复卷与创建效率。
- **校验与修复**：同一页面管理待校验的 `.par2` 目标，逐文件展示完好 / 损坏 / 缺失状态与可用数据块比例；支持「损坏时自动修复」与「修复后自动复验」，也可在队列页选中「可修复」任务批量手动修复。
- **任务队列**：创建、校验、修复任务按顺序串行执行；支持多选移除、批量修复、「立即执行」与「加入队列」、取消当前任务，以及查看已完成任务的逐文件结果。队列不持久化，退出前若仍有等待任务会先确认。
- **修复后清理**：修复成功后可选择删除本次产生的 `.1` 备份文件，以及 `.par2` 主文件与同名 `.vol*.par2` 恢复卷，支持移至回收站；开启自动复验时，恢复卷会等复验通过后再删除。
- **现代界面**：Win11 Fluent 风格、随浅色 / 深色主题自动变色的矢量侧栏徽标、浅色 / 深色 / 跟随系统主题、中英双语实时切换、拖拽与悬停遮罩、实时进度与可展开运行日志。
- **轻量便携**：框架依赖发布时应用本体仅几 MB；配置保存在 `PawPar.exe` 同目录的 `settings.json`，不写注册表（程序目录只读时才回退到 `%APPDATA%\PawPar`）。

## 下载与运行

从 [Releases](https://github.com/moonqianqiu/PawPar/releases) 下载最新版本：

| 下载文件 | 说明 |
| --- | --- |
| `PawPar-<tag>-win-x64-framework-dependent.zip` | 框架依赖单文件，需要安装 .NET 10 Desktop Runtime |
| `PawPar-<tag>-win-x64-self-contained.zip` | 自包含单文件（已压缩），无需安装 .NET 运行时 |

**系统要求**：Windows 10 / 11（x64）；框架依赖版本需要 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)。

解压后目录包含 `PawPar.exe`、`backend\par2.exe`、`backend\COPYING`、`LICENSE`、`THIRD-PARTY-NOTICES.md` 与 `README.md`（发布包只附带 README 文档，详细文档见仓库 `doc\` 目录）。`par2.exe` 不打包进 `PawPar.exe`，始终作为独立后端文件放在 `backend\` 中。

## 快速开始

1. 在「创建恢复卷」页添加文件或文件夹（支持拖拽），调整冗余率 / 恢复块数等选项，然后选择「立即执行」或「加入队列」。
2. 在「校验修复」页添加 `.par2` 文件或扫描文件夹，按需勾选自动修复 / 自动复验，然后立即校验或加入队列。
3. 在「队列」页查看任务进度与结果；选中任务可查看逐文件详细报告，选中「可修复」的校验任务可点击「修复选中项」手动修复。

完整功能与快捷键说明见 [功能详解](doc/features.md)。

## 界面预览

| 任务队列与逐文件结果 | 创建恢复卷（深色主题） |
| --- | --- |
| ![队列页](doc/images/queue-light.png) | ![深色主题](doc/images/create-dark.png) |

## 文档

- [功能详解](doc/features.md)：创建、校验修复、队列、清理、设置、快捷键与命令行参数
- [构建与发布](doc/development.md)：项目结构、本地构建与运行、单元测试 / E2E、发布流程
- [更新历史](CHANGELOG.md)：各版本新增、变更与修复记录

## 许可证与第三方组件

PawPar 自身源码采用 [Mozilla Public License 2.0 (MPL-2.0)](LICENSE)。

程序捆绑的 [par2cmdline](https://github.com/Parchive/par2cmdline) v2.0.0 是独立的第三方可执行程序，仍遵循其自身的 GPL-2.0 许可证，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 [assets/backend/COPYING](assets/backend/COPYING)。
# PawPar 🐾

PawPar 是一个面向 Windows 的现代化 PAR2 恢复工具图形界面，基于 **WPF + .NET 10**，使用系统内置的 Win11 Fluent 主题，并通过捆绑的 [par2cmdline-turbo](https://github.com/animetosho/par2cmdline-turbo) 提供创建、校验与修复能力。

## 功能

- **创建恢复卷**：拖拽或选择文件/文件夹；冗余率滑条与预设，或直接指定恢复块数；块大小、恢复卷大小方案（可变 / 统一 / 限制）、恢复文件数和输出位置可调；高级选项支持内存上限、线程数、并行哈希与自定义基准目录；实时预估源块、恢复块与恢复数据大小
- **校验文件**：逐文件展示完好 / 损坏 / 缺失状态，统计卡显示各状态数量与可用数据块比例；可修复时支持一键“立即修复”
- **修复文件**：依据 `.par2` 恢复卷重建损坏或缺失的源文件，并展示修复后的逐文件结果
- **修复后清理（可选，默认关闭）**：修复成功后可按需删除本次产生的 `.1` 备份文件、删除 `.par2` 主文件及同名 `.vol*.par2` 恢复卷，并支持移至回收站
- **设置页**：集中管理主题、界面语言、默认创建选项（冗余率 / 块大小 / 恢复文件数）、修复后清理开关与快捷键说明
- **中英双语**：设置页可即时切换简体中文 / English，界面与运行提示同步更新
- **键盘快捷键**：`Ctrl+O` 添加文件 / 选择 `.par2`、`Ctrl+Shift+O` 添加文件夹、`Delete` 移除选中项、`Ctrl+1~4` 切换页面、`F5` 开始当前任务、`Esc` 取消
- **流程闭环**：创建完成后可直接「校验刚创建的恢复卷」
- **现代界面**：Win11 Fluent 风格、浅色 / 深色 / 跟随系统主题、拖拽与悬停遮罩、实时进度与可展开运行日志
- **轻量**：框架依赖发布（需要 .NET 10 Desktop Runtime），应用本体只有几 MB
- **便携**：配置保存在 `PawPar.exe` 同目录的 `settings.json`，不写注册表；仅当程序目录只读（如安装在 Program Files）时才回退到 `%APPDATA%\PawPar`

## 系统要求

- Windows 10 / 11（x64）
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)

## 构建

```powershell
dotnet build PawPar.slnx -c Release
```

`src/` 中只保存源代码。通过根目录 `Directory.Build.props` 的 `UseArtifactsOutput`，所有编译产物与中间文件都会输出到仓库根目录的 `artifacts/`（已被 `.gitignore` 忽略）：

```
artifacts/bin/PawPar/<Configuration>/   构建输出
artifacts/obj/PawPar/<Configuration>/   中间文件
```

## 发布（框架依赖，体积最小）

```powershell
dotnet publish src\PawPar\PawPar.csproj -c Release -r win-x64 --self-contained false -o publish
```

发布目录中会包含 `PawPar.exe` 以及 `backend\par2.exe`（par2cmdline-turbo 1.5.0）。`publish/` 位于仓库根目录（已在 `.gitignore` 中忽略），不会写入 `src/`。

本地 `publish/` 仅用于自测和快速运行，不提交到仓库。GitHub Actions 会在推送 `v*` 标签时自动构建并上传 `PawPar-<tag>-win-x64.zip` 到 GitHub Release；该压缩包是框架依赖版，需要安装 .NET 10 Desktop Runtime。

## 命令行参数

可以把文件或文件夹路径作为参数直接传给 `PawPar.exe`，启动后会自动加入创建列表：

```powershell
PawPar.exe "D:\data\project"
```

## 目录结构

```
assets/backend/       捆绑的 par2cmdline-turbo 后端（GPLv2）与许可证
Directory.Build.props 将 bin / obj 统一重定向到根目录 artifacts/
src/PawPar/           WPF 应用源码
  Assets/             应用图标
  Models/             数据模型
  Services/           主题、设置、本地化（Loc）、清理、DWM 外观、par2 进程执行与输出解析
  Themes/             浅色 / 深色配色、控件样式与中英文字符串资源
  MainWindow.xaml     主界面
```

## 许可证

PawPar 自身源码采用 [Mozilla Public License 2.0 (MPL-2.0)](LICENSE)。

程序捆绑的 [par2cmdline-turbo](https://github.com/animetosho/par2cmdline-turbo) v1.5.0 是独立的第三方可执行程序，仍遵循其自身的 GPL-2.0 许可证，详见 `THIRD-PARTY-NOTICES.md` 与 `assets/backend/COPYING`。

## 第三方组件

本程序捆绑 [par2cmdline-turbo](https://github.com/animetosho/par2cmdline-turbo) v1.5.0（GPL-2.0），详见 `THIRD-PARTY-NOTICES.md` 与 `assets/backend/COPYING`。
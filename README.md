# PawPar 🐾

PawPar 是一个面向 Windows 的现代化 PAR2 恢复工具图形界面，基于 **WPF + .NET 10**，使用系统内置的 Win11 Fluent 主题，并通过捆绑的 [par2cmdline](https://github.com/Parchive/par2cmdline) 提供创建、校验与修复能力。

## 功能

- **创建恢复卷**：拖拽或选择文件/文件夹（递归扫描文件夹时跳过目录联结/符号链接，避免重复收录与循环）；冗余率滑条与预设，或直接指定恢复块数；自动块大小按文件总大小选择合理粒度（其中小/大/多文件场景分别处理，支持手动覆盖），分卷方案支持可变（par2 默认）、统一（-u，可选自动或手动恢复文件数；自动时每卷至少 8 个恢复块且分卷效率损失不超过 3 个百分点，最多 4 个）与限制（-l），并可指定输出位置；高级选项支持内存上限、线程数、并行哈希与自定义基准目录；实时预估源块、恢复块、恢复数据大小与创建效率；配置完成后点「立即执行」马上生成，或点「加入队列」稍后与其他任务一起运行（完成时在队列中显示实际效率）
- **校验修复**：在同一页面管理待校验的 `.par2` 目标——可多选添加文件，或扫描文件夹（自动收录主 `.par2`、跳过 `.vol*.par2` 分卷），也支持拖拽添加；「立即执行」马上校验，「加入队列」则排入队列稍后运行。逐文件展示完好 / 损坏 / 缺失状态与可用数据块比例；页面提供两个会被记住的勾选项：「损坏时自动修复」让可修复的损坏自动追加修复任务并紧随该次校验执行，「修复后自动复验」在任意修复任务成功后自动追加一次校验，确认文件已完全恢复；也可在队列页选中「可修复」任务后点「修复选中项」手动修复
- **任务队列**：独立的「队列」页按顺序串行执行创建 / 校验 / 修复任务；支持按住 `Ctrl` / `Shift` 多选队列项，批量移除或对多个「可修复」任务批量执行「修复选中项」（立即修复且不影响其他等待任务）；工具条提供「开始队列」（执行全部等待任务）；「立即执行」只运行当前提交的任务，其余等待任务保持等待；运行期间锁定界面（仍可取消当前任务，取消后后续任务保持等待）；每个任务显示状态、类型、目标与进度/结果，选中已完成任务可查看其逐文件详细结果；支持移除选中任务（不可移除运行中的任务）与「清空已完成」；队列不持久化，退出时若仍有等待任务会先弹窗确认；侧栏会显示队列中的等待/运行数量
- **修复后清理（可选，默认关闭）**：修复成功后可按需删除本次产生的 `.1` 备份文件、删除 `.par2` 主文件及同名 `.vol*.par2` 恢复卷，并支持移至回收站；若同时开启「修复后自动复验」，恢复卷会等到复验通过后再删除，复验未通过时保留以便继续修复
- **设置页**：集中管理主题、界面语言、默认创建选项（冗余率 / 块大小 / 恢复文件数）、修复后清理开关与快捷键说明
- **中英双语**：设置页可即时切换简体中文 / English，界面与运行提示同步更新
- **键盘快捷键**：`Ctrl+O` 添加文件 / 添加校验目标、`Ctrl+Shift+O` 添加文件夹 / 扫描校验文件夹、`Delete` 移除选中项、`Ctrl+1~4` 切换页面（创建 / 校验修复 / 队列 / 设置）、`F5` 当前页主操作（立即执行 / 开始队列）、`Esc` 取消
- **流程闭环**：创建完成后可直接「校验刚创建的恢复卷」，自动切到队列页并开始校验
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

## 本地运行

```powershell
dotnet build src\PawPar\PawPar.csproj -c Release -r win-x64
```

输出位于 `artifacts\bin\PawPar\release_win-x64\`，可直接运行其中的 `PawPar.exe`（同目录的 `backend\par2.exe` 为 par2cmdline 2.0.0）。`artifacts/` 已在 `.gitignore` 中忽略，源码目录和仓库根目录都不会生成构建产物。

## 测试

```powershell
dotnet test PawPar.slnx -c Release
```

单元测试位于 `tests/PawPar.Tests`（xUnit），覆盖 par2 输出解析、块大小 / 恢复块换算 / 分卷布局自动规划、源文件收集、创建前预检与修复后清理逻辑；CI 在构建后会执行该测试。

端到端 UI 自动化测试位于 `tests/e2e/pawpar_e2e.ps1`，会驱动真实的 `PawPar.exe` 验证创建（含可变分卷、实际效率忽略同名相似文件与输出路径/同名旧分卷冲突校验）、自动修复、修复后复验及恢复卷延迟清理（复验未通过时保留恢复卷）、缺失源文件预检、`@` 开头文件名校验、「校验刚创建的恢复卷」不干扰其他等待任务、队列多选与退出确认等流程（使用临时目录，并自动备份 / 还原 exe 旁的 `settings.json`）。先构建 `win-x64` Release，再用 Windows PowerShell 5.1 运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\e2e\pawpar_e2e.ps1
```

## 下载版本与发布

推送形如 `vX.Y.Z` 的 tag 会触发 GitHub Actions 发布两个压缩包，tag 中的版本号会注入程序版本：

| 下载文件 | 说明 |
| --- | --- |
| `PawPar-<tag>-win-x64-framework-dependent.zip` | `PawPar.exe` 为框架依赖单文件，需要安装 .NET 10 Desktop Runtime |
| `PawPar-<tag>-win-x64-self-contained.zip` | `PawPar.exe` 为自包含单文件（已压缩），无需安装 .NET 运行时 |

两个包解压后的结构均为 `PawPar.exe` + `backend\par2.exe` + `backend\COPYING`，并附带 `LICENSE`、`THIRD-PARTY-NOTICES.md`、`README.md`。`par2.exe` 不打包进 `PawPar.exe`，始终作为独立后端文件放在 `backend\` 目录中。

发布流程：

```powershell
git tag v0.2.0
git push origin v0.2.0
```

`.github/workflows/ci.yml` 在 push `master`、Pull Request 和手动触发时执行 Release 构建与单元测试；`.github/workflows/release.yml` 在推送 `v*` tag 时构建两个单文件压缩包并创建或更新 GitHub Release。

本地试发布单文件版本：

```powershell
dotnet publish src\PawPar\PawPar.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts\publish\framework-dependent
dotnet publish src\PawPar\PawPar.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o artifacts\publish\self-contained
```

## 命令行参数

可以把文件或文件夹路径作为参数直接传给 `PawPar.exe`，启动后会自动加入创建列表：

```powershell
PawPar.exe "D:\data\project"
```

## 目录结构

```
assets/backend/       捆绑的 par2cmdline 后端（GPLv2）与许可证
.github/workflows/    CI 构建检查与 tag 自动发布工作流
Directory.Build.props 将 bin / obj 统一重定向到根目录 artifacts/
src/PawPar/           WPF 应用源码
  Assets/             应用图标
  Models/             数据模型
  Services/           主题、设置、本地化（Loc）、清理、DWM 外观、par2 进程执行、输出解析、源文件收集与创建前预检
  Themes/             浅色 / 深色配色、控件样式与中英文字符串资源
  MainWindow.xaml     主界面
tests/PawPar.Tests/   单元测试（xUnit）
tests/e2e/            端到端 UI 自动化脚本（Windows PowerShell 5.1）
```

## 许可证

PawPar 自身源码采用 [Mozilla Public License 2.0 (MPL-2.0)](LICENSE)。

程序捆绑的 [par2cmdline](https://github.com/Parchive/par2cmdline) v2.0.0 是独立的第三方可执行程序，仍遵循其自身的 GPL-2.0 许可证，详见 `THIRD-PARTY-NOTICES.md` 与 `assets/backend/COPYING`。

## 第三方组件

本程序捆绑 [par2cmdline](https://github.com/Parchive/par2cmdline) v2.0.0（GPL-2.0），详见 `THIRD-PARTY-NOTICES.md` 与 `assets/backend/COPYING`。
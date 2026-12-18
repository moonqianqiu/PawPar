# 构建与发布

## 环境要求

- Windows 10 / 11（x64）
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（构建与测试）
- Windows PowerShell 5.1（仅端到端 UI 自动化测试需要，`pwsh` 7 无法加载 `UIAutomationClient`）

## 项目结构

```
assets/backend/       捆绑的 par2cmdline 后端（GPLv2）与许可证
assets/icon/          应用图标矢量源文件
doc/                  功能文档与界面截图
.github/workflows/    CI 构建检查与 tag 自动发布工作流
Directory.Build.props 将 bin / obj 统一重定向到根目录 artifacts/
src/PawPar/           WPF 应用源码
  Assets/             应用图标
  Controls/           结果详情控件
  Models/             数据模型
  Services/           主题、设置、本地化（Loc）、清理、DWM 外观、par2 进程执行、输出解析、源文件收集与创建前预检
  Themes/             浅色 / 深色配色、控件样式与中英文字符串资源
  MainWindow.xaml     主界面
tests/PawPar.Tests/   单元测试（xUnit）
tests/e2e/            端到端 UI 自动化脚本（Windows PowerShell 5.1）
```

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

## 测试与格式检查

```powershell
dotnet test PawPar.slnx -c Release
dotnet format PawPar.slnx --verify-no-changes --no-restore
```

单元测试位于 `tests/PawPar.Tests`（xUnit），覆盖 par2 输出解析、块大小 / 恢复块换算 / 分卷布局自动规划、源文件收集、创建前预检与修复后清理逻辑；CI 在构建后会执行该测试。

端到端 UI 自动化测试位于 `tests/e2e/pawpar_e2e.ps1`，会驱动真实的 `PawPar.exe` 验证创建（含可变分卷、实际效率忽略同名相似文件与输出路径 / 同名旧分卷冲突校验）、自动修复、修复后复验及恢复卷延迟清理（复验未通过时保留恢复卷）、缺失源文件预检、`@` 开头文件名创建后的自动校验且不干扰其他等待任务、提交创建后清空输入、队列多选与退出确认等流程（使用临时目录，并自动备份 / 还原 exe 旁的 `settings.json`）。先构建 `win-x64` Release，再用 Windows PowerShell 5.1 运行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests\e2e\pawpar_e2e.ps1
```

## 发布

推送形如 `vX.Y.Z` 的 tag 会触发 GitHub Actions 发布两个压缩包，tag 中的版本号会注入程序版本：

| 下载文件 | 说明 |
| --- | --- |
| `PawPar-<tag>-win-x64-framework-dependent.zip` | `PawPar.exe` 为框架依赖单文件，需要安装 .NET 10 Desktop Runtime |
| `PawPar-<tag>-win-x64-self-contained.zip` | `PawPar.exe` 为自包含单文件（已压缩），无需安装 .NET 运行时 |

两个包解压后的结构均为 `PawPar.exe` + `backend\par2.exe` + `backend\COPYING`，并附带 `README.md` 以及必需的 `LICENSE`、`THIRD-PARTY-NOTICES.md`；发布包不再附带 `doc\` 目录与 `CHANGELOG.md`。`par2.exe` 不打包进 `PawPar.exe`，始终作为独立后端文件放在 `backend\` 目录中。

发布前先在 `CHANGELOG.md` 添加对应 `## vX.Y.Z` 小节并更新 `src/PawPar/PawPar.csproj` 中的 `<Version>`，提交后打 tag 并推送；发布工作流会用对应 tag 的小节作为 GitHub Release 说明：

```powershell
git tag -a vX.Y.Z -m "PawPar vX.Y.Z"
git push origin vX.Y.Z
```

`.github/workflows/ci.yml` 在 push `master`、Pull Request 和手动触发时执行 Release 构建与单元测试；`.github/workflows/release.yml` 在推送 `v*` tag 时构建两个单文件压缩包并创建或更新 GitHub Release。

本地试发布单文件版本：

```powershell
dotnet publish src\PawPar\PawPar.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts\publish\framework-dependent
dotnet publish src\PawPar\PawPar.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o artifacts\publish\self-contained
```
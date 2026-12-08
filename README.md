# FluentGit

FluentGit 是一个面向 Windows x64 的原生 WinUI 3 Git 客户端。它调用本机 Git，打开的仓库可以继续与终端、编辑器及其他 Git 客户端共用。项目参考 ezgit 的日常操作和 Fork 的桌面工作流，使用独立设计的中文 Fluent 界面。[ezgit](https://github.com/ajjames/ezgit) · [Fork 功能介绍](https://git-fork.com/)

## 运行

1.1.0 的 Windows x64 便携包位于 `artifacts/FluentGit-1.1.0-win-x64.zip`。解压整个目录后运行 `FluentGit.exe`。目标系统为 Windows 10 版本 2004 及以上，压缩包已包括 .NET 和 Windows App SDK。Git for Windows 需已安装且可从 PATH 运行。本次验收使用 Git 2.54.0.windows.1。

仓库中心支持打开、克隆和初始化仓库。也可将仓库目录作为第一个命令行参数传入。多个仓库在独立标签中打开。首次提交前，可以通过右上角的“更多选项 → 提交者身份”设置该仓库的姓名和邮箱。

## 主要工作流

文件树在语法高亮准备好后显示文件，支持 C/C++、C#、Python、JavaScript、XML 等常用语言。注释、关键字和字符串会随明暗主题换色。“文件 → 偏好设置”提供三组独立的字体和字号：界面、文件树代码、提交差异。界面字号可在 10–24 之间调节，保留标题和辅助文字的层级。提交差异的设置同时适用于统一与并排视图。

标题栏左侧的布局按钮可在顶部标签栏和左侧仓库栏之间切换，也可在“窗口”菜单中直接选择位置。“文件 → 偏好设置 → 强调色”支持跟随 Windows、选择预设颜色，或通过色谱和 `#RRGGBB` 输入自定义颜色。窗口恢复时按仓库变化更新，按 F5 可手动刷新。

| 入口 | 操作 |
| --- | --- |
| 提交历史 | 浏览提交拓扑，按说明、作者、路径、引用或哈希搜索。选中提交可查看更改文件、统一或并排差异及图片前后版本。 |
| 提交与文件菜单 | 检出历史版本、新建分支或标签、拣选或还原提交、查看该版本的文件树、文件历史和逐行追溯。 |
| 版本比较 | 从工具栏或分支、标签菜单打开比较，指定左右两个版本，检查变更路径、重命名和逐文件差异。 |
| 本地更改 | 查看工作树和索引，暂存或撤回文件以及支持的文本区块和行，复用提交说明、提交或修订。文件菜单也可丢弃单个未暂存文件的更改。 |
| 分支与远程 | 点击分支筛选历史，通过分支旁的菜单切换、跟踪、重命名、合并、变基或删除。工具栏提供获取、拉取、推送和发布上游分支。 |
| 标签与储藏 | 创建和删除标签，储藏含未跟踪文件的工作区，查看、应用、弹出或删除储藏。 |
| 交互式变基 | 在工具栏“更多选项”中选择从 HEAD 向前的线性提交范围，调整顺序、改写说明、暂停编辑、合并或丢弃提交。 |
| 冲突解决 | 查看冲突区块，采用一侧、两侧或共同基线，也可手工编辑。确认结果后暂存并继续，或中止当前操作。 |
| 文件树与引用日志 | 按目录查看指定提交的文件，从 HEAD 引用日志选择旧提交，恢复为新分支。 |
| 仓库概览 | 查看所有引用可达的提交数量、贡献者统计、本地分支和标签数量。 |
| 子模块与扩展 | 添加和更新子模块、跟踪或拉取 Git LFS 对象、执行 Git-flow 分支流程、开关仓库提交签名、按需读取 GitHub 未读通知。 |

| 1.1.0 新入口 | 操作 |
| --- | --- |
| 文件、窗口 | 快速启动、工作区集合、恢复已关闭的标签、横向与纵向标签、主题、缩放。 |
| 仓库 → 管理工作树 | 从分支、远程分支、标签或提交建立工作树，打开已有工作树，在裸仓库中管理关联工作树。 |
| 视图 → 提交图筛选 | 控制分支、远程、标签、储藏、引用日志和第一父提交，展开或折叠合并。 |
| 本地更改、储藏和历史菜单 | 导入与导出补丁，按路径预检，在工作树或暂存区应用，显示逐词差异，启动已配置的外部工具。 |
| 仓库 → 二分查找 | 设置已知正常和异常版本，逐步标记正常、异常或跳过，结束后恢复原检出。 |
| 仓库统计、文件大小分布、性能测量 | 按周或月查看作者活动，逐层浏览文件体积，测量 Git 读取耗时。 |
| 拉取请求 | 读取 GitHub、GitLab、Bitbucket Cloud 和 Azure DevOps 的请求，打开网页，取到新的本地分支。 |
| 文件 → 管理自定义操作 | 为仓库或文件设置 Git、外部程序、Git Bash 操作，运行前查看参数，运行后查看输出、错误与退出码。 |

Git LFS 和 Git-flow 使用相应的本地扩展。提交签名使用本机的签名工具和密钥。公开 GitHub 仓库可匿名读取拉取请求，私有仓库及未读通知使用 GitHub CLI 登录。其他托管平台的 API 令牌由“子模块与扩展 → 托管访问令牌”管理。远程 Git 传输使用本机 SSH 或凭据管理器。“文件 → 检查更新”支持查询指定 GitHub 发布仓库的稳定版本。

| 快捷键 | 操作 |
| --- | --- |
| Ctrl+O / Ctrl+L | 选择仓库文件夹 / 输入仓库路径 |
| Ctrl+P / Ctrl+G | 快速启动 / 在提交历史中跳转到提交或引用 |
| Ctrl+F | 在历史中搜索提交，或在本地更改中搜索差异文字 |
| Ctrl+Shift+D / 空格 | 展开或收起提交详情 / 从历史列表查看选中提交信息 |
| Ctrl+↑ / Ctrl+↓ | 在工作区差异中跳至上一或下一改动区块 |
| Ctrl+Shift+. | 在历史中切换引用日志，在工作区中切换忽略文件 |
| Ctrl+Enter | 从提交说明框提交已暂存更改 |
| F5 | 刷新当前仓库 |
| Ctrl+W | 关闭当前仓库标签 |
| Ctrl+Shift+T / Ctrl+PgUp / Ctrl+PgDn | 恢复关闭的标签 / 上一个标签 / 下一个标签 |

## Windows x64 安装版

双击 `FluentGit-*-win-x64-setup.exe` 打开 NSIS 安装向导。首页可选择安装目录与桌面快捷方式。已有旧版时会显示升级前后的版本号，并沿用已记录的安装位置和快捷方式选项。向导通过 Windows Installer 升级早期 MSI 安装的 FluentGit。完成页可以直接启动应用，在 Windows 的“已安装的应用”中可以卸载。安装包内含 .NET 和 WinUI 运行时，Git 操作使用本机的 Git for Windows。

“文件 → 偏好设置”的“常规”页会显示强调色的色块和色值。“字体”页可分别预览界面、文件树和提交差异使用的字体与字号。“高级”页提供更新通道、通知与 Git 命令记录。界面语言支持简体中文和 English。应用语言更改后，FluentGit 会等当前操作结束，自动重启并恢复已打开的仓库标签。点击“恢复默认设置”后可以检查各项设置，再选择应用或取消。

“文件 → 检查更新”会查询 [FluentGit 的 GitHub Releases](https://github.com/doublemarkpro/FluentGit/releases)。稳定版默认只查正式发布，预发布版默认也查预发布。发现新版时，可以在窗口内阅读发布说明、查看安装包大小、下载并查看进度。安装包与 GitHub 发布的 SHA256 一致后，窗口提供“打开安装向导”。缺少可校验的 Windows x64 安装包时，可以打开对应的 GitHub 发布页。

在 Windows 上安装 NSIS 3 后，使用 PowerShell 7.3 或更新版本运行 `./packaging/Build-Installer.ps1`，生成 x64 EXE 和同名 SHA256 校验文件，默认输出至 `artifacts`。便携版 NSIS 可以通过 `-MakeNsis` 指定 makensis.exe 的路径。

## 构建与验证

在安装了 .NET 10 SDK、Windows 构建工具和 Git for Windows 的 x64 Windows 上，从项目根目录使用 PowerShell 7 执行以下命令。

```powershell
dotnet build FluentGit.slnx -c Release
dotnet run --project tests/FluentGit.Smoke/FluentGit.Smoke.csproj -c Release
dotnet publish src/FluentGit/FluentGit.csproj -c Release -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o artifacts/FluentGit-1.1.0-win-x64
$folder = (Resolve-Path artifacts/FluentGit-1.1.0-win-x64).Path
$tempZip = Join-Path (Split-Path $folder) ([guid]::NewGuid().ToString("N") + ".tmp")
[IO.Compression.ZipFile]::CreateFromDirectory($folder, $tempZip)
[IO.File]::Move($tempZip, ($folder + ".zip"), $true)
Get-FileHash ($folder + ".zip") -Algorithm SHA256
```

应用项目位于 `src/FluentGit`，Git 调用与状态解析在 `src/FluentGit.Core`。回归检查使用隔离配置、临时工作树和本地裸仓库。

安装 Git LFS、Git-flow 和 GnuPG 后，自动回归还会验证对象下载、分支发布及签名。运行回归时传入 `-- --public-github` 可额外验证 GitHub 的匿名公开接口。[Fork Windows 逐项验收记录](docs/Fork-Windows-验收.md)

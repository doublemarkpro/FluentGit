# FluentGit

**简体中文** · [English](README.en.md)

FluentGit 是一款使用 WinUI 3 构建的 Windows 桌面 Git 客户端。点选提交图中的节点就能看到那次提交改了哪些文件，也可以切到工作区，只暂存准备提交的几行。FluentGit 调用本机 Git，和终端、编辑器共用同一份工作树与暂存区。

[下载 1.5.0 稳定版 · Windows x64](https://github.com/doublemarkpro/FluentGit/releases/download/v1.5.0/FluentGit-1.5.0-win-x64-setup.exe) · [SHA256 校验文件](https://github.com/doublemarkpro/FluentGit/releases/download/v1.5.0/FluentGit-1.5.0-win-x64-setup.exe.sha256) · [最新稳定版发布页](https://github.com/doublemarkpro/FluentGit/releases/latest)

![FluentGit 中文浅色界面：TrailNotes 的提交图、合并记录，以及所选提交的 Python 代码差异](docs/screenshots/history-zh.png)

## 安装与更新

1. 准备 Windows 10 版本 2004（内部版本 19041）或更高版本的 x64 系统。安装 Git for Windows，并确认在终端中能运行 `git --version`。[Git for Windows](https://gitforwindows.org/)
2. 运行上方的 EXE，在向导中选择安装目录，以及是否创建桌面快捷方式。安装包已包含 .NET 和 Windows App SDK 运行时。
3. 在「仓库中心」打开、克隆或初始化仓库。回到仓库中心可回放上次浏览仓库的最近 12 条提交，逐条查看主题、短哈希和合并时的父提交连线。已有仓库也可以从终端用 `FluentGit.exe "D:\Repos\my-project"` 打开。

在「文件 → 检查更新」可读取 GitHub 发布说明、下载安装包，并在 SHA256 校验通过后打开安装向导。稳定版默认只检查正式发布，可在偏好设置中启用预发布通道。1.1.1 和 1.1.2 遇到 GitHub API 限流时，稳定通道可能只显示发布页链接。可暂时将更新通道改为「稳定版和预发布版」再检查，或运行上方安装包覆盖升级。1.2.0 已修复稳定通道的安装包识别。**使用 preview.8 或 preview.9 的用户**，如果检查更新时闪退，请直接运行上方的稳定版安装包覆盖升级。

## 简易模式

在仓库右上角点击「简易模式」，再点一次即可回到专业模式。FluentGit 会在本机按仓库记住选择。已有仓库首次升级后仍使用专业模式。

1. **检查改动。** 在「本次改动」中点文件名预览差异，用复选框选择要保存的文件。FluentGit 会识别 IAR、Keil、STM32Cube、CMake、Visual Studio、Node.js 和 Python 工程。编译产物和固件默认不勾选。
2. **忽略过程文件。** 对未跟踪文件可单独忽略，也可批量忽略编译产物。可选同目录下的同类文件。规则写入本机的 `info/exclude`，可从「忽略规则」撤销，磁盘文件和团队的 `.gitignore` 保持原样。
3. **保存版本。** 检查或编辑自动填写的说明，点击「保存版本」创建本地 Git 提交。其他文件的暂存状态会保留。部分暂存的文件、冲突及合并中的仓库请切回专业模式处理。
4. **查看和上传。** 「版本记录」可以查看当前分支的提交、文件和差异。点击「上传版本」或勾选「保存后上传」，确认目标分支和所有待上传版本。远端有本机缺少的提交时会停止上传，本地版本仍然保留。

## 功能特性

| 想做什么 | 在 FluentGit 中如何操作 |
| --- | --- |
| 按日期回顾多个项目 | 打开「提交统计」，点「统计仓库」旁的文件夹按钮扫描一个顶层目录，扫描时可看到当前目录和预计进度，完成后可全选或勾选要添加的仓库。设置起止日期后，时间线和日历会按仓库颜色显示提交。热力图按每天的提交次数或文本改动行数着色。点一天可查看各仓库的提交和当天新增、删除的行数。改动行数按新增与删除之和计算，跳过合并提交的差异和二进制文件。结束日期所在月份会显示到月底，筛选范围外的日期用淡色占位。点提交可查看文件与差异。 |
| 从统计列表打开仓库 | 用铅笔设置仓库备注和颜色。有备注时列表只显示备注，悬停可查看原仓库名和完整路径。将名称拖到标签栏，或右键选择「在标签页中打开仓库」。已打开的仓库会直接切换到对应标签，统计勾选保持不变。 |
| 找出一行代码的来历 | 在提交历史中按说明、作者、路径或哈希搜索。选中提交查看改动，也可以打开指定版本的文件树、阅读语法高亮的源码，并逐行追溯提交。 |
| 把混在一起的改动拆成几次提交 | 在「本地更改」并排查看未暂存与已暂存的文件。文本差异支持按文件、区块或所选行暂存和撤回。分别填写提交主题与正文，或修订上一次提交。 |
| 审阅两个版本 | 先单击基准提交，再按住 Ctrl 单击目标提交。两行会同时高亮，详情区列出两个版本之间的改动。点历史右上角的分栏按钮，可将详情放在提交列表下方或右侧。拖动分隔线可调整空间，可查看统一或并排差异、词级变化、重命名和图片对比。右键更改文件，选择「使用外部差异工具…」即可用配置的 Git difftool 对比两个提交中的该文件。 |
| 管理分支和并行开发 | 获取、拉取、推送，管理上游分支、标签和储藏。在侧栏「管理工作树」为另一条分支建立独立工作目录。各工作树共享提交历史，各自保留文件和暂存区。管理、新建和移除确认窗口跟随深浅主题。需要改写历史时可拣选、还原提交或执行交互式变基。 |
| 解决冲突、排查回归 | 按冲突区块选择一侧、两侧或手工编辑结果。用二分查找定位引入问题的提交，或从引用日志中的旧提交创建恢复分支。 |
| 处理托管仓库的请求 | 浏览 GitHub、GitLab、Bitbucket Cloud 和 Azure DevOps 上的拉取或合并请求，打开对应网页，或取到本地分支检查。 |
| 切换仓库和配置工具 | 顶部和左侧仓库标签都支持拖动排序。顶部空间不足时，用两侧箭头或鼠标滚轮逐个滚动标签。拖动时标签半透明，越过相邻标签的中点后对方滑动让位。「远程」按仓库分组，每个远程可独立展开查看跟踪分支。工具栏提供获取、拉取、推送、新建分支、储藏和刷新。获取从远程下载提交，刷新（F5）重新读取本地状态。可将常用仓库保存为工作区集合，在仓库概览查看贡献活动与文件大小分布，在子模块与扩展中管理 Git LFS、Git-flow 和自定义操作。 |

![示例仓库的全年提交热力图，选中日期后可查看各项目的提交和改动行数](docs/screenshots/heatmap-zh.png)

<details>
<summary>查看仓库中心回放、跨仓库日历和本地更改</summary>

![仓库中心按真实提交逐步绘制分支及合并连线](docs/screenshots/repository-replay.gif)

![按项目颜色标出每天有提交的仓库](docs/screenshots/activity-zh.png)

![FluentGit 中文工作区：左侧有未暂存和已暂存的文件与提交编辑框，右侧显示当前文件的差异](docs/screenshots/changes-zh.png)

</details>

Git LFS 和 Git-flow 需要安装相应的本地工具。Git 传输沿用本机 SSH 或凭据管理器。读取私有 GitHub 请求或未读通知需登录 GitHub CLI，其他受支持平台可在「子模块与扩展」中配置访问令牌。

### 按自己的习惯使用

「文件 → 偏好设置」提供简体中文和 English，应用语言后会自动重启并恢复仓库标签。可以选择浅色、深色或跟随系统，预览并自定义强调色，也可以分别设置界面、文件树代码、提交差异的字体与字号。

| 快捷键 | 操作 |
| --- | --- |
| `Ctrl+O` / `Ctrl+L` | 选择仓库文件夹 / 输入仓库路径 |
| `Ctrl+P` / `Ctrl+G` | 快速启动命令 / 在历史中跳转到提交或引用 |
| `Ctrl+F` | 搜索提交，或查找工作区差异中的文字 |
| `Ctrl+Enter` | 在提交编辑框中提交已暂存的更改 |
| `Ctrl+W` / `Ctrl+Shift+T` | 关闭 / 恢复仓库标签 |
| `F5` | 刷新当前仓库 |

## 从源码构建

在 x64 Windows 上安装 .NET 10 SDK、Windows 构建工具和 Git for Windows。在项目根目录使用 PowerShell 运行以下命令。

```powershell
dotnet build FluentGit.slnx -c Release
dotnet run --project tests/FluentGit.Smoke/FluentGit.Smoke.csproj -c Release
```

安装 Inno Setup 6.7 后，在 PowerShell 7.3 或更高版本运行以下脚本，即可在 `artifacts/` 生成 Windows x64 安装包和 SHA256 文件。可用 `-Iscc` 指定 `ISCC.exe` 的路径。

```powershell
./packaging/Build-Installer.ps1
```

WinUI 界面位于 [src/FluentGit](src/FluentGit)，Git 命令与状态解析位于 [src/FluentGit.Core](src/FluentGit.Core)。项目的工作流设计参考了 [ezgit](https://github.com/ajjames/ezgit) 和 [Fork](https://git-fork.com/)。[1.1.0 Windows 功能验收记录](docs/Fork-Windows-验收.md)

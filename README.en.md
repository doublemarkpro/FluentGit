# FluentGit

[简体中文](README.md) · **English**

FluentGit is a native WinUI 3 Git client for Windows. Select a commit in the graph to see exactly what changed, or switch to the working tree to stage just the lines you want in your next commit. FluentGit uses your local Git installation and shares the working tree and index with your terminal and editor.

[Download 2.8.1 for Windows x64](https://github.com/doublemarkpro/FluentGit/releases/download/v2.8.1/FluentGit-2.8.1-win-x64-setup.exe) · [SHA256 checksum](https://github.com/doublemarkpro/FluentGit/releases/download/v2.8.1/FluentGit-2.8.1-win-x64-setup.exe.sha256) · [Latest stable release](https://github.com/doublemarkpro/FluentGit/releases/latest)

![FluentGit in English and dark mode, showing the TrailNotes commit graph, a merged branch and the Python diff for the selected commit](docs/screenshots/history-en.png)

## Install and update

1. Use an x64 PC running Windows 10 version 2004 (build 19041) or later. Install Git for Windows and check that `git --version` works in your terminal. [Git for Windows](https://gitforwindows.org/)
2. Run the EXE linked above. Choose an installation folder and whether to create a desktop shortcut. The installer includes the .NET and Windows App SDK runtimes.
3. Open **Repository center** to open, clone or initialize a repository. Return here to replay up to 12 recent commits from the last repository you viewed. Each step shows the subject and short hash, and merge nodes connect to their parents in the replay. You can also open an existing checkout from a terminal with `FluentGit.exe "D:\Repos\my-project"`.

Choose **File → Check for updates** to read GitHub release notes and download an update. FluentGit verifies the SHA256 checksum before offering to start the installer. Stable builds check for stable releases by default. You can opt in to previews in Preferences. In 1.1.1 and 1.1.2, GitHub API rate limits can leave the stable channel with only a release-page link. Temporarily enable preview updates and check again, or run the installer above. Version 1.2.0 fixes stable installer discovery on rate-limited connections. **If preview.8 or preview.9 closes while checking for updates**, run the stable installer above to upgrade in place.

## What's new in 2.8.1

- **Keil MAP support** — Fix missing size tables in armlink reports. Inspect Flash and RAM usage, ranked variables, reserved stack space and the memory layout.
- **Memory alerts** — Usage cards show whether the percentage uses linker capacity or a manual limit. Cards change color when the alert threshold is reached.

## Feature highlights

- **Memory analysis** — Inspect Flash, RAM, reserved stack space, variables and address ranges in the repository sidebar. IAR MSP430 XLINK reports support byte limits and percentage alerts.
- **Firmware traceability** — Link artifacts directly to historical commits, filter history, import older builds in bulk and migrate verified local archives.

- **Firmware** — Run builds by board and configuration, inspect toolchain records, compare Intel HEX by address, set offsets for BIN files and navigate changed ranges. Compare MAP symbols, modules and sections against per-repository Flash and RAM budgets.
- **Customer delivery** — Review a verified library package and add release notes. Generate a ZIP with the source commit, checksums and a matching build summary when available. Search the local delivery history and recheck package integrity.

- **Product workspaces** — Group a main repository with libraries under **Projects → Product workspaces**. Capture committed revisions and submodules, compare commits, authors and files, export delivery reports, or restore to a fresh folder.
- **Bulk operations** — Preview upstream changes before applying fast-forwards. Create matching local tags across selected repositories. Review the per-repository results in the task center.

- **Simple mode** — Review grouped changes, deletions and warnings before saving. Inspect ignore rules, preview local recovery and review incoming, outgoing and overlapping files before synchronization.
- **Import templates** — Customize inclusion, exclusion and encoding rules after scanning a project. Use **Tools → Check project encodings** to compare working files with Git attributes and copy suggested rules.

- **Workspace** — Search tabs by path with Ctrl+Shift+A. Right-click to pin, color or close tabs to the right. Bulk close keeps pinned and busy tabs. Each repository remembers sidebar visibility and pane sizes.
- **Browsing and updates** — Bounded caches for commit pages and file history, 1,000-row history diff pages, resumable downloads in the update dialog, disk checks, installer verification and backups of settings and drafts.

To upgrade, choose **File → Check for updates**. Once the installer opens, close FluentGit before continuing.

![The WinUI 3 activity dashboard shows 14 days of commits, changed lines and outgoing work from two example repositories](docs/screenshots/insights-en.png)

| Where to start | What you can do |
| --- | --- |
| Simple mode → Sync versions | Review incoming and outgoing versions before you confirm a transfer. |
| Simple mode → Versions | Press `Ctrl+F` to search the current branch by message, author, email, hash or path, including old names. Use **Recover version** to review changes before opening a copy or switching to a recovery branch. |
| Local changes → Discard history | Search for a saved copy by path and compare it with the current file. Restoring preserves the index and keeps a copy of the file it replaces. |
| Tools → Project health, Local snapshots | Review sync status, encodings, large files and ignore suggestions. Save a snapshot on demand and preview individual files before restoring them. Star versions and keep local notes. |
| Tools → Search repositories, File timeline, Compare branches | Search by commit metadata, path or changed code. Follow renames, compare two versions of a file, or inspect unique commits and changes on each branch. |
| Tools → Hex comparison, Batch encoding conversion | Compare raw bytes by offset for two files up to 32 MB each. Preview encoding changes and keep local backups when applying them. |
| Tools → Commit templates, Customize shortcuts | Edit subject and body templates, then insert them from **Local changes → Templates & history**. Check for conflicting key assignments or restore defaults. |
| Home → Repository status | Pin favorites and switch between recent repositories, tracked repositories, favorites and project groups. Filter by status, fetch in batches and retry failed items. |
| Projects → Activity dashboard | Filter by author, review daily, weekly and monthly totals, and see a 14-day trend. Open projects with outgoing commits, no commits in 30 days or local changes observed for at least 7 days. |
| Projects → Scheduled fetch | Off by default. Select remotes and run once or fetch every 15, 30, 60 or 120 minutes while FluentGit is open and idle. Reselect a remote when its address or branch scope changes. |
| Commit activity → Activity report | Group by repository, project group or author. Excel includes a summary, commit details and a daily chart. Add a custom introduction and local firmware releases to Markdown and Excel, or export commit details as CSV. Review author emails and full hashes before sharing. |
| Repository → Firmware release | Generate release notes from a range of commits and verify them alongside your build artifacts. |
| View → Tasks | Check progress, elapsed time and errors. Cancel or retry supported operations. After unexpected shutdowns, FluentGit offers to restore tabs and saved drafts. |
| Tools → Back up or migrate a repository, Back up or import settings | Transfer local branches, tags and HEAD in a Git bundle. Restore into a new folder. Settings backups include appearance, shortcuts, templates, workspaces, groups and local paths. Scheduled fetch stays off after import. |

![Monthly report grouped by author, with six commits from two sample repositories and line counts for each change](docs/screenshots/report-en.png)

- **Protect local edits.** FluentGit rechecks the file and index before discarding or restoring changes. The preview shows up to 32 KB. Restoring writes the entire file with its original encoding. Each worktree keeps its own local copies until you remove them through **Open directory**.
- **Snapshots and offline backups.** Opt in per repository. Automatic snapshots run while its tab is open and keep the last 20 unencrypted copies. Each holds up to 100 files or 16 MB. Files over 4 MB, deletions, conflicts, ignored files, build artifacts and suspected secrets are skipped. Back up uncommitted work, stashes, submodules, remotes and LFS objects separately from Git bundles.
- **Batch fetch.** Filter repositories and choose the remotes you want to update. Linked worktrees with the same remote share a single fetch. You can stop the batch and keep completed results. Batch fetch skips merges, pushes, pruning and interactive sign-in. Fetch individually for custom branch mappings or interactive authentication.
- **Read legacy source files.** Choose Auto, UTF-8 or GBK / GB2312 in the file tree to change the preview. Stage or unstage the whole file if the raw patch contains non-UTF-8 bytes. The import wizard generates encoding rules only for selected sources.
- **Organize commit activity.** Use the pencil to assign groups, drag names to reorder repositories, or right-click to remove or relink a folder. Filter by date range and author email beside the date controls. By default, shared commits and their line counts go to the first selected repository in the list, using the full commit hash. Turn off deduplication to count each folder separately.

## Import an existing project

Open **Repository center → New repository → Import existing project**. Selecting a repository or a folder inside one offers to open it with its history and branches intact. Choose **Initialize directly** to start an empty repository.

1. **Select a project.** Browse to an existing folder or paste its path and scan. FluentGit respects existing ignore rules and skips nested repositories and links. You can cancel before creation without changing the project.
2. **Select files.** Expand groups to review individual files. Build output and firmware start unchecked. **Share with project** appends ignore patterns to `.gitignore`. **This computer only** uses `.git/info/exclude`. Possible credentials are excluded locally. Review the selection for other private files.
3. **Check encoding.** Preview Chinese text using its current encoding. For a GB2312 `Legacy/` directory alongside UTF-8 `Tests/`, keep **Detected legacy sources** and review the paths in `.gitattributes`. Check the suggestion, especially for extended GBK characters. **Keep original encoding** adds no conversion rules.
4. **Create and save.** Confirm the file count, message, name and email. FluentGit creates a local `main` branch with the first commit and opens **Versions** in simple mode. To share the work later, add a remote and confirm the upload.

![Reviewing Chinese source code and proposed .gitattributes rules in a TI CCS project](docs/screenshots/import-en.png)

## Simple mode

Click **Simple mode** in the upper-right corner of an open repository. Click it again to return to pro mode. FluentGit remembers the choice locally for each repository. Existing repositories start in pro mode after the upgrade.

1. **Review changes.** Click a file name to preview its diff and use the checkboxes to select files. FluentGit recognizes TI CCS, IAR, Keil, STM32Cube, CMake, Visual Studio, Node.js and Python projects. Build output and firmware start unchecked.
2. **Ignore generated files.** Ignore a new file or select multiple build outputs. Optionally include future files of the same type in the same folders. Remove these local `info/exclude` entries under **Ignore rules**. Files on disk and the shared `.gitignore` stay untouched.
3. **Save a version.** Review or edit the suggested message, then click **Save version** to create a local Git commit. Other staged changes are preserved. Use pro mode for partially staged files, conflicts or a merge in progress.
4. **Review and upload.** **Versions** shows commits, files and diffs for the current branch. Choose **Upload** or **Upload after saving** to review the destination and all pending versions before sending them. If the remote has commits missing locally, the upload stops and your local versions stay intact.
5. **Receive versions.** **Sync versions** fetches the selected branch first. It offers to update a clean working tree when it can fast-forward. When both sides have new commits, switch to pro mode to review and merge them. Canceling the transfer leaves the fetched tracking information in place.
6. **Recover code.** Choose a commit in **Versions** and click **Recover version** to inspect the differences. The default creates a separate worktree with shared history and leaves your files in place. With a clean working tree, you can also switch this folder to a recovery branch. **Return to branch** takes you back while keeping the new commits you made on the recovery branch.

**Change source encoding in an existing repository.** If only legacy sources use GB2312, enter `Legacy/*.c, Legacy/*.h`, select GB2312, insert the rules and review the affected files. Save `.gitattributes` with the corresponding sources. If earlier commits stored the original bytes, you can renormalize unchanged tracked files and review the staged diff before saving. Teammates also need a Git client that supports [working-tree-encoding](https://git-scm.com/docs/gitattributes#_working_tree_encoding).

## From product baseline to delivery

1. Choose a main repository and libraries under **Projects → Product workspaces** and record a baseline. It stores committed Git objects locally. Back up external LFS objects separately.
2. Under **Firmware → Build targets**, configure boards, build tools and archive locations. Review commands before starting the selected targets. Compare BIN or Intel HEX files by address (32 MiB per side) and check the Flash and RAM budgets with a MAP file.
3. Open **Delivery wizard**, choose a package and enter the customer, model, date and release notes. Review every artifact and the source commit. The ZIP includes all listed artifacts. Check MAP files, source paths and notes for internal information before sharing.
4. Customer and private memo fields stay on this machine. Public release notes go in the ZIP. Search **Customer releases** to recheck a delivery against its original SHA256 digest.

## Analyze Keil and IAR MSP430 linker maps

1. Open **Memory analysis** in the professional sidebar or **Firmware → MAP analysis and budgets** in either mode. Maps matching an IAR project name appear first, newest first. Check the configuration and date. Analyze the bootloader and application separately.
2. Leave the baseline empty for a single build, or choose two maps for the same board and configuration. Click **Analyze MAP** and switch between variables, functions, modules, sections and the address layout. XLINK symbol sizes are estimates based on segment parts. Aliases count once. CSTACK reports reserved space. Measure peak runtime stack usage separately.
3. XLINK Flash is CODE plus CONST. RAM uses DATA, excluding the separately listed absolute region. Capacity comes from the recorded linker ranges where possible. The reader also recognizes common same-directory XCL ranges and literal ICF bounds. The largest free block requires an address table that agrees with the RAM total. Complex expressions and missing tables may leave fields unavailable.
4. For Keil armlink, Flash and RAM usage come from `Total ROM Size` and `Total RW Size`. The layout shows load regions, RAM execution regions and verified free space. The linker’s `Max` reflects the configured region limit. If the bootloader reserves part of Flash, check the start address and length of the application partition.
5. Expand **Memory limits and alerts** to save settings per repository on this PC. Percentage alerts trigger **at or above** the threshold, using linker capacity when available and the manual byte limit otherwise. A separate alert triggers when usage **exceeds** the manual byte limit. Zero disables the corresponding alert. Archive matching MAP names with each release to see trends grouped by board and format. Reverify older archives to refresh their index.

## Trace firmware in both directions

- Right-click a commit in **Commit history** and select **Link existing firmware**. Add a version, optional board, files and destination. The commit is pinned without checkout or recompilation. Badges count archived files. Open **Firmware** in the inspector to see checksums and memory totals. The history menu can filter to linked commits.
- **Firmware → Import firmware in bulk** groups BIN, HEX, ELF, OUT and MAP files by folder and base name. It suggests commits from registered SHA256 digests, matching tags or explicit IDs such as `GIT_COMMIT=abcdef012345` in the first 4 MiB of a binary. Review suggestions and resolve unknown or conflicting matches manually. Checked groups sharing a commit and version go into one archive. A manual association cannot prove build provenance.
- In **Firmware → Firmware library**, look up a file by SHA256 and jump back to the source commit. New manifests distinguish manual links and automated builds. Legacy manifests have an unconfirmed origin. The local index leaves Git history intact.
- Use **Firmware → Back up or migrate firmware** to copy and verify the current repository’s archives. On the new PC, restore the repository with its commits and tags. Place the backup in a permanent folder and restore from that folder. Keep the files there after reindexing.

## Prepare a firmware release

1. In **Repository → Firmware release**, select HEAD, a tag or a commit, or enter the full commit hash. Provide a release tag and optionally a hardware model.
2. Select up to 256 previously built files such as BIN, HEX, ELF, MAP and hand-written release notes. Each filename must be unique.
3. Optionally select **Generate release notes**, pick a tag or commit that precedes the source in its history and choose **Preview notes**. This reserves `RELEASE_NOTES.md` for the commits since that starting point, their authors and net file changes between the two versions.
4. Choose an output location and click **Export locally**. Keep the artifacts, notes, `manifest.json` and `SHA256SUMS` together. **Verify folder** checks the manifest, file hashes, source commit and local tags. Checksums verify file integrity. Confirm separately that the artifacts came from the selected source.

To run a trusted local tool, open **Projects → Build project**. Enter one argument per line. Examples cover CMake, IAR, Keil and TI CCS. Install the toolchain separately. Automatic archiving requires a clean working tree before and after the build, an unchanged source commit and fresh output files. Only build trusted projects and keep secrets out of saved arguments.

In **Projects → Firmware library**, find a source commit by version, hardware model or file SHA256. Compare Flash and RAM usage across matching MAP files when the linker provides a supported memory summary. You can also export a ZIP of a selected source revision. When the fetch and push URLs for `origin` identify the same GitHub project, you can open GitHub’s new release page from the verification result.

## Features

| What you want to do | How FluentGit helps |
| --- | --- |
| Review work across projects | In **Commit activity**, use the folder button beside the repository list to scan a parent folder. Follow the current directory and estimated progress, then select individual repositories or add them all. Set a date range to see commits on the timeline or calendar. Color the heatmap by daily commit count or text lines changed. Select a day to see each project's commits and the day's additions and deletions. Lines changed sums text additions and deletions, excluding merge diffs and binary files. Muted cells complete the final month beyond the selected end date. Select a commit to inspect its files and diff. |
| Open a repository from Commit activity | Use the pencil to set an alias and color. The list shows the alias when available. Hover to see the original name and full path. Drag the name onto the tab bar or right-click and choose **Open repository in a tab**. FluentGit reuses an existing tab and keeps your selection of repositories for statistics. |
| Trace a line of code | Search history by message, author, path or hash. Inspect the files changed in a commit, browse the syntax-highlighted file tree at that revision, or use blame to trace individual lines. |
| Split a working tree into focused commits | See unstaged and staged files together in **Local changes**. Stage or unstage text by file, hunk or selected lines. Write a subject and an optional body, or amend the previous commit. |
| Review two revisions | Click a base commit, then Ctrl-click a target commit. Both rows stay highlighted while the inspector lists the changes. Use the layout button at the top right of history to place the inspector below or beside the list. Drag the divider to resize the panes. Read unified or side-by-side diffs, inspect word-level edits and renames, or compare image versions. To compare a file from the two commits in your configured Git difftool, right-click it in the changed-files list and choose the external diff tool. |
| Work on multiple branches | Fetch, pull and push. Manage upstream branches, tags and stashes, or open **Manage worktrees** in the sidebar to check out another branch in its own folder. Worktrees share commit history and keep separate working files and staging areas. The management, creation and removal dialogs follow the window theme. Cherry-pick, revert and interactively rebase commits. |
| Resolve conflicts and track down regressions | Resolve each conflict by taking either side, combining both or editing the result. Bisect to find a regression, or create a recovery branch from a reflog entry. |
| Review hosted changes locally | Browse pull or merge requests from GitHub, GitLab, Bitbucket Cloud and Azure DevOps. Open a request on the host or fetch it into a local branch for review. |
| Organize repositories and tools | Drag to reorder tabs across the top or down the sidebar. When the top bar fills up, use its arrows or the mouse wheel to scroll one tab at a time. A translucent tab follows the pointer and neighboring tabs slide aside at their midpoint. Expand a remote to see its tracking branches. The toolbar includes Fetch, Pull, Push, New branch, Stash and Refresh. Fetch downloads commits from the remote. Refresh (F5) rereads local state. Save a set of repositories as a workspace, review contributor activity and file sizes, and manage submodules, Git LFS, Git-flow and custom actions. |

![Annual heatmap for example repositories with the selected day's commits, additions and deletions](docs/screenshots/heatmap-en.png)

<details>
<summary>See the repository replay, activity calendar and local changes</summary>

![Repository center replaying real commits and drawing both parent edges into a merge](docs/screenshots/repository-replay.gif)

![Activity calendar with color-coded repository names on days with commits](docs/screenshots/activity-en.png)

![FluentGit’s Local changes view with unstaged and staged files, separate commit subject and body fields, and the selected file’s diff](docs/screenshots/changes-en.png)

</details>

Git LFS and Git-flow require their respective local tools. Git transfers use your existing SSH setup or credential manager. Sign in to the GitHub CLI to read private GitHub requests or unread notifications. For other supported hosts, configure an access token under **Submodules and extensions**.

### Make it your own

**File → Preferences** offers English and Simplified Chinese. Applying a language change restarts FluentGit and restores your repository tabs. Choose a light, dark or system theme, preview accent colors, and set the font family and size independently for the interface, file tree code and commit diffs.

| Default shortcut | Action |
| --- | --- |
| `Ctrl+O` / `Ctrl+L` | Choose a repository folder / enter its path |
| `Ctrl+P` / `Ctrl+G` | Open Quick launch / jump to a commit or reference in history |
| `Ctrl+F` | Search versions in simple mode or find commits and working tree diff text in pro mode |
| `Ctrl+Alt+F` | Search across repositories |
| `Ctrl+Enter` | Commit staged changes from the commit editor |
| `Ctrl+W` / `Ctrl+Shift+T` | Close / reopen a repository tab |
| `F5` | Refresh the current repository |

## Build from source

On x64 Windows, install the .NET 10 SDK, Windows build tools and Git for Windows. Run these commands from the repository root in PowerShell.

```powershell
dotnet build FluentGit.slnx -c Release
dotnet run --project tests/FluentGit.Smoke/FluentGit.Smoke.csproj -c Release
```

With Inno Setup 6.7 installed, run the following script in PowerShell 7.3 or later to generate the Windows x64 installer and its SHA256 file in `artifacts/`. Pass `-Iscc` to specify the path to `ISCC.exe`.

```powershell
./packaging/Build-Installer.ps1
```

The WinUI app lives in [src/FluentGit](src/FluentGit). Git commands and repository state parsing live in [src/FluentGit.Core](src/FluentGit.Core). The desktop workflows draw inspiration from [ezgit](https://github.com/ajjames/ezgit) and [Fork](https://git-fork.com/). [Windows feature acceptance notes for 1.1.0 (Chinese)](docs/Fork-Windows-验收.md)

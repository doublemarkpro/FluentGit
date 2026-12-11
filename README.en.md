# FluentGit

[简体中文](README.md) · **English**

FluentGit is a native WinUI 3 Git client for Windows. Select a commit in the graph to see exactly what changed, or switch to the working tree to stage just the lines you want in your next commit. FluentGit uses your local Git installation and shares the working tree and index with your terminal and editor.

[Download 1.3.0 for Windows x64](https://github.com/doublemarkpro/FluentGit/releases/download/v1.3.0/FluentGit-1.3.0-win-x64-setup.exe) · [SHA256 checksum](https://github.com/doublemarkpro/FluentGit/releases/download/v1.3.0/FluentGit-1.3.0-win-x64-setup.exe.sha256) · [Latest stable release](https://github.com/doublemarkpro/FluentGit/releases/latest)

![FluentGit in English and dark mode, showing the TrailNotes commit graph, a merged branch and the Python diff for the selected commit](docs/screenshots/history-en.png)

## Install and update

1. Use an x64 PC running Windows 10 version 2004 (build 19041) or later. Install Git for Windows and check that `git --version` works in your terminal. [Git for Windows](https://gitforwindows.org/)
2. Run the EXE linked above. Choose an installation folder and whether to create a desktop shortcut. The installer includes the .NET and Windows App SDK runtimes.
3. Open **Repository center** to open, clone or initialize a repository. You can also open an existing checkout from a terminal with `FluentGit.exe "D:\Repos\my-project"`.

Choose **File → Check for updates** to read GitHub release notes and download an update. FluentGit verifies the SHA256 checksum before offering to start the installer. Stable builds check for stable releases by default. You can opt in to previews in Preferences. In 1.1.1 and 1.1.2, GitHub API rate limits can leave the stable channel with only a release-page link. Temporarily enable preview updates and check again, or run the installer above. Version 1.2.0 fixes stable installer discovery on rate-limited connections. **If preview.8 or preview.9 closes while checking for updates**, run the stable installer above to upgrade in place.

## Features

| What you want to do | How FluentGit helps |
| --- | --- |
| Review work across projects | In **Development activity**, use the folder button beside the repository list to scan a parent folder. Follow the current directory and estimated progress, then select individual repositories or add them all. Set a date range to see commits on the timeline or calendar. Use the pencil to edit a project's name and color. Select a day to see its commits, then a commit to inspect its files and diff. |
| Trace a line of code | Search history by message, author, path or hash. Inspect the files changed in a commit, browse the syntax-highlighted file tree at that revision, or use blame to trace individual lines. |
| Split a working tree into focused commits | See unstaged and staged files together in **Local changes**. Stage or unstage text by file, hunk or selected lines. Write a subject and an optional body, or amend the previous commit. |
| Review two revisions | Click a base commit, then Ctrl-click a target commit. Both rows stay highlighted while the inspector lists the changes. Use the layout button at the top right of history to place the inspector below or beside the list. Drag the divider to resize the panes. Read unified or side-by-side diffs, inspect word-level edits and renames, or compare image versions. To compare a file from the two commits in your configured Git difftool, right-click it in the changed-files list and choose the external diff tool. |
| Work on multiple branches | Fetch, pull and push. Manage upstream branches, tags and stashes, or create a linked worktree for another branch. Cherry-pick, revert and interactively rebase commits. |
| Resolve conflicts and track down regressions | Resolve each conflict by taking either side, combining both or editing the result. Bisect to find a regression, or create a recovery branch from a reflog entry. |
| Review hosted changes locally | Browse pull or merge requests from GitHub, GitLab, Bitbucket Cloud and Azure DevOps. Open a request on the host or fetch it into a local branch for review. |
| Organize repositories and tools | Open the repository hub or development activity on the left of the navigation bar. Use the repository tabs, branch indicator and sync commands on the right. Move tabs to the left sidebar from View, or save a set of repositories as a workspace. Explore contributor activity and file sizes, manage submodules, and run Git LFS, Git-flow or custom actions. |

![Development activity in dark mode with commit times, color-coded project aliases, subjects and hashes from three local repositories](docs/screenshots/activity-en.png)

![FluentGit’s Local changes view with unstaged and staged files, separate commit subject and body fields, and a side-by-side Python diff](docs/screenshots/changes-en.png)

Git LFS and Git-flow require their respective local tools. Git transfers use your existing SSH setup or credential manager. Sign in to the GitHub CLI to read private GitHub requests or unread notifications. For other supported hosts, configure an access token under **Submodules and extensions**.

### Make it your own

**File → Preferences** offers English and Simplified Chinese. Applying a language change restarts FluentGit and restores your repository tabs. Choose a light, dark or system theme, preview accent colors, and set the font family and size independently for the interface, file tree code and commit diffs.

| Shortcut | Action |
| --- | --- |
| `Ctrl+O` / `Ctrl+L` | Choose a repository folder / enter its path |
| `Ctrl+P` / `Ctrl+G` | Open Quick launch / jump to a commit or reference in history |
| `Ctrl+F` | Search commits or find text in a working tree diff |
| `Ctrl+Enter` | Commit staged changes from the commit editor |
| `Ctrl+W` / `Ctrl+Shift+T` | Close / reopen a repository tab |
| `F5` | Refresh the current repository |

## Build from source

On x64 Windows, install the .NET 10 SDK, Windows build tools and Git for Windows. Run these commands from the repository root in PowerShell.

```powershell
dotnet build FluentGit.slnx -c Release
dotnet run --project tests/FluentGit.Smoke/FluentGit.Smoke.csproj -c Release
```

With NSIS 3 installed, run the following script in PowerShell 7.3 or later to generate the Windows x64 installer and its SHA256 file in `artifacts/`. Pass `-MakeNsis` to point to a portable copy of `makensis.exe`.

```powershell
./packaging/Build-Installer.ps1
```

The WinUI app lives in [src/FluentGit](src/FluentGit). Git commands and repository state parsing live in [src/FluentGit.Core](src/FluentGit.Core). The desktop workflows draw inspiration from [ezgit](https://github.com/ajjames/ezgit) and [Fork](https://git-fork.com/). [Windows feature acceptance notes for 1.1.0 (Chinese)](docs/Fork-Windows-验收.md)

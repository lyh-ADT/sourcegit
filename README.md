# SourceGit - Opensource Git GUI client.

[![stars](https://img.shields.io/github/stars/sourcegit-org/sourcegit.svg)](https://github.com/sourcegit-org/sourcegit/stargazers)
[![forks](https://img.shields.io/github/forks/sourcegit-org/sourcegit.svg)](https://github.com/sourcegit-org/sourcegit/forks)
[![license](https://img.shields.io/github/license/sourcegit-org/sourcegit.svg)](LICENSE)
[![latest](https://img.shields.io/github/v/release/sourcegit-org/sourcegit.svg)](https://github.com/sourcegit-org/sourcegit/releases/latest)
[![downloads](https://img.shields.io/github/downloads/sourcegit-org/sourcegit/total)](https://github.com/sourcegit-org/sourcegit/releases)

## Personal fork: JetBrains-style checkbox workflow

This fork (`lyh-ADT/sourcegit`) keeps SourceGit's upstream features and replaces the staging-area commit workflow with a JetBrains-style checkbox workflow:

- **No staging area.** Local changes are listed directly and have checkboxes. **Commit** commits only the checked files in the active changelist; other files are left untouched.
- **Hunk- and line-level selection.** In the selected file's diff, hunk headers and every added/deleted line have checkboxes. Unchecking a hunk or line keeps it out of the next commit; unselected changes stay in the working tree and in the same changelist. The mode works in combined and side-by-side diff views.
- **Multi-commit line totals.** Selecting two or more commits in the Dashboard shows the aggregate added/deleted line count for the selected commits (per-commit statistics are cached after the first query). Selecting exactly two commits still opens the revision compare view, with the selected-commit totals shown above it; three or more show them under the selected-commits summary.
- **Multiple changelists per repository.** Create, rename, delete and switch changelists; new changes are assigned to the active changelist automatically; move selected files to another changelist from the context menu. Changelist state is stored in the repository's `.git` data, not in the working tree.
- **Smart checkout is on by default.** Switching branches automatically stashes and reapplies local changes (tracked changes; untracked files are left in place). The preference can still be disabled in *Preferences > Git*.
- **Conflict resolution GUI, interactive rebase, workspaces, tabs and single-instance multi-repository management are retained.** Text conflicts can be marked resolved from the conflict view/context menu without a separate staging step.

The commit path uses a temporary Git index (`GIT_INDEX_FILE`), so hooks, signing and the user's Git configuration are still honored while unrelated staged/unstaged changes remain untouched. Changelists still group files, matching JetBrains changelists; within a file, the commit selection can be narrowed to individual hunks and lines (a partial commit keeps the remaining changes in that changelist).

The build commands and license (MIT) are unchanged from upstream.

Automated tests for the fork's changelist/checkbox behavior live in `tests/SourceGit.Tests`:

```sh
dotnet test tests/SourceGit.Tests/SourceGit.Tests.csproj
```

They cover combining staged/unstaged statuses, changelist assignment/move/rename/delete/persistence, checkbox selection, committing only selected files through a temporary index while preserving unrelated staged changes, root commits, rename commits, discard behavior, partial-hunk/line content construction (including insertions, deletions, CRLF and missing final newlines), partial commits of modified/added files, invalidating hunk selections when a file changes afterwards, the huge-diff guard, batching of git command log output, and per-commit/Dashboard multi-selection line statistics. Avalonia Headless UI tests additionally render the real local-changes view and verify checkbox rendering/two-way binding, creating/removing/renaming/switching changelists, new files appearing in the active changelist, checkbox rendering in list and tree view modes, and hunk/line checkbox rendering and clicking in combined and side-by-side diffs. GitHub Actions runs them on pushes to `master`/`develop` and on pull requests (`.github/workflows/tests.yml`).

### Performance notes

- Local-change refresh uses `git status --porcelain=v2 -z` and parses the whole output at once. On a synthetic repo with 1,000 modified files, a warm native `git status` took about 6.1 ms and SourceGit's query (including process launch and parsing) about 7.2 ms, so the app-side parsing overhead is around 1 ms.
- Git command output is buffered and sent to the UI in batches. Previously every output line did a synchronous UI dispatch and a one-line `TextEditor` append, which could block git's output pipes and freeze the app on verbose operations (especially with CRLF-heavy output).
- Text diffs larger than 5 MB are stopped early and replaced by a placeholder with a **Show Anyway** button, instead of parsing and rendering a generated/minified file. The hunk/line checkbox gutter also avoids scanning the entire diff for every visible line.

### Rust core prototype

The experimental, UI-independent Rust prototype lives in `rust/` and currently mirrors the status porcelain-v2 parser, full unified diff parser (inline highlights, LFS and submodule detection), partial-file builder and commit numstat parser. Run `cargo test --workspace` from `rust/` to test it and `cargo run -p sourcegit-bench --release` to benchmark the parsers. `cargo run -p sourcegit-cli -- <command>` exposes the parsers/partial builder over stdin/stdout; C# differential tests invoke that CLI and compare all diff fields against the existing implementations.

The Rust sidecar is enabled by default when `sourcegit-cli` can be found and covers status parsing, numstat parsing, partial-file generation and full diff parsing in the C# application, with automatic fallback to C#. Windows builds ship `sourcegit-cli.exe` alongside `SourceGit.exe`; on other platforms provide the CLI and optionally set `SOURCEGIT_RUST_CLI=/path/to/sourcegit-cli`. Set `SOURCEGIT_RUST_SIDECAR=0` (or `false`) to force the C# implementation. The 5 MB too-large guard stays in C# and skips the sidecar for oversized diffs.

### Safety and rollback

- **Commits** are created with normal `git commit` (temporary index for the selected files), so `reset`, `revert`, `reflog` and SourceGit's existing history operations all work as usual. Unchecked files, including staged ones, are not modified.
- **Unchecked hunks and lines** are not part of the temporary index used for the commit. When a file is only partially committed, its checkbox and changelist assignment are kept so the remaining hunks/lines stay available for the next commit. If the file changes after hunks were selected, the partial selection is rejected as stale and needs to be reselected.
- **Smart checkout** stashes before switching and reapplies afterwards. If the checkout itself fails, the stash is applied back automatically (`SmartCheckout`); if reapplying the stash conflicts, the stash entry is kept and the conflicts are shown in the normal conflict UI.
- **Changelists** are metadata in `.git/sourcegit.uistates`, written atomically. Deleting a changelist only moves its files to another changelist; it never deletes working-tree data.
- **Discard** first creates a backup stash named `SOURCEGIT_DISCARD_BACKUP <time>`: all local changes (including staged, untracked and ignored files) are snapshotted with `git stash push --all` and immediately applied back, then the selected discard runs. If the backup cannot be created (for example, when unmerged entries exist), discard is cancelled. Apply the backup stash later to recover the pre-discard state.
- **Mark Resolved** snapshots the conflict state (unmerged index stages and working file) before staging. While a snapshot exists, an Undo button in the Local Changes toolbar restores the unmerged conflict state; it keeps the current file content so later edits are not overwritten. Snapshots are stored under `.git/sourcegit/conflict-snapshots`, removed after a successful commit/abort/skip, and rejected as stale if HEAD has moved.
- **Changelist rename/delete and checkbox state** still have no one-click undo; deleting a changelist moves its files rather than deleting data.

## Screenshots

* Dark Theme

  ![Theme Dark](./screenshots/theme_dark.png)

* Light Theme

  ![Theme Light](./screenshots/theme_light.png)

* Custom

  You can find custom themes from [sourcegit-theme](https://github.com/sourcegit-org/sourcegit-theme.git). And welcome to share your own themes.

## Highlights

* Supports Windows/macOS/Linux
* Opensource/Free
* Fast
* Deutsch/English/Español/Bahasa Indonesia/Français/Italiano/Português/Русский/Українська/简体中文/繁體中文/日本語/தமிழ் (Tamil)/한국어
* Built-in light/dark themes
* Customize theme
* Visual commit graph
* Supports SSH access with each remote
* GIT commands with GUI
  * Clone/Fetch/Pull/Push...
  * Merge/Rebase/Reset/Revert/Cherry-pick...
  * Amend/Reword/Squash
  * Interactive rebase
  * Branches
  * Remotes
  * Tags
  * Stashes
  * Submodules
  * Worktrees
  * Archive
  * Diff
  * Save as patch/apply
  * File histories
  * Blame
  * Revision Diffs
  * Branch Diff
  * Image Diff - Side-By-Side/Swipe/Blend
* Git command logs
* Search commits
* GitFlow
* Git LFS
* Bisect
* Issue Link
* Workspace
* Custom Action
* Create PR on GitHub/Gitlab/Gitea/Gitee/Bitbucket...
* Using AI to generate commit message
* Built-in conventional commit message helper.

> [!WARNING]
> **Linux** only tested on **Debian 12** on both **X11** & **Wayland**.

## How to Use

**To use this tool, you need to install Git(>=2.25.1) first.**

You can download the latest stable from [Releases](https://github.com/sourcegit-org/sourcegit/releases/latest) or download workflow artifacts from [GitHub Actions](https://github.com/sourcegit-org/sourcegit/actions) to try this app based on latest commits.

This software creates a folder, which is platform-dependent, to store user settings, downloaded avatars and crash logs.

| OS      | PATH                                                                                             |
|---------|--------------------------------------------------------------------------------------------------|
| Windows | `%APPDATA%\SourceGit`                                                                            |
| Linux   | `${XDG_CONFIG_HOME}/SourceGit` (preference.json) `${XDG_CACHE_HOME}/SourceGit` (avatars & logs)  |
| macOS   | `~/Library/Application Support/SourceGit`                                                        |

> [!TIP]
> * You can open this data storage directory from the main menu `Open Data Storage Directory`.
> * You can create a `data` folder next to the `SourceGit` executable to force this app to store data (user settings, downloaded avatars and crash logs) into it (Portable-Mode). Only works with Windows packages and Linux AppImages.

For **Windows** users:

* **MSYS Git is NOT supported**. Please use official [Git for Windows](https://git-scm.com/download/win) instead.
* You can install the latest stable by `scoop` with follow commands:
  ```shell
  scoop bucket add extras
  scoop install sourcegit
  ```
* Pre-built binaries can be found in [Releases](https://github.com/sourcegit-org/sourcegit/releases/latest)

> [!NOTE]
> `git-flow` is no longer shipped with **Git for Windows** since `2.51.1`. You can use it by following these steps:
>  * Download [git-flow-next](https://github.com/gittower/git-flow-next/releases)
>  * Unzip & Rename the `git-flow-next` to `git-flow`
>  * Copy to `$GIT_INSTALL_DIR/cmd` or just add its path to you `PATH` directly

For **macOS** users:

* Thanks [@ybeapps](https://github.com/ybeapps) for making `SourceGit` available on `Homebrew`:
  ```shell
  brew install --cask sourcegit
  ```
* If you want to install `SourceGit.app` from GitHub Release manually, you need run following command to make sure it works:
  ```shell
  sudo xattr -cr /Applications/SourceGit.app
  ```
> [!NOTE]
> macOS packages in the `Release` page of this project are all unsigned. If you are worried about potential security issues with the above command, you can download the signed package from the [distribution repository](https://github.com/ybeapps/homebrew-sourcegit/releases) provided by [@ybeapps](https://github.com/ybeapps) (there is no need to execute the above command while installing `SourceGit`).

* Make sure [git-credential-manager](https://github.com/git-ecosystem/git-credential-manager/releases) is installed on your mac.
* You can run `echo $PATH > ~/Library/Application\ Support/SourceGit/PATH` to generate a custom PATH env file to introduce `PATH` env to SourceGit.

For **Linux** users:

* Thanks [@aikawayataro](https://github.com/aikawayataro) for providing `rpm` and `deb` repositories, hosted on [Codeberg](https://codeberg.org/yataro/-/packages).

  `deb` how to:
  ```shell
  sudo mkdir -p /etc/apt/keyrings
  curl https://codeberg.org/api/packages/yataro/debian/repository.key | sudo tee /etc/apt/keyrings/sourcegit.asc
  echo "deb [signed-by=/etc/apt/keyrings/sourcegit.asc, arch=amd64,arm64] https://codeberg.org/api/packages/yataro/debian generic main" | sudo tee /etc/apt/sources.list.d/sourcegit.list
  sudo apt update
  sudo apt install sourcegit
  ```

  `rpm` how to:
  ```shell
  curl https://codeberg.org/api/packages/yataro/rpm.repo | sed -e 's/gpgcheck=1/gpgcheck=0/' > sourcegit.repo

  # Fedora 41 and newer
  sudo dnf config-manager addrepo --from-repofile=./sourcegit.repo
  # Fedora 40 and earlier
  sudo dnf config-manager --add-repo ./sourcegit.repo

  sudo dnf install sourcegit
  ```

  If your distribution isn't using `dnf`, please refer to the documentation of your distribution on how to add an `rpm` repository.

* `AOSC OS`: In addition to AMD64 and ARM64, support for LoongArch and RISC-V has been added.
  ```shell
  sudo oma install sourcegit
  ```
  
> [!NOTE]
> RISC-V support is untested.

* `AppImage` files can be found on [AppImage hub](https://appimage.github.io/SourceGit/), `xdg-open` (`xdg-utils`) must be installed to support open native file manager.
* Make sure [git-credential-manager](https://github.com/git-ecosystem/git-credential-manager/releases) or [git-credential-libsecret](https://pkgs.org/search/?q=git-credential-libsecret) is installed on your Linux.
* Maybe you need to set environment variable `AVALONIA_SCREEN_SCALE_FACTORS`. See https://github.com/AvaloniaUI/Avalonia/wiki/Configuring-X11-per-monitor-DPI.
* If you can NOT type accented characters, such as `ê`, `ó`, try to set the environment variable `AVALONIA_IM_MODULE` to `none`.

## Commandline arguments

Users can also launcher `SourceGit` from commandline. Usage:

```
<SOURCEGIT_EXEC> <DIR>                       // Open repository in existing `SourceGit` instance or a new one
<SOURCEGIT_EXEC> --history <FILE_OR_DIR>     // Launch `SourceGit` to see the history of a file or dir
<SOURCEGIT_EXEC> --blame <FILE_PATH>         // Launch `SourceGit` to blame a file (HEAD version only) 
```

## OpenAI

This software supports using OpenAI or other AI service that has an OpenAI compatible HTTP API to generate commit message. You need configurate the service in `Preference` window.

For `OpenAI`:

* `Server` must be `https://api.openai.com/v1`

For `OrcaRouter`:

* `Server` should be `https://api.orcarouter.ai/v1`
* `API Key` should be an OrcaRouter API key (prefixed with `sk-orca-`)
* A good starting `Model` is `orcarouter/auto`, which routes each request to the best available model

For `Cheaper Inference`:

* `Server` should be `https://api.cheaperinference.com/v1`
* `API Key` should be a Cheaper Inference API key (prefixed with `ci_live_`)
* A good starting `Model` is `gpt-5.4-mini`

For `Opper`:

* `Server` should be `https://api.opper.ai/v3/compat`
* `API Key` should be an Opper API key, created at https://platform.opper.ai
* A good starting `Model` is `gpt-5.4-mini`

For `API Route`:

* `Server` should be `https://global.api-route.com/v1`
* `API Key` should be your API Route API key
* `Model` can be `gpt-6.1-sol` if it is available to your key; otherwise select an available chat model from the fetched catalog
* See the [API documentation](https://github.com/DennyHo0917/api-route/blob/main/API.md) for authentication and model discovery

For other AI service:

* The `Server` should fill in a URL equivalent to OpenAI's `https://api.openai.com/v1`. For example, when using `Ollama`, it should be `http://localhost:11434/v1` instead of `http://localhost:11434/api/generate`
* The `API Key` is optional that depends on the service

## External Tools

This app supports open repository in external tools listed in the table below.

| Tool                          | Windows | macOS | Linux |
|-------------------------------|---------|-------|-------|
| Visual Studio Code            | YES     | YES   | YES   |
| Visual Studio Code - Insiders | YES     | YES   | YES   |
| VSCodium                      | YES     | YES   | YES   |
| Cursor                        | YES     | YES   | YES   |
| Sublime Text                  | YES     | YES   | YES   |
| Zed                           | YES     | YES   | YES   |
| Visual Studio                 | YES     | NO    | NO    |

> [!NOTE]
> This app will try to find those tools based on some pre-defined or expected locations automatically. If you are using one portable version of these tools, it will not be detected by this app.  
> To solve this problem you can add a file named `external_editors.json` in app data storage directory (config dir for Linux) and provide the path directly.  
> User can also exclude some editors by using `external_editors.json`.

The format of `external_editors.json`:
```json
{
    "tools": {
        "Visual Studio Code": "D:\\VSCode\\Code.exe"
    },
    "excludes": [
        "Visual Studio Community 2019"
    ]
}
```

> [!NOTE]
> This app also supports a lot of `JetBrains` IDEs, installing `JetBrains Toolbox` will help this app to find them.

## Conventional Commit Helper

You can define your own conventional commit types (per-repository) by following steps:

1. Create a json file with your own conventional commit type definitions. For example:
```json
[
  {
    "Name": "New Feature",
    "Type": "Feature",
    "Description": "Adding a new feature",
    "PrefillShortDesc": "this is a test"
  },
  {
    "Name": "Bug Fixes",
    "Type": "Fix",
    "Description": "Fixing a bug"
  }
]
```
2. Configure the `Conventional Commit Types` in repository configuration window.  

## Contributing

Everyone is welcome to submit a PR. Please make sure your PR is based on the latest `develop` branch and the target branch of PR is `develop`.

This project has a submodule in `depends/AvaloniaEdit` which is a custom fork of [Official AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit). 
Please make sure it is initialized - enable `--recurse-submodules` option while cloning or run `git submodule update --init` after cloned.

In short, here are the commands to get started once [.NET tools are installed](https://dotnet.microsoft.com/en-us/download):

```sh
dotnet nuget add source https://api.nuget.org/v3/index.json -n nuget.org
dotnet restore
dotnet build
dotnet run --project src/SourceGit.csproj
```

Thanks to all the people who contribute.

[![Contributors](https://contrib.rocks/image?repo=sourcegit-org/sourcegit&columns=20)](https://github.com/sourcegit-org/sourcegit/graphs/contributors)

## Translation Status

You can find the current translation status in [TRANSLATION.md](https://github.com/sourcegit-org/sourcegit/blob/develop/TRANSLATION.md)

### Translate Utility Script

A script that assists with translations by reading the target language, comparing it with the base language, and going through missing keys one by one, so the translator can provide the translations interactively without needing to check each key manually.

#### Usage

Check for a given language (e.g., `pt_BR`) and optionally check for missing translations:

```bash
python translate_helper.py pt_BR [--check]
```

- `pt_BR` is the target language code (change as needed), it should correspond to a file named `pt_BR.axaml` in the `src/Resources/Locales/` directory, so you can replace it with any other language code you want to translate, e.g., `de_DE`, `es_ES`, etc.
- `--check` is an optional flag used to only check for missing keys without prompting for translations, useful for getting a list of missing translations.

The script will read the base language file (`en_US.axaml`) and the target language file (e.g., `pt_BR.axaml`), identify missing keys, and prompt you to provide translations for those keys. If the `--check` flag is used, it will only list the missing keys without prompting for translations.

## Third-Party Components

For detailed license information, see [THIRD-PARTY-LICENSES.md](THIRD-PARTY-LICENSES.md).

# Build, test, and package Cue4X

## Daily changes and integration

Branch from the latest `origin/develop` and target `develop` explicitly. Enable the [fast local checks](checks.md) once per clone. Run tests for the changed behavior while developing. A pull request into `develop` does not start GitHub Actions.

At a milestone, open a PR from `develop` to `main`. The Windows job checks the proposed merge against the base commit. Documentation changes use the file checks. Product code triggers one Release regression for the batch. Skill and installation guide changes exercise both Windows bundles in a disposable profile. Dependency, workflow and unclassified changes run both. Each new push cancels the previous run for that PR.

When only delivery files change, a run can reuse a successful regression step from the same PR or a prior `develop` commit already merged into `main`. The run summary links to the earlier evidence. No executable is taken from a PR report.

To check an integration early, run `gh workflow run integration.yml --ref develop` once the workflow is on `main`. This requests both suites. Only the PR run counts for merging.

### Branch and tag rules

[Main](../.github/rulesets/main.json) requires a PR against the current base, resolved discussions and a passing `Cue4X / PR` from GitHub Actions. No second maintainer is required. After a merge commit, fast-forward `develop` to the merged `main` if it has no new work. If it has advanced, integrate `main` back through a PR into `develop`. Keep both branches. [Version tags](../.github/rulesets/versions.json) can be created once. Publish fixes under a new version.

The JSON files describe the intended GitHub rules. Editing a file does not apply it. Before changing a rule, list `gh api repos/KitsuneX07/Cue4X/rulesets`, save the current ruleset by ID and test the new conditions on a disposable ref. Apply the reviewed file to that ID with `gh api --method PUT repos/KitsuneX07/Cue4X/rulesets/ID --input FILE`. Check the effective rules and a real PR. To recover, restore the saved writable fields or disable only the new ruleset. Verify a replacement check name before retiring the old one.

## Build from source

On Windows x64, use Git, the .NET 10 SDK, CMake, and the Visual Studio C++ build tools. Choose a short checkout path outside any game directory. If you already have the repository, start at its root and skip the clone.

```powershell
git clone --depth 1 https://github.com/KitsuneX07/Cue4X.git
Set-Location .\Cue4X
```

Initialize the nested dependencies before building. The native library needs them for Alembic support.

```powershell
git -c core.longpaths=true submodule update --init --recursive
dotnet build
$exe = (Resolve-Path .\src\Cue4X.Cli\bin\Debug\net10.0\cue4x.exe).Path
& $exe --version
```

In a new linked Windows worktree, you can replace the submodule command with [`init-submodules.ps1`](../init-submodules.ps1) if the main worktree already has the submodules. Git contacts the upstream repositories and copies cached objects into independent repositories with `--reference --dissociate`. Missing caches use the standard Git update.

For agent installation, use the [published release](../INSTALL.md#install-from-a-github-release). To run the [README example](../README.md#try-it-without-a-game) directly, add the build directory to the current PowerShell session.

```powershell
$env:Path = "$(Split-Path -Parent $exe);$env:Path"
```

## Test

Tests check native library loading and run the CLI in separate processes to verify output, diagnostics, and exit codes. Start with the tests for the changed behavior. For example, to check the [synthetic packages](../tests/Cue4X.Tests/Fixtures/README.md), run the following from the repository root.

```powershell
dotnet test tests/Cue4X.Tests --filter PackageFixtureTests
```

Use `dotnet test tests/Cue4X.Tests -c Release` for a full release check.

## Local packaging check

在已初始化递归子模块的干净工作区中使用 PowerShell 7。先提交 Skill 变更，确保每个版本在 `artifacts` 下的输出目录尚不存在。打包工具从 `HEAD` 提取 Skill，将版本和逐文件 SHA-256 清单分别写入 CLI 根目录及 Skill 的 `cue4x` 目录。发布时上传 `cue4x-win-x64.zip`、`cue4x-skill.zip` 和各自的 `.sha256` 文件。

```powershell
pwsh -NoProfile -File package.ps1 0.1.0
pwsh -NoProfile -File package.ps1 0.2.0
pwsh -NoProfile -File tests/install.ps1
```

这里用两个合成版本模拟升级。验收测试仅在临时用户目录演练 Agent 的文件操作，覆盖旧版迁移、路径处理、更新回滚和卸载。它不随发行包提供。若要验证独立运行，可将两个版本的四项产物、`tests/install.ps1` 和 `tests/Cue4X.Tests/Fixtures/raw` 按相同目录结构复制到仅有 PowerShell 7、无 .NET SDK 的 Windows x64 环境，使用普通用户运行最后一条命令。

## Rehearse and publish a stable version

Use the **Release** workflow on `main`. Pick a new `vX.Y.Z` above the latest stable version. A normal merge never publishes a release. Leave **Publish** unchecked for a read-only rehearsal. Replace the example version before running this command.

```powershell
gh workflow run release.yml --ref main -f tag=v1.2.3
```

The workflow requires a successful integration PR for the current commit. It reuses a passing regression result only for the same Git tree while the report is available. Otherwise it runs the full suite. It always builds the candidate on Windows, checks native support and SHA-256, and tests an upgrade from a synthetic baseline in an isolated profile. Review the dependency warnings and candidate notes. Investigate any new advisory before updating the reviewed list in `scripts/release.ps1`.

For an authorized release, select **Publish** or add `-f publish=true`. Only the publication job can write. It verifies the four assets on the draft before making it Latest. After publication it checks the tag and downloads all four files anonymously.

If an upload stops, inspect the draft and rerun **only the failed job** with the same candidate. Existing files must match their SHA-256 digests. Stop on a mismatch. If publication succeeded but a download failed, verify the existing release and URLs before taking action. Never move a published tag.

#requires -Version 7.0
# 在独立的 pwsh -NoProfile 进程中，用本地发布包演练代理执行的文件操作。
param(
    [Alias('Candidate')][ValidatePattern('^\d+\.\d+\.\d+$')][string]$CandidateVersion = '0.2.0',
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$BaselineVersion = '0.1.0'
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$checkout = Split-Path $PSScriptRoot
$sandbox = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) "Cue4X test $([guid]::NewGuid())"
$env:LOCALAPPDATA = $sandbox
$env:USERPROFILE = $sandbox
$env:CUE4X_CONFIG_HOME = "$sandbox\config"
$env:PATH = "$env:SystemRoot\System32;$env:SystemRoot"
$env:DOTNET_ROOT = "$sandbox\absent"
$root = "$sandbox\Cue4X"
$record = "$root\installation.json"
$bin = [IO.Path]::TrimEndingDirectorySeparator("$sandbox\中文 工具 [x64]\bin\")
$skill = [IO.Path]::GetFullPath('cue4x', "$sandbox\另一个 宿主 [1]\skills\")
$exe = "$bin\cue4x.exe"
$profileFile = "$sandbox\demo.json"

function Check($condition, $label) {
    if (!$condition) { throw $label }
    Write-Host "PASS $label"
}

function Expect-Failure([scriptblock]$action, $message) {
    try { & $action }
    catch {
        if ($_.Exception.Message -ne $message) { throw }
        Write-Host "PASS $message"
        return
    }
    throw "未拒绝操作，预期错误为 $message"
}

function Read-Cli {
    $result = & $exe @args
    if ($LASTEXITCODE) { throw "命令失败 ($LASTEXITCODE) $exe $args" }
    $result | ConvertFrom-Json
}

function Test-Payload($directory, $version) {
    if ([IO.File]::ReadAllText("$directory\.cue4x-version").Trim() -cne $version) { throw '版本不符' }
    $files = foreach ($file in [IO.Directory]::EnumerateFiles($directory, '*', 'AllDirectories')) {
        if ($file -eq "$directory\.cue4x-hashes") { continue }
        $relative = [IO.Path]::GetRelativePath($directory, $file)
        "$((Get-FileHash -LiteralPath $file).Hash) $relative"
    }
    $inventory = [IO.File]::ReadAllLines("$directory\.cue4x-hashes")
    if (Compare-Object $inventory $files -CaseSensitive) { throw '文件清单与内容不符' }
}

function Expand-Bundle($version, $name, $destination, $sidecar) {
    $zip = "$checkout\artifacts\$version\$name.zip"
    if (!$sidecar) { $sidecar = "$zip.sha256" }
    if ((Get-FileHash -LiteralPath $zip).Hash -ne [IO.File]::ReadAllText($sidecar).Trim()) {
        throw '压缩包校验失败'
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $destination)
}

function Test-Commands($version) {
    $actual = & $exe --version
    Check (!$LASTEXITCODE -and $actual -ceq "cue4x $version") "CLI $version"
    & $exe --help | Out-Null
    Check (!$LASTEXITCODE) '帮助可用'
    Read-Cli schema search | Out-Null
}

function Write-Record($cli, [array]$skills) {
    $json = @{schemaVersion = 1; cli = $cli; skills = $skills} | ConvertTo-Json -Depth 4
    [IO.File]::WriteAllText("$record.tmp", $json)
    [IO.File]::Move("$record.tmp", $record, $true)
}

function Stop-IdleDaemon($jobs) {
    if ($null -eq $jobs.items) { throw '任务列表无效' }
    if ($jobs.items | Where-Object state -In 'queued','running') { throw '存在活动任务' }
    Read-Cli daemon stop | Out-Null
    Check (!(Read-Cli daemon status).running) '守护进程已退出'
}

function Open-Lock {
    [IO.File]::Open("$root\install.lock", 'OpenOrCreate', 'ReadWrite', 'None')
}

Write-Host $sandbox
[IO.Directory]::CreateDirectory($root) | Out-Null
$lock = Open-Lock
try {
    $second = $null
    try { $second = Open-Lock } catch [IO.IOException] {}
    if ($second) { $second.Dispose(); throw '重复取得安装锁' }
    Check ([IO.File]::Exists("$root\install.lock")) '安装锁互斥'
    foreach ($version in $BaselineVersion,$CandidateVersion) {
        $stage = "$sandbox\$version"
        Expand-Bundle $version cue4x-win-x64 "$stage\bin"
        Expand-Bundle $version cue4x-skill "$stage\skills"
        Test-Payload "$stage\bin" $version
        Test-Payload "$stage\skills\cue4x" $version
        Check ([IO.File]::Exists("$stage\bin\cue4x.exe") -and
            [IO.File]::Exists("$stage\skills\cue4x\SKILL.md") -and
            ![IO.File]::Exists("$stage\bin\.cue4x-files")) "发布包布局及清单 $version"
    }

    # 在默认位置模拟旧版安装。旧清单仅能证明文件名，保留整个旧目录供核对。
    $first = "$sandbox\$BaselineVersion"
    $next = "$sandbox\$CandidateVersion"
    $legacy = "$root\bin"
    [IO.Directory]::Move("$first\bin", $legacy)
    [IO.File]::Delete("$legacy\.cue4x-hashes")
    [IO.File]::Delete("$legacy\.cue4x-version")
    $digest = [IO.File]::ReadAllText("$checkout\artifacts\$BaselineVersion\cue4x-win-x64.zip.sha256").Trim()
    [IO.File]::WriteAllText("$legacy\.cue4x-install", "$BaselineVersion $digest")
    $files = foreach ($file in [IO.Directory]::EnumerateFiles($legacy, '*', 'AllDirectories')) {
        [IO.Path]::GetRelativePath($legacy, $file)
    }
    [IO.File]::WriteAllLines("$legacy\.cue4x-files", [string[]]$files)
    Check ([IO.File]::Exists("$legacy\licenses\CUE4Parse-LICENSE.txt")) '旧版清单包含许可证'
    [IO.File]::WriteAllText("$legacy\licenses\CUE4Parse-LICENSE.txt", '用户修改')
    [IO.File]::WriteAllText("$legacy\personal.txt", '个人文件')
    $oldSkill = "$sandbox\.agents\skills\cue4x"
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($oldSkill)) | Out-Null
    [IO.Directory]::Move("$first\skills\cue4x", $oldSkill)
    $marker = [IO.File]::ReadAllText("$legacy\.cue4x-install").Split(' ')
    $inventory = [IO.File]::ReadAllLines("$legacy\.cue4x-files")
    Check ($marker[0] -eq $BaselineVersion -and $marker[1] -match '^[0-9A-F]{64}$' -and
        'cue4x.exe' -in $inventory -and 'personal.txt' -notin $inventory) '识别旧版安装'
    Test-Payload $oldSkill $BaselineVersion
    [IO.Directory]::Move($legacy, "$root\legacy-backup")
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($bin)) | Out-Null
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($skill)) | Out-Null
    Expand-Bundle $BaselineVersion cue4x-win-x64 $bin
    [IO.Directory]::Move($oldSkill, $skill)
    Test-Commands $BaselineVersion
    Write-Record @{path = $exe; version = $BaselineVersion} @(@{path = $skill; version = $BaselineVersion})
    Check ([IO.File]::ReadAllText("$root\legacy-backup\personal.txt") -eq '个人文件' -and
        [IO.File]::ReadAllText("$root\legacy-backup\licenses\CUE4Parse-LICENSE.txt") -eq '用户修改') '迁移保留旧目录中的用户文件和改动'

    Copy-Item -LiteralPath "$checkout\tests\Cue4X.Tests\Fixtures\raw" -Destination "$sandbox\data" -Recurse
    [IO.File]::WriteAllText($profileFile, '{"game":"GAME_UE4_27","root":"data"}')
    Check ((Read-Cli info --profile $profileFile).mounted -eq 2) '挂载一对 Pak'
    [IO.File]::WriteAllText("$sandbox\bad.sha256", ("0" * 64))
    Expect-Failure { Expand-Bundle $BaselineVersion cue4x-skill "$sandbox\bad" "$sandbox\bad.sha256" } '压缩包校验失败'
    foreach ($state in 'queued','running') {
        Expect-Failure { Stop-IdleDaemon @{items = @(@{state = $state})} } '存在活动任务'
    }
    Check ((Read-Cli daemon status).running) '操作中止后守护进程仍在运行'
    Stop-IdleDaemon (Read-Cli jobs list)

    $before = [IO.File]::ReadAllText($record)
    $installed = $before | ConvertFrom-Json
    Check ($installed.schemaVersion -eq 1 -and $installed.cli.path -eq $exe -and
        $installed.skills.Count -eq 1 -and $installed.skills[0].path -eq $skill) '记录自定义安装位置'
    $local = "$skill\local.txt"
    [IO.File]::WriteAllText($local, '个人笔记')
    Expect-Failure { Test-Payload $skill $BaselineVersion } '文件清单与内容不符'
    Check ([IO.File]::ReadAllText($local) -eq '个人笔记') '保留技能目录中的额外文件'
    [IO.File]::Delete($local)
    Test-Payload $bin $BaselineVersion
    Test-Payload $skill $BaselineVersion

    # 故意在两个目录切换后检查错误版本，验证回滚后仍可再次升级。
    foreach ($rollback in $true,$false) {
        [IO.Directory]::Move($bin, "$bin.previous")
        [IO.Directory]::Move($skill, "$skill.previous")
        [IO.Directory]::Move("$next\bin", $bin)
        [IO.Directory]::Move("$next\skills\cue4x", $skill)
        try {
            if ($rollback) { Test-Payload $skill $BaselineVersion }
            Test-Commands $CandidateVersion
            Test-Payload $skill $CandidateVersion
            Write-Record @{path = $exe; version = $CandidateVersion} @(@{path = $skill; version = $CandidateVersion})
        } catch {
            [IO.Directory]::Move($skill, "$next\skills\cue4x")
            [IO.Directory]::Move($bin, "$next\bin")
            [IO.Directory]::Move("$skill.previous", $skill)
            [IO.Directory]::Move("$bin.previous", $bin)
            if (!$rollback -or $_.Exception.Message -ne '版本不符') { throw }
            Test-Commands $BaselineVersion
            Test-Payload $skill $BaselineVersion
            Check ([IO.File]::ReadAllText($record) -ceq $before) '回滚恢复 CLI、技能及安装记录'
        }
    }
    $installed = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
    Check ($installed.cli.version -eq $CandidateVersion -and $installed.skills[0].version -eq $CandidateVersion -and
        (Select-String -LiteralPath "$skill\SKILL.md" -SimpleMatch 'references/reporting.md' -Quiet) -and
        [IO.File]::Exists("$skill\references\reporting.md")) '升级后记录与技能引用有效'
    Check ((Read-Cli info --profile $profileFile --no-daemon).mounted -eq 2) '独立挂载'
    $paths = Read-Cli paths
    Check ($paths.bin -eq $bin -and $paths.installationRecord -eq $record -and
        $paths.profiles -eq "$env:CUE4X_CONFIG_HOME\Cue4X\profiles" -and
        $paths.secrets -eq "$env:CUE4X_CONFIG_HOME\Cue4X\secrets" -and
        $paths.cache -eq "$env:CUE4X_CONFIG_HOME\Cue4X\cache" -and
        ![IO.Directory]::Exists($paths.profiles)) '只读查询实际路径'
    Read-Cli profile create demo --from $profileFile | Out-Null
    $result = & $exe index build --profile demo 2> "$sandbox\index.stderr"
    $indexExit = $LASTEXITCODE
    Check ($indexExit -eq 6 -and ($result | ConvertFrom-Json).partial -and
        (Select-String -LiteralPath "$sandbox\index.stderr" -Pattern 'partial' -Quiet)) '部分索引可用'
    $indexes = "$($paths.cache)\indexes"
    Check ([IO.Directory]::GetFiles($indexes, '*.refs').Length -gt 0) '已生成引用索引'
    $secret = "$($paths.secrets)\$('A' * 64).dpapi"
    [IO.Directory]::CreateDirectory($paths.secrets) | Out-Null
    [IO.File]::WriteAllText($secret, '测试密钥')
    if ((Read-Cli daemon status).running) { Stop-IdleDaemon (Read-Cli jobs list) }
    Read-Cli cache clean | Out-Null
    Test-Payload $bin $CandidateVersion
    [IO.File]::WriteAllText("$bin\personal.txt", '保留')
    foreach ($line in [IO.File]::ReadAllLines("$bin\.cue4x-hashes")) {
        $file = Join-Path $bin $line.Substring(65)
        if ((Get-FileHash -LiteralPath $file).Hash -ceq $line.Substring(0,64)) { [IO.File]::Delete($file) }
    }
    [IO.File]::Delete("$bin\.cue4x-hashes")
    Write-Record $null $installed.skills
    $remaining = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
    $profilePath = "$($paths.profiles)\demo.json"
    Check (!$remaining.cli -and $remaining.skills[0].path -eq $skill -and ![IO.File]::Exists($exe) -and
        ![IO.Directory]::GetFiles($indexes, '*.refs').Length -and [IO.File]::Exists("$skill\SKILL.md") -and
        [IO.File]::Exists($secret) -and [IO.File]::Exists($profilePath) -and
        [IO.File]::ReadAllText("$bin\personal.txt") -eq '保留') '单独卸载 CLI，清理索引并保留技能、配置、密钥和个人文件'

    # 演练用户明确确认完全卸载后的操作。
    [IO.File]::Delete($profilePath)
    [IO.File]::Delete($secret)
    [IO.File]::Copy("$skill\SKILL.md", "$sandbox\original.md")
    [IO.File]::AppendAllText("$skill\SKILL.md", '本地修改')
    Expect-Failure { Test-Payload $skill $CandidateVersion } '文件清单与内容不符'
    Check ([IO.File]::ReadAllText("$skill\SKILL.md").EndsWith('本地修改')) '保留用户编辑的技能'
    [IO.File]::Copy("$sandbox\original.md", "$skill\SKILL.md", $true)
    Test-Payload $skill $CandidateVersion
    [IO.Directory]::Delete($skill, $true)
    [IO.File]::Delete($record)
    Check (![IO.File]::Exists($record) -and ![IO.Directory]::Exists($skill) -and
        ![IO.File]::Exists($profilePath) -and ![IO.File]::Exists($secret) -and
        [IO.File]::Exists($profileFile) -and [IO.File]::Exists("$sandbox\data\Raw.pak")) '完全卸载保留外部输入'
} finally {
    $lock.Dispose()
    [IO.File]::Delete("$root\install.lock")
}

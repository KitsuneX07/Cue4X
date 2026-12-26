$ErrorActionPreference = 'Stop'
$repo = New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
Copy-Item .githooks, scripts $repo -Recurse
Push-Location $repo
function Expect($expected, $command) {
    $output = & $command 2>&1
    if ($LASTEXITCODE -ne $expected) { throw "$command returned $LASTEXITCODE $output" }
    if ($expected -eq 1) {
        foreach ($name in @('broken.ps1', 'new name.cs', 'style.cs', 'page.md:1: Missing link', 'page.md:1: Use spaces')) {
            if (!($output -like "*$name*")) { throw "Missing $name in $output" }
        }
    }
}
try {
    git init -q
    git config core.autocrlf false
    git config user.name Tester
    git config user.email test@example.org
    git config core.hooksPath .githooks
    'class C { int x = 1; }' | Set-Content 'space name.cs'
    'delete' | Set-Content old.md
    git add .
    git update-index --chmod=+x .githooks/pre-commit
    Expect 0 { git commit -qm initial }
    git mv 'space name.cs' 'new name.cs'
    git rm old.md
    '[source](new%20name.cs)' | Set-Content page.md
    git add page.md
    'class {' | Set-Content 'new name.cs'
    $elapsed = Measure-Command { Expect 0 { git commit -qm rename } }
    "Hook elapsed $($elapsed.TotalSeconds)s"
    Expect 0 { pwsh -NoProfile -File scripts/check.ps1 -Base HEAD~1 }
    git add 'new name.cs'
    'class C { int x=1; }' | Set-Content style.cs
    'if (' | Set-Content broken.ps1
    "`t#Missing [link](old.md)" | Set-Content page.md
    git add .
    'class C {}' | Set-Content 'new name.cs'
    Expect 1 { git commit -qm invalid }
    git commit --no-verify -qm invalid
    git add 'new name.cs'
    Expect 1 { pwsh -NoProfile -File scripts/check.ps1 -Base HEAD~1 }
} finally {
    Pop-Location
    Remove-Item -LiteralPath $repo.FullName -Recurse -Force
}

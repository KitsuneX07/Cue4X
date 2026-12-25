$ErrorActionPreference = 'Stop'

function Initialize-Modules($repo, $cache) {
    if (!(Test-Path -LiteralPath "$repo/.gitmodules")) { return }

    # Only follow indexed gitlinks. These dependencies use the path as the
    # module name except for simde's munit dependency.
    $entries = git -C $repo ls-files --stage
    if ($LASTEXITCODE) { throw "Cannot read index in $repo" }
    foreach ($entry in $entries) {
        if ($entry -cnotmatch '^160000 [0-9a-f]+ 0\t((?:[A-Za-z0-9_-]+/)*[A-Za-z0-9_-]+)$') { continue }
        $path = $Matches[1]
        $name = if ($path -ceq 'test/munit') { 'munit' } else { $path }
        $reference = "$cache/modules/$name"
        if (!(Test-Path -LiteralPath "$reference/objects" -PathType Container)) { continue }
        git -c core.longpaths=true -C $repo submodule update --init --reference $reference --dissociate -- $path
        if ($LASTEXITCODE) { throw "Cannot initialize $repo/$path" }
        Initialize-Modules "$repo/$path" $reference
    }
}

$common = git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir
if ($LASTEXITCODE) { throw 'Cannot locate repository' }
$local = git -C $PSScriptRoot rev-parse --absolute-git-dir
if ($LASTEXITCODE) { throw 'Cannot locate worktree' }
if ($local -ne $common -and !(Test-Path -LiteralPath "$PSScriptRoot/external/CUE4Parse/.git")) {
    Initialize-Modules $PSScriptRoot $common
}
# Let Git handle missing caches and any new paths outside the fast path.
git -c core.longpaths=true -C $PSScriptRoot submodule update --init --recursive
if ($LASTEXITCODE) { throw 'Recursive submodule update failed' }

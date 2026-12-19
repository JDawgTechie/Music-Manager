param(
    [Parameter(Mandatory)]
    [string]$CompilerPath
)

$ErrorActionPreference = 'Stop'
$compiler = (Resolve-Path -LiteralPath $CompilerPath).Path
$source = Join-Path $PSScriptRoot 'ExplorerVerb.cpp'
$exports = Join-Path $PSScriptRoot 'ExplorerVerb.def'
$output = Join-Path $PSScriptRoot 'Embedded'
$null = New-Item -ItemType Directory -Force -Path $output

$targets = [ordered]@{
    x86 = 'i686-w64-windows-gnu'
    x64 = 'x86_64-w64-windows-gnu'
    arm64 = 'aarch64-w64-windows-gnu'
}

foreach ($name in $targets.Keys) {
    $binary = Join-Path $output "$name.dll"
    & $compiler "--target=$($targets[$name])" -std=c++17 -O2 -Wall -Wextra -Werror -shared -static -s `
        '-Wl,--no-insert-timestamp' -o $binary $source $exports -lole32 -luuid -ladvapi32
    if ($LASTEXITCODE -ne 0) { throw "Explorer helper build failed for $name" }
}

$toolchain = Split-Path (Split-Path $compiler)
$licenses = @(
    (Join-Path $toolchain 'LICENSE.TXT')
    (Join-Path $toolchain 'x86_64-w64-mingw32/share/mingw32/COPYING.MinGW-w64-runtime.txt')
)
$notice = ($licenses | ForEach-Object { Get-Content -LiteralPath $_ -Raw }) -join [Environment]::NewLine
[IO.File]::WriteAllText((Join-Path $output 'RuntimeLicenses.txt'), $notice)

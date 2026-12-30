# Builds and tests BanaNotes, and with -Package makes a folder that runs on any 64-bit Windows 10 or 11 PC.
# Uses the .NET SDK in .tools\dotnet if there is one, otherwise the installed one.
param([switch]$Package, [switch]$SkipTests, [string]$Out)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$local = Join-Path $root '.tools\dotnet\dotnet.exe'
if (Test-Path $local) { $dotnet = $local; $env:DOTNET_ROOT = Split-Path $local } else { $dotnet = (Get-Command dotnet).Source }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'

& $dotnet build "$root\src\BanaNotes.Agent" -c Release -v minimal
if ($LASTEXITCODE) { throw 'Build failed' }
if (-not $SkipTests) {
    & $dotnet run --project "$root\tests\BanaNotes.Tests" -c Release
    if ($LASTEXITCODE) { throw 'Tests failed' }
}
if ($Package) {
    if (-not $Out) { $Out = "$root\dist\BanaNotes" }
    if (Get-Process BanaNotes, BanaNotes.Agent -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$out\*" }) { throw 'BanaNotes is running, or an AI app is using it. Close both, then build again.' }
    # Virus scanners can hold a file for a moment, so emptying the folder gets a few tries.
    for ($try = 1; (Test-Path $out) -and (Get-ChildItem $out); $try++) {
        try { Get-ChildItem $out | Remove-Item -Recurse -Force } catch { if ($try -ge 10) { throw }; Start-Sleep -Milliseconds 500 }
    }
    New-Item -ItemType Directory -Force $out | Out-Null
    # Publishing, unlike building, makes a launcher that looks for .NET in the runtime folder first.
    # The agent tool goes first: it brings along a copy of BanaNotes that the real one then replaces.
    foreach ($p in 'BanaNotes.Agent', 'BanaNotes') {
        & $dotnet publish "$root\src\$p" -c Release -o $out -v quiet -p:DebugType=none
        if ($LASTEXITCODE) { throw 'Publish failed' }
    }
    # A private copy of the .NET runtime, so nothing has to be installed.
    $sdk = Split-Path $dotnet
    $core = Get-ChildItem "$sdk\shared\Microsoft.NETCore.App" | Where-Object Name -like '10.*' | Sort-Object { [version]$_.Name } | Select-Object -Last 1
    foreach ($p in "host\fxr\$($core.Name)", "shared\Microsoft.NETCore.App\$($core.Name)", "shared\Microsoft.WindowsDesktop.App\$($core.Name)") {
        New-Item -ItemType Directory -Force (Split-Path "$out\runtime\$p") | Out-Null
        Copy-Item "$sdk\$p" "$out\runtime\$p" -Recurse
    }
    foreach ($f in 'LICENSE.txt', 'ThirdPartyNotices.txt') { if (Test-Path "$sdk\$f") { Copy-Item "$sdk\$f" "$out\runtime\$f" } }
    New-Item -ItemType Directory -Force "$out\licenses" | Out-Null
    Copy-Item "$root\third_party\pdfium\*" "$out\licenses" -Recurse -Exclude 'pdfium.dll'
    New-Item -ItemType Directory -Force "$out\docs" | Out-Null
    Copy-Item "$root\docs\*.md" "$out\docs"
    foreach ($f in 'LICENSE', 'README.md') { if (Test-Path "$root\$f") { Copy-Item "$root\$f" $out } }
    "Packaged: $out ({0:N0} MB)" -f ((Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB)
}

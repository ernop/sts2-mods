# Build all mods (FlatMap map + DeckView mini-cards + Play Fast pacing + Training Mode) and (optionally) install
# them into the game's mods folder. Works on both Linux (pwsh) and Windows (powershell/pwsh).
# Each mod is fully independent; this script builds them side by side.
#
#   pwsh ./scripts/build.ps1              # build only -> <id>/bin/<id>.dll
#   pwsh ./scripts/build.ps1 -Install     # build, then copy each mod's json + dll into <game>/mods/<id>/
#   pwsh ./scripts/build.ps1 -CleanLocal  # remove <game>/mods/<id>/ so Steam Workshop builds load instead
#   pwsh ./scripts/build.ps1 -Only flatmap
#   pwsh ./scripts/build.ps1 -Public      # build the PUBLIC release variant (reverts to vanilla with a
#                                         # warning on failure, instead of the dev-default strict crash)
#
# Override the game path if it isn't the default Steam location:
#   $env:STS2 = "/path/to/Slay the Spire 2"
[CmdletBinding()]
param(
    [switch]$Install,
    [switch]$CleanLocal,
    [switch]$Public,
    [ValidateSet("flatmap", "deckview", "playfast", "trainmode", "bellbound")][string]$Only
)

$ErrorActionPreference = "Stop"

function Join-Segments([string]$Base, [string[]]$Segments) {
    $p = $Base
    foreach ($s in $Segments) { $p = Join-Path $p $s }
    return $p
}

$root = Split-Path -Parent $PSScriptRoot
$onLinux = ($IsLinux -eq $true)

$game = if ($env:STS2) {
    $env:STS2
} elseif ($onLinux) {
    Join-Segments $HOME @(".local", "share", "Steam", "steamapps", "common", "Slay the Spire 2")
} else {
    "C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2"
}

$dataDirName = if ($onLinux) { "data_sts2_linuxbsd_x86_64" } else { "data_sts2_windows_x86_64" }
$data = Join-Path $game $dataDirName

$mods = @(
    @{ Id = "flatmap";   Csproj = Join-Segments $root @("flatmap", "flatmap.csproj");     Out = Join-Segments $root @("flatmap", "bin");   Manifest = Join-Segments $root @("flatmap", "flatmap.json") }
    @{ Id = "deckview";  Csproj = Join-Segments $root @("deckview", "deckview.csproj");   Out = Join-Segments $root @("deckview", "bin");  Manifest = Join-Segments $root @("deckview", "deckview.json") }
    @{ Id = "playfast";  Csproj = Join-Segments $root @("playfast", "playfast.csproj");   Out = Join-Segments $root @("playfast", "bin");  Manifest = Join-Segments $root @("playfast", "playfast.json") }
    @{ Id = "trainmode"; Csproj = Join-Segments $root @("trainmode", "trainmode.csproj"); Out = Join-Segments $root @("trainmode", "bin"); Manifest = Join-Segments $root @("trainmode", "trainmode.json") }
    @{ Id = "bellbound"; Csproj = Join-Segments $root @("bellbound", "bellbound.csproj"); Out = Join-Segments $root @("bellbound", "bin"); Manifest = Join-Segments $root @("bellbound", "bellbound.json") }
)
if ($Only) { $mods = @($mods | Where-Object { $_.Id -eq $Only }) }

if ($CleanLocal -or $Install) {
    $running = @(Get-Process -Name "SlayTheSpire2" -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        $pids = ($running | Select-Object -ExpandProperty Id) -join ", "
        throw "Refusing to modify '$game/mods' while SlayTheSpire2 is running (PID: $pids). Close Slay the Spire 2 first."
    }
}

if ($CleanLocal) {
    $modsRoot = Join-Path $game "mods"
    foreach ($mod in $mods) {
        $dest = Join-Path $modsRoot $mod.Id
        if (Test-Path $dest) {
            Remove-Item -Recurse -Force $dest
            Write-Host "Removed local copy $dest"
        } else {
            Write-Host "No local copy at $dest"
        }
    }
    return
}

if (-not (Test-Path (Join-Path $data "sts2.dll"))) {
    throw "Couldn't find sts2.dll under '$data'. Set `$env:STS2 to your Slay the Spire 2 install folder."
}

$mode = if ($Public) { "PUBLIC (revert-to-vanilla on failure)" } else { "dev/STRICT (crash on failure)" }
foreach ($mod in $mods) {
    Write-Host "Building $($mod.Id) against $data  [$mode] ..."
    dotnet build $mod.Csproj -c Release -p:Sts2Data="$data" -p:PublicBuild=$($Public.IsPresent.ToString().ToLower()) -o $mod.Out
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $($mod.Id)." }

    $dll = Join-Path $mod.Out "$($mod.Id).dll"
    if (-not (Test-Path $dll)) { throw "Build reported success but $dll is missing." }
    Write-Host "Built $dll"

    if ($Install) {
        $dest = Join-Segments $game @("mods", $mod.Id)
        New-Item -ItemType Directory -Force -Path $dest | Out-Null
        Copy-Item $dll          -Destination $dest -Force
        Copy-Item $mod.Manifest -Destination $dest -Force
        Write-Host "Installed to $dest"
    }
}
if ($Install) {
    Write-Host "Launch STS2 -> Mods menu -> enable the mod(s) -> restart."
}

<#
.SYNOPSIS
Builds and starts the server, or stops it.
#>
[CmdletBinding()]
param(
    [ValidateSet('Start', 'Stop')][string]$Action = 'Start',
    [string]$Config = 'server.json'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\Legacy.Server\Legacy.Server.csproj'
$assembly = Join-Path $root 'src\Legacy.Server\bin\Release\net10.0\Legacy.Server.dll'
$utf8 = New-Object Text.UTF8Encoding $false

function Get-OwnServer {
    # Only a server started from this folder.
    @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" | Where-Object {
        $_.CommandLine -and $_.CommandLine.IndexOf($assembly, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and $_.CommandLine -match '\bserve\b' })
}

if ($Action -eq 'Stop') {
    $running = @(Get-OwnServer)
    if ($running.Count -eq 0) { Write-Output 'No server from this folder is running.'; return }
    foreach ($process in $running) {
        # The server first writes what it still holds; one that does not end within 15 seconds is ended.
        if ($process.CommandLine -match '--config\s+"([^"]+)"') {
            try {
                $port = ([IO.File]::ReadAllText($Matches[1], $utf8) | ConvertFrom-Json).game.port
                $signal = $null
                if ([Threading.EventWaitHandle]::TryOpenExisting("Local\Legacy-Stop-$port", [ref]$signal)) {
                    [void]$signal.Set()
                    $signal.Dispose()
                    Wait-Process -Id $process.ProcessId -Timeout 15 -ErrorAction SilentlyContinue
                }
            } catch { Write-Verbose $_.Exception.Message }
        }
        if (Get-Process -Id $process.ProcessId -ErrorAction SilentlyContinue) { Stop-Process -Id $process.ProcessId -Force }
        Write-Output "Stopped the server (process $($process.ProcessId))."
    }
    return
}
if (@(Get-OwnServer).Count) { throw 'A server from this folder is already running. Run stop-server.bat first.' }

function Read-Config([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing configuration: $Path" }
    try { [IO.File]::ReadAllText($Path, $utf8) | ConvertFrom-Json }
    catch { throw "$Path is not valid JSON; a backslash is written twice. ($($_.Exception.Message))" }
}

$local = Join-Path $root '.local'
[void](New-Item -ItemType Directory -Path $local -Force)
$configPath = if ([IO.Path]::IsPathRooted($Config)) { $Config } else { Join-Path $root $Config }
$options = Read-Config $configPath

# The game folder is asked for once and kept in .local, outside the configuration files. A "clientRoot" set in one of them goes first.
function Test-GameFolder([string]$Path) {
    try { $Path -and [IO.Path]::IsPathRooted($Path) -and [IO.Directory]::Exists([IO.Path]::Combine($Path, 'LoadData')) } catch { $false }
}
$clientRoot = $options.clientRoot
if ($clientRoot) {
    if (-not [IO.Path]::IsPathRooted($clientRoot)) { $clientRoot = Join-Path $root $clientRoot }
    if (-not (Test-GameFolder $clientRoot)) { throw """clientRoot"" in $configPath is not a game folder: it holds no LoadData." }
} else {
    $kept = Join-Path $local 'game-folder.txt'
    if (Test-Path -LiteralPath $kept) { $clientRoot = [IO.File]::ReadAllText($kept, $utf8).Trim() }
    while (-not (Test-GameFolder $clientRoot)) {
        if ($clientRoot) { Write-Output "$clientRoot is not the full path of a folder that holds LoadData." }
        $answer = Read-Host 'Game folder (the one that holds LoadData)'
        $clientRoot = "$answer".Trim().Trim('"')
        if (-not $clientRoot) { throw 'No game folder was given.' }
    }
    [IO.File]::WriteAllText($kept, $clientRoot, $utf8)
    # The server reads a copy of the configuration, <name>.local.json, that names the folder; a character beyond ASCII is written as \uXXXX.
    $value = -join ($clientRoot.Replace('\', '\\').ToCharArray() | ForEach-Object { if ([int]$_ -gt 126) { '\u{0:x4}' -f [int]$_ } else { [string]$_ } })
    $text = [IO.File]::ReadAllText($configPath, $utf8)
    $place = [regex]::Match($text, '"clientRoot"\s*:\s*"()"').Groups[1]
    if (-not $place.Success) { throw "$configPath has no ""clientRoot""." }
    $configPath = [IO.Path]::ChangeExtension($configPath, '.local.json')
    [IO.File]::WriteAllText($configPath, $text.Insert($place.Index, $value), $utf8)
}

$ports = @($options.launcher.port, $options.login.port, $options.game.port, $options.battle.port)
$busy = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object LocalPort -In $ports)
if ($busy.Count) { throw "Port $(($busy.LocalPort | Select-Object -Unique) -join ', ') is in use by another program." }

function Find-Dotnet {
    $candidates = @((Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'), (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'))
    $onPath = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($onPath) { $candidates += $onPath.Source }
    foreach ($candidate in $candidates) {
        if ((Test-Path -LiteralPath $candidate) -and ((& $candidate --list-sdks 2>$null) | Where-Object { $_ -match '^10\.' })) { return $candidate }
    }
}
$dotnet = Find-Dotnet
if (-not $dotnet) {
    Write-Output 'Installing the .NET 10 SDK for this user from https://dot.net ...'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $installer = Join-Path $local 'dotnet-install.ps1'
    try {
        Invoke-WebRequest -UseBasicParsing -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer
        & powershell -NoProfile -ExecutionPolicy Bypass -File $installer -Channel 10.0 -InstallDir (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')
    } catch { Write-Output $_.Exception.Message }
    $dotnet = Find-Dotnet
    if (-not $dotnet) { throw 'The .NET 10 SDK could not be installed. Install it from https://dotnet.microsoft.com/download/dotnet/10.0 and run again.' }
}

& $dotnet build $project -c Release -v:minimal -nologo
if ($LASTEXITCODE -ne 0) { throw "The build failed (exit $LASTEXITCODE)." }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$log = Join-Path $local "server-$stamp.log"
$errors = Join-Path $local "server-$stamp.err.log"
$before = $env:LEGACY_FAREWELLCONFIRM
try {
    $env:LEGACY_FAREWELLCONFIRM = '1'
    $process = Start-Process -FilePath $dotnet -WindowStyle Hidden -WorkingDirectory $root -ArgumentList "`"$assembly`" serve --config `"$configPath`"" -RedirectStandardOutput $log -RedirectStandardError $errors -PassThru
} finally {
    $env:LEGACY_FAREWELLCONFIRM = $before
}
foreach ($second in 1..30) {
    Start-Sleep -Seconds 1
    if ($process.HasExited) { Get-Content -LiteralPath $errors -ErrorAction SilentlyContinue; throw "The server stopped at once; see $errors and $log" }
    if (Select-String -LiteralPath $log -Pattern 'Battle listening' -Quiet) {
        Write-Output "The server is running (process $($process.Id)). Log: $log"
        Write-Output 'To stop it, run stop-server.bat.'
        return
    }
}
Write-Warning "The server has not reported its ports yet; see $log"

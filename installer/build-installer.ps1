$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$publishRoot = Join-Path $repoRoot ".private\installer-publish"
$appPublish = Join-Path $publishRoot "PowerTray"
$servicePublish = Join-Path $publishRoot "PowerTray.Service"
$issPath = Join-Path $PSScriptRoot "PowerTray.iss"
$appVersion = ([xml](Get-Content (Join-Path $repoRoot "Directory.Build.props"))).Project.PropertyGroup.Version
if (-not $appVersion) {
    throw "Version was not found in Directory.Build.props."
}

function Find-InnoCompiler {
    $command = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    $candidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    )

    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            return $candidate
        }
    }

    throw "Inno Setup compiler (ISCC.exe) was not found. Install Inno Setup 6, then rerun this script."
}

if (Test-Path $publishRoot) {
    Remove-Item -LiteralPath $publishRoot -Recurse -Force
}

New-Item -ItemType Directory -Force $publishRoot | Out-Null
New-Item -ItemType Directory -Force $appPublish | Out-Null
New-Item -ItemType Directory -Force $servicePublish | Out-Null

# ReadyToRun compiles ahead of time, so the tray icon appears sooner after sign-in.
dotnet publish (Join-Path $repoRoot "PowerTray\PowerTray.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained false `
    -p:UseAppHost=true `
    -p:PublishReadyToRun=true `
    -p:PublishSingleFile=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $appPublish

# The SDK builds PowerTray.exe as a GUI app with the ApplicationIcon from PowerTray.csproj.
if (-not (Test-Path (Join-Path $appPublish "PowerTray.exe"))) {
    throw "dotnet publish did not produce PowerTray.exe."
}

dotnet publish (Join-Path $repoRoot "PowerTray.Service\PowerTray.Service.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained false `
    -p:UseAppHost=false `
    -p:PublishReadyToRun=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $servicePublish

$iscc = Find-InnoCompiler
& $iscc "/DAppVersion=$appVersion" $issPath

Get-Item (Join-Path $repoRoot ".private\dist\PowerTraySetup.exe")

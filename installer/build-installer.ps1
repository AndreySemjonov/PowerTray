param(
    # A code signing certificate in the store of this user. Without it nothing is signed.
    [string]$CertificateThumbprint
)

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

# The official PawnIO setup, unchanged. The fixed hash keeps any other file out of our setup.
$pawnIoUrl = "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
$pawnIoHash = "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032"
$pawnIoPath = Join-Path $repoRoot ".private\pawnio\PawnIO_setup.exe"
if (-not (Test-Path $pawnIoPath)) {
    New-Item -ItemType Directory -Force (Split-Path $pawnIoPath) | Out-Null
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $pawnIoUrl -OutFile $pawnIoPath -UseBasicParsing
}

if ((Get-FileHash $pawnIoPath -Algorithm SHA256).Hash -ne $pawnIoHash) {
    throw "$pawnIoPath is not the expected PawnIO 2.2.0 setup. Delete it and run this script again."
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
$isccArguments = @("/DAppVersion=$appVersion", $issPath)
if ($CertificateThumbprint) {
    $signScript = Join-Path $PSScriptRoot "sign.ps1"
    $ownFiles = Get-ChildItem $appPublish, $servicePublish -File | Where-Object { $_.Name -match '^PowerTray.*\.(exe|dll)$' }
    & $signScript $CertificateThumbprint $ownFiles.FullName
    # Inno Setup signs the setup and its uninstaller itself. In its command $q is a quote and $f the file.
    $isccArguments = @("/Ssign=powershell.exe -NoProfile -ExecutionPolicy Bypass -File `$q$signScript`$q $CertificateThumbprint `$f", "/DSign") + $isccArguments
}

# An antivirus that looks at the new file can hold it for a moment, and the compiler then gives up.
for ($try = 1; ; $try++) {
    & $iscc $isccArguments
    if ($LASTEXITCODE -eq 0) {
        break
    }

    if ($try -eq 5) {
        throw "The installer could not be built (ISCC exit code $LASTEXITCODE)."
    }

    Write-Host "Trying again in 3 seconds..."
    Start-Sleep -Seconds 3
}

Get-Item (Join-Path $repoRoot ".private\dist\PowerTraySetup.exe")

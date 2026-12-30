# Installs PowerTray on a Windows without .NET, looks whether everything works, and removes it again.
# Only for computers that are thrown away afterwards: the GitHub runner of the CI, or Windows Sandbox.
param(
    [Parameter(Mandatory = $true)]
    [string]$Setup
)

$ErrorActionPreference = "Stop"
if ($env:GITHUB_ACTIONS -ne "true" -and $env:USERNAME -ne "WDAGUtilityAccount") {
    throw "This check changes the installed programs. Run it only in the CI or in Windows Sandbox."
}

$serviceName = "PowerTrayBatteryImpact"
$installDir = Join-Path $env:ProgramFiles "PowerTray"
$app = Join-Path $installDir "PowerTray.exe"
$log = Join-Path $env:TEMP "powertray-setup.log"

function Assert-True([string]$What, [bool]$IsTrue) {
    if (-not $IsTrue) {
        if (Test-Path $log) {
            Get-Content $log -Tail 60 | Write-Host
        }

        # Those of the .NET setup, without the ones of its parts.
        Get-ChildItem $env:TEMP -Filter "Microsoft_Windows_Desktop_Runtime*.log" | Where-Object { $_.Name -notmatch '_\d{3}_' } | ForEach-Object {
            Write-Host "--- $($_.Name)"
            Get-Content $_.FullName -Tail 60 | Write-Host
        }

        throw "FAIL $What"
    }

    Write-Host "PASS $What"
}

# One question to the helper service: a 4-byte length and JSON, both ways.
function Read-HelperAnswer {
    $pipe = New-Object IO.Pipes.NamedPipeClientStream(".", "PowerTray.WindowsBatteryUsage.v1", [IO.Pipes.PipeDirection]::InOut)
    try {
        $pipe.Connect(20000)
        $question = [Text.Encoding]::UTF8.GetBytes('{"requestType":"powerRequests"}')
        $pipe.Write([BitConverter]::GetBytes($question.Length), 0, 4)
        $pipe.Write($question, 0, $question.Length)
        $pipe.Flush()
        $reader = New-Object IO.BinaryReader($pipe)
        return [Text.Encoding]::UTF8.GetString($reader.ReadBytes($reader.ReadInt32())) | ConvertFrom-Json
    }
    finally {
        $pipe.Dispose()
    }
}

# Every version has to go: Windows remembers what is installed, and the setup of .NET then skips it even when the files are gone.
Get-Process dotnet, VBCSCompiler, MSBuild -ErrorAction SilentlyContinue | Stop-Process -Force
$installed = Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*" |
    Where-Object { $_.WindowsInstaller -eq 1 -and $_.DisplayName -match '^Microsoft (Windows Desktop Runtime|ASP\.NET Core Runtime|\.NET Runtime|\.NET Host FX Resolver|\.NET Host) - .*\(x64\)$' }
foreach ($package in $installed) {
    # Visual Studio needs them, which does not matter here.
    $removal = Start-Process msiexec.exe "/x $($package.PSChildName) /qn /norestart IGNOREDEPENDENCIES=ALL" -PassThru -Wait
    Write-Host "Removed $($package.DisplayName): code $($removal.ExitCode)"
}

# What came as plain files, such as the SDK of the CI.
$dotnet = Join-Path $env:ProgramFiles "dotnet"
if (Test-Path $dotnet) {
    Start-Sleep -Seconds 2
    Rename-Item $dotnet "dotnet-away"
}

Assert-True "before: no .NET, no helper service" (-not (Test-Path $dotnet) -and -not (Get-Service $serviceName -ErrorAction SilentlyContinue))

$installation = Start-Process $Setup "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$log`"" -PassThru -Wait
Assert-True "setup finished (exit code $($installation.ExitCode))" ($installation.ExitCode -eq 0)
Assert-True "setup installed the .NET 10 Desktop Runtime" (Test-Path (Join-Path $dotnet "shared\Microsoft.WindowsDesktop.App\10.*"))
Assert-True "files are there" ((Test-Path $app) -and (Test-Path (Join-Path $installDir "PowerTray.Service.dll")))
Assert-True "helper service runs" ((Get-Service $serviceName).Status -eq "Running")
$answer = Read-HelperAnswer
Assert-True "helper service answers" ($null -ne $answer)
Write-Host ($answer | ConvertTo-Json -Compress -Depth 5)

# PowerTray starts in the tray by default. 1 = ManualClose: the window stays open when another program comes to the front.
$settingsDir = Join-Path $env:APPDATA "PowerTray"
New-Item -ItemType Directory -Force $settingsDir | Out-Null
'{ "startMinimized": false, "dashboardWindowBehavior": 1 }' | Set-Content (Join-Path $settingsDir "settings.json")

$running = Start-Process $app -PassThru
Start-Sleep -Seconds 25
$running.Refresh()
Assert-True "PowerTray starts and stays open" (-not $running.HasExited)
Assert-True "its window is open" ($running.MainWindowTitle -eq "PowerTray")

# The open window draws moving graphs, which once took most of a processor without anybody noticing.
# shortcut: without a graphics card the processor draws them here, so the limit is generous. Lower it once some runs show what is normal.
$limitPercent = 100
$before = $running.TotalProcessorTime
$watch = [Diagnostics.Stopwatch]::StartNew()
Start-Sleep -Seconds 30
$running.Refresh()
$percent = [Math]::Round(($running.TotalProcessorTime - $before).TotalSeconds / $watch.Elapsed.TotalSeconds * 100)
Assert-True "the open window uses $percent% of one processor, at most $limitPercent%" ($running.MainWindowTitle -eq "PowerTray" -and $percent -le $limitPercent)
Stop-Process -Id $running.Id -Force
$running.WaitForExit()

Start-Process (Join-Path $installDir "unins000.exe") "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" -Wait
for ($i = 0; $i -lt 30 -and (Test-Path $app); $i++) {
    Start-Sleep -Seconds 1
}

Assert-True "uninstalling removes the program and its helper service" (-not (Test-Path $app) -and -not (Get-Service $serviceName -ErrorAction SilentlyContinue))

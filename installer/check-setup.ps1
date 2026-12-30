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

# Moved away instead of only the runtime: a clean Windows has nothing of .NET 10.
$dotnet = Join-Path $env:ProgramFiles "dotnet"
if (Test-Path $dotnet) {
    Get-Process dotnet, VBCSCompiler, MSBuild -ErrorAction SilentlyContinue | Stop-Process -Force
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

$running = Start-Process $app -PassThru
Start-Sleep -Seconds 15
$running.Refresh()
Assert-True "PowerTray starts and stays open" (-not $running.HasExited)
Stop-Process -Id $running.Id -Force
$running.WaitForExit()

Start-Process (Join-Path $installDir "unins000.exe") "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" -Wait
for ($i = 0; $i -lt 30 -and (Test-Path $app); $i++) {
    Start-Sleep -Seconds 1
}

Assert-True "uninstalling removes the program and its helper service" (-not (Test-Path $app) -and -not (Get-Service $serviceName -ErrorAction SilentlyContinue))

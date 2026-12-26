# Publishes Bridgeless and installs it outside the repo, replacing and restarting any running copy.
param([string]$Destination = "$env:LOCALAPPDATA\Programs\Bridgeless")

$ErrorActionPreference = 'Stop'

# Native AOT looks for the C++ tools through vswhere, which Visual Studio doesn't put on the PATH.
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

$build = "$PSScriptRoot\src\Bridgeless\bin\install"
if (Test-Path $build) { Remove-Item $build -Recurse }
dotnet publish "$PSScriptRoot\src\Bridgeless" -c Release -r win-x64 -o $build
if ($LASTEXITCODE -ne 0) { throw 'Publishing failed, nothing was installed.' }

$running = Get-Process Bridgeless -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process
    $running | Wait-Process
}

New-Item $Destination -ItemType Directory -Force | Out-Null
Copy-Item "$build\*" $Destination -Force
$exe = Join-Path (Resolve-Path $Destination) 'Bridgeless.exe'

$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut("$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Bridgeless.lnk")
$shortcut.TargetPath = $exe
$shortcut.Save()

# "Start with Windows" stores the path of the copy it was turned on in.
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Get-ItemProperty $runKey -Name Bridgeless -ErrorAction SilentlyContinue) {
    Set-ItemProperty $runKey -Name Bridgeless -Value "`"$exe`""
}

Start-Process $exe
Write-Host "Installed to $Destination"

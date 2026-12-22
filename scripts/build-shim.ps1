param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$root = Join-Path $env:RUNNER_TEMP 'osmosis-shim'
Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $root, $OutputDirectory | Out-Null
$bat = Join-Path $root 'build.cmd'
@"
call "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvarsall.bat" amd64_arm
if errorlevel 1 exit /b 1
cl /nologo /O2 /GS- /GR- /EHs-c- /DWINAPI_FAMILY=WINAPI_FAMILY_APP /DWINVER=0x0A00 /D_WIN32_WINNT=0x0A00 /DUNICODE /D_UNICODE /LD "$repo\src\OsmosisShim\shim.cpp" /Fe:"$root\OsmosisShim.dll" /Fo:"$root\\" /link /DEF:"$repo\src\OsmosisShim\shim.def" /SUBSYSTEM:WINDOWS /APPCONTAINER /NODEFAULTLIB /ENTRY:DllMain "C:\Program Files (x86)\Windows Kits\10\Lib\10.0.19041.0\um\arm\WindowsApp.lib"
if errorlevel 1 exit /b 1
"@ | Set-Content $bat -Encoding ascii
$out = & cmd.exe /c $bat 2>&1
$out | Write-Host
if ($LASTEXITCODE -ne 0) { throw "shim build failed ($LASTEXITCODE)" }
Copy-Item "$root\OsmosisShim.dll" $OutputDirectory -Force
$size = (Get-Item "$OutputDirectory\OsmosisShim.dll").Length
Write-Host "OsmosisShim.dll built: $size bytes"

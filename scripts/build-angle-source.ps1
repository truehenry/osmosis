param([Parameter(Mandatory=$true)][string]$BuildRoot,
      [Parameter(Mandatory=$true)][string]$MSBuild)
$ErrorActionPreference = 'Stop'
$commit = 'e0a02ffcdaa58405c7660a552e723606f5ae12a9'
$angle = Join-Path $BuildRoot 'angle'
if (!(Test-Path $MSBuild)) { throw 'Provide MSBuild with the ARM32 UWP C++ toolchain and Windows 10 SDK installed.' }
if (!(Test-Path "$angle\.git")) {
    git clone https://github.com/microsoft/angle.git $angle
    if ($LASTEXITCODE -ne 0) { throw 'ANGLE clone failed' }
}
git -C $angle fetch origin $commit
if ($LASTEXITCODE -ne 0) { throw 'ANGLE fetch failed' }
git -C $angle checkout --detach $commit
if ($LASTEXITCODE -ne 0) { throw 'ANGLE checkout failed' }
# The 2016 project promotes legacy SDK/compiler warnings to errors. Preserve warnings but allow modern v143.
Get-ChildItem "$angle\winrt\10\src" -Filter '*.vcxproj' | ForEach-Object {
    $text = Get-Content $_.FullName -Raw
    $text = $text.Replace('<TreatWarningAsError>true</TreatWarningAsError>', '<TreatWarningAsError>false</TreatWarningAsError>')
    $text = $text.Replace('<DisableSpecificWarnings>', '<DisableSpecificWarnings>4996;')
    [IO.File]::WriteAllText($_.FullName, $text)
}
& $MSBuild "$angle\winrt\10\src\angle.sln" /m /p:Configuration=Release /p:Platform=ARM /p:PlatformToolset=v143 /p:WindowsTargetPlatformVersion=10.0.19041.0
if ($LASTEXITCODE -ne 0) { throw 'ANGLE source build failed' }
Write-Host 'ANGLE Release ARM completed; inspect build outputs and dependency imports before packaging.'

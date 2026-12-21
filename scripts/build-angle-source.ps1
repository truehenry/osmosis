param([Parameter(Mandatory=$true)][string]$BuildRoot,
      [Parameter(Mandatory=$true)][string]$MSBuild)
$ErrorActionPreference = 'Stop'
$commit = 'e0a02ffcdaa58405c7660a552e723606f5ae12a9'
$angle = Join-Path $BuildRoot 'angle'
if (!(Test-Path $MSBuild)) { throw 'Provide MSBuild with v120_wp81 and the Windows Phone 8.1 SDK installed.' }
if (!(Test-Path "$angle\.git")) {
    git clone https://github.com/microsoft/angle.git $angle
    if ($LASTEXITCODE -ne 0) { throw 'ANGLE clone failed' }
}
git -C $angle fetch origin $commit
if ($LASTEXITCODE -ne 0) { throw 'ANGLE fetch failed' }
git -C $angle checkout --detach $commit
if ($LASTEXITCODE -ne 0) { throw 'ANGLE checkout failed' }
& $MSBuild "$angle\winrt\8.1\windowsphone\src\angle.sln" /m /p:Configuration=Release /p:Platform=ARM
if ($LASTEXITCODE -ne 0) { throw 'ANGLE source build failed' }
Write-Host 'ANGLE Release ARM completed; inspect build outputs and dependency imports before packaging.'

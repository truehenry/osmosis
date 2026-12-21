param(
    [Parameter(Mandatory=$true)][string]$VCLibs,
    [Parameter(Mandatory=$true)][string]$RuntimeDirectory,
    [Parameter(Mandatory=$true)][string]$SourceDirectory
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo
$root = Join-Path $env:RUNNER_TEMP 'osmosis-build'
$dist = Join-Path $repo 'dist'
Remove-Item $root,$dist -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$root\runtime", "$root\unpacked", "$root\test-packages", "$dist\bundle\Dependencies" | Out-Null
function Exec([scriptblock]$Command) { & $Command; if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $Command" } }
$sdk = (Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" | Sort-Object FullName -Descending | Select-Object -First 1).DirectoryName
if (!$sdk) { throw 'Windows SDK makeappx.exe not found' }
$makeappx = Join-Path $sdk 'makeappx.exe'
$signtool = Join-Path $sdk 'signtool.exe'
# Refuse to package without the staged engine and corresponding source/notices.
foreach ($name in @('webkit.dll','libEGL.dll','libGLESv2.dll','icudt77l.dat','cacert.pem','runtime-files.json')) {
    if (!(Test-Path "$RuntimeDirectory/$name")) { throw "Missing runtime file: $name" }
}
foreach ($name in @('archives/revival-source.tar.gz','archives/webkit-628d6ce.tar.gz','archives/angle-e0a02ffc.zip','archives/retarget.patch','notices/ANGLE-LICENSE','SHA256SUMS')) {
    if (!(Test-Path "$SourceDirectory/$name")) { throw "Missing corresponding source or notice: $name" }
}
Exec { & python scripts/check-vclibs.py $VCLibs $RuntimeDirectory }
$hashes = Get-Content "$RuntimeDirectory/runtime-files.json" -Raw | ConvertFrom-Json
foreach ($name in @('webkit.dll','libEGL.dll','libGLESv2.dll','icudt77l.dat','cacert.pem')) {
    if ((Get-FileHash "$RuntimeDirectory/$name" -Algorithm SHA256).Hash -ne $hashes.$name.sha256) { throw "Runtime hash mismatch: $name" }
    Copy-Item "$RuntimeDirectory/$name" "$root/runtime/$name"
}
Copy-Item src/OsmosisView.Runtime/AppxManifest.xml,src/OsmosisView.Runtime/Logo.png "$root/runtime"
Exec { & $makeappx unpack /p $VCLibs /d "$root/vc" /o }
[xml]$vcManifest = Get-Content "$root/vc/AppxManifest.xml" -Raw
$vcIdentity = $vcManifest.Package.Identity
if ($vcIdentity.Name -ne 'Microsoft.VCLibs.140.00' -or $vcIdentity.ProcessorArchitecture -ne 'arm' -or [version]$vcIdentity.Version -lt [version]'14.0.27323.0' -or $vcIdentity.Publisher -ne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') { throw 'Unexpected ARM VC++ 14 framework identity' }
Exec { & $signtool verify /pa /v $VCLibs }
Copy-Item $VCLibs "$dist/bundle/Dependencies/Microsoft.VCLibs.ARM.14.00.appx"
# Declare the actual Microsoft framework whose exports have just been checked.
[xml]$runtimeManifest = Get-Content "$root/runtime/AppxManifest.xml" -Raw
$ns = [System.Xml.XmlNamespaceManager]::new($runtimeManifest.NameTable)
$ns.AddNamespace('f', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10')
$dependency = $runtimeManifest.SelectSingleNode('/f:Package/f:Dependencies/f:PackageDependency', $ns)
$dependency.SetAttribute('Name', $vcIdentity.Name)
$dependency.SetAttribute('Publisher', $vcIdentity.Publisher)
$dependency.SetAttribute('MinVersion', $vcIdentity.Version)
$runtimeManifest.Save("$root/runtime/AppxManifest.xml")
Exec { & $makeappx pack /d "$root\runtime" /p "$dist\bundle\OsmosisView.Runtime.appx" /o }
Exec { & msbuild src/OsmosisView.Test/OsmosisView.Test.csproj /restore /p:Configuration=Release /p:Platform=ARM /p:AppxBundle=Never /p:UapAppxPackageBuildMode=SideloadOnly /p:AppxPackageSigningEnabled=false /p:AppxPackageDir="$root\test-packages\" /m }
$test = @(Get-ChildItem "$root\test-packages" -Recurse -Filter '*.appx' | Where-Object { $_.Name -notmatch 'vclibs|net.native' })
if ($test.Count -ne 1) { throw "Expected exactly one test APPX; found $($test.Count)" }
Copy-Item $test[0].FullName "$dist\bundle\OsmosisView.Test.appx"
Get-ChildItem "$root\test-packages" -Recurse -Filter '*.appx' | Where-Object { $_.DirectoryName -match '[\\/]Dependencies[\\/]ARM$' -and $_.Name -notmatch 'vclibs' } | Copy-Item -Destination "$dist\bundle\Dependencies"
# A per-run test identity; private key stays only in the ephemeral Windows certificate store.
$cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=OsmosisView Development' -KeyUsage DigitalSignature -FriendlyName 'OsmosisView test signing' -CertStoreLocation 'Cert:\CurrentUser\My' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3')
try {
    Export-Certificate -Cert $cert -FilePath "$dist\bundle\OsmosisView.cer" | Out-Null
    Import-Certificate -FilePath "$dist\bundle\OsmosisView.cer" -CertStoreLocation 'Cert:\CurrentUser\Root' | Out-Null
    foreach ($app in @('OsmosisView.Runtime.appx','OsmosisView.Test.appx')) {
        $path = "$dist\bundle\$app"
        Exec { & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint $path }
        Exec { & $signtool verify /pa /v $path }
    }
} finally {
    Remove-Item "Cert:\CurrentUser\Root\$($cert.Thumbprint)" -ErrorAction SilentlyContinue
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -ErrorAction SilentlyContinue
}
Exec { & python scripts/validate_packages.py "$dist\bundle" "$RuntimeDirectory/runtime-files.json" Microsoft.VCLibs.140.00 }
Copy-Item scripts/INSTALL.txt "$dist\bundle\INSTALL.txt"
Copy-Item "$RuntimeDirectory/runtime-files.json", "$RuntimeDirectory/static-check.json" "$dist/bundle"
Copy-Item "$SourceDirectory/notices" "$dist/bundle/notices" -Recurse
Copy-Item "$SourceDirectory/archives" "$dist/bundle/source" -Recurse
Copy-Item "$SourceDirectory/SHA256SUMS", "$SourceDirectory/README.txt" "$dist/bundle"
Get-ChildItem "$dist\bundle" -Recurse -File | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash,$_.FullName.Substring(("$dist\bundle\").Length) } | Set-Content "$dist\bundle\SHA256SUMS.txt"
Compress-Archive -Path "$dist\bundle\*" -DestinationPath "$dist\OsmosisView-ARM.zip"
Get-ChildItem "$dist\bundle" -Recurse -File | Select-Object FullName,Length

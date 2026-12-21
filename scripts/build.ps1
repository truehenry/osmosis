param([Parameter(Mandatory=$true)][string]$PhoneVCLibs)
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
$url = 'https://raw.githubusercontent.com/mcap0/windowsphone8.1_revival/8033560ac7c2f5060c3de13d52a5ccb7fcf8ad46/builds/Browser_0.1.0.64_ARM.appx'
Invoke-WebRequest $url -OutFile "$root\browser.appx"
if ((Get-FileHash "$root\browser.appx" -Algorithm SHA256).Hash -ne '0d612233560c3b3e5c289f1f31c265b229f8a9dc805aecbddd76295de27d140b') { throw 'Upstream APPX hash mismatch' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory("$root\browser.appx", "$root\unpacked")
foreach ($name in @('webkit.dll','libEGL.dll','libGLESv2.dll','icudt77l.dat','cacert.pem')) { Copy-Item "$root\unpacked\$name" "$root\runtime\$name" }
Copy-Item src/OsmosisView.Runtime/AppxManifest.xml,src/OsmosisView.Runtime/Logo.png "$root\runtime"
# Validate the supplied package's identity before including it. Its publisher/signature must also verify.
Exec { & $makeappx unpack /p $PhoneVCLibs /d "$root\vc" /o }
[xml]$vcManifest = Get-Content "$root\vc\AppxManifest.xml" -Raw
$vcIdentity = $vcManifest.Package.Identity
if ($vcIdentity.Name -ne 'Microsoft.VCLibs.120.00.Phone' -or $vcIdentity.ProcessorArchitecture -ne 'arm' -or [version]$vcIdentity.Version -lt [version]'12.0.30113.0' -or $vcIdentity.Publisher -ne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') { throw 'Unexpected Phone VC++ package identity' }
Exec { & $signtool verify /pa /v $PhoneVCLibs }
Copy-Item $PhoneVCLibs "$dist\bundle\Dependencies\Microsoft.VCLibs.120.00.Phone.ARM.appx"
Exec { & $makeappx pack /d "$root\runtime" /p "$dist\bundle\OsmosisView.Runtime.appx" /o }
Exec { & msbuild src/OsmosisView.Test/OsmosisView.Test.csproj /restore /p:Configuration=Release /p:Platform=ARM /p:AppxBundle=Never /p:UapAppxPackageBuildMode=SideloadOnly /p:AppxPackageSigningEnabled=false /p:AppxPackageDir="$root\test-packages\" /m }
$test = @(Get-ChildItem "$root\test-packages" -Recurse -Filter '*.appx' | Where-Object { $_.Name -notmatch 'vclibs|net.native' })
if ($test.Count -ne 1) { throw "Expected exactly one test APPX; found $($test.Count)" }
Copy-Item $test[0].FullName "$dist\bundle\OsmosisView.Test.appx"
Get-ChildItem "$root\test-packages" -Recurse -Filter '*.appx' | Where-Object { $_.FullName -ne $test[0].FullName } | Copy-Item -Destination "$dist\bundle\Dependencies"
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
Exec { & python scripts/validate_packages.py "$dist\bundle" }
Copy-Item scripts/INSTALL.txt "$dist\bundle\INSTALL.txt"
Copy-Item third_party/upstream/LICENSE,third_party/upstream/THIRD-PARTY.md "$dist\bundle"
Get-ChildItem "$dist\bundle" -Recurse -File | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash,$_.FullName.Substring(("$dist\bundle\").Length) } | Set-Content "$dist\bundle\SHA256SUMS.txt"
Compress-Archive -Path "$dist\bundle\*" -DestinationPath "$dist\OsmosisView-ARM.zip"
Get-ChildItem "$dist\bundle" -Recurse -File | Select-Object FullName,Length

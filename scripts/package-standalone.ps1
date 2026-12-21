param([Parameter(Mandatory=$true)][string]$InputDirectory,
      [Parameter(Mandatory=$true)][string]$OldVCLibs)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo
function Native([string]$Name, [string]$Exe, [string[]]$Arguments, [int]$TimeoutSeconds = 120) {
    Write-Host "START $Name (timeout ${TimeoutSeconds}s)"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $Exe
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($arg in $Arguments) { [void]$info.ArgumentList.Add($arg) }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $info
    if (!$process.Start()) { throw "$Name failed to start" }
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
        $process.Kill($true)
        throw "$Name timed out after ${TimeoutSeconds}s"
    }
    $out = $stdout.GetAwaiter().GetResult()
    $err = $stderr.GetAwaiter().GetResult()
    if ($out) { Write-Host $out }
    if ($err) { Write-Host $err }
    Write-Host "END $Name after $([math]::Round($timer.Elapsed.TotalSeconds,1))s, exit $($process.ExitCode)"
    if ($process.ExitCode -ne 0) { throw "$Name failed with exit $($process.ExitCode)" }
    if ($Name -eq 'Build test host' -and ($out + $err) -match 'MCG0007') { throw 'Unresolved MCG0007 in test host build' }
}
function Timed([string]$Name, [scriptblock]$Action, [object[]]$Arguments, [int]$TimeoutSeconds = 90) {
    Write-Host "START $Name (timeout ${TimeoutSeconds}s)"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $job = Start-Job -ScriptBlock $Action -ArgumentList $Arguments
    try {
        if (!(Wait-Job $job -Timeout $TimeoutSeconds)) { Stop-Job $job; throw "$Name timed out" }
        $result = @(Receive-Job $job -ErrorAction Stop)
        if ($job.State -ne 'Completed') { throw "$Name failed: $($job.ChildJobs[0].JobStateInfo.Reason)" }
        Write-Host "END $Name after $([math]::Round($timer.Elapsed.TotalSeconds,1))s"
        return $result
    } finally { Remove-Job $job -Force -ErrorAction SilentlyContinue }
}
$root = Join-Path $env:RUNNER_TEMP 'osmosis-standalone'
$project = Join-Path $root 'Test'
$bundle = Join-Path $root 'bundle'
New-Item -ItemType Directory -Force $root,$bundle,"$bundle/Dependencies" | Out-Null
Copy-Item 'src/OsmosisView.Test' $project -Recurse
Add-Type -AssemblyName System.IO.Compression.FileSystem
$engineFiles = @('webkit.dll','libEGL.dll','libGLESv2.dll','icudt77l.dat','cacert.pem')
$archive = [IO.Compression.ZipFile]::OpenRead("$InputDirectory/OsmosisView.Runtime.appx")
try {
    foreach ($name in $engineFiles) {
        $entry = $archive.GetEntry($name)
        if (!$entry) { throw "Missing runtime file $name" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, "$project/$name")
    }
} finally { $archive.Dispose() }
$sdk = (Get-ChildItem "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/makeappx.exe" | Sort-Object FullName -Descending | Select-Object -First 1).DirectoryName
$sign = Join-Path $sdk 'signtool.exe'
$python = (Get-Command python).Source
if ((Get-FileHash $OldVCLibs -Algorithm SHA256).Hash -ne '7E332E4D7D5C9432DC6C9CE94AE085B1C3D7BABBE59EE35071661456F5DA79DD') { throw '2016 VC framework hash mismatch' }
Native 'Verify Microsoft VC framework' $sign @('verify','/pa','/v',$OldVCLibs)
Native 'Check ANGLE VC imports' $python @('scripts/check-vclibs.py',$OldVCLibs,$project)
# Only the test host is rebuilt: its resource path becomes its own package and the framework dependency is removed.
$main = "$project/MainPage.xaml.cs"
$text = Get-Content $main -Raw
$old = 'var runtime = Package.Current.Dependencies.FirstOrDefault(p => p.Id.Name == "OsmosisView.Runtime");'
if (!$text.Contains($old)) { throw 'Expected framework lookup not found' }
$text = $text.Replace($old, 'var runtime = Package.Current;')
[IO.File]::WriteAllText($main,$text)
[xml]$manifest = Get-Content "$project/Package.appxmanifest" -Raw
$manifest.Package.Identity.Name = 'OsmosisView.Standalone'
$ns = [System.Xml.XmlNamespaceManager]::new($manifest.NameTable)
$ns.AddNamespace('f','http://schemas.microsoft.com/appx/manifest/foundation/windows10')
$ns.AddNamespace('mp','http://schemas.microsoft.com/appx/2014/phone/manifest')
$dep = $manifest.SelectSingleNode('/f:Package/f:Dependencies/f:PackageDependency[@Name="OsmosisView.Runtime"]',$ns)
if (!$dep) { throw 'Expected framework dependency not found' }
[void]$dep.ParentNode.RemoveChild($dep)
$phone = $manifest.SelectSingleNode('/f:Package/mp:PhoneIdentity',$ns)
$phone.SetAttribute('PhoneProductId','bc738307-56c1-4792-bc22-515ca6136cc9')
$manifest.Save("$project/Package.appxmanifest")
$csproj = "$project/OsmosisView.Test.csproj"
$text = Get-Content $csproj -Raw
$items = '<ItemGroup>' + (($engineFiles | ForEach-Object { '<Content Include="' + $_ + '" />' }) -join '') + '</ItemGroup>'
if (!$text.Contains('  <Import Project=')) { throw 'Expected project import not found' }
$text = $text.Replace('  <Import Project=', "  $items`n  <Import Project=")
[IO.File]::WriteAllText($csproj,$text)
$msbuild = (Get-Command msbuild).Source
Native 'Build standalone ARM host' $msbuild @($csproj,'/restore','/m','/verbosity:minimal','/p:Configuration=Release','/p:Platform=ARM','/p:AppxBundle=Never','/p:UapAppxPackageBuildMode=SideloadOnly','/p:AppxPackageSigningEnabled=false',"/p:AppxPackageDir=$root/packages/") 600
$apps = @(Get-ChildItem "$root/packages" -Recurse -Filter '*.appx' | Where-Object { $_.DirectoryName -notmatch '[\\/]Dependencies([\\/]|$)' })
if ($apps.Count -ne 1) { throw "Expected one standalone APPX; found $($apps.Count)" }
# The SDK auto-generates a VC++ floor below the verified ANGLE requirement; correct it without rebuilding native code.
$makeappx = Join-Path $sdk 'makeappx.exe'
$unpacked = "$root/unpacked"
Native 'Unpack standalone APPX' $makeappx @('unpack','/p',$apps[0].FullName,'/d',$unpacked,'/o') 180
[xml]$appManifest = Get-Content "$unpacked/AppxManifest.xml" -Raw
$appNs = [System.Xml.XmlNamespaceManager]::new($appManifest.NameTable)
$appNs.AddNamespace('f','http://schemas.microsoft.com/appx/manifest/foundation/windows10')
$vcDependency = $appManifest.SelectSingleNode('/f:Package/f:Dependencies/f:PackageDependency[@Name="Microsoft.VCLibs.140.00"]',$appNs)
if (!$vcDependency) { throw 'Standalone VC++ dependency not found' }
$vcDependency.SetAttribute('MinVersion','14.0.24123.0')
$appManifest.Save("$unpacked/AppxManifest.xml")
Remove-Item -LiteralPath "$unpacked/AppxSignature.p7x", "$unpacked/AppxBlockMap.xml", "$unpacked/[Content_Types].xml", "$unpacked/AppxMetadata/CodeIntegrity.cat" -Force -ErrorAction SilentlyContinue
Native 'Pack standalone APPX with verified VC++ minimum' $makeappx @('pack','/d',$unpacked,'/p',"$bundle/OsmosisView.Standalone.appx",'/o') 300
Copy-Item "$InputDirectory/Dependencies/Microsoft.NET.Native.Framework.1.7.appx", "$InputDirectory/Dependencies/Microsoft.NET.Native.Runtime.1.7.appx" "$bundle/Dependencies/"
Copy-Item $OldVCLibs "$bundle/Dependencies/Microsoft.VCLibs.ARM.14.00.appx"
Copy-Item "$InputDirectory/notices" "$bundle/notices" -Recurse
$certThumbprint = $null
$trustStore = if ($env:GITHUB_ACTIONS -eq 'true') { 'Cert:\LocalMachine\Root' } else { 'Cert:\CurrentUser\Root' }
try {
    $certThumbprint = (Timed 'Create signing certificate' {
        $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=OsmosisView Development' -KeyUsage DigitalSignature -KeyExportPolicy NonExportable -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -CertStoreLocation 'Cert:\CurrentUser\My' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}')
        $cert.Thumbprint
    } @() 90)
    [void](Timed 'Export public certificate' { param($thumb,$path) Export-Certificate -Cert "Cert:\CurrentUser\My\$thumb" -FilePath $path | Out-Null } @($certThumbprint,"$bundle/OsmosisView.cer") 60)
    Native 'Sign standalone APPX' $sign @('sign','/fd','SHA256','/sha1',$certThumbprint,"$bundle/OsmosisView.Standalone.appx") 180
    [void](Timed 'Trust test certificate noninteractively' { param($path,$store) Import-Certificate -FilePath $path -CertStoreLocation $store | Out-Null } @("$bundle/OsmosisView.cer",$trustStore) 60)
    Native 'Verify standalone signature' $sign @('verify','/pa','/v',"$bundle/OsmosisView.Standalone.appx") 180
} finally {
    if ($certThumbprint) {
        Remove-Item "$trustStore/$certThumbprint" -ErrorAction SilentlyContinue
        Remove-Item "Cert:\CurrentUser\My\$certThumbprint" -DeleteKey -ErrorAction SilentlyContinue
    }
}
@'
Standalone isolation test: trust the supplied self-signed test certificate after verifying its fingerprint.
Install missing matching ARM dependencies, then install OsmosisView.Standalone.appx. VC++ 14 ARM >= 14.0.24123.0 is required. Do not downgrade or remove newer frameworks.
The engine and ANGLE files are bundled in this test app. This package does not depend on OsmosisView.Runtime.
The device's API compatibility and rendering remain unverified. This is a diagnostic package, not the shared runtime.
Engine and library source: https://github.com/truehenry/osmosis/actions/runs/50775848478/artifacts/17427396235
'@ | Set-Content "$bundle/INSTALL.txt" -Encoding utf8
Get-ChildItem $bundle -Recurse -File | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash,$_.FullName.Substring($bundle.Length+1) } | Set-Content "$bundle/SHA256SUMS.txt"
New-Item -Type Directory -Force "$repo/dist" | Out-Null
Native 'Create standalone installation ZIP' (Get-Command 7z).Source @('a','-tzip','-mx=0',"$repo/dist/OsmosisView-Standalone.zip","$bundle/*") 300
# Preserve the exact generated host source without copying the reused engine binaries.
foreach ($name in $engineFiles) { Remove-Item "$project/$name" -Force }
Remove-Item "$project/bin", "$project/obj", "$project/AppPackages" -Recurse -Force -ErrorAction SilentlyContinue
Native 'Archive standalone host source' (Get-Command 7z).Source @('a','-tzip',"$repo/dist/OsmosisView-Standalone-source.zip","$project/*") 120
Write-Host "Standalone APPX size: $((Get-Item "$bundle/OsmosisView.Standalone.appx").Length) bytes"

param([Parameter(Mandatory=$true)][string]$InputDirectory,
      [Parameter(Mandatory=$true)][string]$OldVCLibs,
      [Parameter(Mandatory=$true)][string]$ShimPath)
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
$root = Join-Path $env:RUNNER_TEMP 'osmosis-repackage'
$bundle = Join-Path $root 'bundle'
New-Item -Type Directory -Force $bundle | Out-Null
Copy-Item "$InputDirectory/*" $bundle -Recurse
$sdk = (Get-ChildItem "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/makeappx.exe" | Sort-Object FullName -Descending | Select-Object -First 1).DirectoryName
$makeappx = Join-Path $sdk 'makeappx.exe'; $sign = Join-Path $sdk 'signtool.exe'; $python = (Get-Command python).Source
if ((Get-FileHash $OldVCLibs -Algorithm SHA256).Hash -ne '7E332E4D7D5C9432DC6C9CE94AE085B1C3D7BABBE59EE35071661456F5DA79DD') { throw '2016 VC++ framework hash mismatch' }
Native 'Verify Microsoft framework signature' $sign @('verify','/pa','/v',$OldVCLibs)
Native 'Unpack 2016 VC framework' $makeappx @('unpack','/p',$OldVCLibs,'/d',"$root/vc",'/o')
[xml]$vc = Get-Content "$root/vc/AppxManifest.xml" -Raw
$id = $vc.Package.Identity
if ($id.Name -ne 'Microsoft.VCLibs.140.00' -or $id.Version -ne '14.0.24123.0' -or $id.ProcessorArchitecture -ne 'arm' -or $id.Publisher -ne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') { throw 'Unexpected 2016 VC identity' }
foreach ($name in @('OsmosisView.Runtime','OsmosisView.Test')) {
    $old = "$bundle/$name.appx"; $dir = "$root/$name"
    Native "Unpack $name" $makeappx @('unpack','/p',$old,'/d',$dir,'/o') 180
    Remove-Item -LiteralPath "$dir/AppxSignature.p7x", "$dir/AppxBlockMap.xml", "$dir/[Content_Types].xml", "$dir/AppxMetadata/CodeIntegrity.cat" -Force -ErrorAction SilentlyContinue
}
$rt = "$root/OsmosisView.Runtime"
Native 'Check ANGLE imports against 2016 VC framework' $python @('scripts/check-vclibs.py',$OldVCLibs,$rt)
# Windows 10 Mobile 1607 kernelbase.dll lacks SHGetFolderPathW; redirect that
# single import slot to the in-package shim without touching engine code.
Copy-Item $ShimPath "$rt/OsmosisShim.dll" -Force
Native 'Patch webkit SHGetFolderPathW import' $python @('scripts/patch-webkit-imports.py',"$rt/webkit.dll","$rt/webkit.dll.patched") 180
Move-Item "$rt/webkit.dll.patched" "$rt/webkit.dll" -Force
[xml]$manifest = Get-Content "$rt/AppxManifest.xml" -Raw
$ns = [System.Xml.XmlNamespaceManager]::new($manifest.NameTable)
$ns.AddNamespace('f','http://schemas.microsoft.com/appx/manifest/foundation/windows10')
$manifest.SelectSingleNode('/f:Package/f:Identity',$ns).SetAttribute('Version','0.1.0.1')
$dependency = $manifest.SelectSingleNode('/f:Package/f:Dependencies/f:PackageDependency[@Name="Microsoft.VCLibs.140.00"]',$ns)
if (!$dependency) { throw 'VC++ dependency is missing' }
[void]$dependency.ParentNode.RemoveChild($dependency)
if (!$manifest.SelectSingleNode('/f:Package/f:Dependencies/f:TargetDeviceFamily',$ns)) { throw 'Framework target-device family missing' }
$manifest.Save("$rt/AppxManifest.xml")
$testDir = "$root/OsmosisView.Test"
[xml]$testManifest = Get-Content "$testDir/AppxManifest.xml" -Raw
$testNs = [System.Xml.XmlNamespaceManager]::new($testManifest.NameTable)
$testNs.AddNamespace('f','http://schemas.microsoft.com/appx/manifest/foundation/windows10')
$testVC = $testManifest.SelectSingleNode('/f:Package/f:Dependencies/f:PackageDependency[@Name="Microsoft.VCLibs.140.00"]',$testNs)
if (!$testVC) { throw 'Test app VC++ dependency is missing' }
$testVC.SetAttribute('MinVersion','14.0.24123.0')
$testRuntime = $testManifest.SelectSingleNode('/f:Package/f:Dependencies/f:PackageDependency[@Name="OsmosisView.Runtime"]',$testNs)
if (!$testRuntime) { throw 'Test app Runtime dependency is missing' }
$testRuntime.SetAttribute('MinVersion','0.1.0.1')
$testManifest.Save("$testDir/AppxManifest.xml")
foreach ($name in @('OsmosisView.Runtime','OsmosisView.Test')) {
    Remove-Item "$bundle/$name.appx" -Force
    Native "Pack $name" $makeappx @('pack','/d',"$root/$name",'/p',"$bundle/$name.appx",'/o') 300
}
Copy-Item $OldVCLibs "$bundle/Dependencies/Microsoft.VCLibs.ARM.14.00.appx" -Force
$certThumbprint = $null
$trustStore = if ($env:GITHUB_ACTIONS -eq 'true') { 'Cert:\LocalMachine\Root' } else { 'Cert:\CurrentUser\Root' }
try {
    $certThumbprint = (Timed 'Create nonexportable signing certificate' {
        $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=OsmosisView Development' -KeyUsage DigitalSignature -KeyExportPolicy NonExportable -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -CertStoreLocation 'Cert:\CurrentUser\My' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}')
        $cert.Thumbprint
    } @() 90)
    [void](Timed 'Export public certificate' { param($thumb,$path) Export-Certificate -Cert "Cert:\CurrentUser\My\$thumb" -FilePath $path | Out-Null } @($certThumbprint,"$bundle/OsmosisView.cer") 60)
    foreach ($name in @('OsmosisView.Runtime','OsmosisView.Test')) { Native "Sign $name" $sign @('sign','/fd','SHA256','/sha1',$certThumbprint,"$bundle/$name.appx") 180 }
    [void](Timed 'Trust certificate noninteractively' { param($path,$store) Import-Certificate -FilePath $path -CertStoreLocation $store | Out-Null } @("$bundle/OsmosisView.cer",$trustStore) 60)
    foreach ($name in @('OsmosisView.Runtime','OsmosisView.Test')) { Native "Verify $name" $sign @('verify','/pa','/v',"$bundle/$name.appx") 180 }
} finally {
    if ($certThumbprint) {
        Remove-Item "$trustStore/$certThumbprint" -ErrorAction SilentlyContinue
        Remove-Item "Cert:\CurrentUser\My\$certThumbprint" -DeleteKey -ErrorAction SilentlyContinue
    }
}
Native 'Validate package contents' $python @('scripts/validate-framework-fix.py',$bundle,"$bundle/runtime-files.json") 180
@'
OsmosisView test deployment (ARM, Windows 10 Mobile 1607):
1. Enable app sideloading and trust OsmosisView.cer on a test device. Verify its fingerprint first.
2. Install Dependencies only when the matching framework identity and minimum version are not already present.
   A newer installed version must not be downgraded or removed.
3. Install OsmosisView.Runtime.appx before OsmosisView.Test.appx.
The framework has no package dependencies. The test app requires Microsoft.VCLibs.140.00 ARM >= 14.0.24123.0 and .NET Native Framework and Runtime 1.7.
Phone compatibility, DLL loading and rendering are not yet verified. Signatures use a new self-signed test certificate.
Corresponding engine and dependency source: https://github.com/truehenry/osmosis/actions/runs/50775848478/artifacts/17427396235
Osmosis project source accompanies this release as a separate Actions artifact.
'@ | Set-Content "$bundle/INSTALL.txt" -Encoding utf8
Get-ChildItem $bundle -Recurse -File | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash,$_.FullName.Substring($bundle.Length+1) } | Set-Content "$bundle/SHA256SUMS.txt"
New-Item -Type Directory -Force "$repo/dist" | Out-Null
Native 'Create installation ZIP' (Get-Command 7z).Source @('a','-tzip','-mx=0',"$repo/dist/OsmosisView-ARM-framework-fix.zip","$bundle/*") 300
Native 'Archive Osmosis source' (Get-Command git).Source @('archive','--format=zip','-o',"$repo/dist/OsmosisView-source.zip",'HEAD') 120
Write-Host "Runtime APPX size: $((Get-Item "$bundle/OsmosisView.Runtime.appx").Length) bytes"
Write-Host "Test APPX size: $((Get-Item "$bundle/OsmosisView.Test.appx").Length) bytes"

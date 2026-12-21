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
$bundle = Join-Path $dist 'bundle'
New-Item -ItemType Directory -Force "$root/runtime", "$root/test-packages", "$bundle/Dependencies" | Out-Null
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
$sdk = (Get-ChildItem "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/makeappx.exe" | Sort-Object FullName -Descending | Select-Object -First 1).DirectoryName
if (!$sdk) { throw 'Windows SDK makeappx.exe not found' }
$makeappx = Join-Path $sdk 'makeappx.exe'
$signtool = Join-Path $sdk 'signtool.exe'
$msbuild = (Get-Command msbuild).Source
$python = (Get-Command python).Source
foreach ($name in @('webkit.dll','libEGL.dll','libGLESv2.dll','icudt77l.dat','cacert.pem','runtime-files.json','static-check.json')) {
    if (!(Test-Path "$RuntimeDirectory/$name")) { throw "Missing runtime file: $name" }
}
foreach ($name in @('archives/revival-source.tar.gz','archives/webkit-628d6ce.tar.gz','archives/angle-e0a02ffc.zip','archives/retarget.patch','notices/ANGLE-LICENSE','SHA256SUMS')) {
    if (!(Test-Path "$SourceDirectory/$name")) { throw "Missing corresponding source or notice: $name" }
}
Native 'Check VC++ imports' $python @('scripts/check-vclibs.py',$VCLibs,$RuntimeDirectory)
$hashes = Get-Content "$RuntimeDirectory/runtime-files.json" -Raw | ConvertFrom-Json
foreach ($name in @('webkit.dll','libEGL.dll','libGLESv2.dll','icudt77l.dat','cacert.pem')) {
    if ((Get-FileHash "$RuntimeDirectory/$name" -Algorithm SHA256).Hash -ne $hashes.$name.sha256) { throw "Runtime hash mismatch: $name" }
    Copy-Item "$RuntimeDirectory/$name" "$root/runtime/$name"
}
Copy-Item src/OsmosisView.Runtime/AppxManifest.xml,src/OsmosisView.Runtime/Logo.png "$root/runtime"
Native 'Unpack Microsoft VC framework' $makeappx @('unpack','/p',$VCLibs,'/d',"$root/vc",'/o')
[xml]$vcManifest = Get-Content "$root/vc/AppxManifest.xml" -Raw
$vcIdentity = $vcManifest.Package.Identity
if ($vcIdentity.Name -ne 'Microsoft.VCLibs.140.00' -or $vcIdentity.ProcessorArchitecture -ne 'arm' -or [version]$vcIdentity.Version -lt [version]'14.0.27323.0' -or $vcIdentity.Publisher -ne 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') { throw 'Unexpected ARM VC++ 14 framework identity' }
Native 'Verify Microsoft VC signature' $signtool @('verify','/pa','/v',$VCLibs)
Copy-Item $VCLibs "$bundle/Dependencies/Microsoft.VCLibs.ARM.14.00.appx"
[xml]$runtimeManifest = Get-Content "$root/runtime/AppxManifest.xml" -Raw
$ns = [System.Xml.XmlNamespaceManager]::new($runtimeManifest.NameTable)
$ns.AddNamespace('f', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10')
$dependency = $runtimeManifest.SelectSingleNode('/f:Package/f:Dependencies/f:PackageDependency', $ns)
$dependency.SetAttribute('Name', $vcIdentity.Name)
$dependency.SetAttribute('Publisher', $vcIdentity.Publisher)
$dependency.SetAttribute('MinVersion', $vcIdentity.Version)
$runtimeManifest.Save("$root/runtime/AppxManifest.xml")
Native 'Pack runtime APPX' $makeappx @('pack','/d',"$root/runtime",'/p',"$bundle/OsmosisView.Runtime.appx",'/o') 300
$buildArgs = @('src/OsmosisView.Test/OsmosisView.Test.csproj','/restore','/m','/verbosity:minimal','/p:Configuration=Release','/p:Platform=ARM','/p:AppxBundle=Never','/p:UapAppxPackageBuildMode=SideloadOnly','/p:AppxPackageSigningEnabled=false',"/p:AppxPackageDir=$root/test-packages/")
Native 'Build test host' $msbuild $buildArgs 600
$test = @(Get-ChildItem "$root/test-packages" -Recurse -Filter '*.appx' | Where-Object { $_.DirectoryName -notmatch '[\\/]Dependencies([\\/]|$)' })
if ($test.Count -ne 1) { throw "Expected exactly one test APPX; found $($test.Count)" }
Copy-Item $test[0].FullName "$bundle/OsmosisView.Test.appx"
Get-ChildItem "$root/test-packages" -Recurse -Filter '*.appx' | Where-Object { $_.DirectoryName -match '[\\/]Dependencies[\\/]ARM$' -and $_.Name -notmatch 'vclibs' } | Copy-Item -Destination "$bundle/Dependencies"
$certThumbprint = $null
$trustStore = if ($env:GITHUB_ACTIONS -eq 'true') { 'Cert:\LocalMachine\Root' } else { 'Cert:\CurrentUser\Root' }
try {
    $certThumbprint = (Timed 'Create nonexportable signing certificate' {
        $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=OsmosisView Development' -KeyUsage DigitalSignature -KeyExportPolicy NonExportable -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -CertStoreLocation 'Cert:\CurrentUser\My' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}')
        $cert.Thumbprint
    } @() 90)
    [void](Timed 'Export public certificate' { param($thumb,$path) Export-Certificate -Cert "Cert:\CurrentUser\My\$thumb" -FilePath $path | Out-Null } @($certThumbprint,"$bundle/OsmosisView.cer") 60)
    foreach ($app in @('OsmosisView.Runtime.appx','OsmosisView.Test.appx')) { Native "Sign $app" $signtool @('sign','/fd','SHA256','/sha1',$certThumbprint,"$bundle/$app") 180 }
    [void](Timed 'Trust test certificate noninteractively' { param($path,$store) Import-Certificate -FilePath $path -CertStoreLocation $store | Out-Null } @("$bundle/OsmosisView.cer",$trustStore) 60)
    foreach ($app in @('OsmosisView.Runtime.appx','OsmosisView.Test.appx')) { Native "Verify $app" $signtool @('verify','/pa','/v',"$bundle/$app") 180 }
} finally {
    if ($certThumbprint) {
        Remove-Item "$trustStore/$certThumbprint" -ErrorAction SilentlyContinue
        Remove-Item "Cert:\CurrentUser\My\$certThumbprint" -DeleteKey -ErrorAction SilentlyContinue
    }
}
Native 'Validate package contents' $python @('scripts/validate_packages.py',$bundle,"$RuntimeDirectory/runtime-files.json",'Microsoft.VCLibs.140.00') 180
Copy-Item scripts/INSTALL.txt "$bundle/INSTALL.txt"
Copy-Item "$RuntimeDirectory/runtime-files.json", "$RuntimeDirectory/static-check.json" "$bundle/"
[void](Timed 'Copy corresponding source and notices' { param($source,$destination)
    $ErrorActionPreference = 'Stop'
    Copy-Item "$source/notices" "$destination/notices" -Recurse
    Copy-Item "$source/archives" "$destination/source" -Recurse
    Copy-Item "$source/SHA256SUMS", "$source/README.txt" $destination
} @($SourceDirectory,$bundle) 600)
Native 'Archive current Osmosis source' (Get-Command git).Source @('archive','--format=zip','-o',"$bundle/source/osmosis-current-source.zip",'HEAD') 120
[void](Timed 'Hash installation bundle' { param($destination)
    $ErrorActionPreference = 'Stop'
    Get-ChildItem $destination -Recurse -File | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash,$_.FullName.Substring($destination.Length + 1) } | Set-Content "$destination/SHA256SUMS.txt"
} @($bundle) 600)
$sevenzip = (Get-Command 7z).Source
Native 'Create installation ZIP' $sevenzip @('a','-tzip','-mx=0',"$dist/OsmosisView-ARM.zip","$bundle/*") 600
Get-ChildItem $bundle -Recurse -File | Select-Object FullName,Length

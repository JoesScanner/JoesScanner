#requires -Version 7.4
param([Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$Commit,
      [Parameter(Mandatory)][string]$RunDirectory, [switch]$DevelopmentRecipe, [switch]$StoreUpload)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$run=[IO.Path]::GetFullPath($RunDirectory)
if ($run -eq $root -or $run.StartsWith("$root\",[StringComparison]::OrdinalIgnoreCase)) { throw 'Run outside the checkout' }
if ((git -C $root rev-parse HEAD) -ne $Commit) { throw 'Unexpected checkpoint' }
if (!$DevelopmentRecipe -and (git -C $root status --porcelain)) { throw 'Clean checkout required' }
if ($DevelopmentRecipe -and $StoreUpload) { throw 'Store uploads require a committed recipe' }
$null=New-Item -ItemType Directory -Path $run
git clone --quiet --no-local --no-checkout -- $root "$run/source"
git -C "$run/source" checkout --quiet --detach $Commit
Push-Location "$run/source"
try {
    $profile='JoesScanner/Properties/PublishProfiles/Release-MSIX-win-x64.pubxml'
    if ($DevelopmentRecipe) { Copy-Item "$root/$profile" $profile -Force }
    $project='JoesScanner/JoesScanner.csproj'
    $p=(dotnet msbuild $project -getProperty:TargetFrameworks,ApplicationDisplayVersion,ApplicationVersion | Out-String | ConvertFrom-Json).Properties
    $tfm=@($p.TargetFrameworks.Split(';') | Where-Object {$_ -match '^net[\d.]+-windows[\d.]+$'})
    if ($tfm.Count -ne 1) { throw 'Expected one Windows target' }
    $version=$p.ApplicationDisplayVersion
    $expected="$version.0"
    function Assert-Manifest([string]$file,[switch]$Built){
        [xml]$xml=Get-Content -LiteralPath $file -Raw
        $id=$xml.Package.Identity
        $app=$xml.Package.Applications.Application
        if ($id.Name -cne 'JoesScanner.JoesScanner' -or $id.Publisher -cne 'CN=B69465BC-2064-4894-A665-14C31889B833' -or
            $id.Version -cne $expected -or $app.Id -cne 'App' -or $app.Executable -ine 'JoesScanner.exe') { throw 'Package identity or version mismatch' }
        if ($Built -and $id.ProcessorArchitecture -ne 'x64') { throw 'Unexpected package architecture' }
    }
    Assert-Manifest JoesScanner/Platforms/Windows/Package.appxmanifest
    $storeArgs = @()
    if ($StoreUpload) {
        $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
        $cmf = & $vswhere -latest -products '*' -find 'VC\Tools\MSVC\**\bin\Hostx64\x64\mspdbcmf.exe' | Select-Object -First 1
        if (!$cmf) { throw 'Install or select Visual Studio C++ build tools for the Store symbol package' }
        $storeArgs = @('-p:UapAppxPackageBuildMode=StoreUpload', "-p:PdbCmfx64ExeFullPath=$cmf", "-p:PdbCmfx86ExeFullPath=$cmf")
    }
    dotnet publish $project -c Release -f $tfm[0] -r win-x64 "-p:TargetFrameworks=$($tfm[0])" -p:PublishProfile=Release-MSIX-win-x64 "-p:PackagingRun=$run/output" -p:GenerateAppxPackageOnBuild=true -p:AppxBundle=Never -p:AppxPackageSigningEnabled=false -p:GenerateTemporaryStoreCertificate=false -p:UseMonoRuntime=false "-p:Version=$version" "-p:SourceRevisionId=$Commit" @storeArgs
    $files=@(Get-ChildItem "$run/output/packages" -File -Recurse -Filter *.msix | Where-Object { $_.FullName -notmatch '\\Dependencies\\' })
    if ($files.Count -ne 1) { throw 'Expected exactly one application MSIX' }
    $file=$files[0]
    if ($StoreUpload) {
        $uploads = @(Get-ChildItem "$run/output/packages" -File -Recurse -Filter *.msixupload)
        if ($uploads.Count -ne 1) { throw 'Expected one SDK-produced Store upload' }
        & "$PSScriptRoot/Test-MSIXResources.ps1" -Package $uploads[0].FullName -ImagesDirectory 'JoesScanner/Resources/Images'
        $zip = [IO.Compression.ZipFile]::OpenRead($uploads[0].FullName)
        try {
            $entry = $zip.GetEntry($file.Name)
            if (!$entry) { throw 'Upload is missing the expected MSIX' }
            $innerDir = New-Item -Type Directory -Path "$run/store-payload"
            $innerPath = Join-Path $innerDir.FullName $file.Name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $innerPath)
            $file = Get-Item -LiteralPath $innerPath
        } finally { $zip.Dispose() }
    } else { & "$PSScriptRoot/Test-MSIXResources.ps1" -Package $file.FullName -ImagesDirectory 'JoesScanner/Resources/Images' }
    $makeappx=Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" | Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
    & $makeappx.FullName unpack /p $file.FullName /d "$run/extracted"
    Assert-Manifest "$run/extracted/AppxManifest.xml" -Built
    . "$PSScriptRoot/Verify-Payload.ps1"
    Assert-AppIdentity "$run/extracted" $version $Commit
    foreach ($name in 'JoesScanner.exe','JoesScanner.dll') {
        if ((Get-FileHash "$run/extracted/$name").Hash -ne (Get-FileHash "$run/output/publish/$name").Hash) { throw "Payload mismatch: $name" }
    }
    if ((Get-AuthenticodeSignature $file.FullName).Status -ne 'NotSigned' -or (Test-Path "$run/extracted/AppxSignature.p7x")) { throw 'Unexpected signature' }
    $null=New-Item -ItemType Directory "$run/pending"
    Copy-Item $file.FullName "$run/pending/$($file.Name)"
    if ($StoreUpload) { Copy-Item $uploads[0].FullName "$run/pending" }
    $record = @{commit=$Commit; developmentRecipe=[bool]$DevelopmentRecipe; profileSHA256=(Get-FileHash $profile).Hash; displayVersion=$version; build=$p.ApplicationVersion; architecture='x64'; classification='unsigned-test'; file=$file.Name; sha256=(Get-FileHash $file.FullName).Hash; sdk=(dotnet --version); payload=@(Get-PayloadInventory "$run/extracted")}
    if ($StoreUpload) {
        $record.classification = 'store-upload'
        $record.upload = @{ file=$uploads[0].Name; sha256=(Get-FileHash $uploads[0].FullName).Hash }
    }
    $record | ConvertTo-Json -Depth 4 | Set-Content "$run/pending/manifest.json"
    Rename-Item "$run/pending" artifacts
} finally {Pop-Location}

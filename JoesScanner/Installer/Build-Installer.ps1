#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Commit,
    [Parameter(Mandatory)][string]$RunDirectory,
    [switch]$DevelopmentRecipe,
    [string]$ISCC = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$SignerThumbprint,
    [uri]$TimestampUrl
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$PSNativeCommandUseErrorActionPreference = $true
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$run = [IO.Path]::GetFullPath($RunDirectory)
if ($run.StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase) -or $run -eq $root) { throw 'Choose a new run directory outside the checkout' }
if ((git -C $root rev-parse HEAD) -cne $Commit) { throw 'HEAD differs from requested commit' }
if (!$DevelopmentRecipe -and (git -C $root status --porcelain --untracked-files=all)) { throw 'Clean checkout required' }
if ($DevelopmentRecipe -and $SignerThumbprint) { throw 'Development recipes produce unsigned tests only' }
if ($SignerThumbprint -and $TimestampUrl.Scheme -ne 'https') { throw 'An HTTPS timestamp service is required' }
$null = Get-Item -LiteralPath $ISCC
$null = New-Item -ItemType Directory -Path $run
$src = Join-Path $run source
git clone --quiet --no-checkout --no-local -- $root $src
git -C $src checkout --quiet --detach $Commit
if ((git -C $src rev-parse HEAD) -cne $Commit) { throw 'Checkout verification failed' }
$recipe = Join-Path $run recipe
$null = New-Item -ItemType Directory -Path $recipe
foreach ($name in 'Build-Installer.ps1','Verify-Payload.ps1','build-installer.cmd','JoesScannerSetup.iss','logo.ico') {
    $local = Join-Path $PSScriptRoot $name
    if (!$DevelopmentRecipe) { $local = "$src/JoesScanner/Installer/$name" }
    Copy-Item -LiteralPath $local -Destination $recipe
}
. "$recipe/Verify-Payload.ps1"
Push-Location $src
try {
    $project = "$src/JoesScanner/JoesScanner.csproj"
    $properties = (dotnet msbuild $project -getProperty:ApplicationDisplayVersion,ApplicationVersion,ApplicationId,TargetFrameworks | Out-String | ConvertFrom-Json).Properties
    $version = $properties.ApplicationDisplayVersion
    $framework = @($properties.TargetFrameworks.Split(';') | Where-Object { $_ -match '^net[\d.]+-windows[\d.]+$' })
    if ($framework.Count -ne 1 -or $version -notmatch '^\d+\.\d+\.\d+$' -or $properties.ApplicationId -cne 'app.joesscanner.com') { throw 'Unexpected project identity, version or framework' }
    $publish = "$run/publish"
    Invoke-AppPublish $project $framework[0] $version $Commit $publish
    Assert-AppIdentity $publish $version $Commit
    $classification = 'unsigned-test'
    if ($SignerThumbprint) {
        $signTool = (Get-Command signtool.exe).Source
        foreach ($name in 'JoesScanner.dll','JoesScanner.exe') {
            & $signTool sign /sha1 $SignerThumbprint /fd SHA256 /tr $TimestampUrl.AbsoluteUri /td SHA256 "$publish/$name"
        }
        $classification = 'signed'
    }
    function Read-Signature([string]$Path) {
        $sig = Get-AuthenticodeSignature -LiteralPath $Path
        if ($SignerThumbprint) {
            if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Thumbprint -ne $SignerThumbprint -or !$sig.TimeStamperCertificate) { throw "Unexpected signer or timestamp: $Path" }
        } elseif ($sig.Status -ne 'NotSigned') { throw "Unexpected signature status: $Path" }
        [string]$sig.Status
    }
    $exeSignature = Read-Signature "$publish/JoesScanner.exe"
    $dllSignature = Read-Signature "$publish/JoesScanner.dll"
    $inventory = @(Get-PayloadInventory $publish)
    $stage = (New-Item -ItemType Directory "$run/stage").FullName
    $entries = foreach ($item in $inventory) {
        if ($item.path -match '["{}#;]') { throw "Unsupported payload filename: $($item.path)" }
        $dest = Join-Path $stage $item.path
        $null = [IO.Directory]::CreateDirectory((Split-Path $dest))
        Copy-Item -LiteralPath (Join-Path $publish $item.path) -Destination $dest
        $subdir = Split-Path $item.path
        $installDir = if ($subdir) { "{app}\$subdir" } else { '{app}' }
        'Source: "' + $dest + '"; DestDir: "' + $installDir + '"; Flags: ignoreversion'
    }
    $list = "$run/payload.iss"
    $entries | Set-Content -Encoding utf8BOM $list
    $pending = (New-Item -ItemType Directory "$run/pending").FullName
    $base = "JoesScanner-$version-win-x64-$classification"
    Assert-PayloadInventory $inventory $stage
    $innoVersion = $null
    $signArgs = @()
    if ($SignerThumbprint) {
        if ($TimestampUrl.AbsoluteUri -notmatch '^https://[A-Za-z0-9./:_-]+$') { throw 'Unsupported timestamp URL' }
        $stubDir = (New-Item -ItemType Directory "$run/signed-uninstaller").FullName
        $signArgs = @("/DSignedStubDir=$stubDir", '/DDistributionSigning=1', ('/Sdistribution=$q' + $signTool + '$q sign /sha1 ' + $SignerThumbprint + ' /fd SHA256 /td SHA256 /tr ' + $TimestampUrl.AbsoluteUri + ' $f'))
    }
    & $ISCC @signArgs "/DMyAppVersion=$version" "/DArtifactDir=$pending" "/DArtifactName=$base" "/DPayloadList=$list" "$recipe/JoesScannerSetup.iss" | ForEach-Object {
        if ($_ -match '^Compiler engine version: Inno Setup (\d+(?:\.\d+)+)') { $innoVersion = $Matches[1] }
        Write-Output $_
    }
    if (!$innoVersion) { throw 'Inno compiler engine version unavailable' }
    if ($LASTEXITCODE) { throw 'Installer compilation failed' }
    Assert-PayloadInventory $inventory $stage
    $wrapper = Get-Item -LiteralPath "$pending/$base.exe"
    if ($wrapper.VersionInfo.FileVersion.Trim() -ne "$version.0") { throw "Wrapper version mismatch: $($wrapper.VersionInfo.FileVersion.Trim())" }
    $manifest = [ordered]@{
        commit=$Commit; developmentRecipe=[bool]$DevelopmentRecipe; recipe=@(Get-PayloadInventory $recipe)
        displayVersion=$version; platformBuild=$properties.ApplicationVersion; applicationId=$properties.ApplicationId
        assemblyVersion=[Reflection.AssemblyName]::GetAssemblyName("$publish/JoesScanner.dll").Version.ToString()
        informationalVersion=(Get-Item "$publish/JoesScanner.dll").VersionInfo.ProductVersion
        executableVersion=(Get-Item "$publish/JoesScanner.exe").VersionInfo.FileVersion
        architecture='x64'; framework=$framework[0]; sdk=(dotnet --version); msbuild=(dotnet msbuild -version -nologo)
        inno=$innoVersion; isccSha256=(Get-FileHash -LiteralPath $ISCC).Hash; workloads=@(dotnet workload list)
        classification=$classification; signer=$SignerThumbprint; exeSignature=$exeSignature; dllSignature=$dllSignature
        installer=@{name=$wrapper.Name; sha256=(Get-FileHash $wrapper.FullName).Hash; version=$wrapper.VersionInfo.FileVersion.Trim(); signature=(Read-Signature $wrapper.FullName)}
        payload=$inventory
    }
    $manifest | ConvertTo-Json -Depth 6 | Set-Content "$pending/manifest.json"
    Rename-Item -LiteralPath $pending -NewName artifacts
    Write-Output "Built $run\artifacts. Verify the exact installed payload before distribution."
} finally { Pop-Location }

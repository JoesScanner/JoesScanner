# Shared by the build and the installed-file check (Windows PowerShell 5.1 or later).
function Get-PayloadInventory([string]$Directory) {
    $root = (Get-Item -LiteralPath $Directory).FullName
    foreach ($file in Get-ChildItem -LiteralPath $root -File -Recurse -Force | Sort-Object FullName) {
        [pscustomobject]@{ path = $file.FullName.Substring($root.Length + 1); sha256 = (Get-FileHash -LiteralPath $file.FullName).Hash }
    }
}

function Assert-PayloadInventory($Expected, [string]$Directory, [switch]$Installed) {
    $actual = @(Get-PayloadInventory $Directory)
    if ($Installed) {
        $actual = @($actual | Where-Object { $_.path -notmatch '^unins\d{3}\.(exe|dat|msg)$' })
    }
    if (!$Expected -or !$actual -or (Compare-Object $Expected $actual -Property path,sha256)) {
        throw "Payload files or SHA-256 hashes differ in $Directory"
    }
}

function Assert-AppIdentity([string]$Directory, [string]$Version, [string]$Commit) {
    $exe = Get-Item -LiteralPath (Join-Path $Directory 'JoesScanner.exe')
    $dll = Get-Item -LiteralPath (Join-Path $Directory 'JoesScanner.dll')
    $assembly = [Reflection.AssemblyName]::GetAssemblyName($dll.FullName)
    if ($assembly.Name -cne 'JoesScanner' -or $assembly.Version -ne [version]"$Version.0") { throw 'Unexpected assembly identity or version' }
    foreach ($file in $exe,$dll) {
        $info = $file.VersionInfo
        if ($info.FileVersion -ne "$Version.0" -or $info.ProductVersion -cne "$Version+$Commit" -or
            $info.OriginalFilename -ine 'JoesScanner.dll') { throw "Version or identity mismatch in $($file.Name): $($info.FileVersion) $($info.ProductVersion) $($info.OriginalFilename)" }
    }
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($exe.FullName))
    try {
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'Expected an AMD64 PE executable' }
    } finally { $reader.Dispose() }
    $deps = Get-Content -Raw -LiteralPath (Join-Path $Directory 'JoesScanner.deps.json') | ConvertFrom-Json
    if ($deps.runtimeTarget.name -notlike '*/win-x64') { throw 'Incorrect runtime payload' }
}

function Invoke-AppPublish([string]$Project, [string]$Framework, [string]$Version, [string]$Commit, [string]$Destination) {
    if (Test-Path -LiteralPath $Destination) { throw "Publish destination already exists: $Destination" }
    & dotnet publish $Project -c Release -f $Framework -r win-x64 --self-contained true -o $Destination `
        "-p:TargetFrameworks=$Framework" -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true `
        -p:UseMonoRuntime=false "-p:Version=$Version" "-p:SourceRevisionId=$Commit"
    if ($LASTEXITCODE) { throw "Application publish failed ($LASTEXITCODE)" }
}

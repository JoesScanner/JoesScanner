#requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Package,
    [string]$ImagesDirectory = "$PSScriptRoot/../Resources/Images"
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.Drawing.Common

# The Store contract is one x64 application MSIX. Inspect the file the operator will upload.
$inputFile = Get-Item -LiteralPath $Package
$work = [IO.Directory]::CreateTempSubdirectory('JoesScanner-MSIX-')
try {
    $msix = $inputFile.FullName
    if ($inputFile.Extension -ieq '.msixupload') {
        $upload = [IO.Compression.ZipFile]::OpenRead($msix)
        try {
            $payloads = @($upload.Entries | Where-Object { $_.FullName -match '\.(msix|appx)(bundle)?$' })
            if ($payloads.Count -ne 1 -or $payloads[0].FullName -notmatch '\.msix$') {
                throw 'Expected one application MSIX in the Windows Store upload'
            }
            $msix = Join-Path $work.FullName 'application.msix'
            [IO.Compression.ZipFileExtensions]::ExtractToFile($payloads[0], $msix)
        } finally { $upload.Dispose() }
    } elseif ($inputFile.Extension -ine '.msix') { throw 'Expected an MSIX or MSIXUPLOAD' }

    $sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makepri.exe" |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
    if (!$sdk) { throw 'Windows SDK MakePri is required' }
    $layout = Join-Path $work.FullName 'layout'
    & (Join-Path $sdk.Directory 'makeappx.exe') unpack /p $msix /d $layout | Out-Null
    $dump = Join-Path $work.FullName 'resources.xml'
    & $sdk.FullName dump /if "$layout/resources.pri" /of $dump /dt detailed | Out-Null
    [xml]$pri = Get-Content -LiteralPath $dump -Raw

    # This catalog is independent of the project's MauiImage glob so accidental removals fail.
    $names = @('banner','logo_button','mc_communications','mc_fastforward_double','mc_history',
        'mc_history_full','mc_jump_to_live','mc_log','mc_next','mc_pause','mc_play','mc_previous',
        'mc_rewind_double','mc_settings','mc_speeddown','mc_speedup','mc_stats','mc_stop','mc_volume')
    foreach ($name in $names) {
        $uri = "ms-resource://JoesScanner.JoesScanner/Files/$name.png"
        $node = $pri.SelectSingleNode("//NamedResource[@uri='$uri']/Candidate[@type='Path'][QualifierSet/Qualifier[@name='Scale' and @value='100']]/Value")
        if (!$node) { throw "Missing scale-100 file candidate for $uri" }
        $relative = $node.InnerText
        if ([IO.Path]::GetFileName($relative) -cne $relative) { throw "Unexpected root image path for $uri" }
        $file = Join-Path $layout $relative
        if ((Get-FileHash -LiteralPath $file).Hash -ne (Get-FileHash "$ImagesDirectory/$name.png").Hash) {
            throw "Packaged pixels differ from the approved source for $name"
        }
        $bitmap = [Drawing.Bitmap]::new($file)
        try { $null = $bitmap.GetPixel(0,0) } finally { $bitmap.Dispose() }
    }
    "PASS $($names.Count) Windows images have PRI candidates, decode and match the approved PNG bytes. $($inputFile.Name) SHA-256 $((Get-FileHash $inputFile.FullName).Hash)"
} finally {
    if ($work.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        Remove-Item -LiteralPath $work.FullName -Recurse -Force
    }
}

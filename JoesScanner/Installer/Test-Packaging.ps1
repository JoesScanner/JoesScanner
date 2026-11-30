#requires -Version 7.4
param([Parameter(Mandatory)][string]$RunDirectory)
$ErrorActionPreference = 'Stop'
$run = (Resolve-Path -LiteralPath $RunDirectory).Path
$m = Get-Content -LiteralPath "$run/artifacts/manifest.json" -Raw | ConvertFrom-Json
$trial = (New-Item -ItemType Directory -Path "$run/negative-$([guid]::NewGuid())").FullName
$realDotnet = (Get-Command dotnet.exe).Source
$realCompiler = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6/ISCC.exe'
$builder = Join-Path $PSScriptRoot 'Build-Installer.ps1'

foreach ($scenario in 'FailedBuild','WrongVersion','ContaminatedStage') {
    $trialDirectory = Join-Path $trial $scenario
    $compiler = $realCompiler
    $reason = switch ($scenario) {
        FailedBuild { 'Application publish failed|exit code:?[ ]+1' }
        WrongVersion { 'Unexpected assembly identity or version' }
        ContaminatedStage { 'Payload files or SHA-256 hashes differ' }
    }
    if ($scenario -eq 'ContaminatedStage') {
        # Change the stage during compilation to exercise the post-compile inventory check.
        $compiler = Join-Path $trial 'contaminated-compiler.ps1'
        @'
Set-Content -LiteralPath "$trialDirectory/stage/unexpected-stale.dll" -Value 'negative test'
& $realCompiler @args
if ($LASTEXITCODE) { throw 'Negative test compiler failed' }
'@ | Set-Content -LiteralPath $compiler
    }
    # Run the real publisher with a fault confined to this trial's detached source checkout.
    function dotnet {
        $arguments = @(for ($index = 0; $index -lt $args.Count; $index++) {
            # PowerShell splits unquoted native switches such as -p:Property=value when calling a function.
            if ([string]$args[$index] -match '^-(p|getProperty):$') {
                [string]$args[$index] + ($args[++$index] -join ',')
            } else { $args[$index] }
        })
        if ($arguments[0] -eq 'publish') {
            if ((Get-Location).Path -ne (Join-Path $trialDirectory source)) { throw 'Unexpected fault injection path' }
            if ($scenario -eq 'FailedBuild') {
                Set-Content -LiteralPath 'JoesScanner/PackagingFailure.cs' -Value '#error Increment46 intentional compiler failure'
            } elseif ($scenario -eq 'WrongVersion') {
                $arguments = @($arguments | Where-Object { $_ -notlike '-p:Version=*' }) + '-p:Version=0.0.0'
            }
        }
        & $realDotnet @arguments
    }
    $failure = $null
    try {
        & $builder -DevelopmentRecipe -Commit $m.commit -RunDirectory $trialDirectory -ISCC $compiler
    } catch { $failure = $_ }
    if (!$failure -or $failure.Exception.Message -notmatch $reason) { throw "Unexpected $scenario outcome: $failure" }
    if ($scenario -eq 'FailedBuild' -and !(Test-Path -LiteralPath "$trialDirectory/source/JoesScanner/PackagingFailure.cs")) { throw 'Compiler fault was never injected' }
    if (Test-Path -LiteralPath "$trialDirectory/artifacts") { throw "$scenario promoted failed artifacts" }
    Write-Output "PASS $scenario rejected. No artifacts promoted."
}

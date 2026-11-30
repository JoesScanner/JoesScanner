# Windows x64 installer

Run the build from the repository root on Windows x64. Install Git, PowerShell 7.4 or later, the .NET SDK selected by global.json, its MAUI Windows workload and Windows SDK, and Inno Setup 6. The build uses the unpackaged, self-contained Windows target. To use a nonstandard compiler location, pass `-ISCC "C:\path\to\ISCC.exe"`.

## Build

Choose the full commit approved for packaging. Use a new directory on a volume with several GB free. The command refuses an existing run directory, including an empty one.

```powershell
$commit = git rev-parse HEAD  # compare with the independently approved checkpoint
$run = Join-Path $env:TEMP ("JoesScanner-build-" + [guid]::NewGuid())
.\JoesScanner\Installer\build-installer.cmd -Commit $commit -RunDirectory $run
if ($LASTEXITCODE) { throw 'Packaging failed' }
```

A regular build requires a clean checkout with the recipe committed. For testing a packaging change before commit, append `-DevelopmentRecipe`. This uses the identified application commit from a fresh detached clone and snapshots the local build recipe. The manifest records each recipe file's SHA-256. Development runs can only produce unsigned test installers.

The project’s evaluated ApplicationDisplayVersion drives the executable, assembly, wrapper and filename. ApplicationVersion is the separate platform build number. The independent Inno AppId and historical shortcuts preserve the installer upgrade identity. The command checks the commit, project ID, assembly identity, file and informational versions, PE architecture, runtime identifier, staged payload and wrapper. Inno receives an explicit file list. Only a successful run promotes the wrapper and manifest into `$run\artifacts`. Intermediate output from a failed run is diagnostic material. Always start a new run after failure.

## Verify the exact artifact

```powershell
$m = Get-Content "$run\artifacts\manifest.json" -Raw | ConvertFrom-Json
$file = Join-Path "$run\artifacts" $m.installer.name
if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $m.installer.sha256) { throw 'Installer hash mismatch' }
Get-AuthenticodeSignature -LiteralPath $file | Select-Object Status,SignerCertificate,TimeStamperCertificate
```

In a fresh, isolated Windows VM or Windows Sandbox, install this exact file. Copy the manifest and Verify-Payload.ps1 from the reviewed checkout into the guest. Verify all extracted files against the pre-compilation inventory. Inno generates its own uninstall bookkeeping at installation time.

```powershell
. .\Verify-Payload.ps1
$m = Get-Content .\manifest.json -Raw | ConvertFrom-Json
$installed = "C:\Program Files\Joe's Scanner"
Assert-PayloadInventory $m.payload $installed -Installed
Assert-AppIdentity $installed $m.displayVersion $m.commit
```

Launch the installed program and check Settings → About. In a separate upgrade trial, install the verified prior public artifact, seed a disposable representative profile, run the candidate in place, compare every manifested file by hash, inventory any older files retained, confirm preserved settings, then uninstall and check shortcuts, registration and user data. The recipe removes ten identified obsolete files from the published legacy installer only when their individual SHA-256 hashes match. Its old resources.pri shadows the new WinUI resource index and can leave the window blank. Preserve and investigate any unknown resource index in a disposable copy before approving another historical upgrade path. Retain the installer hash, manifest and guest results together. To exercise the compiler failure, binary mismatch and contaminated staging guards on a successful build:

```powershell
pwsh -NoProfile -File .\JoesScanner\Installer\Test-Packaging.ps1 -RunDirectory $run
```

## Distribution signing

Unsigned runs produce a filename ending in `-unsigned-test.exe`. For a distribution candidate, use a clean committed recipe, the authorized signing identity available to Windows SignTool, and signtool.exe on PATH. Append `-SignerThumbprint <approved-certificate-thumbprint> -TimestampUrl <approved-HTTPS-RFC3161-URL>` to the build command. Signing covers JoesScanner.exe, JoesScanner.dll and the final wrapper. The build checks Authenticode validity, signer thumbprint and a timestamp on all three. In distribution mode Inno calls the same timestamped SignTool command for its uninstaller and wrapper. On an isolated signed installation run the checks below before approving distribution. Keep private keys and certificate credentials outside the repository. Independently retain the approved final manifest hash or sign the manifest through the release process. A matching locally supplied manifest alone does not authenticate its publisher.

This procedure reproduces source and payload provenance. SDK patches permitted by global.json, workload versions, restored dependencies, compilation timestamps and signing timestamps can affect hashes between runs. Retain the manifest with the actual distributed artifact.

## Signed installation verification

Use a currently valid, trusted code-signing certificate with private-key access in the signing account. Confirm its thumbprint with the release owner. Use an approved RFC 3161 HTTPS timestamp authority. After installing the signed wrapper in a disposable VM, check JoesScanner.exe, JoesScanner.dll, the original wrapper and the installed unins000.exe. For each file run the following commands, require exit code zero, Status Valid, the approved signer thumbprint and an identified trusted timestamp authority. Archive the verification output and final hashes.

```powershell
signtool verify /pa /all /tw /v $file
Get-AuthenticodeSignature -LiteralPath $file | Select-Object Status,SignerCertificate,TimeStamperCertificate
```

## MSIX

Run from the clean approved checkout with the Windows SDK MakeAppx installed. Each invocation requires a new directory. The supported build derives the framework from the project and checks both source and extracted manifests against the project version and approved Store identity. The profiles default to unique output paths. Use the script for distribution preparation and provenance checks.

```powershell
pwsh -File .\JoesScanner\Installer\Build-MSIX.ps1 -Commit (git rev-parse HEAD) -RunDirectory (Join-Path $env:TEMP ("JoesScanner-MSIX-" + [guid]::NewGuid()))
```

The artifacts directory contains the unsigned test MSIX and its manifest. Resolve applicable x64 framework dependencies in the isolated guest before installation. For independent distribution, copy the verified MSIX into a new signing directory. The approved code-signing certificate subject must match the embedded manifest Publisher. Use SignTool with the certificate already available to the signing account. Check the signer thumbprint, timestamp and package signature, record the new signed SHA-256 separately, and install the exact signed file with Add-AppxPackage in an isolated guest that already trusts that chain.

```powershell
signtool sign /sha1 $thumbprint /fd SHA256 /tr $timestampUrl /td SHA256 $file
signtool verify /pa /all /tw /v $file
Get-AuthenticodeSignature -LiteralPath $file | Select-Object Status,SignerCertificate,TimeStamperCertificate
Get-FileHash -Algorithm SHA256 -LiteralPath $file
```

Microsoft Store distribution uses the reserved package identity and publisher. Prepare the appropriate Store upload artifact in a separate clean release run. Microsoft signs the delivered Store package. Verify its final identity, signature and installation through the authorized Store release workflow. The unsigned test MSIX and an independently signed sideload package do not establish Store acceptance.

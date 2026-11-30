#define MyAppName "Joe's Scanner"
#ifndef MyAppVersion
#error Supply version and payload through build-installer.cmd
#endif
#define MyAppPublisher "Joe's Scanner"
#define MyAppExeName "JoesScanner.exe"

// Preserve the published installer identity, including its literal closing brace.

#define MyIconFile ".\logo.ico"

[Setup]
#ifdef DistributionSigning
SignTool=distribution
SignedUninstaller=yes
SignedUninstallerDir={#SignedStubDir}
#endif
AppId={{b9ac30a1-b43f-4f02-81ca-a8bd8257abc3}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}.0
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir={#ArtifactDir}
OutputBaseFilename={#ArtifactName}
Compression=lzma
SolidCompression=yes
SetupIconFile={#MyIconFile}
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop icon"; GroupDescription: "Additional icons:"; Flags: unchecked

[Files]
; The build script supplies the individually verified payload files.
#include PayloadList

[InstallDelete]
; Files unique to the verified published installer with SHA-256 F83DBF89DBD9AE07D885CE6ABC91F78FE55D2DE07D2CFBB73961F0DFDE88444F.
; Its resources.pri shadows the current WinUI resource index during in-place upgrade.
Type: files; Name: "{app}\logo.scale-100.png"; Check: IsPublishedLegacyFile('logo.scale-100.png', 'D8772261AA72FA32889B3DACEA69FDE77932B003567E077C3BD3477A3739DDA6')
Type: files; Name: "{app}\Microsoft.WindowsAppRuntime.Insights.Resource.dll"; Check: IsPublishedLegacyFile('Microsoft.WindowsAppRuntime.Insights.Resource.dll', 'D4BD0E275DB08D4680AC7D65448ED7414EF366B47CFBC4818CBD7084CB146DA7')
Type: files; Name: "{app}\mscordaccore_amd64_amd64_10.0.125.57005.dll"; Check: IsPublishedLegacyFile('mscordaccore_amd64_amd64_10.0.125.57005.dll', '65560A337D6A32EE191659314438F694E24002D100BA7366998FB58E6DFE54E3')
Type: files; Name: "{app}\mscorrc.dll"; Check: IsPublishedLegacyFile('mscorrc.dll', '10565660F78E642C000F3A4BF78F07EFF29E10DB4A3158E2510B79CEB2288478')
Type: files; Name: "{app}\NpuDetect\NPUDetect.dll"; Check: IsPublishedLegacyFile('NpuDetect\NPUDetect.dll', 'C92811A59FB7A114A8F589CA3C7FA97953F427819466F97F62106D25F25DA208')
Type: files; Name: "{app}\resources.pri"; Check: IsPublishedLegacyFile('resources.pri', '2AF6F86EF4DAF3D5652FCA57F230D340DD1C7186826688BB45913B7237ABFEF3')
Type: files; Name: "{app}\WindowsAppRuntime.DeploymentExtensions.OneCore.dll"; Check: IsPublishedLegacyFile('WindowsAppRuntime.DeploymentExtensions.OneCore.dll', '4BFCB6C95601E86CAAD9DD43FEB0536B51355B97853936D22F493CC7AC432F91')
Type: files; Name: "{app}\WindowsAppRuntime.png"; Check: IsPublishedLegacyFile('WindowsAppRuntime.png', 'C702C6A10A5BBDE4DBFE1A607367C4F1BD88B44A576EB95394A9D70753694503')
Type: files; Name: "{app}\WindowsAppSdk.AppxDeploymentExtensions.Desktop.dll"; Check: IsPublishedLegacyFile('WindowsAppSdk.AppxDeploymentExtensions.Desktop.dll', '6105A678189A2F0B577C22683AA108A1A49B2CD28553C81C0BC231B148951865')
Type: files; Name: "{app}\WindowsAppSdk.AppxDeploymentExtensions.Desktop-EventLog-Instrumentation.dll"; Check: IsPublishedLegacyFile('WindowsAppSdk.AppxDeploymentExtensions.Desktop-EventLog-Instrumentation.dll', 'E392B0A35A1089D45F8DC2BA1CB6BD9407459B07D521A0D3314FC361ED8AAD5E')

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
function IsPublishedLegacyFile(RelativeName, ExpectedHash: String): Boolean;
var
  Path: String;
begin
  Path := ExpandConstant('{app}\') + RelativeName;
  Result := False;
  if FileExists(ExpandConstant('{app}\JoesScanner.exe')) and FileExists(Path) then
    Result := CompareText(GetSHA256OfFile(Path), ExpectedHash) = 0;
end;

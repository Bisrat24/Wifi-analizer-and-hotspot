#define AppVersion "1.11.3"
#define AppName "WiFi Analyzer & Hotspot Pro"
#define ExeName "WifiAnalyzerHotspot.exe"

[Setup]
AppId={{7A8E5F4C-9B2D-4E6A-8C31-5D0F1B2A3E44}
AppMutex=WifiAnalyzerHotspot_SingleInstance_Mutex_Bisrat24
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\WifiAnalyzerHotspot
DefaultGroupName={#AppName}
OutputDir=..
OutputBaseFilename=WifiAnalyzerHotspotSetup_{#AppVersion}
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
AllowNoIcons=yes
UninstallDisplayIcon={app}\{#ExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\{#ExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#ExeName}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\{#ExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent shellexec
Filename: "{app}\{#ExeName}"; Parameters: "--minimized"; Flags: nowait shellexec; Check: ShouldAutoLaunchMinimized
Filename: "{app}\{#ExeName}"; Flags: nowait shellexec; Check: ShouldAutoLaunchVisible

[Code]
function HasParamSwitch(const SwitchName: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), SwitchName) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function ShouldAutoLaunchMinimized: Boolean;
begin
  Result := HasParamSwitch('/AUTOUPGRADEMINIMIZED');
end;

function ShouldAutoLaunchVisible: Boolean;
begin
  Result := HasParamSwitch('/AUTOUPGRADE') and not HasParamSwitch('/AUTOUPGRADEMINIMIZED');
end;

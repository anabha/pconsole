; Inno Setup Installer Script for PlayConsoleNative (Windows 11 WinUI 3 Unpackaged)
#define MyAppName "Play Console"
#define MyAppVersion "1.0.3"
#define MyAppExeName "PlayConsoleNative.exe"

[Setup]
AppId={{B4E2C7F1-8D9A-4F3B-A2E1-9C4D5E6F7A8B}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=PlayConsoleNative
DefaultDirName={localappdata}\Programs\PlayConsoleNative
DefaultGroupName={#MyAppName}
DisableDirPage=auto
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousGroup=yes
UsePreviousTasks=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=PlayConsoleNative-Setup-{#MyAppVersion}-win-x64
SetupIconFile=..\PlayConsoleNative\Assets\PlayConsole.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\publish\win-x64\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\PlayConsole.ico"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\PlayConsole.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function ExtractExePathFromUninstallString(const S: string): string;
var
  P: Integer;
begin
  Result := Trim(S);
  if Result = '' then
    Exit;
  if Result[1] = '"' then
  begin
    Delete(Result, 1, 1);
    P := Pos('"', Result);
    if P > 0 then
      Result := Copy(Result, 1, P - 1);
  end
  else
  begin
    P := Pos('.exe', Lowercase(Result));
    if P > 0 then
      Result := Copy(Result, 1, P + 3);
  end;
end;

function UninstallCrossScopeIfPresent(const RootKey: Integer): Boolean;
var
  SubKey, UninstallStr, ExePath: string;
  ResultCode: Integer;
begin
  Result := True;
  SubKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B4E2C7F1-8D9A-4F3B-A2E1-9C4D5E6F7A8B}_is1';
  if RegQueryStringValue(RootKey, SubKey, 'UninstallString', UninstallStr) then
  begin
    ExePath := ExtractExePathFromUninstallString(UninstallStr);
    if (ExePath <> '') and FileExists(ExePath) then
    begin
      if not ShellExec('', ExePath, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      begin
        Result := False;
        Exit;
      end;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not UninstallCrossScopeIfPresent(HKLM64) then
  begin
    Result := 'Could not remove the previous all-users installation of Play Console. Please allow the uninstaller prompt or uninstall it from Windows Settings first.';
    Exit;
  end;
  if not UninstallCrossScopeIfPresent(HKLM32) then
  begin
    Result := 'Could not remove the previous all-users installation of Play Console. Please allow the uninstaller prompt or uninstall it from Windows Settings first.';
    Exit;
  end;
end;

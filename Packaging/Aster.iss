[Setup]
AppId=karzert.Aster
AppName=Aster
AppVersion={#AppVersion}
AppPublisher=karzert
AppPublisherURL=https://github.com/karzert/Aster
AppUpdatesURL=https://github.com/karzert/Aster/releases
VersionInfoVersion={#NumericVersion}
VersionInfoProductName=Aster
VersionInfoProductTextVersion={#AppVersion}
PrivilegesRequired=lowest
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
WizardStyle=modern dynamic
DefaultDirName={localappdata}\Programs\Aster
DisableDirPage=auto
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousTasks=yes
AllowNoIcons=yes
SetupIconFile=..\Aster\Assets\app.ico
UninstallDisplayIcon={app}\Aster.exe
OutputDir=..\dist
OutputBaseFilename=Aster-Setup-x64
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=no
RestartApplications=no
AppMutex=Local\Aster.Single
SetupMutex=Local\Aster.Setup

[Languages]
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "..\dist\Aster\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\Aster"; Filename: "{app}\Aster.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\Aster"; Filename: "{app}\Aster.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Aster.exe"; Description: "{cm:LaunchProgram,Aster}"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[Code]
function InitializeSetup(): Boolean;
var
  OldDir: String;
  I: Integer;
begin
  Result := False;
  if RegQueryStringValue(HKCU, 'Software\Aster', 'InstallDir', OldDir) and
     FileExists(AddBackslash(OldDir) + 'Aster.exe') then
  begin
    SuppressibleMsgBox('检测到旧版 MSI。请先在 Windows 设置的“已安装的应用”中卸载 Aster，再运行此向导。个人配置将保留。', mbError, MB_OK, IDOK);
    Exit;
  end;

  // Online updates start the wizard just before the main window closes.
  for I := 1 to 50 do
  begin
    if not CheckForMutexes('Local\Aster.Single') then Break;
    Sleep(100);
  end;
  Result := True;
end;

function CheckDirectory(): String;
var
  Target, Previous, DataDir: String;
  Entry: TFindRec;
begin
  Target := AddBackslash(ExpandFileName(WizardDirValue));
  DataDir := ExpandConstant('{localappdata}\Aster\');
  Result := '请选择一个空的程序目录，不能安装到个人配置目录。';
  if Pos(Uppercase(DataDir), Uppercase(Target)) = 1 then Exit;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\karzert.Aster_is1',
                         'InstallLocation', Previous) then
  begin
    if CompareText(Target, AddBackslash(Previous)) <> 0 then
    begin
      Result := '升级时请沿用原安装路径。如需更换路径，请先卸载 Aster。';
      Exit;
    end;
  end
  else if FindFirst(Target + '*', Entry) then
  begin
    try
      repeat
        if (Entry.Name <> '.') and (Entry.Name <> '..') then Exit;
      until not FindNext(Entry);
    finally
      FindClose(Entry);
    end;
  end;
  Result := '';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Error: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    Error := CheckDirectory();
    Result := Error = '';
    if not Result then SuppressibleMsgBox(Error, mbError, MB_OK, IDOK);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := CheckDirectory();
end;

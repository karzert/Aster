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
Source: "..\dist\upgrade-files.txt"; Flags: dontcopy
Source: "..\dist\Aster\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\Aster"; Filename: "{app}\Aster.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\Aster"; Filename: "{app}\Aster.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Aster.exe"; Description: "{cm:LaunchProgram,Aster}"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[Code]
var
  BackupDir: String;
  PreviousFiles: TStringList;
  Committed: Boolean;

function MoveFileEx(Existing, NewName: String; Flags: Cardinal): Boolean;
  external 'MoveFileExW@kernel32.dll stdcall';

// Move only files from this release. A failed upgrade must not mix two versions.
procedure PrepareUpgrade();
var
  Files: TArrayOfString;
  I: Integer;
  Target, Backup: String;
begin
  if not DirExists(ExpandConstant('{app}')) then Exit;
  ExtractTemporaryFile('upgrade-files.txt');
  if not LoadStringsFromFile(ExpandConstant('{tmp}\upgrade-files.txt'), Files) then
  begin
    SuppressibleMsgBox('无法读取升级文件清单，请重新下载安装包。', mbError, MB_OK, IDOK);
    Abort;
  end;
  BackupDir := ExpandConstant('{app}\.aster-rollback');
  if not CreateDir(BackupDir) then
  begin
    SuppressibleMsgBox('无法创建升级备份。请检查目录权限或上次升级保留的文件。' + #13#10 + BackupDir, mbError, MB_OK, IDOK);
    Abort;
  end;
  PreviousFiles := TStringList.Create;
  for I := 0 to GetArrayLength(Files) - 1 do
  begin
    Target := ExpandConstant('{app}\') + Files[I];
    if not FileExists(Target) then Continue;
    Backup := BackupDir + '\' + Files[I];
    if not ForceDirectories(ExtractFileDir(Backup)) or not RenameFile(Target, Backup) then
    begin
      Log('Upgrade blocked: ' + Target);
      SuppressibleMsgBox('无法替换 ' + ExtractFileName(Target) + '。请关闭正在使用该文件的程序，检查目录权限后重试。', mbError, MB_OK, IDOK);
      Abort;
    end;
    PreviousFiles.Add(Files[I]);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then PrepareUpgrade();
  if CurStep = ssPostInstall then Committed := True;
end;

procedure DeinitializeSetup();
var
  I: Integer;
  Backup, Target, Folder: String;
begin
  if PreviousFiles = nil then Exit;
  if not Committed then Log('Restoring previous Aster files');
  for I := PreviousFiles.Count - 1 downto 0 do
  begin
    Target := ExpandConstant('{app}\') + PreviousFiles[I];
    Backup := BackupDir + '\' + PreviousFiles[I];
    if Committed then
      DeleteFile(Backup)
    else if not MoveFileEx(Backup, Target, 1) then
      Log('Could not restore ' + Target + ' from ' + Backup);
    Folder := ExtractFileDir(Backup);
    while (Length(Folder) > Length(BackupDir)) and RemoveDir(Folder) do
      Folder := ExtractFileDir(Folder);
  end;
  if not RemoveDir(BackupDir) then
    SuppressibleMsgBox('有备份文件未能恢复或清理，已保留在 ' + BackupDir, mbError, MB_OK, IDOK);
  PreviousFiles.Free;
end;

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

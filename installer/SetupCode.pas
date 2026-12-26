{ The installer's own steps. Included by ApexSolePOS.iss.
  Rules: the shop's data is never changed or deleted here. Before an upgrade it is copied and the copy is checked; the
  data itself is upgraded by the program at its next start, which makes its own copy and puts it back if a step fails. }

const
  RoleStandalone = 0;
  RoleClient = 1;
  RoleServer = 2;
  ProgramMutex = 'Local\ApexSolePOS.Desktop.SingleInstance';
  RecommendedMemoryKb = 3670016; { 3.5 GB: a 4 GB computer reports a little less }
  BrandGreen = $303C10;          { #103C30 as BGR }

var
  RolePage: TInputOptionWizardPage;
  CheckPassed: Boolean;
  UpdatedFolder: String; { where the program was, once the work began }

{ ---------- Windows functions ---------- }

function GetPhysicallyInstalledSystemMemory(var Kilobytes: Int64): Integer; { 0 = not known }
  external 'GetPhysicallyInstalledSystemMemory@kernel32.dll stdcall setuponly';

{ SQLite is part of Windows 10 and 11. It only ever opens the copy of the shop's data, never the data itself. }
function sqlite3_open16(FileName: String; var Db: LongWord): Integer;
  external 'sqlite3_open16@winsqlite3.dll stdcall delayload setuponly';
function sqlite3_prepare16_v2(Db: LongWord; Sql: String; Bytes: Integer; var Statement: LongWord; Tail: LongWord): Integer;
  external 'sqlite3_prepare16_v2@winsqlite3.dll stdcall delayload setuponly';
function sqlite3_step(Statement: LongWord): Integer;
  external 'sqlite3_step@winsqlite3.dll stdcall delayload setuponly';
function sqlite3_column_int(Statement: LongWord; Column: Integer): Integer;
  external 'sqlite3_column_int@winsqlite3.dll stdcall delayload setuponly';
function sqlite3_finalize(Statement: LongWord): Integer;
  external 'sqlite3_finalize@winsqlite3.dll stdcall delayload setuponly';
function sqlite3_close(Db: LongWord): Integer;
  external 'sqlite3_close@winsqlite3.dll stdcall delayload setuponly';

{ ---------- where the data is ---------- }

{ Storage:DataRoot of the installed appsettings.json, or '' for the default folder. }
function ConfiguredDataRoot(const AppFolder: String): String;
var
  Content: AnsiString;
  Text, Name, Value: String;
  I, J: Integer;
begin
  Result := '';
  if not LoadStringFromFile(AddBackslash(AppFolder) + 'appsettings.json', Content) then
    Exit;
  Text := UTF8Decode(Content);
  I := Pos('"DataRoot"', Text);
  if I = 0 then
    Exit;
  Text := Copy(Text, I + 10, Length(Text));
  I := Pos('"', Text);
  if I = 0 then
    Exit;
  Text := Copy(Text, I + 1, Length(Text));
  I := Pos('"', Text);
  Value := Copy(Text, 1, I - 1);
  StringChangeEx(Value, '\\', '\', True);
  { The program expands variables such as %PUBLIC% too. }
  while True do
  begin
    I := Pos('%', Value);
    if I = 0 then
      Break;
    J := Pos('%', Copy(Value, I + 1, Length(Value)));
    if J < 2 then
      Break;
    Name := Copy(Value, I + 1, J - 1);
    if GetEnv(Name) = '' then
      Break;
    Value := Copy(Value, 1, I - 1) + GetEnv(Name) + Copy(Value, I + J + 1, Length(Value));
  end;
  Result := RemoveBackslashUnlessRoot(Trim(Value));
end;

function HoldsData(const Root: String): Boolean;
begin
  Result := FileExists(Root + '\Data\{#DatabaseFile}') or FileExists(Root + '\network.json');
end;

{ The same rule as AppPaths.DefaultRoot in the program: data in the folder of earlier copies is used where it is. }
function DefaultDataRoot: String;
var
  Common, Earlier: String;
begin
#ifdef TestRoot
  Common := '{#TestRoot}\ProgramData';
#else
  Common := ExpandConstant('{commonappdata}');
#endif
  Result := Common + '\Apex\SolePOS';
  Earlier := Common + '\ApexSolePOS';
  if (not HoldsData(Result)) and HoldsData(Earlier) then
    Result := Earlier;
end;

function DataRootOf(const AppFolder: String): String;
begin
  Result := ConfiguredDataRoot(AppFolder);
  if Result = '' then
    Result := DefaultDataRoot;
end;

function DataRoot(Param: String): String;
begin
  Result := DataRootOf(ExpandConstant('{app}'));
end;

function UsesDefaultDataRoot: Boolean;
begin
  Result := ConfiguredDataRoot(ExpandConstant('{app}')) = '';
end;

{ ---------- what this computer is ---------- }

function RoleName(const Role: Integer): String;
begin
  case Role of
    RoleClient: Result := 'Client';
    RoleServer: Result := 'Server';
  else
    Result := 'Standalone';
  end;
end;

function SelectedRole: Integer;
begin
  Result := RolePage.SelectedValueIndex;
end;

function IsServer: Boolean;
begin
  Result := SelectedRole = RoleServer;
end;

{ Kept for the next upgrade; /ROLE=Standalone, Client or Server chooses it in an unattended installation. }
procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'Role', RoleName(SelectedRole));
end;

{ ---------- start of setup ---------- }

function InstalledVersion: String;
var
  Key: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + ExpandConstant('{#BrandAppId}') + '_is1';
  if not RegQueryStringValue(HKA, Key, 'DisplayVersion', Result) then
    Result := '';
end;

function InitializeSetup: Boolean;
var
  Installed, This: Int64;
  Memory: Int64;
begin
  Result := True;
  if StrToVersion(InstalledVersion, Installed) and StrToVersion('{#AppVersion}', This) and (ComparePackedVersion(Installed, This) > 0) then
  begin
    SuppressibleMsgBox('A newer version (' + InstalledVersion + ') is already installed on this computer.' + #13#10#13#10 +
      'This setup contains version {#AppVersion}. An older version cannot work with data of a newer one, so nothing was changed.',
      mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;

  if (GetPhysicallyInstalledSystemMemory(Memory) <> 0) and (Memory < RecommendedMemoryKb) then
    Result := SuppressibleMsgBox('This computer has less than 4 GB of memory. The program may be slow (8 GB is recommended).' + #13#10#13#10 +
      'Install it anyway?', mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

procedure InitializeWizard;
var
  Previous: String;
begin
  WizardForm.WelcomeLabel1.Font.Color := BrandGreen;
  WizardForm.FinishedHeadingLabel.Font.Color := BrandGreen;
  WizardForm.PageNameLabel.Font.Color := BrandGreen;

  RolePage := CreateInputOptionPage(wpLicense, 'Type of installation', 'How will this computer be used?',
    'Most shops need the first choice. It can be changed later in the program or by running setup again.', True, False);
  RolePage.Add('Standalone PC (recommended): one computer runs the shop and keeps its data');
  RolePage.Add('Counter of a shop server: this computer works with the data of the shop''s server');
  RolePage.Add('Shop server: this computer keeps the data for several counters (needs PostgreSQL)');

  Previous := ExpandConstant('{param:ROLE|}');
  if Previous = '' then
    Previous := GetPreviousData('Role', 'Standalone');
  RolePage.SelectedValueIndex := RoleStandalone;
  if CompareText(Previous, 'Client') = 0 then
    RolePage.SelectedValueIndex := RoleClient
  else if CompareText(Previous, 'Server') = 0 then
    RolePage.SelectedValueIndex := RoleServer;
end;

{ ---------- component checks ---------- }

function PostgreSqlIsInstalled: Boolean;
var
  Names: TArrayOfString;
begin
  Result := RegGetSubkeyNames(HKLM64, 'SOFTWARE\PostgreSQL\Installations', Names) and (GetArrayLength(Names) > 0);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = RolePage.ID) and IsServer and not PostgreSqlIsInstalled then
    Result := SuppressibleMsgBox('PostgreSQL was not found on this computer. The shop server keeps its data in PostgreSQL (version 16 or 17).' + #13#10#13#10 +
      'Setup can copy the server files now. Install PostgreSQL afterwards and then choose "Set up the shop server" in the Start menu. ' +
      'The Administrator Manual explains the steps.' + #13#10#13#10 + 'Continue?', mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  Root: String;
begin
  Root := DataRootOf(WizardDirValue);
  Result := MemoDirInfo + NewLine + NewLine +
    'Type of installation:' + NewLine + Space + RolePage.CheckListBox.ItemCaption[SelectedRole] + NewLine + NewLine +
    'Shop data:' + NewLine + Space + Root + NewLine;
  if FileExists(Root + '\Data\{#DatabaseFile}') then
    Result := Result + Space + 'Existing data was found. It is kept, and a backup is made before anything is installed.' + NewLine
  else
    Result := Result + Space + 'New folder. The shop is set up when the program starts the first time.' + NewLine;
  if MemoTasksInfo <> '' then
    Result := Result + NewLine + MemoTasksInfo;
end;

{ ---------- backup and check of existing data, before any file is replaced ---------- }

{ Runs a query that gives one number; -1 when it cannot be answered. }
function QueryNumber(const Db: LongWord; const Sql: String): Integer;
var
  Statement: LongWord;
begin
  Result := -1;
  Statement := 0;
  if sqlite3_prepare16_v2(Db, Sql, -1, Statement, 0) = 0 then
  begin
    if sqlite3_step(Statement) = 100 then
      Result := sqlite3_column_int(Statement, 0);
    sqlite3_finalize(Statement);
  end;
end;

{ Reads the copy: problems found in the file, and steps of a newer version. -1 = not known. }
procedure CheckCopy(const FileName: String; var Problems, UnknownSteps: Integer);
var
  Db: LongWord;
begin
  Problems := -1;
  UnknownSteps := -1;
  try
    Db := 0;
    if sqlite3_open16(FileName, Db) = 0 then
    begin
      { Takes work left in the -wal file (after a power cut) into the copy, so that the copy is one complete file. }
      QueryNumber(Db, 'PRAGMA wal_checkpoint(TRUNCATE)');
      Problems := QueryNumber(Db, 'SELECT count(*) FROM pragma_quick_check WHERE quick_check <> ''ok''');
      UnknownSteps := QueryNumber(Db, 'SELECT count(*) FROM __EFMigrationsHistory WHERE MigrationId NOT IN (' + KnownMigrations + ')');
    end;
    if Db <> 0 then
      sqlite3_close(Db);
  except
    Log('The copy could not be checked: ' + GetExceptionMessage);
  end;
  Log(Format('Copy of the data checked: problems %d, steps of a newer version %d (-1 = not known).', [Problems, UnknownSteps]));
end;

function CopyAndCompare(const Source, Target: String): Boolean;
begin
  Result := False;
  if not CopyFile(Source, Target, True) then
    Exit;
  try
    Result := GetSHA256OfFile(Source) = GetSHA256OfFile(Target);
  except
    Log('Comparing the copy failed: ' + GetExceptionMessage);
  end;
end;

{ Returns a message when the installation must not go on; nothing was changed then. }
function BackUpData(const Root: String): String;
var
  Source, Folder, Target: String;
  Problems, UnknownSteps: Integer;
begin
  Result := '';
  Source := Root + '\Data\{#DatabaseFile}';
  if not FileExists(Source) then
    Exit;

  Folder := Root + '\Data\UpgradeBackups';
  Target := Folder + '\before-setup-{#AppVersion}-' + GetDateTimeString('yyyymmdd-hhnnss', #0, #0) + '.db';
  if not (ForceDirectories(Folder) and CopyAndCompare(Source, Target) and
    ((not FileExists(Source + '-wal')) or CopyAndCompare(Source + '-wal', Target + '-wal'))) then
  begin
    DeleteFile(Target);
    DeleteFile(Target + '-wal');
    Result := 'The backup of the shop''s data could not be made, so nothing was installed or changed.' + #13#10#13#10 +
      'Close the program on this computer, check that the disk has enough free space, and run setup again.' + #13#10 + 'Folder: ' + Folder;
    Exit;
  end;
  Log('Backup of the shop''s data: ' + Target);

  CheckCopy(Target, Problems, UnknownSteps);
  if UnknownSteps > 0 then
    Result := 'The shop''s data was already used with a newer version of this program. This older version cannot open it, so nothing was installed or changed.' +
      '' + #13#10#13#10 + 'Use the newest setup file, or contact support (WhatsApp 0371 2218055).'
  else if Problems > 0 then
  begin
    if SuppressibleMsgBox('The shop''s data file has damage. Setup does not repair or change it; a copy was kept.' + #13#10#13#10 +
      'After the installation, restore the newest good backup (Backup and Restore) or contact support (WhatsApp 0371 2218055).' + #13#10#13#10 +
      'Continue with the installation?', mbConfirmation, MB_YESNO, IDYES) <> IDYES then
      Result := 'The installation was stopped. Nothing was changed.';
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  I: Integer;
begin
  UpdatedFolder := WizardDirValue;
  { The program closes by itself when it started this setup as an update; give it time. }
  for I := 1 to 60 do
  begin
    if not CheckForMutexes(ProgramMutex) then
      Break;
    Sleep(500);
  end;
  if CheckForMutexes(ProgramMutex) then
    Result := 'The program is still open. Close it, then press Back and Install again. Nothing was changed.'
  else
    Result := BackUpData(DataRootOf(WizardDirValue));
end;

{ ---------- after the files were copied ---------- }

function InstallationIsReady: Boolean;
begin
  Result := CheckPassed;
end;

procedure CheckInstallation;
var
  Code: Integer;
  Problem: String;
begin
  { As the person who started setup, not as administrator: this shows that daily work needs no administrator rights. }
  if not ExecAsOriginalUser(ExpandConstant('{app}\{#AppExeName}'), '--check-installation', '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Code := 10;
  Log(Format('Installation check ended with code %d.', [Code]));
  CheckPassed := Code = 0;
  case Code of
    0: Exit;
    11: Problem := 'This Windows user cannot save files in the data folder:' + #13#10 + DataRoot('');
    12: Problem := 'The shop''s data was already used with a newer version. Install the newest version.';
    13: Problem := 'The shop''s data file cannot be read. Do not delete anything; restore a backup or contact support.';
  else
    Problem := 'A part of the program could not be started. Run setup again; if a virus scanner removed files, allow the program.';
  end;
  SuppressibleMsgBox('The files were installed, but the check afterwards found a problem.' + #13#10#13#10 + Problem + #13#10#13#10 +
    'Support: WhatsApp 0371 2218055', mbError, MB_OK, IDOK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if not SaveStringToFile(ExpandConstant('{app}\installation.json'),
      '{ "Installation": { "Role": "' + RoleName(SelectedRole) + '" } }' + #13#10, False) then
      Log('installation.json could not be written.');
    CheckInstallation;
  end;
end;

{ "Update now" in the program starts setup with /RELAUNCH=1: at the end the program opens again, as the person who was using
  it and not as administrator. This also happens when nothing was installed; the program then says so. }
procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if (ExpandConstant('{param:RELAUNCH|0}') <> '1') or (UpdatedFolder = '') or not FileExists(AddBackslash(UpdatedFolder) + '{#AppExeName}') or
    CheckForMutexes(ProgramMutex) then
    Exit;
#ifdef TestRoot
  { The installer test opens no window. }
  if ExecAsOriginalUser(AddBackslash(UpdatedFolder) + '{#AppExeName}', '--check-installation', '', SW_HIDE, ewWaitUntilTerminated, Code) then
#else
  if ExecAsOriginalUser(AddBackslash(UpdatedFolder) + '{#AppExeName}', '', UpdatedFolder, SW_SHOWNORMAL, ewNoWait, Code) then
#endif
    Log('The program was opened again.')
  else
    Log(Format('The program could not be opened again (%d).', [Code]));
end;

{ ---------- uninstall: the program goes, the data stays ---------- }

var
  KeptDataRoot: String;

function InitializeUninstall: Boolean;
begin
  Result := True;
  while CheckForMutexes(ProgramMutex) do
    if SuppressibleMsgBox('The program is open. Close it, then press Retry.', mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
  KeptDataRoot := DataRootOf(ExpandConstant('{app}'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  Server: String;
begin
  if CurUninstallStep = usUninstall then
  begin
#ifndef TestRoot
    { The optional Windows backup task would start a program that is no longer there. }
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /F /TN "Apex SolePOS\Backup while closed"', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Server := ExpandConstant('{app}\Server\Uninstall-ApexServer.ps1');
    if FileExists(Server) then
      Exec(ExpandConstant('{sysnative}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -ExecutionPolicy Bypass -File "' + Server + '"', '',
        SW_HIDE, ewWaitUntilTerminated, Code);
#endif
    { A settings file that names another data folder is kept: a later installation finds the data with it. }
    if ConfiguredDataRoot(ExpandConstant('{app}')) = '' then
      DeleteFile(ExpandConstant('{app}\appsettings.json'));
  end
  else if CurUninstallStep = usPostUninstall then
    SuppressibleMsgBox('The program was removed.' + #13#10#13#10 + 'The shop''s data and backups were kept in:' + #13#10 + KeptDataRoot + #13#10#13#10 +
      'Installing the program again uses this data. Keep the folder as long as the shop needs its records.', mbInformation, MB_OK, IDOK);
end;

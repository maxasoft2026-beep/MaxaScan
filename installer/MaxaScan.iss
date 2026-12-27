; MaxaScan installer (Inno Setup). Built by build.ps1:
;   ISCC.exe /DAppVersion=0.1.0 /DDistDir=..\dist\MaxaScan /DLangFile=..\dist\languages.iss /O..\dist installer\MaxaScan.iss
; Mode chosen here: Normal (window), Server (background service that scans and answers paired laptops) or Both.
; The service is always installed: in Normal mode it only keeps MaxaScan up to date, quietly.
; Silent update (from the service): MaxaScan-Setup.exe /VERYSILENT /UPDATE=1 – keeps the mode and settings.
; Silent first install of a server: /VERYSILENT /MODE=server

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef DistDir
  #define DistDir "..\dist\MaxaScan"
#endif

[Setup]
AppId={{B2E7D4A1-6C3F-4F59-8E2A-71D05C9A3F62}
AppName=MaxaScan
AppVersion={#AppVersion}
AppVerName=MaxaScan {#AppVersion}
AppPublisher=MaxaSoft
AppPublisherURL=https://maxasoft.app
VersionInfoVersion={#AppVersion}
VersionInfoDescription=MaxaScan Setup
DefaultDirName={autopf}\MaxaScan
DefaultGroupName=MaxaScan
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputBaseFilename=MaxaScan-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=yes
; The language of Windows is offered first; English when it is not one of the 21. An update keeps the chosen one.
LanguageDetectionMethod=uilanguage
WizardSmallImageFile=maxasoft-logo-128.png
CloseApplications=yes
SetupIconFile=maxascan.ico
UninstallDisplayIcon={app}\MaxaScan.exe
UninstallDisplayName=MaxaScan
#ifdef Sign
SignTool=sign
SignedUninstaller=yes
#endif

; The 21 languages and the texts: made by build.ps1 from src\MaxaScan.App\i18n (English first – the fallback).
; The language chosen here becomes the program's language.
#include LangFile

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Check: WantsWindow

[Files]
Source: "{#DistDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,install.json"; Flags: ignoreversion recursesubdirs createallsubdirs
; A copy of this setup: the way back if a later update does not start (automatic rollback).
Source: "{srcexe}"; DestDir: "{commonappdata}\MaxaScan\update\installed"; DestName: "MaxaScan-Setup-{#AppVersion}.exe"; Flags: external ignoreversion

[InstallDelete]
Type: files; Name: "{commonappdata}\MaxaScan\update\installed\MaxaScan-Setup-*"

[Icons]
Name: "{autoprograms}\MaxaScan"; Filename: "{app}\MaxaScan.exe"
Name: "{autodesktop}\MaxaScan"; Filename: "{app}\MaxaScan.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\MaxaScan.exe"; Description: "{cm:StartApp}"; Flags: postinstall nowait skipifsilent shellexec; Check: WantsWindow

[UninstallDelete]
Type: files; Name: "{app}\install.json"
Type: dirifempty; Name: "{app}"

[Code]
var
  ModePage: TInputOptionWizardPage;
  Mode: String;
  IsUpdate: Boolean;

function HasDesktopRuntime10: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec) then
  try
    repeat
      if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then Result := True;
    until Result or not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

// The mode of an earlier installation (kept by updates), from {app}\install.json.
function ReadOldMode(const Dir: String): String;
var
  S: AnsiString;
begin
  Result := '';
  if LoadStringFromFile(AddBackslash(Dir) + 'install.json', S) then
  begin
    if Pos('"server"', S) > 0 then Result := 'server'
    else if Pos('"both"', S) > 0 then Result := 'both'
    else if Pos('"normal"', S) > 0 then Result := 'normal';
  end;
end;

function InitializeSetup: Boolean;
var
  Code: Integer;
begin
  Result := HasDesktopRuntime10;
  if not Result then
  begin
    if not WizardSilent then
      if SuppressibleMsgBox(CustomMessage('NeedDotNet'), mbConfirmation, MB_YESNO, IDNO) = IDYES then
        ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, Code);
    Exit;
  end;
  IsUpdate := ExpandConstant('{param:UPDATE|0}') = '1';
  Mode := LowerCase(ExpandConstant('{param:MODE|}'));
end;

procedure InitializeWizard;
begin
  ModePage := CreateInputOptionPage(wpSelectTasks - 1, CustomMessage('ModeTitle'), CustomMessage('ModeSub'), '', True, False);
  ModePage.Add(CustomMessage('ModeNormal'));
  ModePage.Add(CustomMessage('ModeServer'));
  ModePage.Add(CustomMessage('ModeBoth'));
  ModePage.SelectedValueIndex := 0;
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Old: String;
begin
  if CurPageID = ModePage.ID then
  begin
    Old := ReadOldMode(WizardDirValue);
    if Old = 'server' then ModePage.SelectedValueIndex := 1
    else if Old = 'both' then ModePage.SelectedValueIndex := 2;
  end;
end;

function ChosenMode: String;
begin
  if Mode <> '' then
    Result := Mode
  else if IsUpdate or WizardSilent then
  begin
    Result := ReadOldMode(ExpandConstant('{app}'));
    if Result = '' then Result := 'normal';
  end
  else if ModePage.SelectedValueIndex = 1 then Result := 'server'
  else if ModePage.SelectedValueIndex = 2 then Result := 'both'
  else Result := 'normal';
end;

function WantsWindow: Boolean;
begin
  Result := ChosenMode <> 'server';
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = ModePage.ID) and (Mode <> '');
end;

// Before files are copied: stop the service and close the window (an update must replace their files).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop MaxaScan', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(2000);
  // The window (also the one in the tray) keeps its files open: close it, or the files cannot be replaced.
  // Every user's window is closed; the new version starts again in the tray at the next sign-in.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM MaxaScan.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(800);
end;

function RunHidden(const Exe, Params: String): Integer;
begin
  if not Exec(Exe, Params, '', SW_HIDE, ewWaitUntilTerminated, Result) then Result := -1;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  M, Data, Lang, CodeFile, Ps: String;
  Lines: TArrayOfString;
  Code: Integer;
begin
  if CurStep <> ssPostInstall then Exit;
  M := ChosenMode;
  Lang := ActiveLanguage;
  StringChangeEx(Lang, '_', '-', True);
  SaveStringToFile(ExpandConstant('{app}\install.json'), '{ "Mode": "' + M + '", "Language": "' + Lang + '" }', False);

  // Service data: only SYSTEM and administrators (pairing data, the server's key, the scan of every drive).
  Data := ExpandConstant('{commonappdata}\MaxaScan');
  ForceDirectories(Data);
  // Only SYSTEM and Administrators: set on the folder itself, then every file inside takes the folder's rights.
  // (With /T on the first command the files that existed lost all their rights on an update.)
  RunHidden(ExpandConstant('{sys}\icacls.exe'), '"' + Data + '" /inheritance:r /grant:r *S-1-5-18:(OI)(CI)F *S-1-5-32-544:(OI)(CI)F /C /Q');
  RunHidden(ExpandConstant('{sys}\icacls.exe'), '"' + Data + '\*" /reset /T /C /Q');

  Code := RunHidden(ExpandConstant('{app}\MaxaScan.Service.exe'), '--install ' + M);
  if (Code <> 0) and not WizardSilent then
    SuppressibleMsgBox(FmtMessage(CustomMessage('ServiceFailed'), [IntToStr(Code)]), mbError, MB_OK, IDOK);

  // The window starts with Windows next to the clock (warnings keep coming), for every user.
  Ps := '-NoProfile -ExecutionPolicy Bypass -Command "' +
    '$a = New-ScheduledTaskAction -Execute ''' + ExpandConstant('{app}\MaxaScan.exe') + ''' -Argument ''--tray''; ' +
    '$t = New-ScheduledTaskTrigger -AtLogOn; ' +
    '$p = New-ScheduledTaskPrincipal -GroupId ''S-1-5-32-545'' -RunLevel Limited; ' +
    '$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit 0; ' +
    'Register-ScheduledTask -TaskPath ''\MaxaScan\'' -TaskName ''Tray'' -Action $a -Trigger $t -Principal $p -Settings $s -Force | Out-Null';
  if M <> 'server' then
    Ps := Ps + '; if (' + IntToStr(Ord(IsUpdate)) + ') { Start-ScheduledTask -TaskPath ''\MaxaScan\'' -TaskName ''Tray'' }"'
  else
    Ps := Ps + '; Disable-ScheduledTask -TaskPath ''\MaxaScan\'' -TaskName ''Tray'' | Out-Null"';
  RunHidden(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Ps);

  // A new server shows its pairing code for the laptop.
  if (M <> 'normal') and not IsUpdate and not WizardSilent then
  begin
    CodeFile := ExpandConstant('{tmp}\code.txt');
    RunHidden(ExpandConstant('{app}\MaxaScan.Service.exe'), '--new-code "' + CodeFile + '"');
    if LoadStringsFromFile(CodeFile, Lines) and (GetArrayLength(Lines) >= 3) then
      SuppressibleMsgBox(FmtMessage(CustomMessage('PairCode'), [Lines[0], Lines[1], Lines[2]]), mbInformation, MB_OK, IDOK);
    DeleteFile(CodeFile);
  end;
end;

// ---- Uninstall: nothing may stay behind – the window, the icon by the clock, the service, the task, the firewall rule ----

// The running windows from our folder. With Stop they are ended by force. Copies from elsewhere are not touched.
function Running(const Stop: Boolean): Integer;
var
  Wmi, List, P: Variant;
  I: Integer;
begin
  Result := 0;
  try
    Wmi := CreateOleObject('WbemScripting.SWbemLocator');
    Wmi := Wmi.ConnectServer('.', 'root\cimv2');
    List := Wmi.ExecQuery('SELECT * FROM Win32_Process WHERE Name = ''MaxaScan.exe''');
    for I := 0 to List.Count - 1 do begin
      P := List.ItemIndex(I);
      if not VarIsNull(P.ExecutablePath) then
        if CompareText(P.ExecutablePath, ExpandConstant('{app}\MaxaScan.exe')) = 0 then begin
          Result := Result + 1;
          if Stop then P.Terminate();
        end;
    end;
  except
    Log('Running: ' + GetExceptionMessage);
  end;
end;

procedure CloseWindows;
var
  Code, I: Integer;
begin
  if Running(False) = 0 then Exit;
  Exec(ExpandConstant('{app}\MaxaScan.exe'), '--end', '', SW_HIDE, ewNoWait, Code);
  for I := 1 to 20 do begin
    Sleep(500);
    if Running(False) = 0 then Break;
  end;
  if Running(True) > 0 then begin
    Log('Window stopped by force');
    Sleep(1500);
  end;
end;

procedure RemoveTask;
var
  Scheduler, Folder: Variant;
begin
  try
    Scheduler := CreateOleObject('Schedule.Service');
    Scheduler.Connect();
    Folder := Scheduler.GetFolder('\MaxaScan');
    Folder.DeleteTask('Tray', 0);
    Folder := Scheduler.GetFolder('\');
    Folder.DeleteFolder('MaxaScan', 0);
  except
    Log('RemoveTask: ' + GetExceptionMessage);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Service, Info, Clean: String;
  Lines: TArrayOfString;
begin
  if CurUninstallStep <> usUninstall then Exit;
  Service := ExpandConstant('{app}\MaxaScan.Service.exe');
  CloseWindows;
  RemoveTask;
  if RunHidden(Service, '--uninstall') <> 0 then begin
    // .NET may already be gone: the same with the tools of Windows.
    RunHidden(ExpandConstant('{sys}\sc.exe'), 'stop MaxaScan');
    Sleep(3000);
    RunHidden(ExpandConstant('{sys}\sc.exe'), 'delete MaxaScan');
    RunHidden(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall delete rule name="MaxaScan"');
  end;
  // Logs and update files always go. The saved data and the files in quarantine – only after a yes; quietly they stay.
  Clean := '--clean';
  Info := ExpandConstant('{tmp}\data.txt');
  RunHidden(Service, '--data-info "' + Info + '"');
  if not UninstallSilent and LoadStringsFromFile(Info, Lines) and (GetArrayLength(Lines) >= 3) and (Lines[0] = '1') then
    if SuppressibleMsgBox(CustomMessage('Data'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then begin
      Clean := Clean + ' data';
      if Lines[1] <> '0' then
        if SuppressibleMsgBox(FmtMessage(CustomMessage('Quarantine'), [Lines[1], Lines[2]]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
          Clean := Clean + ' quarantine';
    end;
  RunHidden(Service, Clean);
end;

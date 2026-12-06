; Inno Setup script for DownScaler24K (per-user install, no administrator rights needed).
; Built by tools\Build-Release.ps1 and by the GitHub release workflow:
;   ISCC /DAppVersion=1.3.0 /DSourceDir=<folder with DownScaler24K.exe> /DOutputDir=<folder> installer\DownScaler24K.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "DownScaler24K"
#define AppExe "DownScaler24K.exe"
#define AppUrl "https://github.com/dashibo/MSFS2024-Downscaler"

[Setup]
; AppId must never change: Windows finds the installed copy by it, and the app looks its uninstall entry up
; under this id (Updater.UninstallKey) to keep the shown version right after a self-update.
AppId={{6B1E0C52-7C0F-4D0A-9E7B-24D0A5C1E2F4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
UninstallDisplayName={#AppName}
AppPublisher=kobiwaldi
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}

; Per user: the folder is writable without administrator rights, so the app can update itself there.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
UsePreviousAppDir=yes

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-Setup-{#AppVersion}
SetupIconFile=..\src\DownScaler24K.App\Assets\DownScaler24K.ico
UninstallDisplayIcon={app}\{#AppExe}
WizardStyle=modern
; The EXE is already compressed (single file with compression); a light setting keeps the build fast.
Compression=lzma2/normal
SolidCompression=yes

; An open DownScaler24K is closed by the [Code] below (never in the middle of a run); the Restart Manager
; stays on as a fallback for anything else holding the file.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\readme.md"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; A silent update restarts the app if it had to close it.
Filename: "{app}\{#AppExe}"; Flags: nowait skipifnotsilent; Check: WasAppClosed

[UninstallDelete]
; Left-overs of a self-update. Settings (%AppData%\DownScaler24K) and backups are deliberately kept.
Type: files; Name: "{app}\{#AppExe}.old"
Type: files; Name: "{app}\*.download"

[CustomMessages]
english.SimRunning=Microsoft Flight Simulator (%1) is running.%n%nPlease close the simulator first, then click Retry. The installation does not continue while the simulator is running.
german.SimRunning=Microsoft Flight Simulator (%1) läuft gerade.%n%nBitte beenden Sie zuerst den Simulator und klicken Sie dann auf „Wiederholen“. Solange der Simulator läuft, wird die Installation nicht fortgesetzt.
english.SimRunningAbort=The installation was stopped because Microsoft Flight Simulator is running. Close the simulator and start the setup again.
german.SimRunningAbort=Die Installation wurde abgebrochen, weil Microsoft Flight Simulator läuft. Beenden Sie den Simulator und starten Sie das Setup erneut.
english.AppBusy=DownScaler24K is reducing, replacing or restoring textures right now.%n%nLet it finish (or cancel it in the app), then click Retry. The app is never closed in the middle of this work.
german.AppBusy=DownScaler24K verkleinert, ersetzt oder stellt gerade Texturen wieder her.%n%nWarten Sie, bis der Vorgang fertig ist (oder brechen Sie ihn in der App ab), und klicken Sie dann auf „Wiederholen“. Mitten in dieser Arbeit wird die App nie geschlossen.
english.AppBusyAbort=The installation was stopped because DownScaler24K is still working. Start the setup again when it has finished.
german.AppBusyAbort=Die Installation wurde abgebrochen, weil DownScaler24K noch arbeitet. Starten Sie das Setup erneut, wenn der Vorgang fertig ist.
english.AppWontClose=DownScaler24K could not be closed (maybe a message is still open in the app).%n%nPlease close DownScaler24K yourself, then click Retry.
german.AppWontClose=DownScaler24K ließ sich nicht schließen (vielleicht ist in der App noch eine Meldung offen).%n%nBitte schließen Sie DownScaler24K selbst und klicken Sie dann auf „Wiederholen“.
english.AppWontCloseAbort=The installation was stopped because DownScaler24K is still open.
german.AppWontCloseAbort=Die Installation wurde abgebrochen, weil DownScaler24K noch geöffnet ist.
english.UpdateInfo=Update: DownScaler24K %1 is installed and will be updated to version %2.%nSettings, presets and backups are kept.
german.UpdateInfo=Update: DownScaler24K %1 ist installiert und wird auf Version %2 aktualisiert.%nEinstellungen, Voreinstellungen und Backups bleiben erhalten.
english.ReinstallInfo=DownScaler24K %1 is already installed and will be installed again (repair).%nSettings, presets and backups are kept.
german.ReinstallInfo=DownScaler24K %1 ist bereits installiert und wird erneut installiert (Reparatur).%nEinstellungen, Voreinstellungen und Backups bleiben erhalten.
english.AppWillClose=DownScaler24K is open and will be closed before installing.
german.AppWillClose=DownScaler24K ist geöffnet und wird vor der Installation geschlossen.
english.DowngradeAsk=A newer version of DownScaler24K (%1) is already installed.%n%nReplace it with the older version %2?
german.DowngradeAsk=Es ist bereits eine neuere Version von DownScaler24K (%1) installiert.%n%nTrotzdem durch die ältere Version %2 ersetzen?
english.ReadyUpdateTitle=Ready to Update
german.ReadyUpdateTitle=Bereit zum Aktualisieren
english.ButtonUpdate=&Update
german.ButtonUpdate=&Aktualisieren
english.UninstallCloseApp=DownScaler24K is open and will be closed for uninstalling.
german.UninstallCloseApp=DownScaler24K ist geöffnet und wird für die Deinstallation geschlossen.
english.ReadyUpdateDescription=Setup is now ready to update DownScaler24K on your computer.
german.ReadyUpdateDescription=Das Setup ist jetzt bereit, DownScaler24K auf Ihrem Computer zu aktualisieren.
english.ReadyUpdateLabel=Click Update to continue.
german.ReadyUpdateLabel=Klicken Sie auf „Aktualisieren“, um fortzufahren.

[Code]
const
  { Same key the app refreshes after a self-update (Updater.UninstallKey). }
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B1E0C52-7C0F-4D0A-9E7B-24D0A5C1E2F4}_is1';
  { Held by the app while it reduces, replaces, restores or deletes backups (BusyMarker.Name). }
  BusyMutex = 'DownScaler24K.Busy';
  AppExeName = '{#AppExe}';
  ThisVersion = '{#AppVersion}';

var
  InstalledVersion: String;   { '' = no installation found, so this is a fresh install }
  AppWasClosed: Boolean;

{ Leading number of S up to the next dot ("3+abc" gives 3); S keeps the rest. }
function NextVersionPart(var S: String): Integer;
var
  I: Integer;
begin
  Result := 0;
  I := 1;
  while (I <= Length(S)) and (S[I] >= '0') and (S[I] <= '9') do
  begin
    Result := Result * 10 + Ord(S[I]) - Ord('0');
    I := I + 1;
  end;
  I := Pos('.', S);
  if I = 0 then S := '' else Delete(S, 1, I);
end;

{ 1 if A is newer than B, -1 if older, 0 if the same (major.minor.patch). }
function CompareVersions(A, B: String): Integer;
var
  I, X, Y: Integer;
begin
  Result := 0;
  for I := 1 to 3 do
  begin
    X := NextVersionPart(A);
    Y := NextVersionPart(B);
    if X > Y then begin Result := 1; Exit; end;
    if X < Y then begin Result := -1; Exit; end;
  end;
end;

function IsUpdate: Boolean;
begin
  Result := InstalledVersion <> '';
end;

function WasAppClosed: Boolean;
begin
  Result := AppWasClosed;
end;

{ Version of an installation whose exe still exists, otherwise ''. }
function FindInstalledVersion: String;
var
  Dir: String;
begin
  Result := '';
  if RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', Dir) and FileExists(AddBackslash(Dir) + AppExeName) then
    if not RegQueryStringValue(HKCU, UninstallKey, 'DisplayVersion', Result) then Result := '';
end;

function WmiProcesses(const Where: String): Variant;
var
  Locator, Service: Variant;
begin
  Locator := CreateOleObject('WbemScripting.SWbemLocator');
  Service := Locator.ConnectServer('.', 'root\CIMV2');
  Result := Service.ExecQuery('SELECT Name, ProcessId, ExecutablePath FROM Win32_Process WHERE ' + Where);
end;

{ "MSFS 2024" / "MSFS 2020" while a simulator runs, '' otherwise (also when Windows cannot tell). }
function RunningSimulator: String;
var
  Found: Variant;
  I: Integer;
  Name: String;
begin
  Result := '';
  try
    Found := WmiProcesses('Name = ''FlightSimulator.exe'' OR Name = ''FlightSimulator2024.exe''');
    for I := 0 to Found.Count - 1 do
    begin
      Name := Found.ItemIndex(I).Name;
      if CompareText(Name, 'FlightSimulator2024.exe') = 0 then Name := 'MSFS 2024' else Name := 'MSFS 2020';
      if Result = '' then Result := Name
      else if Pos(Name, Result) = 0 then Result := Result + ', ' + Name;
    end;
  except
    Result := '';
  end;
end;

function AppExePath: String;
begin
  Result := ExpandConstant('{app}\') + AppExeName;
end;

{ Number of DownScaler24K processes started from the installation folder. With DoClose each one is asked to
  close like a click on X (taskkill without /F sends WM_CLOSE) - never killed. }
function AppProcesses(DoClose: Boolean): Integer;
var
  Found, P: Variant;
  I, Pid, Code: Integer;
  Path: String;
begin
  Result := 0;
  try
    Found := WmiProcesses('Name = ''' + AppExeName + '''');
    for I := 0 to Found.Count - 1 do
    begin
      P := Found.ItemIndex(I);
      if VarIsNull(P.ExecutablePath) then Path := '' else Path := P.ExecutablePath;
      if CompareText(Path, AppExePath) = 0 then
      begin
        Result := Result + 1;
        if DoClose then
        begin
          Pid := P.ProcessId;
          Exec(ExpandConstant('{sys}\taskkill.exe'), '/PID ' + IntToStr(Pid), '', SW_HIDE, ewWaitUntilTerminated, Code);
        end;
      end;
    end;
  except
    Result := 0;
  end;
end;

{ Closes an open DownScaler24K, but never while it is working. '' = closed or not open; otherwise the reason to stop. }
function CloseRunningApp: String;
var
  Waited: Integer;
begin
  Result := '';
  while AppProcesses(False) > 0 do
  begin
    if CheckForMutexes(BusyMutex) then
    begin
      if SuppressibleMsgBox(CustomMessage('AppBusy'), mbInformation, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then
      begin
        Result := CustomMessage('AppBusyAbort');
        Exit;
      end;
    end
    else
    begin
      AppProcesses(True);
      Waited := 0;
      while (Waited < 10000) and (AppProcesses(False) > 0) do
      begin
        Sleep(250);
        Waited := Waited + 250;
      end;
      if AppProcesses(False) = 0 then
        AppWasClosed := True
      else if SuppressibleMsgBox(CustomMessage('AppWontClose'), mbError, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then
      begin
        Result := CustomMessage('AppWontCloseAbort');
        Exit;
      end;
    end;
  end;
end;

{ True = go on. While a simulator runs the installation never goes on. }
function SimulatorClosed: Boolean;
var
  Sim: String;
begin
  Result := True;
  Sim := RunningSimulator;
  while Sim <> '' do
  begin
    if SuppressibleMsgBox(FmtMessage(CustomMessage('SimRunning'), [Sim]), mbError, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
    Sim := RunningSimulator;
  end;
end;

function InitializeSetup: Boolean;
begin
  Result := False;
  InstalledVersion := FindInstalledVersion;
  if not SimulatorClosed then Exit;
  if IsUpdate and (CompareVersions(InstalledVersion, ThisVersion) > 0) then
    if SuppressibleMsgBox(FmtMessage(CustomMessage('DowngradeAsk'), [InstalledVersion, ThisVersion]),
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then Exit;
  Result := True;
end;

{ An update keeps the folder (DisableDirPage=auto) and the earlier choice of the desktop icon. }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectTasks) and IsUpdate;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpReady) and IsUpdate then
  begin
    WizardForm.PageNameLabel.Caption := CustomMessage('ReadyUpdateTitle');
    WizardForm.PageDescriptionLabel.Caption := CustomMessage('ReadyUpdateDescription');
    WizardForm.ReadyLabel.Caption := CustomMessage('ReadyUpdateLabel');
    WizardForm.NextButton.Caption := CustomMessage('ButtonUpdate');
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := '';
  if IsUpdate then
  begin
    if CompareVersions(InstalledVersion, ThisVersion) = 0 then
      Result := FmtMessage(CustomMessage('ReinstallInfo'), [InstalledVersion])
    else
      Result := FmtMessage(CustomMessage('UpdateInfo'), [InstalledVersion, ThisVersion]);
    Result := Result + NewLine + NewLine;
  end;
  if AppProcesses(False) > 0 then Result := Result + CustomMessage('AppWillClose') + NewLine + NewLine;
  if MemoDirInfo <> '' then Result := Result + MemoDirInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then Result := Result + MemoTasksInfo + NewLine;
end;

{ Checked again right before files are replaced: the simulator or the app may have been started meanwhile. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not SimulatorClosed then
    Result := CustomMessage('SimRunningAbort')
  else
    Result := CloseRunningApp;
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  if AppProcesses(False) > 0 then
  begin
    if SuppressibleMsgBox(CustomMessage('UninstallCloseApp'), mbInformation, MB_OKCANCEL, IDOK) <> IDOK then
      Result := False
    else
      Result := CloseRunningApp = '';
  end;
end;

#ifndef BuildVersion
  #define BuildVersion "1.0.3"
#endif
#ifndef PayloadDir
  #error Run Build.ps1 to prepare the application files.
#endif

[Setup]
AppId={{1465C519-914B-45F6-B507-F0652E386EA7}
AppName=Kierownik
AppVersion={#BuildVersion}
VersionInfoVersion={#BuildVersion}
DefaultDirName={autopf}\Kierownik
DefaultGroupName=Kierownik
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\Installfiles
OutputBaseFilename=Kierownik-{#BuildVersion}-Setup-x64
SetupIconFile=Kierownik.ico
UninstallDisplayIcon={app}\Kierownik.exe
UninstallDisplayName=Kierownik
CloseApplications=force
CloseApplicationsFilter=Kierownik.exe,telegram-bot-api.exe
RestartApplications=no
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"

[Files]
Source: "{#PayloadDir}\Kierownik.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; DestName: "Instrukcja.txt"; Flags: ignoreversion
Source: "..\vendor\telegram-api\*"; DestDir: "{app}\telegram-api"; Flags: ignoreversion

[Icons]
Name: "{autodesktop}\Kierownik"; Filename: "{app}\Kierownik.exe"; WorkingDir: "{app}"
Name: "{autoprograms}\Kierownik\Kierownik"; Filename: "{app}\Kierownik.exe"; WorkingDir: "{app}"
Name: "{autoprograms}\Kierownik\Ustawienia"; Filename: "{app}\Kierownik.exe"; Parameters: "--settings"

[Registry]
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Kierownik"; ValueData: """{app}\Kierownik.exe"" --tray"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\Kierownik.exe"; Description: "Otwórz Kierownika"; Flags: postinstall nowait skipifsilent runasoriginaluser

[UninstallDelete]
Type: files; Name: "{app}\stan.json"

[Code]
function RunServiceSetup(Command: String): Boolean;
var
  ExitCode: Integer;
begin
  Result := Exec(ExpandConstant('{app}\Kierownik.exe'), Command, ExpandConstant('{app}'),
    SW_HIDE, ewWaitUntilTerminated, ExitCode) and (ExitCode = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
begin
  Result := '';
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{autopf}\Kierownik')) <> 0 then
  begin
    Result := 'Kierownik musi być zainstalowany w swoim folderze w Program Files.';
    Exit;
  end;
  if not FileExists(ExpandConstant('{tmp}\Kierownik.exe')) then
    ExtractTemporaryFile('Kierownik.exe');
  if not Exec(ExpandConstant('{tmp}\Kierownik.exe'), '--setup-check-runtime', ExpandConstant('{tmp}'),
    SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
    Result := 'Zainstaluj .NET Desktop Runtime 10 (x64) i ponów instalację Kierownika.'
  else if FileExists(ExpandConstant('{app}\Kierownik.exe')) and not RunServiceSetup('--setup-stop') then
    Result := 'Gdy działa poprzedni Kierownik, instalator musi zatrzymać jego usługę. Sprawdź ją w usługach Windows.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and not RunServiceSetup('--setup-install') then
    RaiseException('Windows nie uruchomił usługi Kierownik. Sprawdź dziennik instalatora i Podgląd zdarzeń.');
end;

function InitializeUninstall(): Boolean;
begin
  Result := RunServiceSetup('--setup-remove');
  if not Result then
    MsgBox('Windows nie usunął usługi Kierownik. Sprawdź ją w usługach Windows i ponów odinstalowanie.',
      mbError, MB_OK);
end;

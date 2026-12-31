#ifndef Payload
  #error Payload must name the published directory
#endif
#ifndef BuildLabel
  #error Missing release version
#endif
#ifndef AppFileVersion
  #error Missing Windows file version
#endif
#define ProductName "AETHER BETA 1.0"
#define SetupId "FC0E7A71-AE55-4A15-AC3E-A557096ED9C7"
#define PlaylistId "AETHER.Desktop.Playlist"
#define EngineFolder "AETHER-Desktop"
[Setup]
SetupArchitecture=x64
AppId={{{#SetupId}}
DefaultGroupName={#ProductName}
AppName={#ProductName}
AppPublisherURL=https://github.com/vmry/AETHER
AppSupportURL=https://github.com/vmry/AETHER/discussions
AppUpdatesURL=https://github.com/vmry/AETHER/releases
AppPublisher=AETHER contributors
VersionInfoCopyright=Copyright (c) AETHER contributors
AppVersion={#BuildLabel}
VersionInfoProductName={#ProductName}
AppVerName={#ProductName}
VersionInfoVersion={#AppFileVersion}
DefaultDirName={localappdata}\Programs\{#EngineFolder}
DisableDirPage=no
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
UninstallDisplayIcon={app}\AETHER.exe
SetupIconFile=..\art\AETHER.ico
WizardSmallImageFile=..\art\logo.png
WizardImageFile=..\art\logo.png
WizardImageStretch=yes
WizardSizePercent=112,106
DisableWelcomePage=yes
DisableReadyPage=yes
DisableStartupPrompt=yes
LanguageDetectionMethod=uilanguage
UsePreviousLanguage=no
ShowLanguageDialog=no
UsePreviousAppDir=yes
UsePreviousTasks=yes
AppMutex=Local\{#EngineFolder}-{username}
CloseApplicationsFilter=AETHER.exe
SetupLogging=no
OutputBaseFilename=AETHER-{#BuildLabel}-windows-x64
Compression=lzma2/fast
SolidCompression=yes
ChangesAssociations=yes
CloseApplications=no
RestartApplications=no
WizardStyle=modern dark windows11 hidebevels
WizardBackColor=#0b0b0e
[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
[Messages]
english.SetupWindowTitle={#ProductName}   ·   Setup
german.SetupWindowTitle={#ProductName}   ·   Installation
english.WizardSelectDir=Install {#ProductName}
german.WizardSelectDir={#ProductName} installieren
english.SelectDirDesc=A E T H E R      /      01     Location
german.SelectDirDesc=A E T H E R      /      01     Speicherort
english.SelectDirLabel3=Installation folder
german.SelectDirLabel3=Installationsordner
english.SelectDirBrowseLabel=For your Windows account, including .NET and WinUI. This beta has no Windows publisher signature. AETHER verifies signed updates.
german.SelectDirBrowseLabel=Für dein Windows-Konto, inklusive .NET und WinUI. Diese Beta hat keine Windows-Herausgebersignatur. AETHER prüft Updates kryptografisch.
english.WizardSelectTasks=Open AETHER from Windows
german.WizardSelectTasks=AETHER unter Windows öffnen
english.SelectTasksDesc=A E T H E R      /      02     Shortcuts and playlists
german.SelectTasksDesc=A E T H E R      /      02     Verknüpfungen und Playlists
english.SelectTasksLabel2={#ProductName} will appear in the Start menu. Choose any additional options. Your default player will stay the same.
german.SelectTasksLabel2={#ProductName} erscheint im Startmenü. Wähle bei Bedarf weitere Optionen aus. Dein Standardplayer bleibt unverändert.
english.WizardInstalling=Installing {#ProductName}
german.WizardInstalling={#ProductName} wird installiert
english.InstallingLabel=A E T H E R      /      03     Installation
german.InstallingLabel=A E T H E R      /      03     Installation
english.FinishedHeadingLabel={#ProductName} is ready
german.FinishedHeadingLabel={#ProductName} ist bereit
english.WizardUninstalling=Removing {#ProductName}
german.WizardUninstalling={#ProductName} entfernen
english.UninstallStatusLabel=Removing %1 and its shortcuts
german.UninstallStatusLabel=%1 und seine Verknüpfungen werden entfernt
english.ConfirmUninstall=Remove %1 and its shortcuts?%n%nYou can decide separately whether to keep your profile. Recordings and backups will be kept.
german.ConfirmUninstall=%1 und seine Verknüpfungen entfernen?%n%nÜber dein Profil entscheidest du gesondert. Aufnahmen und Sicherungen bleiben erhalten.
english.FinishedLabel=Start {#ProductName} now or open it later from the Start menu. Press F1 in the player for help.
german.FinishedLabel=Starte {#ProductName} jetzt oder öffne den Player später über das Startmenü. Mit F1 öffnest du die Hilfe.
[CustomMessages]
english.MediaMissing=AETHER requires Windows Media Foundation. On Windows N, install the Media Feature Pack in Settings under Optional features, restart Windows and try again.
german.MediaMissing=AETHER benötigt Windows Media Foundation. Installiere bei Windows N das Media Feature Pack in den Einstellungen unter „Optionale Features“. Starte Windows anschließend neu.
english.SystemMissing=Windows system components for graphics or storage are missing. Check your Windows installation, then run setup again.
german.SystemMissing=Windows-Komponenten für Grafik oder Speicherung fehlen. Prüfe deine Windows-Installation und starte das Setup erneut.
english.Checking=Verifying installed files
german.Checking=Installierte Dateien werden geprüft
english.FirstRun=First launch
german.FirstRun=Beim ersten Start
english.FirstRunHelp=Add your playlist or provider account in the player. AETHER includes no channels or subscriptions.
german.FirstRunHelp=Füge im Player deine Playlist oder dein Anbieterkonto hinzu. AETHER enthält keine Sender oder Abonnements.
english.Options=Optional
german.Options=Optional
english.ProductFolder=Choose an empty local folder or the existing {#ProductName} folder. Folders with linked destinations, profiles or other editions are not suitable.
german.ProductFolder=Wähle einen leeren lokalen Ordner oder den bisherigen Ordner von {#ProductName}. Ordner mit Umleitungen, Profilen oder anderen Editionen sind ungeeignet.
english.Resume=Finish interrupted installation
german.Resume=Unterbrochene Installation abschließen
english.Incomplete=Setup could not verify the installation. Close AETHER and run this installer again in the same folder.
german.Incomplete=Die Installation konnte nicht geprüft werden. Schließe AETHER und starte dieses Setup im selben Ordner erneut.
english.Switch=Deutsch
german.Switch=English
english.Upgrade=Update {#ProductName}
german.Upgrade={#ProductName} aktualisieren
english.Repair=Repair {#ProductName}
german.Repair={#ProductName} reparieren
english.Older=A newer version is already installed. Setup will exit.
german.Older=Eine neuere Version ist bereits installiert. Die Installation wird beendet.
english.UnknownVersion=Setup cannot verify the installed version. Your files have not been changed.
german.UnknownVersion=Die installierte Version lässt sich nicht prüfen. Deine Dateien wurden nicht geändert.
english.SwitchError=Could not reopen setup in the selected language.
german.SwitchError=Die Installation konnte in der gewählten Sprache nicht neu geöffnet werden.
english.Data=Your library, recordings and settings will be kept.
german.Data=Bibliothek, Aufnahmen und Einstellungen bleiben erhalten.
english.DeleteProfile=Also delete your local AETHER profile?%n%nThis permanently removes the library, sign-in details, guide, favourites, settings and pending restore. Recording files and separate backups will stay on this PC.%n%nChoose No to keep the profile for a future installation.
german.DeleteProfile=Auch dein lokales AETHER-Profil löschen?%n%nDamit entfernst du Bibliothek, Zugangsdaten, Programmführer, Favoriten, Einstellungen und eine ausstehende Wiederherstellung dauerhaft. Aufnahmedateien und separate Sicherungen bleiben erhalten.%n%nMit Nein behältst du das Profil für eine spätere Installation.
english.ProfileLocked=Some profile files could not be removed. Close AETHER and check the profile folder in your local app data.
german.ProfileLocked=Einige Profildateien konnten nicht entfernt werden. Schließe AETHER und prüfe den Profilordner in deinen lokalen Anwendungsdaten.
english.OpenWith=Add {#ProductName} to Open with for M3U and M3U8
german.OpenWith={#ProductName} unter „Öffnen mit“ für M3U und M3U8 eintragen
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:Options}"; Flags: unchecked
Name: "associate"; Description: "{cm:OpenWith}"; GroupDescription: "{cm:Options}"; Flags: unchecked
[Files]
#ifndef FileList
  #error Only build from the approved payload manifest
#endif
#include FileList
[UninstallDelete]
Type: dirifempty; Name: "{app}\.aether-engine-{#SetupId}"
Type: dirifempty; Name: "{app}\.aether-install-pending"
[Icons]
Name: "{group}\{#ProductName}"; Filename: "{app}\AETHER.exe"
Name: "{userdesktop}\{#ProductName}"; Filename: "{app}\AETHER.exe"; Tasks: desktopicon
[Registry]
Root: HKCU; Subkey: "Software\Classes\{#PlaylistId}"; ValueType: string; ValueData: "{#ProductName} Playlist"; Flags: uninsdeletekey; Tasks: associate
Root: HKCU; Subkey: "Software\Classes\{#PlaylistId}\DefaultIcon"; ValueType: string; ValueData: """{app}\AETHER.exe"",0"; Tasks: associate
Root: HKCU; Subkey: "Software\Classes\{#PlaylistId}\shell\open\command"; ValueType: string; ValueData: """{app}\AETHER.exe"" ""%1"""; Tasks: associate
Root: HKCU; Subkey: "Software\Classes\.m3u\OpenWithProgids"; ValueType: none; ValueName: "{#PlaylistId}"; Flags: uninsdeletevalue uninsdeletekeyifempty; Tasks: associate
Root: HKCU; Subkey: "Software\Classes\.m3u8\OpenWithProgids"; ValueType: none; ValueName: "{#PlaylistId}"; Flags: uninsdeletevalue uninsdeletekeyifempty; Tasks: associate
[Run]
Filename: "{app}\AETHER.exe"; Description: "{cm:LaunchProgram,{#ProductName}}"; Flags: nowait postinstall skipifsilent unchecked
[Code]
var
  ChangeLanguage: TNewButton;
  ProgressCaption, Edition, FirstRun, FirstRunHelp: TNewStaticText;
  Track: TBitmapImage;
  Reopening: Boolean;
  ModeCaption: String;
  OriginalHeading, OriginalBody: String;

{ Accept canonical beta and stable versions. Preserve the downgrade guard. }
function ReadRelease(Value: String; var Base: Int64; var Track, Build: Integer): Boolean;
var
  Cut, Part, N: Integer;
  Suffix, Core, WordPart: String;
begin
  Result := False;
  Track := 3;
  Build := 0;
  Cut := Pos('-', Value);
  if Cut > 0 then begin
    Suffix := Copy(Value, Cut + 1, Length(Value));
    Value := Copy(Value, 1, Cut - 1);
    Cut := Pos('.', Suffix);
    if Cut < 2 then Exit;
    case Copy(Suffix, 1, Cut - 1) of
      'beta': Track := 1;
    else
      Exit;
    end;
    Suffix := Copy(Suffix, Cut + 1, Length(Suffix));
    Build := StrToIntDef(Suffix, -1);
    if (Build < 1) or (Build > 65535) or (IntToStr(Build) <> Suffix) then Exit;
  end;
  { Require three canonical numeric components. StrToVersion also accepts
    some abbreviated versions which are ambiguous at an upgrade boundary. }
  Core := Value + '.';
  for Part := 1 to 3 do begin
    Cut := Pos('.', Core);
    if (Cut < 2) or (Cut > 6) then Exit;
    WordPart := Copy(Core, 1, Cut - 1);
    N := StrToIntDef(WordPart, -1);
    if (N < 0) or (N > 65535) or (IntToStr(N) <> WordPart) then Exit;
    Delete(Core, 1, Cut);
  end;
  if Core <> '' then Exit;
  if not StrToVersion(Value + '.0', Base) then Exit;
  Result := True;
end;

function InitializeSetup(): Boolean;
var
  Previous: String;
  A, B: Int64;
  OldTrack, NewTrack, OldBuild, NewBuild, Difference: Integer;
begin
  Result := False;
  if not FileExists(ExpandConstant('{sys}\mfplat.dll')) or
     not FileExists(ExpandConstant('{sys}\mf.dll')) or
     not FileExists(ExpandConstant('{sys}\mfreadwrite.dll')) then begin
    SuppressibleMsgBox(CustomMessage('MediaMissing'), mbError, MB_OK, IDOK);
    Exit;
  end;
  if not FileExists(ExpandConstant('{sys}\winsqlite3.dll')) or
     not FileExists(ExpandConstant('{sys}\d3d11.dll')) or
     not FileExists(ExpandConstant('{sys}\dxgi.dll')) then begin
    SuppressibleMsgBox(CustomMessage('SystemMissing'), mbError, MB_OK, IDOK);
    Exit;
  end;
  Result := True;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#SetupId}}_is1', 'DisplayVersion', Previous) then begin
    if Previous = '{#BuildLabel}' then ModeCaption := CustomMessage('Repair')
    else ModeCaption := CustomMessage('Upgrade');
    if not ReadRelease(Previous, A, OldTrack, OldBuild) or
       not ReadRelease('{#BuildLabel}', B, NewTrack, NewBuild) then begin
      SuppressibleMsgBox(CustomMessage('UnknownVersion'), mbError, MB_OK, IDOK);
      Result := False;
      Exit;
    end;
    Difference := ComparePackedVersion(A, B);
    if Difference = 0 then Difference := OldTrack - NewTrack;
    if Difference = 0 then Difference := OldBuild - NewBuild;
    if Difference > 0 then begin
      SuppressibleMsgBox(CustomMessage('Older'), mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if Reopening then begin Cancel := True; Confirm := False; end;
end;

procedure SwitchClick(Sender: TObject);
var
  Lang: String;
  Code: Integer;
begin
  if ActiveLanguage = 'english' then Lang := 'german' else Lang := 'english';
  if Pos('"', WizardForm.DirEdit.Text) <> 0 then Exit;
  Reopening := Exec(ExpandConstant('{srcexe}'), '/LANG=' + Lang + ' /DIR="' + WizardForm.DirEdit.Text + '"', '', SW_SHOWNORMAL, ewNoWait, Code);
  if Reopening then WizardForm.Close
  else MsgBox(CustomMessage('SwitchError'), mbError, MB_OK);
end;

{ Three segments echo the player's seek bar. The text remains native and
  states the step independently, including in Windows contrast themes. }
procedure SetTrack(Step: Integer);
var
  Width, I, Part: Integer;
  Bar: TRect;
begin
  if HighContrastActive then Exit;
  Width := Track.Width;
  Track.Bitmap.Width := Width;
  Track.Bitmap.Height := Track.Height;
  with Track.Bitmap.Canvas do begin
    Brush.Color := $0E0B0B;
    Bar.Left := 0;
    Bar.Top := 0;
    Bar.Right := Width;
    Bar.Bottom := Track.Height;
    FillRect(Bar);
    for I := 0 to 2 do begin
      if I < Step then Brush.Color := $54CFFF else Brush.Color := $393431;
      Part := Width div 3;
      Bar.Left := Part * I;
      Bar.Right := Part * (I + 1) - ScaleX(3);
      FillRect(Bar);
    end;
  end;
  Track.Visible := Step > 0;
  Track.Invalidate;
end;

procedure InitializeWizard();
var
  Left, Width, IntroTop: Integer;
begin
  ChangeLanguage := TNewButton.Create(WizardForm);
  ChangeLanguage.Parent := WizardForm;
  ChangeLanguage.SetBounds(ScaleX(14), WizardForm.NextButton.Top, ScaleX(92), WizardForm.NextButton.Height);
  ChangeLanguage.Caption := CustomMessage('Switch');
  ChangeLanguage.OnClick := @SwitchClick;
  Left := WizardForm.PageDescriptionLabel.Left;
  Width := WizardForm.MainPanel.ClientWidth - 2 * Left;
  WizardForm.WizardSmallBitmapImage.Visible := False;
  WizardForm.PageNameLabel.SetBounds(Left, ScaleY(27), Width, ScaleY(34));
  WizardForm.PageNameLabel.Font.Name := 'Segoe UI';
  WizardForm.PageNameLabel.Font.Size := 16;
  WizardForm.PageNameLabel.Font.Style := [fsBold];
  WizardForm.PageDescriptionLabel.SetBounds(Left, ScaleY(8), Width - ScaleX(135), ScaleY(19));
  WizardForm.PageDescriptionLabel.Font.Style := [fsBold];
  if not HighContrastActive then begin
    WizardForm.PageDescriptionLabel.StyleElements := [];
    WizardForm.PageDescriptionLabel.Color := $0E0B0B;
    WizardForm.PageDescriptionLabel.Font.Color := $54CFFF;
    Track := TBitmapImage.Create(WizardForm);
    Track.Parent := WizardForm.MainPanel;
    Track.SetBounds(Left + Width - ScaleX(104), ScaleY(16), ScaleX(108), ScaleY(3));
    Track.Anchors := [akTop, akRight];
  end;
  Edition := TNewStaticText.Create(WizardForm);
  Edition.Parent := WizardForm.SelectDirPage;
  Edition.Caption := 'Windows x64     /     {#BuildLabel}     /     Every channel. One place.';
  Edition.Left := WizardForm.DirEdit.Left;
  WizardForm.SelectDirBitmapImage.Visible := False;
  WizardForm.SelectDirLabel.Left := WizardForm.DirEdit.Left;
  WizardForm.SelectDirLabel.Font.Style := [fsBold];
  IntroTop := WizardForm.SelectDirLabel.Top + ScaleY(6);
  WizardForm.SelectDirBrowseLabel.Top := IntroTop;
  WizardForm.SelectDirBrowseLabel.Height := ScaleY(53);
  WizardForm.SelectDirLabel.Top := IntroTop + ScaleY(69);
  WizardForm.DirEdit.Top := WizardForm.SelectDirLabel.Top + ScaleY(24);
  WizardForm.DirBrowseButton.Top := WizardForm.DirEdit.Top - ScaleY(1);
  Edition.Top := WizardForm.DiskSpaceLabel.Top - ScaleY(21);
  Edition.Anchors := [akLeft, akBottom];
  FirstRun := TNewStaticText.Create(WizardForm);
  FirstRun.Parent := WizardForm.SelectTasksPage;
  FirstRun.Caption := CustomMessage('FirstRun');
  FirstRun.Font.Style := [fsBold];
  FirstRun.Left := WizardForm.TasksList.Left;
  FirstRun.Top := WizardForm.SelectTasksPage.ClientHeight - ScaleY(61);
  FirstRun.Anchors := [akLeft, akBottom];
  FirstRunHelp := TNewStaticText.Create(WizardForm);
  FirstRunHelp.Parent := WizardForm.SelectTasksPage;
  FirstRunHelp.AutoSize := False;
  FirstRunHelp.WordWrap := True;
  FirstRunHelp.SetBounds(FirstRun.Left, FirstRun.Top + ScaleY(20), WizardForm.TasksList.Width, ScaleY(41));
  FirstRunHelp.Caption := CustomMessage('FirstRunHelp');
  FirstRunHelp.Anchors := [akLeft, akBottom, akRight];
  WizardForm.TasksList.Height := FirstRun.Top - WizardForm.TasksList.Top - ScaleY(9);
  if not HighContrastActive then begin
    FirstRun.StyleElements := [];
    FirstRun.Color := $0E0B0B;
    FirstRun.Font.Color := $54CFFF;
    FirstRunHelp.StyleElements := [];
    FirstRunHelp.Color := $0E0B0B;
    FirstRunHelp.Font.Color := $C8C0BF;
    Edition.StyleElements := [];
    Edition.Color := $0E0B0B;
    Edition.Font.Color := $C8C0BF;
  end;
  WizardForm.FilenameLabel.Visible := False;
  ProgressCaption := TNewStaticText.Create(WizardForm);
  ProgressCaption.Parent := WizardForm.InstallingPage;
  ProgressCaption.AutoSize := False;
  ProgressCaption.SetBounds(WizardForm.FilenameLabel.Left, WizardForm.FilenameLabel.Top,
    WizardForm.FilenameLabel.Width, WizardForm.FilenameLabel.Height);
  WizardForm.WizardBitmapImage2.Visible := False;
  WizardForm.FinishedHeadingLabel.Left := ScaleX(28);
  WizardForm.FinishedHeadingLabel.Width := WizardForm.FinishedPage.ClientWidth - ScaleX(56);
  WizardForm.FinishedHeadingLabel.Font.Name := 'Segoe UI';
  WizardForm.FinishedHeadingLabel.Font.Size := 16;
  WizardForm.FinishedHeadingLabel.Font.Style := [fsBold];
  WizardForm.FinishedLabel.Left := WizardForm.FinishedHeadingLabel.Left;
  WizardForm.FinishedLabel.Width := WizardForm.FinishedHeadingLabel.Width;
  WizardForm.RunList.Left := WizardForm.FinishedHeadingLabel.Left;
  WizardForm.RunList.Width := WizardForm.FinishedHeadingLabel.Width;
  OriginalHeading := SetupMessage(msgWizardSelectDir);
  OriginalBody := SetupMessage(msgSelectDirBrowseLabel);
end;

procedure InitializeUninstallProgressForm();
begin
  UninstallProgressForm.PageNameLabel.Font.Name := 'Segoe UI';
  UninstallProgressForm.PageNameLabel.Font.Size := 13;
  UninstallProgressForm.PageNameLabel.Font.Style := [fsBold];
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  if MaxProgress > 0 then
    ProgressCaption.Caption := IntToStr(Round(100.0 * CurProgress / MaxProgress)) + ' %';
  ProgressCaption.Visible := MaxProgress > 0;
end;

function PendingSetup(): String;
begin
  Result := ExpandConstant('{app}\.aether-install-pending');
end;

function ProfileFileAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function DriveType(Root: String): Cardinal;
  external 'GetDriveTypeW@kernel32.dll stdcall';

{ No path lookup through a junction, a mapped share or an existing profile.
  New directories can be absent, but inaccessible components are not empty. }
function LocalProductPath(Folder: String): Boolean;
var
  Path, Node, Remaining: String;
  Cut: Integer;
  Attributes, Failure, Drive: Cardinal;
begin
  Result := False;
  Path := RemoveBackslashUnlessRoot(Folder);
  if (Length(Path) <= 3) or (Copy(Path, 2, 2) <> ':\') or
     (Pos(':', Copy(Path, 3, Length(Path))) <> 0) or (Pos('/', Path) <> 0) then Exit;
  Drive := DriveType(Copy(Path, 1, 3));
  if (Drive <> 2) and (Drive <> 3) then Exit;
  Remaining := Copy(Path, 4, Length(Path)) + '\';
  Path := Copy(Path, 1, 3);
  while Remaining <> '' do begin
    Cut := Pos('\', Remaining);
    if Cut = 0 then Exit;
    Node := Copy(Remaining, 1, Cut - 1);
    Delete(Remaining, 1, Cut);
    if (Node = '') or (Node <> Trim(Node)) or (Copy(Node, Length(Node), 1) = '.') then Exit;
    Path := AddBackslash(Path) + Node;
    if (Pos(Uppercase(ExpandConstant('{localappdata}\AETHER-')), Uppercase(Path)) = 1) or
       (CompareText(Path, ExpandConstant('{localappdata}\AETHER')) = 0) then Exit;
    Attributes := ProfileFileAttributes(Path);
    if Attributes = $FFFFFFFF then begin
      Failure := DLLGetLastError;
      if (Failure <> 2) and (Failure <> 3) then Exit;
    end else if ((Attributes and $400) <> 0) or ((Attributes and $10) = 0) then Exit;
    if (Remaining <> '') and (Attributes <> $FFFFFFFF) then begin
      if FileExists(AddBackslash(Path) + 'portable.flag') or FileExists(AddBackslash(Path) + 'AETHER.exe') or
         DirExists(AddBackslash(Path) + '.aether-design-12') or
         DirExists(AddBackslash(Path) + '.aether-design-14') then Exit;
    end;
  end;
  Result := True;
end;

function UnlinkedProductTree(Folder: String; Level: Integer): Boolean;
var
  Rec: TFindRec;
begin
  Result := False;
  if Level > 16 then Exit;
  if not FindFirst(AddBackslash(Folder) + '*', Rec) then Exit;
  try
    repeat
      if (Rec.Name <> '.') and (Rec.Name <> '..') then begin
        if (Rec.Attributes and $400) <> 0 then Exit;
        if (Rec.Attributes and $10) <> 0 then
          if not UnlinkedProductTree(AddBackslash(Folder) + Rec.Name, Level + 1) then Exit;
      end;
    until not FindNext(Rec);
    Result := True;
  finally
    FindClose(Rec);
  end;
end;

function SafeProfileFolder(Folder: String): Boolean;
var
  Path: String;
  Attributes: Cardinal;
begin
  Result := False;
  Path := RemoveBackslashUnlessRoot(Folder);
  if Copy(Path, 2, 2) <> ':\' then Exit;
  while Length(Path) > 3 do begin
    Attributes := ProfileFileAttributes(Path);
    if (Attributes = $FFFFFFFF) or ((Attributes and $400) <> 0) then Exit;
    Path := ExtractFileDir(Path);
  end;
  Result := True;
end;

procedure RemoveOwned(Folder, Name: String; var Failed: Boolean);
var
  Path: String;
begin
  Path := Folder + Name;
  if not FileExists(Path) then Exit;
  if ((ProfileFileAttributes(Path) and $400) <> 0) or not DeleteFile(Path) then
    Failed := True;
end;

procedure EraseLocalLibrary(Folder: String);
var
  Failed: Boolean;
begin
  if not SafeProfileFolder(Folder) or CheckForMutexes(ExpandConstant('Local\{#EngineFolder}-{username}')) then begin
    SuppressibleMsgBox(CustomMessage('ProfileLocked'), mbError, MB_OK, IDOK);
    Exit;
  end;
  Failed := False;
  RemoveOwned(Folder, 'library.db', Failed);
  if not Failed then begin
    RemoveOwned(Folder, 'library.db-wal', Failed);
    RemoveOwned(Folder, 'library.db-shm', Failed);
    RemoveOwned(Folder, 'library.db-journal', Failed);
    RemoveOwned(Folder, 'library.db.previous', Failed);
    RemoveOwned(Folder, 'restore.ready', Failed);
    RemoveOwned(Folder, 'session.state', Failed);
    RemoveOwned(Folder, 'window.json', Failed);
    RemoveOwned(Folder, 'window.json.tmp', Failed);
    RemoveOwned(Folder, 'restore.tmp', Failed);
  end;
  if Failed then SuppressibleMsgBox(CustomMessage('ProfileLocked'), mbError, MB_OK, IDOK)
  else RemoveDir(RemoveBackslashUnlessRoot(Folder));
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Folder: String;
begin
  { A silent uninstall always preserves the profile. Never recurse here.
    Recordings and backups can live inside this folder by user choice. }
  if (Step <> usPostUninstall) or UninstallSilent then Exit;
  Folder := ExpandConstant('{localappdata}\{#EngineFolder}\Profile\');
  if not SafeProfileFolder(Folder) or not FileExists(Folder + 'library.db') then Exit;
  if SuppressibleMsgBox(CustomMessage('DeleteProfile'), mbConfirmation,
     MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then Exit;
  EraseLocalLibrary(Folder);
end;


procedure CurPageChanged(CurPageID: Integer);
var
  Interrupted: Boolean;
begin
  ChangeLanguage.Visible := CurPageID = wpSelectDir;
  case CurPageID of
    wpSelectDir: SetTrack(1);
    wpSelectTasks: begin
      SetTrack(2);
      WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
    end;
    wpInstalling: SetTrack(3);
  else
    SetTrack(0);
  end;
  if CurPageID <> wpSelectDir then Exit;
  WizardForm.PageNameLabel.Caption := OriginalHeading;
  WizardForm.SelectDirBrowseLabel.Caption := OriginalBody;
  { Before the directory page is accepted, only the edit field has a path. }
  Interrupted := False;
    if LocalProductPath(WizardForm.DirEdit.Text) then Interrupted := DirExists(AddBackslash(WizardForm.DirEdit.Text) + '.aether-install-pending');
  if Interrupted or (ModeCaption <> '') then begin
    if Interrupted then WizardForm.PageNameLabel.Caption := CustomMessage('Resume')
    else WizardForm.PageNameLabel.Caption := ModeCaption;
    WizardForm.SelectDirBrowseLabel.Caption := CustomMessage('Data');
  end;
end;


function EmptyOrProduct(Folder: String): Boolean;
var
  Rec: TFindRec;
begin
  Result := True;
  if not DirExists(Folder) then Exit;
  if DirExists(AddBackslash(Folder) + '.aether-engine-{#SetupId}') then begin
    Result := UnlinkedProductTree(Folder, 0);
    Exit;
  end;
  if FindFirst(AddBackslash(Folder) + '*', Rec) then begin
    try
      repeat
        if (Rec.Name <> '.') and (Rec.Name <> '..') then begin
          Result := False;
          Exit;
        end;
      until not FindNext(Rec);
    finally
      FindClose(Rec);
    end;
  end else Result := False;
end;
function CanInstall(Folder: String): Boolean;
var
  Prefix, Installed: String;
begin
  Result := False;
  if not LocalProductPath(Folder) then Exit;
  Prefix := AddBackslash(Folder);
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#SetupId}}_is1', 'InstallLocation', Installed) and
     (Installed <> '') and (CompareText(Prefix, AddBackslash(Installed)) <> 0) then Exit;
  Result := not FileExists(Prefix + 'portable.flag') and
            not DirExists(Prefix + 'Profile') and
            not FileExists(Prefix + 'library.db') and EmptyOrProduct(Folder);
end;

function FolderWarning(): String;
begin
  Result := CustomMessage('ProductFolder');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and not CanInstall(WizardForm.DirEdit.Text) then begin
    SuppressibleMsgBox(FolderWarning(), mbError, MB_OK, IDOK);
    Result := False;
  end;
end;


function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CanInstall(ExpandConstant('{app}')) then Result := FolderWarning();
end;

procedure VerifyInstalled(Name, Digest: String);
var
  Target: String;
begin
  Target := ExpandConstant('{app}\') + Name;
  if not FileExists(Target) or (CompareText(GetSHA256OfFile(Target), Digest) <> 0) then
    RaiseException(CustomMessage('Incomplete'));
end;


procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then begin
    if not CanInstall(ExpandConstant('{app}')) then RaiseException(FolderWarning());
    if not ForceDirectories(ExpandConstant('{app}\.aether-engine-{#SetupId}')) then RaiseException(CustomMessage('Incomplete'));
    if not ForceDirectories(PendingSetup()) then RaiseException(CustomMessage('Incomplete'));
  end;
  if CurStep = ssPostInstall then begin
    ProgressCaption.Caption := CustomMessage('Checking');
    #include FileList + ".verify"
    if not RemoveDir(PendingSetup()) then RaiseException(CustomMessage('Incomplete'));
  end;
end;

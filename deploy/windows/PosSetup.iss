; Store installer (Tugas 18c). Build with deploy\windows\build-installer.ps1 (self-contained win-x64 publish + ISCC).
;
; Two setup types:
;   server - "PC Server": Node Service (Windows service) + cashier app. Wizard: MySQL connection, node code, HQ URL,
;            sync token; tested with "Pos.NodeService configure --test-only" before going on; then configure (settings in
;            %ProgramData%\PosNodeService\config, token with DPAPI), init-from-hq, service + firewall (install-service.ps1).
;   kasir  - "PC Kasir": cashier app only. Wizard: address of the PC Server (empty = search the LAN on first start).
; Upgrade: same AppId; the service is stopped before files are replaced and started again (database migrations run
; when it starts); %ProgramData% (settings, keys, device credential, backups, logs) is never touched or removed.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\..\artifacts\publish"
#endif

[Setup]
AppId={{6C1E2B57-3F5D-4C2A-9A0E-7D4B1F8E2C11}
AppName=POS Toko
AppVersion={#AppVersion}
AppPublisher=POS Multi-Cabang
DefaultDirName={autopf}\PosToko
DefaultGroupName=POS Toko
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
UsePreviousSetupType=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputBaseFilename=PosTokoSetup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
; Inno Setup has no official Indonesian translation: standard texts stay English, every POS page is Indonesian.
Name: "en"; MessagesFile: "compiler:Default.isl"

[Types]
Name: "server"; Description: "PC Server (Node Service + aplikasi kasir)"
Name: "kasir"; Description: "PC Kasir (aplikasi kasir saja)"

[Components]
Name: "node"; Description: "Node Service (layanan Windows, database toko, sinkron ke pusat)"; Types: server; Flags: fixed
Name: "desktop"; Description: "Aplikasi kasir"; Types: server kasir; Flags: fixed

[Files]
; Program files only: settings, keys and data live in %ProgramData% and survive upgrades.
Source: "{#PublishDir}\node\*"; DestDir: "{app}\NodeService"; Components: node; Excludes: "appsettings.Local.json"; Flags: recursesubdirs ignoreversion
Source: "install-service.ps1"; DestDir: "{app}\NodeService\deploy"; Components: node; Flags: ignoreversion
Source: "uninstall-service.ps1"; DestDir: "{app}\NodeService\deploy"; Components: node; Flags: ignoreversion
Source: "{#PublishDir}\desktop\*"; DestDir: "{app}\Kasir"; Components: desktop; Flags: recursesubdirs ignoreversion
; The same Node Service files, extracted to {tmp} during the wizard to test the connection before installing.
Source: "{#PublishDir}\node\*"; DestDir: "{tmp}\nodecheck"; Excludes: "appsettings.Local.json"; Flags: dontcopy recursesubdirs

[Icons]
Name: "{autoprograms}\POS Kasir"; Filename: "{app}\Kasir\Pos.Desktop.exe"
Name: "{autodesktop}\POS Kasir"; Filename: "{app}\Kasir\Pos.Desktop.exe"

[Run]
Filename: "{app}\Kasir\Pos.Desktop.exe"; Description: "Buka aplikasi kasir (Aktivasi Perangkat)"; Flags: postinstall nowait skipifsilent

[UninstallRun]
; Removes the service and its firewall rules; %ProgramData% (data, keys, backups) is kept on purpose.
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\NodeService\deploy\uninstall-service.ps1"""; Components: node; Flags: runhidden waituntilterminated; RunOnceId: "RemovePosNodeService"

[Code]
const
  ServiceName = 'PosNodeService';

var
  MySqlPage: TInputQueryWizardPage;
  NodePage: TInputQueryWizardPage;
  KasirPage: TInputQueryWizardPage;
  ServerConfigured: Boolean;

function ProgramDataDir(): String;
begin
  Result := ExpandConstant('{commonappdata}');
end;

function NodeSettingsFile(): String;
begin
  Result := ProgramDataDir() + '\PosNodeService\config\appsettings.Local.json';
end;

function DesktopSettingsFile(): String;
begin
  Result := ProgramDataDir() + '\PosDesktop\settings.json';
end;

{ An existing PC Server (upgrade or reinstall): its settings are kept and the server pages are skipped. }
function IsServerConfigured(): Boolean;
begin
  Result := FileExists(NodeSettingsFile());
end;

function JsonStr(Value: String): String;
begin
  Result := Value;
  StringChangeEx(Result, '\', '\\', True);
  StringChangeEx(Result, '"', '\"', True);
  Result := '"' + Result + '"';
end;

function InputJson(): String;
begin
  Result := '{' +
    '"mysql_host":' + JsonStr(MySqlPage.Values[0]) + ',' +
    '"mysql_port":' + IntToStr(StrToIntDef(MySqlPage.Values[1], 0)) + ',' +
    '"mysql_user":' + JsonStr(MySqlPage.Values[2]) + ',' +
    '"mysql_password":' + JsonStr(MySqlPage.Values[3]) + ',' +
    '"database":' + JsonStr(MySqlPage.Values[4]) + ',' +
    '"node_code":' + JsonStr(NodePage.Values[0]) + ',' +
    '"hq_url":' + JsonStr(NodePage.Values[1]) + ',' +
    '"sync_token":' + JsonStr(NodePage.Values[2]) + ',' +
    '"mysql_service":' + JsonStr(MySqlPage.Values[5]) + '}';
end;

{ Runs "Pos.NodeService configure" with the wizard's values; the result file has ERROR:/WARNING: lines or OK. }
function RunConfigure(Exe: String; TestOnly: Boolean; var Output: String): Boolean;
var
  InputFile, ResultFile, Params: String;
  Code: Integer;
  Lines: AnsiString;
begin
  InputFile := ExpandConstant('{tmp}\install-input.json');
  ResultFile := ExpandConstant('{tmp}\install-result.txt');
  SaveStringToFile(InputFile, InputJson(), False);
  DeleteFile(ResultFile);
  Params := 'configure --input "' + InputFile + '" --result "' + ResultFile + '"';
  if TestOnly then
    Params := Params + ' --test-only';
  Result := Exec(Exe, Params, ExtractFileDir(Exe), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  if LoadStringFromFile(ResultFile, Lines) then
    Output := String(Lines)
  else
    Output := 'Node Service tidak bisa dijalankan (kode ' + IntToStr(Code) + ').';
  DeleteFile(InputFile);                                  { holds the MySQL password and the token }
end;

procedure InitializeWizard();
begin
  ServerConfigured := IsServerConfigured();

  MySqlPage := CreateInputQueryPage(wpSelectComponents, 'Database MySQL',
    'Koneksi ke MySQL 8.4 di PC ini (lihat docs/install-store.md).',
    'Gunakan user aplikasi (bukan root) dan database utf8mb4 yang sudah dibuat.');
  MySqlPage.Add('Alamat MySQL:', False);
  MySqlPage.Add('Port:', False);
  MySqlPage.Add('User aplikasi:', False);
  MySqlPage.Add('Password:', True);
  MySqlPage.Add('Nama database:', False);
  MySqlPage.Add('Nama layanan MySQL (Windows):', False);
  MySqlPage.Values[0] := 'localhost';
  MySqlPage.Values[1] := '3306';
  MySqlPage.Values[2] := 'pos_app';
  MySqlPage.Values[4] := 'pos_toko';
  MySqlPage.Values[5] := 'MySQL84';

  NodePage := CreateInputQueryPage(MySqlPage.ID, 'Toko dan Pusat',
    'Kode node dan sambungan ke pusat (dari admin pusat: Toko & Gudang).',
    'Tombol Berikutnya menguji koneksi MySQL dan pusat sebelum melanjutkan.');
  NodePage.Add('Kode node (misalnya TK01):', False);
  NodePage.Add('URL pusat (misalnya https://pusat.contoh.com):', False);
  NodePage.Add('Token sinkron (pos_...):', True);

  KasirPage := CreateInputQueryPage(wpSelectComponents, 'Server Toko',
    'Alamat PC Server di jaringan toko.',
    'Isi alamat PC Server (misalnya 192.168.1.10), atau kosongkan untuk mencari otomatis saat aplikasi kasir pertama dibuka.');
  KasirPage.Add('Alamat PC Server:', False);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (PageID = MySqlPage.ID) or (PageID = NodePage.ID) then
    Result := (not WizardIsComponentSelected('node')) or ServerConfigured;
  if PageID = KasirPage.ID then
    Result := WizardIsComponentSelected('node') or FileExists(DesktopSettingsFile());
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Output: String;
begin
  Result := True;
  if CurPageID = NodePage.ID then
  begin
    WizardForm.NextButton.Enabled := False;
    try
      ExtractTemporaryFiles('{tmp}\nodecheck\*');
      if not RunConfigure(ExpandConstant('{tmp}\nodecheck\Pos.NodeService.exe'), True, Output) then
      begin
        MsgBox('Pengaturan belum benar:' + #13#10#13#10 + Output, mbError, MB_OK);
        Result := False;
      end
      else if Pos('WARNING:', Output) > 0 then
        Result := MsgBox('Pemeriksaan selesai dengan peringatan:' + #13#10#13#10 + Output + #13#10#13#10 + 'Lanjutkan?',
          mbConfirmation, MB_YESNO) = IDYES;
    finally
      WizardForm.NextButton.Enabled := True;
    end;
  end;
end;

{ The MySQL service name: asked on the first install; later install-service.ps1 reads it from the saved settings. }
{ Upgrade: stop the running service so its files can be replaced. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if WizardIsComponentSelected('node') then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop ' + ServiceName, '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(3000);
  end;
end;

function ServerUrl(): String;
var
  Address: String;
begin
  if WizardIsComponentSelected('node') then
  begin
    Result := 'http://localhost:5080';
    exit;
  end;
  Address := Trim(KasirPage.Values[0]);
  if (Address <> '') and (Pos('://', Address) = 0) then
  begin
    Address := 'http://' + Address;
    if Pos(':', Copy(Address, 8, Length(Address))) = 0 then
      Address := Address + ':5080';
  end;
  Result := Address;
end;

{ The cashier app's settings: written once (an upgrade keeps printer, width and address). }
procedure WriteDesktopSettings();
begin
  if FileExists(DesktopSettingsFile()) then
    exit;
  ForceDirectories(ExtractFileDir(DesktopSettingsFile()));
  SaveStringToFile(DesktopSettingsFile(),
    '{' + #13#10 +
    '  "node_service_url": ' + JsonStr(ServerUrl()) + ',' + #13#10 +
    '  "printer_name": "",' + #13#10 +
    '  "receipt_width": 48' + #13#10 +
    '}' + #13#10, False);
end;

procedure InstallService();
var
  Code: Integer;
  MySqlService: String;
begin
  MySqlService := '';
  if not ServerConfigured then
    MySqlService := Trim(MySqlPage.Values[5]);
  WizardForm.StatusLabel.Caption := 'Memasang layanan PosNodeService dan aturan firewall...';
  if not Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\NodeService\deploy\install-service.ps1') +
      '" -InstallDir "' + ExpandConstant('{app}\NodeService') + '" -MySqlService "' + MySqlService + '"', '', SW_HIDE,
      ewWaitUntilTerminated, Code) or (Code <> 0) then
    MsgBox('Layanan PosNodeService gagal dipasang (kode ' + IntToStr(Code) + '). Jalankan install-service.ps1 sebagai administrator; lihat log di ' +
      ProgramDataDir() + '\PosNodeService\logs.', mbError, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Output: String;
  Code: Integer;
  Exe: String;
begin
  if CurStep <> ssPostInstall then
    exit;
  WriteDesktopSettings();
  if not WizardIsComponentSelected('node') then
    exit;

  Exe := ExpandConstant('{app}\NodeService\Pos.NodeService.exe');
  if not ServerConfigured then
  begin
    WizardForm.StatusLabel.Caption := 'Menyimpan pengaturan Node Service...';
    if not RunConfigure(Exe, False, Output) then
    begin
      MsgBox('Pengaturan Node Service gagal disimpan:' + #13#10#13#10 + Output, mbError, MB_OK);
      exit;
    end;
    WizardForm.StatusLabel.Caption := 'Mengisi database dari pusat (init-from-hq)...';
    if not Exec(Exe, 'init-from-hq', ExtractFileDir(Exe), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      MsgBox('Database toko belum diisi dari pusat (init-from-hq, kode ' + IntToStr(Code) + ').' + #13#10 +
        'Bila database ini hasil restore/sudah berisi data, abaikan. Bila belum, pastikan internet tersambung lalu jalankan ' +
        '"Pos.NodeService.exe init-from-hq" sebagai administrator. Log: ' + ProgramDataDir() + '\PosNodeService\logs',
        mbInformation, MB_OK);
  end;
  InstallService();
end;

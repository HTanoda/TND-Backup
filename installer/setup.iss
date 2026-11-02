; -- setup.iss --
; TND Backup インストーラー (Inno Setup 7)
;
; 確定方針 (再提案しないこと。詳細は inno-setup-packaging スキル参照):
;   - AppId は下の 1 個の GUID で固定。以後絶対に変更しない (変更すると旧版が孤立し二重インストールになる)。
;   - インストーラー本体 (EXE) は既定の 32-bit のまま (SetupArchitecture は設定しない)。
;     ArchitecturesAllowed / ArchitecturesInstallIn64BitMode で x64 互換機のみインストール対象にする。
;   - Inno Setup の商用ライセンスは購入しない (license.txt 上で商用利用も許諾されている)。
;   - [Code] セクションは書かない。
;
; ビルド (サポートされているのはこちらのみ): powershell -File installer\build.ps1
;   Directory.Build.props の <Version> を唯一の正として読み取り、
;   ISCC に /DMyAppVersion=<version> を渡して呼び出す (publish → ISCC → 生成物確認まで一括)。
;
; ISCC 単独実行 (バージョン未指定) は開発時の構文確認用。MyAppVersion が
; コマンドラインで渡されなかった場合は "0.0.0-dev" にフォールバックし、
; 見た目にも開発ビルドだと分かるようにする。dist\publish が無いと [Files] で止まる。

#define MyAppName       "TND Backup"
#define MyAppSlug       "TNDBackup"
#ifndef MyAppVersion
  #define MyAppVersion  "0.0.0-dev"
#endif
#define MyAppPublisher  "HIROKI TANODA (TND)"
#define MyAppCopyright  "Copyright (c) 2026 HIROKI TANODA (TND). All rights reserved."
#define MyAppExeName    "TNDBackup.exe"
#define MyAppIcoFile    "..\src\TNDBackup.App\Assets\app.ico"

[Setup]
; アプリの GUID (src\TNDBackup.App\Services\AppIdentity.cs の AppIdentity.Guid、2026-11-01 にアプリの骨組みで 1 度だけ採番)。
; 画面と画面なしの実行の錠の名前 (下の AppMutex) と同じ値。以後変更しないこと。
AppId={{2455A3C7-AF68-42B1-92B5-1786BEB6AD21}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright={#MyAppCopyright}
; 利用者権限でのインストール (管理者権限不要)。%LOCALAPPDATA%\Programs\TND Backup に入る。
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
OutputDir=..\dist
OutputBaseFilename={#MyAppSlug}-Setup-{#MyAppVersion}
SetupIconFile={#MyAppIcoFile}
UninstallDisplayIcon={app}\{#MyAppExeName}
; アプリが動いているならインストール / アンインストールを止めて「終了してから続行」を出す。
; 1 つ目は画面の単独起動の錠 (src\TNDBackup.App\Services\SingleInstance.cs の MutexName)、
; 2 つ目は予約などの画面なしの実行 (--run / --dry-run) の錠 (HeadlessLock.cs の MutexName)。
; 実行中の exe を差し替えないため両方を見る。値は 2 つのファイルの名前と完全に一致させること
; (あちらは AppIdentity.Guid から組み立てるので、ここには実値を書く。AppId と同じ GUID・波括弧なし)。
AppMutex=Local\TNDBackup.SingleInstance.2455A3C7-AF68-42B1-92B5-1786BEB6AD21,Local\TNDBackup.Headless.2455A3C7-AF68-42B1-92B5-1786BEB6AD21
Compression=lzma2
SolidCompression=yes
; x64 (および x64 互換の Arm64) Windows のみインストール対象。x64 は非推奨表記のため x64compatible を使う。
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
; Windows 10 1809 (ビルド 17763) 未満では Windows App SDK が動かないため、インストーラーの時点で断る。
MinVersion=10.0.17763
DisableProgramGroupPage=yes
WizardStyle=modern

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; dotnet publish (Release, win-x64, self-contained) の出力一式をそのまま同梱する
; (TNDBackup.exe、TNDBackup.pri、Windows App SDK と .NET のランタイム、Assets\app.ico)。
; 開発用の TNDBackup.Cli.exe は publish 出力に入らない (build.ps1 で確かめる)。
Source: "..\dist\publish\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
; ライセンスの表示 (MIT の本体と、同梱した第三者のソフトウェアのライセンス)。バイナリの再配布にはこの表示が要る。
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\app.ico"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\app.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

; アンインストール時に保存先 (複製と退避) と %LOCALAPPDATA%\TND\TNDBackup (設定・状態・ログ) は消さない。
; 入れ直したときに同じ設定で続けられ、保存先の複製から復元できるようにするため。
; 既定の Inno Setup の挙動どおり {app} 配下の [Files] だけを削除するので、
; [UninstallDelete] セクションは意図的に置かない。

[UninstallRun]
; ファイルを消す前に、同梱の exe 自身に後片付けをさせる。どちらも失敗してもアンインストールは止めない (終了コード 0)。
; 1. 予約 (タスク スケジューラの「TND Backup (<利用者名>)」。アンインストールする利用者の分だけ) を解除する。
Filename: "{app}\{#MyAppExeName}"; Parameters: "--unregister-task"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "UnregisterTask"
; 2. 通知の登録 (HKCU の AppUserModelId と COM の登録) を消す。
Filename: "{app}\{#MyAppExeName}"; Parameters: "--unregister-notifications"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "UnregisterNotifications"

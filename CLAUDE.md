# TND Backup

Windows 用のバックアップツール (Windows のファイル履歴の置き換え)。robocopy によるミラー複製と、上書き・削除される前の旧版の退避を行う。
このリポジトリは公開 (GitHub、MIT) 前提で、共通の開発ガイドは作者の個人設定 (`~/.claude/CLAUDE.md`) から自動で読み込まれる。本ファイルだけで読めるようにしてあり、作者の環境固有のパスや値は書かない。

## プロジェクト固有メモ

- プロジェクト名: TND Backup
- 想定利用者: 作者本人、同僚、不特定の公開利用者 (GitHub で配布)
- 設置先 PC / 共有フォルダ: 利用者の PC (x64 Windows)。保存先は利用者が選ぶ外付けドライブ・NAS など
- 採用ランタイム: .NET 10 self-contained (win-x64)。コピーの実体は Windows 標準の `robocopy.exe`
- 採用 UI 形態: WinUI 3 (Windows App SDK 2.6.4、unpackaged、self-contained) の `TNDBackup.exe` 1 本。引数なしで画面 (状態・設定・復元)、`--run` / `--dry-run` / `--unregister-task` / `--unregister-notifications` は画面を出さずに処理する (予約はこの exe の `--run` を呼ぶ)。`TNDBackup.Cli` は開発用のコンソールで、配布物に入れない
- 採用 DB / データ保存方式: DB なし。`%LOCALAPPDATA%\TND\TNDBackup\` の JSON (`settings.json` / `state.json`)
- 配布方式: Inno Setup 7 のインストーラー `TNDBackup-Setup-<版>.exe` (`installer\setup.iss`、利用者権限、既定のインストール先 `%LOCALAPPDATA%\Programs\TND Backup`、AppId = `AppIdentity.Guid` で以後変更しない) を GitHub Releases (`https://github.com/HTanoda/TND-Backup`) に置く。コード署名はしない

## このプロジェクト固有の追加ルール

- **製作者表記**: `Copyright (c) <年> HIROKI TANODA (TND). All rights reserved.`。版数・製作者の唯一の正は `Directory.Build.props`。ライセンスは MIT (`LICENSE`)。
- **実行時にネットワークへ出ない**。NuGet はテスト基盤と、計画 2 の WinUI 3 まわり以外に増やさない。
- **日本語ファイル名を作らない**。ドキュメントと UI 文言は日本語、識別子は英語。
- **利用者にスタックトレースを見せない**。日本語の 1 行 (原因と次の行動) を出し、詳細は `logs\app-YYYYMMDD.log` にだけ書く。ログに個人情報・パスワード・ファイルの内容を出さない (ファイル名は可)。
- **安全性の不変条件** (設計書 §7): 削除・上書きしてよいのは、目印 (`.tndbackup\marker.json`) が一致した保存先の自分の PC 名フォルダーの中だけ。元フォルダーへは書かない。元が「無い / 見に行けない / 空」のときミラーを変更しない。存在確認の false を「無い」と読まない (例外の種類で判定し、分類できないものは到達不能として上に出す)。
- **「〜しました」と画面・ログに出すのは、効果を確かめたときだけ**。確かめられないときは「要求しました (確認できず)」と書き分ける。
- **日付フォルダー名とログファイル名は `CultureInfo.InvariantCulture` で整形する** (和暦の PC 対策)。日付は実行開始時に 1 回だけ決める (23:59 開始でも退避が割れない)。
- **`git commit` / `git push` は明示の指示があったときだけ**。`main` へは直接コミットしない。
- UI を作る・レビューするときは `apple-design` スキルを参照する。ただしオフライン制約が優先で、外部フォントや CDN は使わない。

## ビルド・テスト・publish

```
dotnet build TNDBackup.sln -c Debug
dotnet test tests/TNDBackup.Core.Tests -c Debug
dotnet test tests/TNDBackup.Core.Tests -c Debug --filter "Category=Integration"
dotnet run --project src/TNDBackup.Cli -- --dry-run --data-root %TEMP%\tndb-manual
powershell -File installer\build.ps1
```

- ビルドは `-p:Platform=x64` 付きと指定なしの両方で 0 警告を保つ。
- テストは現在 792 件合格 (統合 29 件を含む、2026-11-02 の修正波 C Part 2b の後の実測)。統合テストは実 `robocopy.exe` を使う (`[Trait("Category","Integration")]`)。
- 配布物のビルドは `powershell -File installer\build.ps1` だけ (`Directory.Build.props` の `Version` を読み、`dotnet publish src\TNDBackup.App -c Release -r win-x64 --self-contained -p:Platform=x64 -o dist\publish` → 必要なファイル (`TNDBackup.exe` / `TNDBackup.pri` / `Assets\app.ico` と、self-contained の印の `coreclr.dll` / `Microsoft.UI.Xaml.dll` / `Microsoft.WindowsAppRuntime.dll`) があり `TNDBackup.Cli` が無いことを確かめる → ISCC → `dist\TNDBackup-Setup-<版>.exe`)。**`PublishTrimmed` を使わない** (予約の COM を `dynamic` で呼んでいるため trimming で壊れる)。
- **Windows App SDK は 2.6.4 以上を保つ。** 2.5.1 以前の self-contained では `Microsoft.WindowsAppRuntime.Insights.Resource.dll` が publish に入らず通知の登録が 0x8007007E で失敗した (microsoft/WindowsAppSDK #6071 / #6774)。2.6.4 では同じ条件で成功する (2026-11-02 に 2.5.1 と並べて実機で確認)。以前はランタイムから抜き出した DLL を `Vendor\` に同梱して回避していたが、再配布の根拠が曖昧だったので外した。版を上げるときは、この DLL なしで通知の登録が通ることを `--run` のログ (`toast: 通知の表示を要求しました`) で確かめる。
- `setup.iss` の `AppMutex` は画面の錠 (`SingleInstance.MutexName`) と画面なしの実行の錠 (`HeadlessLock.MutexName`) の実値。`AppIdentity.Guid` を変えるなら両方とも変わるので、変えない。
- enum の switch 式は既定の腕 (`_`) を書かずに全部の値を並べる (`Directory.Build.props` で CS8509 をエラー、CS8524 を抑止)。`NotRunReason` / `SkipReason` / `SettingsIssue` に値を足すと、文言 (Headless の `ReportText`) と `StateStore` の書き忘れがビルドで止まる。
- 手動確認 (保存先が未設定の状態): 「実行しませんでした (保存先が設定されていません)」、終了コード 2。
- 画面なしの引数 (`TNDBackup.exe` と Cli で共通): `--run [--force] [--override-guard]` / `--dry-run` / `--data-root <フォルダー>`。終了コード 0 成功、1 失敗あり、2 実行せず。
- 画面なしの実行のログのモジュール名は `headless` (計画 1 の `cli` から改名)。ほかに `run` (BackupRunner)、`toast` (通知) など。

## 壊しやすいところ

- **robocopy の一覧出力の形式に依存している** (`Robocopy/RobocopyListParser.cs`、`RobocopySummaryParser.cs`)。タブ区切り、`/FP` のフルパス、`/BYTES`、`/UNILOG` は UTF-16 LE BOM。日本語 Windows (CP932) では出力が日本語になるので、判定はクラス名 (言語) に依存させず、パスと存在確認で分類する。フィクスチャは実機ログ。引数を変えたら統合テストを必ず回す。
- **退避と整理のファイル操作は `\\?\` 前置**で行う (`Run/LongPath.cs`)。260 文字超のパスで `File.Move` が失敗して旧版を失わないため。`Path.GetFullPath` の正規化 (末尾の空白・ドット、ルート) との組み合わせに注意する。
- **日付の整形は InvariantCulture**。`ToString("yyyyMMdd")` をカルチャ指定なしで書かない。
- **文字コードと改行**: ソースは UTF-8 (BOM なし) LF。`.ps1` / `.iss` / `.cmd` / `.bat` / `.sln` は CRLF (`.gitattributes` で固定済み。`.ps1` / `.iss` は UTF-8 BOM)。Write ツールが CRLF を出すことがあるので、書いたあと `git ls-files --eol` で `i/lf w/lf` を確認し、先頭 3 バイトが `EF BB BF` でないことも見る。既存ソースの一括置換を PowerShell の `Get-Content` / `Set-Content` でしない (BOM なしの UTF-8 を cp932 として読んで壊れる)。
- XML 系ファイル (`.xaml` / `.csproj` / `.props`) のコメント本文に `--` を書かない (ビルドが止まる)。

## リポジトリ構成

```
TNDBackup.sln
Directory.Build.props              版数・製作者の唯一の正
src/TNDBackup.Core/                ロジック (UI 非依存)
  AppPaths.cs / Logging/ / Settings/ / State/
  Destination/                     保存先の目印・階層・到達性
  Sources/                         元フォルダーの判定・表示名・包含関係
  Robocopy/                        引数、起動、一覧と集計の読み取り
  Run/                             歯止め・退避・整理・間引き・BackupRunner・RunReport
src/TNDBackup.Headless/            画面なし実行の中身 (引数・手順・文言・IRunObserver)。Cli と配布物の exe が共有
src/TNDBackup.Cli/                 開発用の入口 (--run / --dry-run)。HeadlessRun を呼ぶだけ。配布物に入れない
src/TNDBackup.App/                 配布物の TNDBackup.exe (WinUI 3。自前の Program.Main、画面、通知)
tests/TNDBackup.Core.Tests/        xUnit (Fakes/、Integration/)
installer/                         setup.iss (Inno Setup 7)、build.ps1 (publish → ISCC)
docs/                              HANDOFF.md、manual-test-checklist.md、releases/、superpowers/specs、superpowers/plans
THIRD-PARTY-NOTICES.txt            同梱する第三者のソフトウェアのライセンス (インストール先にも入れる)
```

## 文書ポインタ

- 設計書: [docs/superpowers/specs/2026-10-22-tnd-backup-design.md](docs/superpowers/specs/2026-10-22-tnd-backup-design.md) (意図、安全性の規則 §7、機能 §6、配布 §8)
- 計画 1 (Core と画面なし実行): [docs/superpowers/plans/2026-10-22-tnd-backup-core.md](docs/superpowers/plans/2026-10-22-tnd-backup-core.md) (冒頭の Global Constraints がパス・ログ書式・設定の既定・robocopy 引数・終了コードの正)
- 引き継ぎ (最初に読む): [docs/HANDOFF.md](docs/HANDOFF.md)
- 計画 2 (WinUI 3 の画面・予約登録・通知・復元・インストーラー): [docs/superpowers/plans/2026-10-24-tnd-backup-app.md](docs/superpowers/plans/2026-10-24-tnd-backup-app.md) (設計書 §12 の決定を前提にする。Core の変更は「Core への変更」節に限る)
- 手動テスト一覧 (実機・人の目で確かめる項目と結果): [docs/manual-test-checklist.md](docs/manual-test-checklist.md)
- リリース ノート: [docs/releases/](docs/releases/) (`v1.0.0.md` が初版)

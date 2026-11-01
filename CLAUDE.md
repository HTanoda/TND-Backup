# TND Backup

Windows 用のバックアップツール (Windows のファイル履歴の置き換え)。robocopy によるミラー複製と、上書き・削除される前の旧版の退避を行う。
このリポジトリは公開 (GitHub、MIT) 前提で、共通の開発ガイドは作者の個人設定 (`~/.claude/CLAUDE.md`) から自動で読み込まれる。本ファイルだけで読めるようにしてあり、作者の環境固有のパスや値は書かない。

## プロジェクト固有メモ

- プロジェクト名: TND Backup
- 想定利用者: 作者本人、同僚、不特定の公開利用者 (GitHub で配布)
- 設置先 PC / 共有フォルダ: 利用者の PC (x64 Windows)。保存先は利用者が選ぶ外付けドライブ・NAS など
- 採用ランタイム: .NET 10 self-contained (win-x64)。コピーの実体は Windows 標準の `robocopy.exe`
- 採用 UI 形態: WinUI 3 (計画 2 で作る)。現在は画面なしのコンソール `TNDBackup.Cli` のみ
- 採用 DB / データ保存方式: DB なし。`%LOCALAPPDATA%\TND\TNDBackup\` の JSON (`settings.json` / `state.json`)
- 配布方式: Inno Setup 7 のインストーラー + GitHub Releases (計画 2)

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
dotnet publish src/TNDBackup.Cli -c Release -r win-x64 --self-contained
```

- テストは現在 450 件合格。統合テストは実 `robocopy.exe` を使う (`[Trait("Category","Integration")]`)。
- enum の switch 式は既定の腕 (`_`) を書かずに全部の値を並べる (`Directory.Build.props` で CS8509 をエラー、CS8524 を抑止)。`NotRunReason` / `SkipReason` / `SettingsIssue` に値を足すと、文言 (Headless の `ReportText`) と `StateStore` の書き忘れがビルドで止まる。
- 手動確認 (保存先が未設定の状態): 「実行しませんでした (保存先が設定されていません)」、終了コード 2。
- Cli の引数: `--run [--force] [--override-guard]` / `--dry-run` / `--data-root <フォルダー>`。終了コード 0 成功、1 失敗あり、2 実行せず。
- publish のコマンドは計画 2 で確定する (WinUI 3 とインストーラーの形に合わせる)。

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
src/TNDBackup.Cli/                 開発用の入口 (--run / --dry-run)。HeadlessRun を呼ぶだけ
tests/TNDBackup.Core.Tests/        xUnit (Fakes/、Integration/)
docs/                              HANDOFF.md、superpowers/specs、superpowers/plans
```

計画 2 で `src/TNDBackup.App/` (WinUI 3) と `installer/` (Inno Setup) を足す。

## 文書ポインタ

- 設計書: [docs/superpowers/specs/2026-10-22-tnd-backup-design.md](docs/superpowers/specs/2026-10-22-tnd-backup-design.md) (意図、安全性の規則 §7、機能 §6、配布 §8)
- 計画 1 (Core と画面なし実行): [docs/superpowers/plans/2026-10-22-tnd-backup-core.md](docs/superpowers/plans/2026-10-22-tnd-backup-core.md) (冒頭の Global Constraints がパス・ログ書式・設定の既定・robocopy 引数・終了コードの正)
- 引き継ぎ (最初に読む): [docs/HANDOFF.md](docs/HANDOFF.md)
- 計画 2 (WinUI 3 の画面・予約登録・通知・復元・インストーラー): [docs/superpowers/plans/2026-10-24-tnd-backup-app.md](docs/superpowers/plans/2026-10-24-tnd-backup-app.md) (設計書 §12 の決定を前提にする。Core の変更は「Core への変更」節に限る)

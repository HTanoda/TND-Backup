# HANDOFF — TND Backup (次のセッションが最初に読む)

更新: 2026-10-23 (計画 1 の Task 10 で書き直し)

## いまの状態

- ブランチ `feature/core` (main から分岐)。計画 1/2 ([docs/superpowers/plans/2026-10-22-tnd-backup-core.md](superpowers/plans/2026-10-22-tnd-backup-core.md)): **Task 1〜10 完了。最終の全体レビュー未実施。**
- Core (`src/TNDBackup.Core`) と画面なしの Cli (`src/TNDBackup.Cli`、`--run` / `--dry-run`) が動く。UI (WinUI 3)、予約登録、通知、インストーラーは未着手 (計画 2)。
- テスト: 389 件合格 (統合テストは実 `robocopy.exe` を使う)。
- 台帳 (ledger): `.superpowers/sdd/2026-10-22-tnd-backup-core/progress.md` (git 管理外)。`Task N: complete` の行があるタスクは再実行しない。各タスクの Minor (deferred) は台帳の `minor (deferred)` 行にある。

## 次にやること (この順)

1. 最終の全体レビュー (`git merge-base main HEAD`..HEAD)。
2. `finishing-a-development-branch` でブランチを仕上げる。
3. 計画 2 の計画書を書く (設計書 §6.5〜6.8、§8)。画面・復元・予約 (タスク スケジューラ)・多言語・インストーラー。

## 検証手順

```
dotnet build TNDBackup.sln -c Debug
dotnet test tests/TNDBackup.Core.Tests -c Debug
dotnet test tests/TNDBackup.Core.Tests -c Debug --filter "Category=Integration"
dotnet run --project src/TNDBackup.Cli -- --dry-run --data-root %TEMP%\tndb-manual
```

- 手動確認 (保存先が未設定の空のデータ置き場): 「実行しませんでした (保存先が設定されていません)」、終了コード 2。`--data-root` を付けると、設定・状態・ログを `%LOCALAPPDATA%\TND\TNDBackup` ではなく指定フォルダーに置く (本物のデータを触らない)。
- 実機での通し確認が要るときは、`settings.json` に架空のフォルダー (元と保存先) を書いて `--dry-run` → `--run` の順に実行し、`logs\app-YYYYMMDD.log` と `logs\robocopy\` を見る。
- publish (計画 2 で確定): `dotnet publish src/TNDBackup.Cli -c Release -r win-x64 --self-contained`。

## 計画 2 で使う Core のエントリ

使い方の手本は `src/TNDBackup.Cli/CliApp.cs`。画面側もこの順に組み立てる。

| 型 | 役割 |
|---|---|
| `AppPaths` (`TNDBackup.Core`) | データの置き場。`AppPaths.Default` は `%LOCALAPPDATA%\TND\TNDBackup`、テストや `--data-root` は `new AppPaths(root)`。`SettingsPath` / `StatePath` / `LogDir` / `RobocopyLogDir`。フォルダーの作成: `DailyFileLogger` のコンストラクターが `LogDir` を、`SourcePipeline` が `RobocopyLogDir` を、設定・状態の保存 (`JsonFile.WriteAtomic`) がその親フォルダーを作る。Cli は起動時に 3 つとも作るが、Core 側でも作るので必須ではない。 |
| `DailyFileLogger` | `new DailyFileLogger(paths.LogDir)`。`ILogger` と `IDisposable`。`TryError` は書けたログファイルの完全パスを返す (書けなければ null。名前ではないので `Path.Combine` しない)。利用者向けの案内は、書けたファイルだけを指す。 |
| `SettingsStore` | `Load(path)` / `Save(path, settings)` / `Clamp`。壊れていれば `SettingsLoadException` (CLI は終了コード 2)。ファイルが無ければ既定値。 |
| `StateStore` | `Load(path)` / `Apply(prev, report)` / `Save(path, state)`。壊れていれば `StateLoadException` (CLI は Warn して `RunState.Empty` から続ける)。**お試し実行 (`report.DryRun`) の結果は `Apply` も `Save` もしない。** |
| `BackupRunner` | `new BackupRunner(paths, new RealFileSystemProbe(), new ProcessRobocopyRunner(), log, () => DateTimeOffset.Now)`。`RunAsync(settings, state, options, progress, ct)` が `RunReport` を返す。`progress` は `IProgress<string>?`。 |
| `RunOptions` | `RunOptions(DryRun, Force, OverrideGuard, MachineName, AppVersion)`。`Force` は間引きを無視、`OverrideGuard` は大量変更の歯止めを外す。 |
| `RunReport` | `Outcome` (`RunOutcome`: Success / SuccessWithWarnings / Failed / NotRun)、`ExitCode` (0 / 1 / 2)、`Sources` (`SourceReport`: 対象ごとの `Skip`、robocopy の終了コード、集計、退避の数・失敗数、歯止めの判定)、`NotRunReason` (実行せずの理由、`NotRun` のとき)、`DryRun`、`StartedAt` / `EndedAt`、`DestinationFreeBytes`。 |
| `ProcessRobocopyRunner` / `RealFileSystemProbe` | 実機用の実装。`IRobocopyRunner` / `IFileSystemProbe` は単体テスト用の差し込み口。 |
| `RobocopyStopFailedException` | 取り消しで robocopy を止められたと確かめられなかった。握りつぶさず、利用者に「タスク マネージャーで robocopy.exe を確認」と案内する。取り消し (`OperationCanceledException`) は別に扱う。 |

画面で使うときの注意:

- `RunAsync` の取り消しは各境界で確認される。`OperationCanceledException` が出たら、報告も状態の保存もしない (次回は間引かれずに実行される = 安全側)。
- 実行の結果を `state.json` に残す前に、複製は済んでいる。保存に失敗したら「実行の結果を記録できませんでした」と案内し、複製の失敗とは言い分ける。
- UI の文言は `NotRunReason.NoDestinationConfigured` を「未設定か正しくありません」と書く (下の保留を参照)。

## 実装時に決めた主な裁定 (設計書・計画書にも反映済み)

- robocopy の一覧 (`/L`) の判定は**クラス名 (言語) に依存しない**: パスがどちらの root 配下か + ミラー側の存在 (`File.GetAttributes`、FNF/DNF のみ不在) で Extras / New / Overwrites。分類できない行は `Unclassified`、エラー行 (`(0x` + 16 進 8 桁 `)`) は `Errors` に数え、どちらも > 0 でその対象は失敗。集計は見出しでなく固定順でも読む。理由: 日本語 Windows の CP932 では robocopy の出力が日本語になる。
- 保存先の門: 目印 (`.tndbackup\marker.json`) の id 一致が無ければ書かない。Guid.Empty は不一致。壊れた目印は Mismatch。目印の作成は一時ファイルから `File.Move(overwrite:false)` で公開。保存先の階層は `<保存先>\<PC名>\<表示名>` と `<保存先>\<PC名>\_deleted\yyyyMMdd\<表示名>`。
- 退避 (`Staging`) と整理 (`Retention`) の全ファイル操作は `\\?\` 前置 (`Run/LongPath.cs`)。再解析ポイント (ジャンクション) は追わない・触らない。Retention の根は `_deleted` / `logs` 名を要求。退避に 1 件でも失敗したら、その対象の本番 robocopy は実行しない。
- Runner の対象ごとの順序: MirrorPath → 包含判定 → ミラー列挙 → SourceProbe → 鎖の再解析ポイント → 一覧 → Unclassified/Errors → 保存先の再確認 → 空き容量 (対象単位、Skip `InsufficientSpace`) → 歯止め → (dry run はここまで) → 退避 → 本番。取り消しは各境界で確認し、`RobocopyStopFailedException` はそのまま投げ直す。本番の集計が読めなければ exit < 8 でも失敗 (16)。
- Cli: dry run の結果は `state.json` に書かない。利用者にはスタックトレースを見せず、ログの場所を案内。`SettingsLoadException` は exit 2、`StateLoadException` は Warn して空の状態から。
- 設定 JSON は手書き前提: 省略キーは仕様の既定値、大文字小文字と末尾カンマに寛容。

## 保留 (parked) と申し送り

- TOCTOU (属性確認と移動の間のジャンクション差し替え) は脅威モデル外として受容 → README の制限事項に書く。
- `FileAttributes.ReparsePoint` は重複除去や OneDrive プレースホルダーにも付くため、そういう NAS では旧版が退避されず複製が止まりうる → README/HANDOFF に明記、`LinkTarget` 判定への絞り込みを計画 2 で検討。
- 全対象が Skip でも全体の `LastSuccess` が進む (設計どおり)。計画 2 で間引きの起点にするかを判断。
- `NoDestinationConfigured` は「未設定」と「設定が正しくない」の両方を指す → UI 文言は「未設定か正しくありません」。
- 元側の行ごとの `GetAttributes` は NAS で件数分の往復 (未計測)。
- 各タスクの Minor (deferred) 一覧は台帳の `minor (deferred)` 行を参照。最終レビューで要否を判断する。

## 壊しやすいところ

- robocopy の出力形式 (タブ区切り、`/FP`、`/UNILOG` は UTF-16 LE BOM)。フィクスチャは実機ログ。
- `\\?\` 前置と `Path.GetFullPath` の正規化の組み合わせ (末尾空白名、末尾ドットのルート)。
- `.ps1` / `.iss` は UTF-8 BOM + CRLF、ソースは UTF-8 BOM なし LF (`.gitattributes` 済み)。Write ツールが CRLF を出すことがあるので `git ls-files --eol` で確認。
- Codex の `setup refresh had errors` は古いランタイム残骸が原因 (`~/.claude/rules/codex-setup-refresh-error-is-stale-runtime.md`)。

## 落とし穴 (計画 2 で踏みやすいもの)

- お試し実行の結果を `state.json` に書かない (Cli の取り決め)。`StateStore.Apply` はお試し実行なら `LastReport` だけを差し替えて最終成功などは動かさないが、お試しの結果を「前回の実行」として残さないため、呼び出し側が `report.DryRun` で `Apply` / `Save` ごと飛ばす。
- 存在確認 (`File.Exists` / `Directory.Exists`) の false を「無い」と読まない。届かない共有・権限のないフォルダーも false になる。`File.GetAttributes` など例外を投げ分ける API を使い、不在と見なすのは FileNotFound / DirectoryNotFound だけ。
- 日付フォルダー名・ログ名は `CultureInfo.InvariantCulture` (和暦 PC 対策。画面側で日付を整形して保存先のパスを作るときも同じ)。
- 利用者に出す文は、確かめた範囲だけを言う (「複製しました」は robocopy の終了コードと集計を見てから)。確認が失敗しても本体の操作が成功していることがある。
- 失敗は終了コード・ログ・画面の結果・通知の 4 か所に出す (設計書 §7-6)。

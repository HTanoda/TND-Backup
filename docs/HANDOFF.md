# HANDOFF — TND Backup (次のセッションが最初に読む)

更新: 2026-10-23 (セッション「セキュリティアラート確認」からの引き継ぎ)

## いまの状態

- ブランチ `feature/core` (main から分岐)。計画 1/2 ([docs/superpowers/plans/2026-10-22-tnd-backup-core.md](superpowers/plans/2026-10-22-tnd-backup-core.md)) の **Task 1〜8 が完了、Task 9 は実装済みでレビュー未実施、Task 10 (文書) は未着手**。
- テスト: `dotnet test tests/TNDBackup.Core.Tests -c Debug` → 378 件合格 (統合テストは実 robocopy を使う。`[Trait("Category","Integration")]`)。
- 手動確認: `dotnet run --project src/TNDBackup.Cli -- --dry-run --data-root %TEMP%\tndb-manual` → 「実行しませんでした (保存先が設定されていません)」、終了コード 2。
- 作業ツリーはクリーン。最新コミットは `50fc732 feat: Cli と実 robocopy の統合テスト`。

## 進め方 (superpowers の subagent-driven-development を継続)

- 台帳 (ledger): `.superpowers/sdd/2026-10-22-tnd-backup-core/progress.md` (git 管理外。1 行目が計画ファイル名。`Task N: complete` 行があるタスクは再実行しない)。ブリーフ `task-N-brief.md`、実装者の報告 `task-N-report.md`、レビュー用 diff `review-<base>..<head>.diff`、Codex のプロンプトと結果 `codex-*-taskN-*.md` も同じフォルダー。
- 次にやること (この順):
  1. **Task 9 のレビュー**: `bash <skill>/scripts/review-package docs/superpowers/plans/2026-10-22-tnd-backup-core.md 1f35174 50fc732` → Claude (opus) の task-reviewer と Codex の読み取り専用レビューを並列に。Codex は `cd "D:/TND Backup" && node C:/Users/htano/.claude/plugins/cache/openai-codex/codex/1.0.6/scripts/codex-companion.mjs task --prompt-file <prompt>.md > <result>.md` (プロンプトの 1 行目は「Start immediately — … complete report …」、スキルの語を書かない。実行前に `~/.codex/.sandbox/sandbox.<日付>.log` 末尾に `completed with errors` が無いか確認)。
  2. Task 10 (CLAUDE.md / HANDOFF.md / README.md の骨子)。本ファイルは Task 10 で書き直してよい。
  3. 最終の全体レビュー (`git merge-base main HEAD`..HEAD、最上位モデル + Codex)、1 回の修正波、`finishing-a-development-branch`。
  4. 計画 2 (WinUI 3 の画面・予約登録・通知・インストーラー) の計画書を書く (設計書 §6.5〜6.8、§8)。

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

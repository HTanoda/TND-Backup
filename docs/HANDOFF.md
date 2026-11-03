# HANDOFF — TND Backup (次のセッションが最初に読む)

更新: 2026-11-03 夜 (**1.0.1 を公開**: 状態の画面の内容が右に寄る B1 の再発を実機で根本原因まで特定して修正 (`Controls/PageColumn`)。計画 2 の Task 1〜17 完了。最終の全体レビュー → 修正波 C (Part 1 / 1b / 2 / 2b) → 再レビュー → 配布物の作り直し → 受け入れの取り直し (Task 17、NG 0) → **main へマージ (9058e84)、タグ v1.0.0、origin へ push、GitHub Release v1.0.0 にインストーラーを添付済み = 1.0.0 を公開**。残るのは利用者の環境が要る手動テスト 12 項目の結果の記録だけ。受け入れ確認の結果は `docs/manual-test-checklist.md`)

## いまの状態

- **1.0.0 は main に取り込み済み** (2026-11-03、利用者の指示「仕上げをお願い」。`feature/app` を `--no-ff` でマージ = 9058e84、注釈付きタグ `v1.0.0`、`origin/main` とタグを push)。`feature/app` はローカルに残している (push していない。以後の作業は main から新しいブランチを切る)。計画 2 ([docs/superpowers/plans/2026-10-24-tnd-backup-app.md](superpowers/plans/2026-10-24-tnd-backup-app.md)) は superpowers:subagent-driven-development で実行した。
  - **Task 1〜14 完了** (Core の追加、Headless、通知、予約、保存先の判定、整理、既知フォルダー、入力検証、復元の一覧と実行、WinUI 3 の骨組み、トースト、設定画面、状態画面と初回の案内、復元画面)。各 Task は Claude のレビュー承認済み。
  - **Codex (GPT) のレビュー** を Task 1〜13 の差分に対して実施済み (Core/Headless と App の 2 本。結果は台帳フォルダーの `codex-*-report.md`)。採用した指摘は修正波 A (Core/Headless、完了・再レビュー済み) と修正波 B (App) に振り分けた。
  - **修正波 B (App) は完了・再レビュー済み** (コミット 12f215b / a6bc76e / f5a00d4 / dd282d7 / 448d6c6 / c03e593)。B1〜B11 すべて対処済み、新たな Critical / Important なし。承認した逸脱 (B1 は Stretch + MaxWidth のまま / B2 対象から外れた複製は自動で調べ直す / B4 は「最後に要求した値と比べる」形、448d6c6 と c03e593 は組 / B8 は適用のたびに世代を進める) と、最終修正波に回した Minor 4 件 (閉じる拒否の穴、世代に更新時刻を含めるため配色の保存でも Stale になる、RemnantSummaryText の既定の腕、Cancel が錠の中でコールバックを走らせる) は台帳の `Fix wave B:` 行にある。**B1 の症状が利用者の環境で消えたかは利用者の目で未確認** (手動テスト一覧の 6-1。Task 16 で確かめる)。
  - **Windows App SDK を 2.5.1 → 2.6.4 に更新し、`Vendor\` の Insights DLL 同梱をやめた (2026-11-02)。** 理由: ランタイムの MSIX から抜き出した DLL の再配布はライセンス (§3(a)(i) 「NuGet が置くファイル」) の文言上グレーだった。同じ PC で 2.5.1 は DLL なしだと `Register` が 0x8007007E、2.6.4 は成功することを並べて確認 (publish の出力に DLL は入らないままだが、要らなくなった)。publish のファイル一覧は 2.5.1 と同一 (DLL の 1 件を除く)。画面の起動と初回の案内も 2.6.4 で確認。**版を 2.6.4 未満に下げない。**
  - **Task 15 完了・レビュー済み**: `installer/setup.iss` (Inno Setup 7、AppId = `AppIdentity.Guid`、`AppMutex` に画面と画面なしの実行の 2 つの錠、`[UninstallRun]` で予約と通知の登録を解除、`[UninstallDelete]` なし、LICENSE と THIRD-PARTY-NOTICES.txt もインストール先に入れる)、`installer/build.ps1` (publish → 必要なファイルの確認 → ISCC)、`THIRD-PARTY-NOTICES.txt`、README (利用者向けに書き直し)、`docs/releases/v1.0.0.md` (SHA-256 は Task 16 で記入)、`docs/manual-test-checklist.md`、版 `1.0.0`。開発機でインストール → 初回の案内 → 予約 (空白を含むインストール先から起動) → 実行中の上書きインストールで「実行中を検出」→ アンインストール (予約・通知の登録が消え、データの置き場と保存先は残る) を確かめた (結果は手動テスト一覧の 1 章)。画面のボタンからの予約登録は未確認 (保存先が要るため、同じ Core の関数で代替した)。
  - **Task 16 (受け入れ確認) 完了 (2026-11-02)**: 手動テスト一覧 46 項目のうち OK 28、一部 OK 4 (2-7 / 5-3 / 5-4 / 6-1)、NG 2 (4-3 / 5-5。4-3 は修正波 C で README を直して解決、5-5 は修正波 C でピッカーを替えて対処し受け入れで取り直す)、未確認 12 (1-9 / 1-10 / 2-2 / 2-8 / 3-1 / 3-2 / 3-3 / 4-1 / 4-2 / 4-8 / 5-12 / 6-2)。NG と未確認の中身は下の「人の目で確かめる項目 / NG」。2.6.4 のインストーラーでインストール → 初回の案内 → 予約 → 実行 → アンインストールの通し (1-2〜1-8) も取り直した。利用者の環境が要る項目 (NAS、外付けの抜き差し、OneDrive、OS の配色とアニメーション、トーストの目視とクリック、B1 の撮り直し) は利用者に依頼中で、報告があれば同じ行を書き換える。開発機のアプリはアンインストール済み (架空のフォルダー・予約・データの置き場の settings / state も片付け済み。logs だけ残る)。
  - 最終の全体レビュー (Claude + Codex) を実施し、指摘は修正波 C (`.superpowers/sdd/2026-10-24-tnd-backup-app/fixwave-C-brief.md`、作者のローカル) にまとめた。**Part 1 (Core / Headless / installer / docs、C1〜C12) 完了** (報告は同じフォルダーの `fixwave-C-part1-report.md`)。**Part 2 (App、A1〜A13) 完了** (報告は `fixwave-C-part2-report.md`): 閉じる判断の拒否と時間切れ、画面の中の実行・整理の削除・復元の排他と「元の場所に戻す」の `RunLock`、整理の候補の世代から更新時刻を外す、文言の対応表の削除、Windows App SDK のフォルダー ピッカー、`WM_DPICHANGED` の推奨矩形の書き換え、復元の画面の縦の配置、単独起動の待ち、復元の確認の文の言い分けなど。
  - **修正波 C の再レビュー完了** (Part 1 と Part 2 をそれぞれ独立にレビューし、指摘は Part 1b (Core の後始末 5 件、`fixwave-C-part1b-report.md`) と Part 2b (App 10 件、`fixwave-C-part2b-report.md`) で対処。修正波 C は 4860ccf..8ea0c70 の 36 コミット)。繰り越した Minor (別の保存先を開いた Compact の復元画面で InfoBar を開くと一覧が約 2 行 / `OperationGate.TryEnter` の中の通知が投げると錠が残る / 実行中に復元の画面を開くと空の一覧が残る / `Cancel()` が錠の中) は台帳の `Fix wave C Part 2b:` 行にある。
  - **`dist\TNDBackup-Setup-1.0.0.exe` は 8ea0c70 の時点で `installer\build.ps1` により publish から作り直した** (2026-11-02、66,549,967 バイト、SHA-256 はリリース ノートに記入)。コードを変えたらもう一度作り直して SHA-256 を書き換える。
  - **Task 17 (受け入れの取り直し) 完了 (2026-11-03)**: `dist\TNDBackup-Setup-1.0.0.exe` の SHA-256 がリリース ノートの値と一致することを確かめてから、`/VERYSILENT` でインストールして、修正波 C で動きが変わった行と新設の行 13 行 (1-4 / 1-5 / 1-6 / 5-6 / 2-10 / 5-5 / 6-2 / 6-3 / 2-11 / 2-12 / 5-13 / 6-4 / 6-5) を取り直した。結果は **OK 12、一部 OK 1 (6-5: 設定の保存先は 3 行見えるが、別の保存先 + 案内では約 2 行 = 既知の繰り越し Minor。実際の 1366x768 の画面は未確認)、NG 0、未確認 0**。旧 NG 5-5 (Temp 配下のフォルダー選択) と旧未確認 6-2 (保存待ちの最中に閉じる)、旧観測 6-3 (外部の SetWindowPos で 150% へ飛ぶ) は解消を確認。予約は `TND Backup (<利用者名>)` で登録・自動の登録し直し・画面の「予約を解除」・アンインストールでの解除まで確かめた。人の操作で作れない状態は別のプロセスで作った (`settings.json` への batch oplock で保存を止める・失敗させる、アプリ バーで作業領域を論理 464 px に狭める)。観測 (NG にしていない) は下の「人の目で確かめる項目 / NG」の Task 17 の節。開始時に、修正波 C より前のビルド (2026-11-02 07:25 のインストール) が開発機に入ったままだったので、先にアンインストールしてから始めた。終了後はアンインストール済み: 予約 `TND Backup (<利用者名>)` なし、インストール先なし、データの置き場は logs だけ (settings / state と、5-13 で残った一時ファイルを削除)。`%TEMP%\tndb-acc17` は削除した。架空の保存先 `<ドライブ>:\tndb-acc17-dest` (約 8 GB) は、ツールの安全確認が削除を止めたため残っている (利用者が削除する)。
  - **1.0.0 を公開済み** (2026-11-03、Release `v1.0.0` に `TNDBackup-Setup-1.0.0.exe` を添付)。架空の保存先 `<ドライブ>:\tndb-acc17-dest` は 2026-11-03 に利用者の指示で削除済み。
  - **1.0.1 (2026-11-03 夜)**: 利用者が B1 の再発 (状態の画面の内容が右に寄り右端が切れる) をスクリーンショットで報告。UIA の境界矩形で実測し (根の ScrollViewer は内容領域いっぱい、列の左端が 220 論理 px で窓の幅・DPI によらず一定、設定の画面は 88 で正常)、Debug ビルドの二分探索で根本原因を特定: 状態の画面は短い文字列ばかりで列の求める幅が 614 にとどまり、ScrollViewer がその求める幅で中央に寄せた位置から MaxWidth 880 の列を描くため (880−614)/2 ≈ 133 ずれる (設定の画面は長い説明文で求める幅が 880 に達していたため偶然正常)。修正波 B の「DPI 非対応のキャプチャと同じ見た目」という評価は誤りだった。修正は `src/TNDBackup.App/Controls/PageColumn.cs` (求める幅を与えられた幅いっぱいにする StackPanel) を状態・設定・初回の案内の列に使う (main 2f28626)。版 1.0.1、`docs/releases/v1.0.1.md`、手動テスト一覧 6-1 は OK に更新。この PC には 1.0.1 を上書きインストール (予約の Command は同じパスで不変) し、状態の画面の左端 88.0 = 期待を計測。
- テスト: 792 件 (単体、統合 29 件を含む) 合格 (修正波 C Part 2b の後、2026-11-02 の実測。修正波 C の前は 756 件)。ビルドは `dotnet build TNDBackup.sln -c Debug -p:Platform=x64` と指定なしの両方で 0 警告。インストーラーは `dist\TNDBackup-Setup-1.0.0.exe` (63.5 MB、ISCC 警告 0、publish 524 ファイル)。
- 台帳 (ledger): `.superpowers/sdd/2026-10-24-tnd-backup-app/progress.md` (作者のローカル、git 管理外)。`Task N: complete` の行があるタスクは再実行しない。**裁定 (`Ruling:`)、deferred minor、人の目で確かめる項目、受け入れ確認への申し送りはすべてここにある。** 再開時は最初に読む。
- GitHub: 公開リポジトリ `https://github.com/HTanoda/TND-Backup` (利用者が作成し、綴りの誤りを 2026-11-01 に改名して修正)。2026-11-03 に `main` とタグ `v1.0.0` を push 済み (既定ブランチは main)。push の前に履歴を確かめた: 作者の環境固有の値は、コミットの作者名 (GitHub アカウントと同じ)、リポジトリの URL、古い HANDOFF の版にあるローカルのスクリプトのパス 1 行 (ユーザー名のみ) だけで、PC 名・ドライブ構成・共有名は無い。README / リリース ノートの URL はこの名前に合わせる。
- **作者の PC の毎日のバックアップは 2026-11-03 に 1.0.0 へ切り替え済み** (利用者の指示。配布物をインストールし、初回の案内で旧スクリプトと同じ対象 7 件・除外・保持 30 日・毎日 12:00 + サインイン時を設定。保存先は旧スクリプトの保存先の中に作った `TND Backup` フォルダーで、旧複製と旧退避はそのまま残している。お試し → 本番 (約 55 GB、10 分、警告なし) → 予約 `TND Backup (<利用者名>)` の登録まで画面から行った。詳細は台帳)。旧スクリプトの予約「TND Profile Backup」は無効のまま残している (新しい予約が数日安定したら削除し、旧複製・旧退避も不要になれば利用者が消す)。
- アプリ アイコンは利用者作成の絵 (`assets/icon-source.png`) から生成した `src/TNDBackup.App/Assets/app.ico` (多サイズ) に差し替え済み。

## 計画からの主な逸脱 (台帳に理由つきで記録済み)

- `TaskStatus` → `ScheduledTaskStatus` に改名 (`System.Threading.Tasks.TaskStatus` と衝突)。
- `MirrorCleanup.Delete(DestinationSettings, machineName, dirs, ct)` は削除の直前 (と各件の直前) に目印を照合し、不一致なら `MarkerVerificationException` / `Failures` で何も消さない。
- `FolderSizeEstimator` と `RestoreCatalog` は実リンク (ReparsePoint かつ LinkTarget != null) だけを除外し、OneDrive のプレースホルダーは数える・一覧に入れる。Staging / Retention / SafeDelete は従来どおり ReparsePoint 属性で判定 (README の制限事項)。
- `DailyFileLogger` は 1 行ごとに開いて追記して閉じる (FileShare.ReadWrite + 名前付き Mutex `Global\TNDBackup.Log`)。画面を開いたままでも予約の実行がログを書ける。
- 復元: 同じ先 (表示名 + 相対パス) を指す項目が選択に複数あれば Core は全件失敗し、画面は事前に弾く。`CountConflicts` が 0 でも `SkipExisting` で実行 (数えた後に現れたファイルを上書きしない)。`Failures.Error` は分類済みの固定文。
- 復元の一覧 (`RestoreCatalog`) は、PC 名フォルダーそのもの、またはその直下の `_deleted` が実リンクなら黙って空・旧版 0 件にせず `IOException` を投げる (画面は「一覧を作れませんでした」)。それ以外の実リンクのフォルダーには黙って入らない (修正波 C2 / Part 1b)。
- 「このまま実行」はお試し実行の報告には出さない。
- トーストのクリック起動は COM が付ける `-Embedding` 引数を受け付ける (`HeadlessArguments.IsNotificationLaunch`)。
- 予約のタスク名は利用者ごとの `TND Backup (<利用者名>)` (`TaskXml.TaskNameFor(Environment.UserName)`。計画・設計の当初は `TND Backup` 1 つ)。タスク スケジューラのルートの名前空間は PC で 1 つなので、同じ PC の別の利用者の予約を上書き・削除しないため (修正波 C4、1.0.0 配布前に変更)。
- 画面の中の実行・整理の削除・復元は同時に 1 つ (`Services/OperationGate`)。「元の場所に戻す」は予約の実行とも排他にするため、書く直前に Core の `RunLock` を取る (`RunLock` を public にした。設計書 §6.5 に追記。修正波 C A2)。

## 次にやること (この順)

1. (完了 2026-11-03) 受け入れの取り直し (Task 17)。NG 0。利用者の環境が要る 12 項目は利用者に依頼したまま。Task 17 の観測 (下の節) を直すかどうかは利用者・コントローラーが決める (直すならコードを変えて `installer\build.ps1` で作り直し、SHA-256 を書き換え、該当の行を取り直す)。
2. (完了 2026-11-03) main への仕上げ (マージ 9058e84) と push、タグ `v1.0.0`。
3. (完了 2026-11-03) GitHub Release `v1.0.0` (https://github.com/HTanoda/TND-Backup/releases/tag/v1.0.0) を作成し `TNDBackup-Setup-1.0.0.exe` を添付。利用者が権限を許可したうえで `gh release create v1.0.0 "dist\TNDBackup-Setup-1.0.0.exe" --title "TND Backup 1.0.0" --notes-file docs\releases\v1.0.0.md --latest` を実行。添付したファイルをダウンロードし直して SHA-256 がリリース ノートの値と一致することを確かめた。
4. 以後の修正は main から新しいブランチを切り、版を上げたら `Directory.Build.props` の `Version` → `build.ps1` → `docs/releases/v<版>.md` に SHA-256 → タグ → Release の順。
5. (完了 2026-11-03) 1.0.1: 上の手順どおり (ブランチ `fix/status-page-column` → main に `--no-ff` マージ → 版 1.0.1 → `build.ps1` → `docs/releases/v1.0.1.md` に SHA-256 → タグ `v1.0.1` → Release に `TNDBackup-Setup-1.0.1.exe` を添付)。

## 人の目で確かめる項目 / NG (Task 16、2026-11-02 / Task 17、2026-11-03)

詳細 (再現手順と観測) は `docs/manual-test-checklist.md` の該当行。

### Task 17 (2026-11-03) の観測 (NG にしていない。直すかは利用者・コントローラーが決める)

- **5-5: 除外の「除外するフォルダーを選ぶ」は、選択の画面を開いている間も有効のまま。** `Controls/SourceList.xaml` の `Sources_AddExcludePath` のボタン (176 行目) は `CanPickFolder` に結び付いていない (「フォルダーを追加」は結び付いている)。`SettingsViewModel.IsPickingFolder` のコメントは「「フォルダーを追加」と除外の「選ぶ」を押せない」と言うが、押せないのは前者だけ。2 回目を押しても `PickFolderAsync` が null を返すので 2 つ目の画面は開かない (実害なし、見た目と文書の食い違い)。
- **5-13: 時間切れで閉じると、止まっていた保存の一時ファイル `settings.json.<GUID>.tmp` がデータの置き場に残る。** `JsonFile.WriteAtomic` の catch で消す前にプロセスが終わるため。次の保存には影響しない (名前が毎回違う) が、置き場にごみが残る。
- **6-4: DPI が変わらない移動で、作業領域より高い大きさを外部から要求すると、そのまま作業領域を超える** (150% で 1300x1900 → 1350x1900、作業領域 1848)。矩形を作業領域に収めるのは `WM_DPICHANGED` のときだけの設計。旧観測 (起動直後の窓が 150% へ飛んで 4102 px) は再現しない。
- **6-5: 別の保存先を開いた Compact の状態で案内を開くと、一覧は約 2 行** (既知の繰り越し Minor と同じ)。設定の保存先では 3 行。実際の 1366x768 の画面は未確認 (この PC ではアプリ バーで作業領域を狭めて代替)。
- **2-11: 状態の画面へ移って復元の画面に戻ると、一覧の選択が外れる** (検索語は残る)。選び直せば、実行が終わった時点で押せるようになる。

- **4-3 (旧 NG): README を実装に合わせて解決 (修正波 C)。** ルート (と途中) がジャンクションの対象は、その先の実体を複製する (保存先との重なりは `FinalPath` の実体で判定、対象の中のジャンクションには `/XJ` で入らない)。元の根がリンクだと失敗にすると、利用者プロファイルの移動 (`C:\Users` がジャンクション) で全対象が失敗するため、コードは変えず README の制限事項・リリース ノート・手動テスト一覧 4-3 を書き換えた (4-3 は OK)。
- **(解消) 旧 NG 5-5 (一部): フォルダー選択で `%TEMP%` 配下を選ぶと失敗し、案内の文言が実態と違う。** WinRT の `FolderPicker.PickSingleFolderAsync` が `%LOCALAPPDATA%\Temp` 配下のフォルダー (空でも中身があっても) で COMException 0x80004005 を投げ、画面は「フォルダーを選ぶ画面を開けませんでした」と言う (実際は開けて、選んだ後に失敗している)。`%LOCALAPPDATA%` や `D:` 直下は成功。Temp 配下だけの制限と思われる (ピッカーのブローカーの制限)。対処の候補: 文言を「選んだフォルダーを受け取れませんでした」に分け、README の制限事項に Temp 配下は選べない旨を書く。**修正波 C で対処 (A6: Windows App SDK の `Microsoft.Windows.Storage.Pickers.FolderPicker` に替え、案内は「フォルダーを選択できませんでした。別の場所を選び直してください。…」の 1 つにした。README の制限事項には足していない)。Task 17 (2026-11-03) で配布物でも Temp 配下のパスが返ることを確かめ、5-5 は OK。**
- **(解消) 旧未確認 6-2 (B5)**: 保存が失敗する状態で設定を変えて閉じると、保存は数ミリ秒で失敗して案内が設定の画面に出る。その後に閉じると (保存待ちが無いので) 設計どおり閉じ、変更は失われる。「保存待ちの最中に閉じる」はローカルの保存が速すぎて人の操作では作れず、`DeferCloseWhilePending` → 設定の画面へ移る経路は確かめられなかった。コードどおりに動いているかは最終レビューで読む。**修正波 C で対処** (A1: 保存の失敗と robocopy の停止の失敗は閉じるのを拒否する印を立て、ほかの待ちの終わりでも閉じない。待ちが 10 秒で時間切れになったら、以後は設定の待ちを見ずに閉じる)。**Task 17 (2026-11-03) で、`settings.json` への batch oplock で保存を止めて「保存待ちの最中に閉じる」を作り、閉じずに設定の画面へ移る経路 (6-2) と 10 秒の時間切れ (5-13) を確かめた (どちらも OK)。**
- **(解消) 旧観測 6-3 (B9)**: 利用者の操作 (端のドラッグ、最大化、Win+← のスナップ、モニター間の移動) は正常。ただし、起動後まだ大きさを変えていない窓に外部から `SetWindowPos` で位置と大きさを同時に変える (`SWP_NOZORDER | SWP_NOACTIVATE`、例: 1300x900 → 1300x1000) と、窓が 150% のモニターへ飛び、2 回目で高さが作業領域を超える (4102 px、縮められない) ことが再現した。大きさだけ (`SWP_NOMOVE`) なら起きず、一度でも大きさを変えた後は位置+大きさでも起きない。窓を並べ替えるツール (FancyZones など) が踏みうる。`WindowSizeLimits` の `WM_GETMINMAXINFO` / `WM_DPICHANGED` の扱いを最終レビューで読む。**修正波 C で対処** (A7: `WM_DPICHANGED` の後の自前の `SetWindowPos` をやめ、推奨矩形をそのモニターの作業領域に収めて書き換えるだけにした。新しい行 6-4)。**Task 17 (2026-11-03) で配布物でも 150% へ飛ばず、4102 px にもならないことを確かめた (6-3 / 6-4 とも OK。同じ DPI での高すぎる要求は上の Task 17 の観測)。**
- **未確認 3-1 / 3-2 / 3-3 / 5-4 (トーストの目視とクリック)**: 通知の要求はログで確認したが、深夜の実施で画面にトーストが出なかった (応答不可の自動規則の時間帯と思われる)。利用者に日中の確認を依頼中。
- **未確認 5-12**: 42,187 件の復元の走査が 0.1 秒で終わり、進捗の表示と「中止」を見られなかった。もっと大きな保存先 (数十万件) で見る。
- **未確認 (利用者の環境)**: 2-2 (NAS の切断)、4-1 / 4-2 (NAS の UNC と割り当てドライブでの `FinalPath`)、4-8 (OneDrive 配下の既知フォルダー)、2-1 の実物の外付けの抜き差し、2-7 の OS の配色の切り替え、2-8 (アニメーション効果オフ)、6-1 の利用者の撮り方。1-9 (2 つ目の版)、1-10 (Windows 10) は環境が無い。
- 5-7 の案内は「登録されていますが、内容が今の設定と違います」で、スケジューラで無効にされたことは文言から分からない (修正波 A の申し送りの答え)。
- 5-2 の「設定ファイルを開く」ボタンは押していない (5-6 の画面の「予約を解除」と 5-5 の復元の「別の保存先を開く」は Task 17 で押して確かめた)。

## 検証手順

```
dotnet build TNDBackup.sln -c Debug
dotnet test tests/TNDBackup.Core.Tests -c Debug
dotnet test tests/TNDBackup.Core.Tests -c Debug --filter "Category=Integration"
dotnet run --project src/TNDBackup.Cli -- --dry-run --data-root %TEMP%\tndb-manual
powershell -File installer\build.ps1
```

- 手動確認 (保存先が未設定の空のデータ置き場): 「実行しませんでした (保存先が設定されていません)」、終了コード 2。`--data-root` を付けると、設定・状態・ログを `%LOCALAPPDATA%\TND\TNDBackup` ではなく指定フォルダーに置く (本物のデータを触らない)。
- 実機での通し確認が要るときは、`settings.json` に架空のフォルダー (元と保存先) を書いて `--dry-run` → `--run` の順に実行し、`logs\app-YYYYMMDD.log` と `logs\robocopy\` を見る。
- 配布物のビルド: `powershell -File installer\build.ps1` (App を Release / win-x64 / self-contained / `-p:Platform=x64` で `dist\publish` に publish し、必要なファイルと Cli が無いことを確かめてから ISCC で `dist\TNDBackup-Setup-<版>.exe`)。`PublishTrimmed` は使わない (予約の COM を `dynamic` で呼ぶため)。
- ログのモジュール名: 画面なしの実行は `headless` (計画 1 の `cli` から改名)、実行の本体は `run`、通知は `toast`。

## 計画 2 で使う Core のエントリ

使い方の手本は `src/TNDBackup.Headless/HeadlessRun.cs`。画面側もこの順に組み立てる。

| 型 | 役割 |
|---|---|
| `AppPaths` (`TNDBackup.Core`) | データの置き場。`AppPaths.Default` は `%LOCALAPPDATA%\TND\TNDBackup`、テストや `--data-root` は `new AppPaths(root)`。`SettingsPath` / `StatePath` / `LogDir` / `RobocopyLogDir`。フォルダーの作成: `DailyFileLogger` のコンストラクターが `LogDir` を、`SourcePipeline` が `RobocopyLogDir` を、設定・状態の保存 (`JsonFile.WriteAtomic`) がその親フォルダーを作る。Cli は起動時に 3 つとも作るが、Core 側でも作るので必須ではない。 |
| `DailyFileLogger` | `new DailyFileLogger(paths.LogDir)`。`ILogger` と `IDisposable`。`TryError` は書けたログファイルの完全パスを返す (書けなければ null。名前ではないので `Path.Combine` しない)。利用者向けの案内は、書けたファイルだけを指す。 |
| `SettingsStore` | `Load(path)` / `Save(path, settings)` / `Clamp`。壊れていれば `SettingsLoadException` (CLI は終了コード 2)。ファイルが無ければ既定値。 |
| `StateStore` | `Load(path)` / `Apply(prev, report)` / `Save(path, state)`。壊れていれば `StateLoadException` (CLI は Warn して `RunState.Empty` から続ける)。**お試し実行 (`report.DryRun`) の結果は `Apply` も `Save` もしない。** |
| `BackupRunner` | `new BackupRunner(paths, new RealFileSystemProbe(), new ProcessRobocopyRunner(log), log, () => DateTimeOffset.Now)` (Headless と画面の実行はどちらもこの形。`ProcessRobocopyRunner` に log を渡すと robocopy の起動失敗の理由がログに出る)。`RunAsync(settings, state, options, progress, ct)` が `RunReport` を返す。`progress` は `IProgress<string>?`。 |
| `RunOptions` | `RunOptions(DryRun, Force, OverrideGuard, MachineName, AppVersion)`。`Force` は間引きを無視、`OverrideGuard` は大量変更の歯止めを外す。 |
| `RunReport` | `Outcome` (`RunOutcome`: Success / SuccessWithWarnings / Failed / NotRun)、`ExitCode` (0 / 1 / 2)、`Sources` (`SourceReport`: 対象ごとの `Skip`、robocopy の終了コード、集計、退避の数・失敗数、歯止めの判定、空き容量不足の `Space` (必要量と空き)、一覧の後の変更の `UnstagedChanges`)、`NotRunReason` (実行せずの理由、`NotRun` のとき。`NoSourcesConfigured` / `InvalidSettings` / `AnotherRunInProgress` を含む)、`SettingsIssue` (`InvalidSettings` の中身)、`DryRun`、`StartedAt` / `EndedAt`、`DestinationFreeBytes`。 |
| `ProcessRobocopyRunner` / `RealFileSystemProbe` | 実機用の実装。`IRobocopyRunner` / `IFileSystemProbe` は単体テスト用の差し込み口。 |
| `RobocopyStopFailedException` | 取り消しで robocopy を止められたと確かめられなかった。握りつぶさず、利用者に「タスク マネージャーで robocopy.exe を確認」と案内する。取り消し (`OperationCanceledException`) は別に扱う。 |

画面で使うときの注意:

- `RunAsync` の取り消しは各境界で確認される。`OperationCanceledException` が出たら、報告も状態の保存もしない (次回は間引かれずに実行される = 安全側)。
- 実行の結果を `state.json` に残す前に、複製は済んでいる。保存に失敗したら「実行の結果を記録できませんでした」と案内し、複製の失敗とは言い分ける。
- UI の文言は `NotRunReason.NoDestinationConfigured` を「未設定か正しくありません」と書く (下の保留を参照)。
- 文言の手本は `src/TNDBackup.Headless/ReportText.cs`。enum の switch 式は既定の腕 (`_`) を書かずに全部の値を並べる (`Directory.Build.props` で漏れ CS8509 をエラーにしてある)。理由を足したら画面側の switch もビルドで止まる。
- 実行の排他 (`RunLock`、名前付き Mutex) は `RunAsync` の中で取る。画面の「今すぐバックアップ」と予約の実行が重なると、後から来たほうが `NotRun(AnotherRunInProgress)` で返る (待たない)。この報告は dry run と同じく `StateStore.Apply` / `Save` しない (先の実行の記録を古い状態で上書きしないため。Cli の取り決め)。
- 対象 0 件は `NotRun(NoSourcesConfigured)` になる。初回起動 (settings が無い) の案内は画面側で別に扱う (Clamp が不正な対象を黙って落とす件は計画 2 の UI の入力検証で扱い、Clamp に ILogger は足していない)。

## 実装時に決めた主な裁定 (設計書・計画書にも反映済み)

- robocopy の一覧 (`/L`) の判定は**クラス名 (言語) に依存しない**: パスがどちらの root 配下か + ミラー側の存在 (`File.GetAttributes`、FNF/DNF のみ不在) で Extras / New / Overwrites。分類できない行は `Unclassified`、エラー行 (`(0x` + 16 進 8 桁 `)`) は `Errors` に数え、どちらも > 0 でその対象は失敗。集計は見出しでなく固定順でも読む。理由: 日本語 Windows の CP932 では robocopy の出力が日本語になる。
- 保存先の門: 目印 (`.tndbackup\marker.json`) の id 一致が無ければ書かない。Guid.Empty は不一致。壊れた目印は Mismatch。目印の作成は一時ファイルから `File.Move(overwrite:false)` で公開。保存先の階層は `<保存先>\<PC名>\<表示名>` と `<保存先>\<PC名>\_deleted\yyyyMMdd\<表示名>`。
- 退避 (`Staging`) と整理 (`Retention`) の全ファイル操作は `\\?\` 前置 (`Run/LongPath.cs`)。再解析ポイント (ジャンクション) は追わない・触らない。Retention の根は `_deleted` / `logs` 名を要求。退避に 1 件でも失敗したら、その対象の本番 robocopy は実行しない。
- Runner の前提確認: 保存先の設定 → 対象 0 件 (`NoSourcesConfigured`) → 設定の矛盾 (id 無し・id 重複・大文字小文字だけ違う表示名・データの置き場と保存先の重なり → `InvalidSettings`) → 実行の排他 (`AnotherRunInProgress`) → 間引き → 保存先の到達と目印 → PC 名の登録。設定の門と排他は dry run にも効く。
- Runner の対象ごとの順序: MirrorPath → 包含判定 (文字列) → ミラー列挙 → SourceProbe → 包含判定 (実体のパス、`FinalPath`。確かめられなければ失敗 16) → 鎖の再解析ポイント → 一覧 → Unclassified/Errors → 保存先の再確認 → 空き容量 (対象単位、足りなければ失敗 16、`SourceReport.Space`) → 歯止め → (dry run はここまで) → 退避 → 本番 → 本番の集計と一覧の突き合わせ (多ければ警告、`UnstagedChanges`)。取り消しは各境界で確認し、`RobocopyStopFailedException` はそのまま投げ直す。本番の集計が読めなければ exit < 8 でも失敗 (16)。
- Cli: dry run と `NotRun(AnotherRunInProgress)` の結果は `state.json` に書かない。利用者にはスタックトレースを見せず、ログの場所を案内。`SettingsLoadException` は exit 2、`StateLoadException` は Warn して空の状態から。
- 設定 JSON は手書き前提: 省略キーは仕様の既定値、大文字小文字と末尾カンマに寛容。

## 保留 (parked) と申し送り

- TOCTOU (属性確認と移動の間のジャンクション差し替え) は脅威モデル外として受容 → README の制限事項に書く。
- `FileAttributes.ReparsePoint` は重複除去や OneDrive プレースホルダーにも付くため、そういう NAS では旧版が退避されず複製が止まりうる → README/HANDOFF に明記、`LinkTarget` 判定への絞り込みを計画 2 で検討。
- 全対象が Skip でも全体の `LastSuccess` が進む (設計どおり)。計画 2 で間引きの起点にするかを判断。
- `NoDestinationConfigured` は「未設定」と「設定が正しくない」の両方を指す → UI 文言は「未設定か正しくありません」。
- 元側の行ごとの `GetAttributes` は NAS で件数分の往復 (未計測)。Retention の NAS での性能も未計測。
- 各タスクの Minor (deferred) 一覧は台帳の `minor (deferred)` 行を参照 (作者のローカル)。最終レビューで要否を判断済み (下の項目のほかは修正波で対処)。
- **一覧と本番の間の変更 (最終レビュー F1)**: 計画 1 は「検知して警告」(`UnstagedChanges`) まで。旧版を確実に残す完全な解決 (ボリューム シャドウ コピーのスナップショットから複製する、または本番の破壊操作を退避済みの項目に限る) は計画 2 以降で検討する。README の制限事項に記載済み。
- **元が到達不能 (アクセス拒否など) のときの区分 (最終レビュー F6、2026-10-24 に利用者が決定)**: 設計書 6.3 どおり Skip = 警告・exit 0 で、全体の `LastSuccess` は進む (ミラーは変更しないので旧版は失われない)。「外付けが外れている」(Missing) も「アクセス拒否」(Unreachable) も失敗に格上げしない。代わりに計画 2 の通知で補う: **警告の通知** (通知が onFailure だけだと、Skip が続く対象を見逃す。連続日数のトーストを必ず実装する)。
- Process.Start の失敗の理由が終了コード 16 にしか残らない (`ProcessRobocopyRunner.cs` の起動失敗。ログに理由を足すのは計画 2 で)。
- ドライブの根 (`D:\`) を対象にすると、System Volume Information / $RECYCLE.BIN で毎回失敗する → 計画 2 で既定の除外名に入れる。
- `JsonFile.Options` が public な可変 static。`RunAsync` に Clamp を通らない設定 (Sources が null など) を渡すと NullReferenceException (Cli は必ず `SettingsStore.Load` を通すので起きない。画面側も Load / Clamp を通すこと)。
- データの置き場が保存先と同じ・入れ子なら実行しない (`InvalidSettings`/`DataRootOverlap`)。置き場が対象の中にあるのは許す (ユーザー フォルダーの根 `C:\Users\<名前>` を対象にすると、既定の置き場 `%LOCALAPPDATA%\TND\TNDBackup` はその中に入る)。そのときはログと `state.json` も複製される (無害。保存先への書き込みは目印の照合の後という規則は破れない)。
- 実行の排他の Mutex は `Global\` 名前空間 (タスク スケジューラの別のセッションと対話の起動も排他)。`Global\` がアクセス拒否 (UnauthorizedAccessException) なら、別のアカウント・別の昇格状態の実行が同名の Mutex を持っているとみなして `NotRun(AnotherRunInProgress)` (Warn)。IOException のときだけ前置なしの名前 (同じログオン セッションの中だけ) に落として Warn を残す。落ちた実行と `Global\` で取れた別の実行どうしは排他にならない。同じ共有を別の綴り (割り当てたドライブ文字と UNC) で指した実行も別の名前になる (README の制限事項に記載)。
- (解消済み) 後から来た実行の `NotRun(AnotherRunInProgress)` が `state.json` を古い状態で上書きする競合: Cli はこの結果を記録しない (再レビュー M3)。
- **受け入れ確認の項目**: NAS などで `GetFinalPathNameByHandleW` (`FinalPath`) が失敗する環境では、実体のパスでの重なりを確かめられず、毎回全対象が失敗 (16) になりうる。実機の NAS (SMB) と割り当てたドライブで、元・保存先の最終パスが取れることを確かめる。
- `SourceProbe.HasAnyFile` はシンボリック リンクのファイルも「ファイルが有る」に数える (フォルダーのリンクだけたどらない)。
- `SkipReason.InsufficientSpace` を削除したので、開発中に作った `state.json` にこの値が残っていると読めない (`StateLoadException` → Cli は Warn して空の状態から続ける)。配布前なので移行は用意していない。

## 壊しやすいところ

- robocopy の出力形式 (タブ区切り、`/FP`、`/UNILOG` は UTF-16 LE BOM)。フィクスチャは実機ログ。
- `\\?\` 前置と `Path.GetFullPath` の正規化の組み合わせ (末尾空白名、末尾ドットのルート)。
- `.ps1` / `.iss` は UTF-8 BOM + CRLF、ソースは UTF-8 BOM なし LF (`.gitattributes` 済み)。Write ツールが CRLF を出すことがあるので `git ls-files --eol` で確認。
- レビューを Codex に任せたときの `setup refresh had errors` は、Codex 側の古いランタイムの残骸が原因 (このリポジトリの問題ではない。作者のローカルのメモに手順あり)。

## 落とし穴 (計画 2 で踏みやすいもの)

- お試し実行の結果を `state.json` に書かない (Cli の取り決め)。`StateStore.Apply` はお試し実行なら `LastReport` だけを差し替えて最終成功などは動かさないが、お試しの結果を「前回の実行」として残さないため、呼び出し側が `report.DryRun` で `Apply` / `Save` ごと飛ばす。
- 存在確認 (`File.Exists` / `Directory.Exists`) の false を「無い」と読まない。届かない共有・権限のないフォルダーも false になる。`File.GetAttributes` など例外を投げ分ける API を使い、不在と見なすのは FileNotFound / DirectoryNotFound だけ。
- 日付フォルダー名・ログ名は `CultureInfo.InvariantCulture` (和暦 PC 対策。画面側で日付を整形して保存先のパスを作るときも同じ)。
- 利用者に出す文は、確かめた範囲だけを言う (「複製しました」は robocopy の終了コードと集計を見てから)。確認が失敗しても本体の操作が成功していることがある。
- 失敗は終了コード・ログ・画面の結果・通知の 4 か所に出す (設計書 §7-6)。

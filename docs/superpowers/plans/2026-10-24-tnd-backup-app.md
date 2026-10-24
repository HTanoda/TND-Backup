# TND Backup App 実装計画 (計画 2/2: 画面・予約・通知・復元・インストーラー)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 計画 1 で完成した `TNDBackup.Core` の上に、WinUI 3 の画面 (状態・設定・復元)、タスク スケジューラへの予約登録、トースト通知、復元、日本語 UI (英語の雛形つき)、Inno Setup 7 のインストーラーを載せ、`TNDBackup-Setup-1.0.0.exe` を GitHub Releases に出せる状態にする。

**Architecture:** 画面を持たないロジック (通知の判定、予約の XML と COM、保存先の選択の判定、復元の一覧と復元の実行、既知フォルダー、設定の入力検証) はすべて `TNDBackup.Core` に足して xUnit で固める。計画 1 の Cli の中身 (引数・実行の手順・文言) は新しいクラスライブラリ `TNDBackup.Headless` に移し、`TNDBackup.Cli` (開発用) と `TNDBackup.App` (配布物) の両方がそれを呼ぶ。`TNDBackup.App` は WinUI 3 (unpackaged、self-contained) の 1 本の exe で、自前の `Main` が `--run` / `--dry-run` / `--unregister-task` / `--unregister-notifications` を XAML を起動せずに処理し、それ以外で画面を出す。画面は ViewModel (CommunityToolkit.Mvvm) を薄く保ち、Core の型をそのまま表示する。UI は `BackupRunner` を Cli と同じ順序 (Load → RunAsync → Apply → Save、お試し実行と AnotherRunInProgress は Apply / Save しない) で呼ぶ。

**Tech Stack:** .NET 10、WinUI 3 (Windows App SDK 2.5.1、`WindowsPackageType=None`、`WindowsAppSDKSelfContained=true`、`SelfContained=true`、win-x64)、CommunityToolkit.Mvvm 8.4.2、Microsoft.Windows.SDK.BuildTools 10.0.28000.2705、xUnit 2.9.3、Inno Setup 7 (`C:\Program Files\Inno Setup 7\ISCC.exe`)、タスク スケジューラ (COM `Schedule.Service`、XML 定義)、`AppNotificationManager` (Windows App SDK)。

**Spec:** `docs/superpowers/specs/2026-10-22-tnd-backup-design.md` (§6.5〜6.9、§7、§8、§9、§12)。計画 1: `docs/superpowers/plans/2026-10-22-tnd-backup-core.md` (Global Constraints のパス・設定の既定・robocopy 引数・終了コードはそのまま有効)。引き継ぎ: `docs/HANDOFF.md` (Core のエントリと落とし穴)。

## Global Constraints

- 計画 1 の Global Constraints (製作者表記、UTF-8 BOM なし LF、データの置き場、ログ書式、設定の既定と範囲、保存先の階層、robocopy 引数、終了コード、InvariantCulture、§7 の不変条件) はそのまま効く。
- 対応 OS: Windows 10 1809 以降 / Windows 11、x64。`TargetFramework` `net10.0-windows10.0.19041.0`、`TargetPlatformMinVersion` `10.0.17763.0`。管理者権限不要 (インストールも実行も利用者権限、`PrivilegesRequired=lowest`、マニフェスト `asInvoker`)。
- 実行時にネットワークへ出ない。テレメトリ・更新確認なし。NuGet に足してよいのは `Microsoft.WindowsAppSDK` 2.5.1、`Microsoft.Windows.SDK.BuildTools` 10.0.28000.2705、`CommunityToolkit.Mvvm` 8.4.2 だけ (タスク スケジューラのライブラリは入れない)。
- 配布物の実行ファイルは `TNDBackup.exe` 1 本 (利用者の決定)。`TNDBackup.Cli.exe` はリポジトリに残すがインストーラーに入れない。タスク スケジューラは `TNDBackup.exe --run` を呼ぶ。
- 画面の文字列はすべて `src/TNDBackup.App/Strings/ja/Resources.resw`。`Strings/en/Resources.resw` は同じキーで値は日本語のコピー (最初の版は日本語のみ。利用者の決定)。設定画面に「言語」は出さない。
- 画面の用語は設計書 §11 (対象 / 保存先 / 複製 / 退避 / 取り出す / 元の場所に戻す / お試し実行)。「ミラー」「リテンション」「スケジューラ」「state」「マーカー」を画面に出さない (「目印」と言う)。
- 利用者にスタックトレースを見せない。画面には日本語の 1 行 (原因と次の行動) とログの場所。例外の詳細は `logs\app-YYYYMMDD.log` にだけ。
- 破壊的な確認ダイアログは「元の場所へ上書き」と「対象から外れた複製の削除 (除外の残りを含む)」の 2 か所だけ。
- システム フォント、Windows のアクセント色、`theme` (system / light / dark) は settings.json の既存の値。動きを減らすは OS の設定 (`UISettings.AnimationsEnabled`) に従い、アプリ側の設定は持たない。外部 UI ライブラリ・外部フォント・CDN は使わない。アイコンは Segoe Fluent Icons。
- AppId は Task 15 で 1 回だけ採番し、以後変更しない。インストーラー本体は 32-bit のまま、`ArchitecturesAllowed=x64compatible`。`DefaultDirName={localappdata}\Programs\TND Backup`。`[UninstallDelete]` は置かない。
- 版数は `Directory.Build.props` の `Version` が唯一の正。Task 15 で `1.0.0` にする。
- XML 系ファイル (`.xaml` / `.csproj` / `.props` / タスクの XML) のコメント本文に `--` を書かない。`.iss` / `.ps1` は UTF-8 BOM + CRLF。`[Code]` は書かない (必要になったら `inno-setup-packaging` の規則で)。
- Core の既存の公開 API の署名は変えない。足すだけ (下の「Core への変更」)。

## Core への変更 (明示)

既存の公開 API の署名は変えず、次の追加・内部の整理だけを行う。

| Task | 変更 | 種類 |
|---|---|---|
| 1 | `RobocopyArgs.VolumeSystemDirNames` (`System Volume Information` / `$RECYCLE.BIN`) を一覧・本番の両方の `/XD` に常に入れる | 挙動の変更 (ドライブの根を対象にしたときの毎回失敗を直す。HANDOFF の保留) |
| 1 | `ProcessRobocopyRunner(ILogger? log = null)` を足し、起動失敗の理由をログに書く | 追加 (既定ではログなし。既存の呼び出しはそのまま) |
| 5 | `Retention` の再帰削除 (`\\?\`、再解析ポイントをたどらない、読み取り専用の解除) を `internal static class SafeDelete` に抜き出し、`MirrorCleanup` と共用する | 内部の整理 (挙動は `RetentionTests` で固定済み) |
| 7 | `BackupRunner` の設定の門 (id 無し・id 重複・表示名重複・置き場の重なり) を `SettingsGate.FindIssues` に抜き出し、Runner は先頭の 1 件を使う。UI の `SettingsEditor.Validate` も同じ関数を呼ぶ (規則を 2 か所に持たない) | 内部の整理 (判定の順序と結果は `BackupRunnerTests` で固定済み) |
| 3〜9 | 新しい名前空間 `Notifications` / `Scheduling` / `Restore`、`Destination.DestinationSetup` / `MirrorCleanup`、`Sources.KnownFolders` / `FolderSizeEstimator`、`Settings.SettingsEditor` | 追加 |

やらないこと (保留のまま): `FileAttributes.ReparsePoint` 判定の `LinkTarget` への絞り込み (NAS の受け入れ確認で実害が出たら別計画)、一覧と本番の間の変更の完全な解決 (VSS)、全対象 Skip でも全体の `LastSuccess` が進む規則の変更 (設計書 §6.3 の理由どおり維持)。

## 決定済み (設計書 §12 と同じ内容の要約)

- 元フォルダーが Unreachable (アクセス拒否など) → **警告のまま** (利用者)。Core は変えない。
- 英語 UI → **日本語のみ + 英語の雛形** (利用者)。
- 復元 → **§6.5 全部 + 設定なしの復元** (保存先と PC 名を選ぶ)。フォルダー単位の選択はしない (利用者)。設定なしのときは「元の場所に戻す」を使えない (元のパスが分からない)。
- 実行ファイル → **`TNDBackup.exe` 1 本** (利用者)。
- 通知の規則 (設計者): 失敗は即 (`onFailure`)。歯止めは即 (設定で止めない)。目印不一致・目印なし・対象なし・設定の矛盾・保存先未設定は即。保存先が見つからないのは `DestinationMissingSince` からの暦日数が `onDestinationMissingDays` 以上で毎回 (≒ 毎日)。対象の飛ばしは `SourceState.ConsecutiveSkips` が `onDestinationMissingDays` 以上で毎回 (警告つき成功は `LastSuccess` を進めるので間引きが効き、連続回数 ≒ 連続日数。画面の「今すぐ」で水増しされるのは受容)。お試し実行・間引き・別の実行が進行中は通知しない。画面から始めた実行はトーストを出さない (結果は画面にある)。
- 予約の実装手段 (設計者): COM `Schedule.Service` を `dynamic` で呼ぶ (NuGet なし)。定義は XML (`RegisterTask`)、読み戻しも XML、次回予定は `NextRunTime`。「無い」は HRESULT 0x80070002 だけで判定する。
- ドライブの根の既定の除外 (設計者): Core の `RobocopyArgs` が `/XD` に常に入れる (画面には出さない。README に書く)。
- 設定の保存 (設計者): 設定画面は変更のたびに `SettingsStore.Save` (保存ボタンなし)。表示名は編集不可 (フォルダー名から自動、重複は `(2)` で一意化)。同じパスの二重登録は拒否。
- 版数 (設計者): 最初の配布は `1.0.0`。

## Review Focus

仕様が暗に要求するが、どのタスクのテストも直接は踏まない入力。各行のテストは行末のタスクに追加してある。

1. **トーストをクリックしたとき、アプリが既に開いている** → 2 つ目のウインドウを出さず、開いているウインドウを前面にして状態画面を出す。閉じているときは起動して状態画面。→ Task 11 (手動確認) と Task 10 (`SingleInstance`)。
2. **予約の `--run` と画面の「今すぐバックアップ」が重なる** → 後から来たほうが `NotRun(AnotherRunInProgress)`。トーストは出さず、`state.json` を古い状態で上書きせず、画面は自分の結果だけを出す。→ Task 3 (`Decide_AnotherRunInProgress_IsSilent`)、Task 13 (手動確認)。
3. **「元の場所に戻す」で元フォルダーの根が無い (外付けが外れている)** → その対象の項目はすべて失敗「元フォルダーが見つかりません」。根を作らない。→ Task 9 (`ToOriginal_SourceRootMissing_FailsWithoutCreating`)。
4. **同じフォルダーを 2 回追加する、または既存の対象の中のフォルダーを追加する** → 同じパス (大文字小文字を区別せず正規化して同じ) は拒否。入れ子は警告 (二重に複製される) として表示。→ Task 7 (`Validate_DuplicatePath_IsRejected`、`Validate_NestedSources_Warns`)。
5. **予約の実行中にインストーラーで上書きインストールする** → `AppMutex` が画面の錠と `--run` の錠の両方を見て、「終了してから続行」を出す。実行中の exe を差し替えない。→ Task 15 (手動確認)。

---

## ファイル構成

```
src/TNDBackup.Core/
  Robocopy/RobocopyArgs.cs                 (修正) VolumeSystemDirNames を /XD に常に入れる
  Robocopy/ProcessRobocopyRunner.cs        (修正) ILogger? を受け、起動失敗の理由を Error で書く
  Run/SafeDelete.cs                        (新規、Retention から抜き出し) \\?\ の再帰削除
  Settings/SettingsGate.cs                 (新規、BackupRunner から抜き出し) 設定の矛盾の判定
  Settings/SettingsEditor.cs               (新規) 画面の入力検証、対象の追加 (id と一意な表示名)
  Notifications/NotificationPolicy.cs      (新規) 実行結果と状態からトーストの要否を決める (純粋関数)
  Scheduling/TaskDefinition.cs, TaskXml.cs, ITaskScheduler.cs, ComTaskScheduler.cs  (新規)
  Destination/DestinationSetup.cs          (新規) 保存先に選んだフォルダーの判定と目印の作成・引き継ぎ
  Destination/MirrorCleanup.cs             (新規) 対象から外れた複製・除外の残りの列挙と削除
  Sources/KnownFolders.cs, FolderSizeEstimator.cs  (新規)
  Restore/RestoreEntry.cs, RestoreCatalog.cs, RestoreFilter.cs, RestoreRunner.cs  (新規)
src/TNDBackup.Headless/                    (新規、Cli から移動) HeadlessRun.cs, HeadlessArguments.cs, ReportText.cs, IRunObserver.cs, ToastText.cs
src/TNDBackup.Cli/Program.cs               (修正) HeadlessRun を呼ぶだけ
src/TNDBackup.App/                         (新規) WinUI 3
  TNDBackup.App.csproj, app.manifest, Program.cs (自前の Main), App.xaml(.cs), MainWindow.xaml(.cs)
  Assets/app.ico
  Vendor/WindowsAppRuntime/Microsoft.WindowsAppRuntime.Insights.Resource.dll, README.md
  Strings/ja/Resources.resw, Strings/en/Resources.resw, Strings/Strings.cs
  Services/AppServices.cs, SingleInstance.cs, ThemeService.cs, HeadlessLock.cs, FolderPickers.cs
  Services/Notifications/ToastSender.cs, ToastObserver.cs, NotificationRegistration.cs
  ViewModels/StatusViewModel.cs, SettingsViewModel.cs, SourceItemViewModel.cs, RestoreViewModel.cs, RestoreEntryViewModel.cs, Formatters.cs
  Views/StatusPage.xaml, SettingsPage.xaml, RestorePage.xaml, FirstRunPage.xaml
  Controls/DestinationPicker.xaml, SourceList.xaml, SchedulePanel.xaml
installer/setup.iss, installer/build.ps1
tests/TNDBackup.Core.Tests/                 各ファイルに対応する *Tests.cs、Integration/ (CliTests → HeadlessRunTests、ComTaskSchedulerTests)、StringsReswParityTests.cs
docs/manual-test-checklist.md, docs/releases/v1.0.0.md, README.md, THIRD-PARTY-NOTICES.txt, CLAUDE.md, docs/HANDOFF.md
```

---

### Task 1: Core の小さな直し (ドライブの根の既定の除外、robocopy 起動失敗の理由)

**Files:**
- Modify: `src/TNDBackup.Core/Robocopy/RobocopyArgs.cs`, `src/TNDBackup.Core/Robocopy/ProcessRobocopyRunner.cs`
- Test: `tests/TNDBackup.Core.Tests/RobocopyArgsTests.cs`, `tests/TNDBackup.Core.Tests/ProcessRobocopyRunnerTests.cs`

**Interfaces:**
- Produces: `public static readonly IReadOnlyList<string> RobocopyArgs.VolumeSystemDirNames = ["System Volume Information", "$RECYCLE.BIN"]`。`ForList` / `ForMirror` は `/UNILOG:` の直後に必ず `/XD` を出し、その後ろに `VolumeSystemDirNames` → `ExcludeDirNames` → `ExcludePaths` の順で並べる。
- Produces: `public ProcessRobocopyRunner(ILogger? log = null)`。`internal ProcessRobocopyRunner(Action<Process> kill, TimeSpan stopWait, ILogger? log, Func<ProcessStartInfo, Process?> start)` (既存の internal ctor は残して委譲)。起動が例外で失敗したら `log.Error("robocopy", "robocopy.exe を起動できませんでした。", e)`、`null` が返ったら `log.Error("robocopy", "robocopy.exe を起動できませんでした (プロセスが作られませんでした)。")` を書いて 16 を返す。

- [ ] **Step 1: 失敗するテストを書く**

```csharp
[Fact]
public void ForMirror_AlwaysExcludesVolumeSystemFolders_BeforeUserExcludes()
{
    var j = new RobocopyJob(@"D:\", @"E:\b\PC-A\Drive D", [".venv"], [@"D:\big"], @"C:\l\r.log");
    var a = RobocopyArgs.ForMirror(j);
    var xd = a.ToList().IndexOf("/XD");
    Assert.Equal(["/XD", "System Volume Information", "$RECYCLE.BIN", ".venv", @"D:\big"], a.Skip(xd));
}

[Fact]
public void NoUserExcludes_StillEmitsXD_WithVolumeSystemFolders()
{
    var j = new RobocopyJob(@"C:\s", @"E:\m", [], [], @"C:\l\l.log");
    Assert.Equal(["/XD", "System Volume Information", "$RECYCLE.BIN"], RobocopyArgs.ForList(j).TakeLast(3));
    Assert.Equal(["/XD", "System Volume Information", "$RECYCLE.BIN"], RobocopyArgs.ForMirror(j).TakeLast(3));
}

[Fact]
public async Task RunAsync_StartThrows_LogsReason_AndReturnsFatal()
{
    var log = new RecordingLogger(); // Fakes/ に無ければ作る: Info/Warn/Error を (level, module, message, ex) のリストに控える ILogger
    var r = new ProcessRobocopyRunner(p => p.Kill(true), TimeSpan.FromSeconds(1), log,
                                      _ => throw new System.ComponentModel.Win32Exception(2, "見つかりません"));
    Assert.Equal(16, await r.RunAsync([@"C:\a", @"C:\b", "/L"], CancellationToken.None));
    Assert.Contains(log.Entries, e => e.Level == "ERROR" && e.Module == "robocopy" && e.Exception is Win32Exception);
}
```

既存の `NoExcludes_NoXD` は削除し、`ForMirror_HasSpecSwitches_AndExcludes` / `ForList_ExactOrder_WithExcludes` / `OnlyExcludePaths_StillEmitsXD` の期待値に `System Volume Information`、`$RECYCLE.BIN` を `/XD` の直後に足す。

- [ ] **Step 2: テストを実行して失敗を確認**: `dotnet test tests/TNDBackup.Core.Tests -c Debug --filter "FullyQualifiedName~RobocopyArgsTests|FullyQualifiedName~ProcessRobocopyRunnerTests"`。期待: 新しい 3 件が FAIL (期待値の不一致、ctor が無い)。
- [ ] **Step 3: 実装する**: `RobocopyArgs.Build` の `/XD` を無条件にし、`VolumeSystemDirNames` を先頭に。`ProcessRobocopyRunner` に `_log` と `_start` を足し、`Process.Start(psi)` を `_start(psi)` に置き換える。
- [ ] **Step 4: 統合テストを含めて全部実行**: `dotnet test tests/TNDBackup.Core.Tests -c Debug` と `--filter "Category=Integration"`。期待: すべて PASS (実 robocopy で `/XD` の既定が害を出さないことを確かめる)。
- [ ] **Step 5: README の制限事項に 1 行足す**: 「`System Volume Information` と `$RECYCLE.BIN` はどの階層でも複製しません」。
- [ ] **Step 6: コミット**: `git add -A && git commit -m "fix: ドライブの根の System Volume Information / \$RECYCLE.BIN を常に除外し、robocopy の起動失敗の理由をログに残す"`

---

### Task 2: Cli の中身を `TNDBackup.Headless` に移し、結果の観測口を足す

**Files:**
- Create: `src/TNDBackup.Headless/TNDBackup.Headless.csproj` (`net10.0-windows` のクラスライブラリ、Core を参照、`InternalsVisibleTo TNDBackup.Core.Tests`)、`HeadlessRun.cs` (CliApp から)、`HeadlessArguments.cs` (CliArguments から)、`ReportText.cs` (移動)、`IRunObserver.cs`
- Modify: `src/TNDBackup.Cli/Program.cs` (Headless を参照して `HeadlessRun.RunAsync(args, Console.Out)` を呼ぶだけ)、`src/TNDBackup.Cli/TNDBackup.Cli.csproj`、`TNDBackup.sln`、`tests/TNDBackup.Core.Tests/TNDBackup.Core.Tests.csproj` (Headless を参照に足す)
- Delete: `src/TNDBackup.Cli/CliApp.cs`, `CliArguments.cs`, `ReportText.cs`
- Test: `tests/TNDBackup.Core.Tests/Integration/HeadlessRunTests.cs` (CliTests を改名・移植)、`tests/TNDBackup.Core.Tests/ReportTextTests.cs` (名前空間を直す)、`tests/TNDBackup.Core.Tests/HeadlessArgumentsTests.cs` (あれば改名)

**Interfaces:**
- Produces: `namespace TNDBackup.Headless`
  - `public static class HeadlessRun { public static Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, IRunObserver? observer = null); internal static Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, IRunObserver? observer, Action<CancellationTokenSource>? afterRunnerReturned); }`。中身は CliApp と同じ順序 (Load → RunAsync → 表示 → Apply/Save (dry run と AnotherRunInProgress は飛ばす) → 締めの 1 行)。終了コードも同じ。
  - `public interface IRunObserver { void Completed(BackupSettings settings, RunReport report, RunState stateAfter, bool recorded); }`。呼ぶのは報告が得られたときだけ (取り消し・例外・設定の読み込み失敗では呼ばない)。`recorded` は `Save` が成功したとき true (`stateAfter` は保存した状態)。保存しなかった (dry run / AnotherRunInProgress) か保存に失敗したときは false (`stateAfter` は読み込んだ状態)。観測者の例外は `log.TryError` に書いて飲み込み、終了コードを変えない。
  - `public sealed record HeadlessArguments(bool DryRun, bool Force, bool OverrideGuard, string? DataRoot)` に `Parse`、`Usage(string exeName)`、`GuardOverrideCommand(string exeName, string? dataRoot)` (既存の文言を exe 名で組み立てる)。
  - `public static class ReportText` (既存のまま public に)。

- [ ] **Step 1: プロジェクトを作って移す**: Headless プロジェクトを作り、3 ファイルを `git mv` で移して名前空間と型名を変える。Cli の Program は Headless を呼ぶだけにする。sln に足す。
- [ ] **Step 2: 失敗するテストを書く** (HeadlessRunTests に追加。既存の CliTests のケースは `Program.Main` を 1 件だけ残し、残りは `HeadlessRun.RunAsync` を呼ぶ形に変える)

```csharp
sealed class RecordingObserver : IRunObserver
{
    public List<(RunReport Report, RunState After, bool Recorded)> Calls { get; } = [];
    public void Completed(BackupSettings s, RunReport r, RunState after, bool recorded) => Calls.Add((r, after, recorded));
}

[Fact]
public async Task Run_CallsObserver_WithSavedState()
{
    var b = Bench.WithDestinationAndOneSource(); // CliTests の既存のフィクスチャ (架空の元・目印つき保存先・settings.json を作るヘルパー。名前はそのファイルのものに合わせる)
    var obs = new RecordingObserver();
    var exit = await HeadlessRun.RunAsync(["--run", "--data-root", b.Data], TextWriter.Null, obs);
    Assert.Equal(0, exit);
    var call = Assert.Single(obs.Calls);
    Assert.True(call.Recorded);
    Assert.Equal(StateStore.Load(Path.Combine(b.Data, "state.json")), call.After);
}

[Fact]
public async Task DryRun_CallsObserver_NotRecorded_AndWritesNoState()
{
    var b = Bench.WithDestinationAndOneSource();
    var obs = new RecordingObserver();
    await HeadlessRun.RunAsync(["--dry-run", "--data-root", b.Data], TextWriter.Null, obs);
    var call = Assert.Single(obs.Calls);
    Assert.False(call.Recorded);
    Assert.True(call.Report.DryRun);
    Assert.Throws<FileNotFoundException>(() => File.GetAttributes(Path.Combine(b.Data, "state.json")));
}

[Fact]
public async Task ObserverThrows_DoesNotChangeExitCode()
{
    var b = Bench.WithDestinationAndOneSource();
    var exit = await HeadlessRun.RunAsync(["--run", "--data-root", b.Data], TextWriter.Null, new ThrowingObserver());
    Assert.Equal(0, exit);
    Assert.Contains("観測", File.ReadAllText(Directory.GetFiles(Path.Combine(b.Data, "logs"), "app-*.log").Single()));
}
```

- [ ] **Step 3: テストを実行して失敗を確認**: `dotnet test tests/TNDBackup.Core.Tests -c Debug --filter "FullyQualifiedName~HeadlessRunTests"`。期待: 新しい 3 件が FAIL (`IRunObserver` が無い)。
- [ ] **Step 4: 実装する**: `HeadlessRun` に observer の呼び出しを足す (保存の成否を見てから 1 回だけ)。
- [ ] **Step 5: 全テストを実行**: `dotnet test tests/TNDBackup.Core.Tests -c Debug` と `--filter "Category=Integration"`。期待: 計画 1 の 450 件 + 3 件 PASS。
- [ ] **Step 6: HANDOFF の「計画 2 で使う Core のエントリ」の文に「使い方の手本は `src/TNDBackup.Headless/HeadlessRun.cs`」と書き換える。**
- [ ] **Step 7: コミット**: `git add -A && git commit -m "refactor: Cli の中身を TNDBackup.Headless に移し、実行結果の観測口 IRunObserver を足す"`

---

### Task 3: 通知の判定 (Core) と文言 (Headless)

**Files:**
- Create: `src/TNDBackup.Core/Notifications/NotificationPolicy.cs`, `src/TNDBackup.Headless/ToastText.cs`
- Test: `tests/TNDBackup.Core.Tests/NotificationPolicyTests.cs`, `tests/TNDBackup.Core.Tests/ToastTextTests.cs`

**Interfaces:**
- Produces: `namespace TNDBackup.Core.Notifications`
  - `public enum AlertKind { Failed, GuardBlocked, SetupProblem, DestinationMissing, SourcesSkipped }`
  - `public sealed record Alert(AlertKind Kind, NotRunReason Reason, IReadOnlyList<string> DisplayNames, int Days)` (`Reason` は SetupProblem のときだけ意味を持つ。`Days` は DestinationMissing の暦日数と SourcesSkipped の最大の連続回数)。
  - `public static class NotificationPolicy { public static IReadOnlyList<Alert> Decide(BackupSettings settings, RunReport report, RunState stateAfter, DateOnly today); }`
  - 規則 (この順で並べる): (1) `report.DryRun` または `NotRun` が `Throttled` / `AnotherRunInProgress` → 空。(2) `Outcome == Failed` かつ `settings.Notifications.OnFailure` → `Failed` (失敗した対象の表示名)。(3) `Skip == GuardBlocked` の対象があれば `GuardBlocked` (`OnFailure` に関わらず)。(4) `NotRun` が `MarkerMissing` / `MarkerMismatch` / `NoSourcesConfigured` / `InvalidSettings` / `NoDestinationConfigured` / `InsufficientSpace` → `SetupProblem(Reason)`。(5) `NotRun == DestinationUnreachable` → `days = (today - DateOnly.FromDateTime(stateAfter.DestinationMissingSince.Value.LocalDateTime)).Days + 1` (`Since` が null なら 1)。`days >= OnDestinationMissingDays` なら `DestinationMissing(Days: days)`。(6) `Outcome` が Success / SuccessWithWarnings のとき、`Skip` が `None` / `GuardBlocked` 以外で `stateAfter.Sources` の `ConsecutiveSkips >= OnDestinationMissingDays` の対象 → まとめて 1 件の `SourcesSkipped` (`Days` は最大の `ConsecutiveSkips`)。switch 式は既定の腕を書かない。
- Produces: `namespace TNDBackup.Headless`: `public static class ToastText { public static (string Title, string Body) For(Alert a, RunReport report, BackupSettings settings); }` (`report` は SourcesSkipped の理由の文、`settings` は NoDestinationConfigured の言い分けに使う)。文言: Failed「バックアップに失敗しました」/「Documents、Pictures が失敗しました。アプリを開いて結果を確認してください」。GuardBlocked「変更が大きすぎるため止めました」/「Documents の変更が大きすぎます。元フォルダーを確かめてから、状態画面の『このまま実行』で続けてください」。SetupProblem「バックアップを実行できません」/ `ReportText` の NotRun 文言 (「保存先の目印が違います」など)。DestinationMissing「保存先が見つかりません」/「{Days} 日間、保存先に届いていません。外付けドライブや NAS の接続を確かめてください」。SourcesSkipped「バックアップされていない対象があります」/「Documents は {Days} 回続けてバックアップされていません (元フォルダーがありません)」(理由は `stateAfter` でなく `report.Sources` の `Skip` を `ReportText` と同じ文で)。

- [ ] **Step 1: 失敗するテストを書く** (表形式。`Fixtures.Report(...)` / `Fixtures.State(...)` のような小さな組み立て関数をテストファイルの中に書く)

```csharp
[Fact] public void Decide_DryRun_IsEmpty();
[Fact] public void Decide_Throttled_IsEmpty();
[Fact] public void Decide_AnotherRunInProgress_IsSilent();   // Review Focus 2
[Fact] public void Decide_Failed_WithOnFailure_ListsFailedSources();   // 2 対象のうち 1 つが exit 8 → DisplayNames は失敗した 1 つだけ
[Fact] public void Decide_Failed_WithoutOnFailure_IsEmpty_UnlessGuard();   // onFailure false、GuardBlocked の対象あり → GuardBlocked だけ
[Fact] public void Decide_GuardBlocked_IsImmediate();
[Theory] [InlineData(NotRunReason.MarkerMismatch)] [InlineData(NotRunReason.MarkerMissing)] [InlineData(NotRunReason.NoSourcesConfigured)] [InlineData(NotRunReason.InvalidSettings)] [InlineData(NotRunReason.NoDestinationConfigured)]
public void Decide_SetupProblems_AreImmediate(NotRunReason reason);
[Fact] public void Decide_DestinationMissing_Day2_Of3_IsEmpty();   // since = 10/22 12:00、today = 10/23、days=3 → 空
[Fact] public void Decide_DestinationMissing_Day3_Of3_Alerts_WithDays3();   // today = 10/24 → Alert.Days == 3
[Fact] public void Decide_DestinationMissing_SinceNull_CountsAsDay1();
[Fact] public void Decide_SourceSkipped_BelowThreshold_IsEmpty();   // ConsecutiveSkips 2、days 3
[Fact] public void Decide_SourceSkipped_AtThreshold_AlertsOnce_WithAllNames();   // 2 対象とも 3 回 → 1 件、DisplayNames 2 つ、Days 3
[Fact] public void Decide_Order_IsFailedGuardSetupDestinationSources();
```

ToastTextTests: 5 種それぞれ `Title` と `Body` の完全一致 1 件ずつ。

- [ ] **Step 2: 失敗を確認**: `--filter "FullyQualifiedName~NotificationPolicyTests|FullyQualifiedName~ToastTextTests"`。期待: コンパイルエラー。
- [ ] **Step 3: 実装する** (`Decide` は LINQ の純粋関数。日付は `DateOnly` の差だけで、時刻・タイムゾーンの計算をしない)。
- [ ] **Step 4: 成功を確認**: 同じフィルター。期待: 全部 PASS。
- [ ] **Step 5: 変異確認**: `days >= N` を `>` にしてテストが落ちることを見せ、戻す。
- [ ] **Step 6: コミット**: `git commit -am "feat: 通知の判定 (NotificationPolicy) とトーストの文言"`

---

### Task 4: 予約 (タスク スケジューラ) の定義 XML と COM 経由の登録

**Files:**
- Create: `src/TNDBackup.Core/Scheduling/TaskDefinition.cs`, `TaskXml.cs`, `ITaskScheduler.cs`, `ComTaskScheduler.cs`, `TaskSchedulerException.cs`
- Test: `tests/TNDBackup.Core.Tests/TaskXmlTests.cs`, `tests/TNDBackup.Core.Tests/Integration/ComTaskSchedulerTests.cs` (`[Trait("Category","Integration")]`)

**Interfaces:**
- Produces: `namespace TNDBackup.Core.Scheduling`
  - `public sealed record TaskDefinition(string ExePath, string Arguments, TimeOnly DailyAt, bool RunAtLogon)`
  - `public static class TaskXml { public const string TaskName = "TND Backup"; public static string Build(TaskDefinition d, string userId); public static TaskDefinition? TryParse(string xml); }`
    - `Build`: 名前空間 `http://schemas.microsoft.com/windows/2004/02/mit/task`、`version="1.2"`。`RegistrationInfo/Description` = `TND Backup の毎日のバックアップ`。`Triggers/CalendarTrigger`: `StartBoundary` = `2026-01-01T{HH:mm}:00` (固定日付、InvariantCulture。過去の開始でも毎日の予定は次回から効く)、`ScheduleByDay/DaysInterval` = 1。`RunAtLogon` のとき `LogonTrigger/UserId` = userId。`Principals/Principal`: `UserId` = userId、`LogonType` = `InteractiveToken`、`RunLevel` = `LeastPrivilege`。`Settings`: `MultipleInstancesPolicy` = `IgnoreNew`、`DisallowStartIfOnBatteries` = false、`StopIfGoingOnBatteries` = false、`StartWhenAvailable` = true、`RunOnlyIfNetworkAvailable` = false、`ExecutionTimeLimit` = `PT6H`、`Enabled` = true、`Hidden` = false、`WakeToRun` = false。`Actions/Exec`: `Command` = ExePath、`Arguments` = Arguments。XML は `XDocument` で組む (文字列連結しない)。
    - `TryParse`: 上の要素を読み戻す。`CalendarTrigger` が無い・`StartBoundary` の時刻が読めない・`Exec/Command` が無いなら null。`LogonTrigger` の有無で `RunAtLogon`。
  - `public enum TaskStatusKind { Registered, NotRegistered, Unavailable }`
  - `public sealed record TaskStatus(TaskStatusKind Kind, TaskDefinition? Definition, DateTimeOffset? NextRun, string? Error)`
  - `public interface ITaskScheduler { TaskStatus Query(); TaskStatus Register(TaskDefinition d); TaskStatus Unregister(); }`
    - `Register`: 登録してから読み戻し (`Query`) し、`Definition` が `d` と一致しなければ `TaskSchedulerException("予約を登録しましたが、読み戻した内容が一致しません")`。登録に失敗したら `TaskSchedulerException` (InnerException に COMException)。§7-5: 「登録しました」と言ってよいのは読み戻しが一致したとき。
    - `Unregister`: 無ければそのまま `NotRegistered` を返す (冪等)。
  - `public sealed class ComTaskScheduler(ILogger log, string taskName = TaskXml.TaskName) : ITaskScheduler`: `Type.GetTypeFromProgID("Schedule.Service")` → `Activator.CreateInstance` → `dynamic`。`Connect()`、`GetFolder("\\")`。`Query`: `GetTask(taskName)` の `COMException` で `HResult == unchecked((int)0x80070002)` だけを `NotRegistered`、それ以外の例外は `Unavailable(Error: e.Message)` とログ (Warn)。`Definition` は `task.Xml` を `TryParse`。`NextRun` は `task.NextRunTime` (`DateTime`。年が 1900 より前なら null)。`Register`: `RegisterTask(taskName, xml, 6 /* TASK_CREATE_OR_UPDATE */, null, null, 3 /* TASK_LOGON_INTERACTIVE_TOKEN */, null)`。`Unregister`: `DeleteTask(taskName, 0)`。userId は `WindowsIdentity.GetCurrent().User!.Value` (SID)。
  - `public sealed class TaskSchedulerException(string message, Exception? inner = null) : Exception`

- [ ] **Step 1: 失敗するテストを書く**

```csharp
public class TaskXmlTests
{
    static readonly TaskDefinition D = new(@"C:\Users\u\AppData\Local\Programs\TND Backup\TNDBackup.exe", "--run", new TimeOnly(12, 0), true);

    [Fact]
    public void Build_ThenTryParse_RoundTrips()
        => Assert.Equal(D, TaskXml.TryParse(TaskXml.Build(D, "S-1-5-21-1-2-3-1001")));

    [Fact]
    public void Build_HasRequiredSettings()
    {
        var x = XDocument.Parse(TaskXml.Build(D, "S-1-5-21-1-2-3-1001"));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var s = x.Root!.Element(ns + "Settings")!;
        Assert.Equal("IgnoreNew", s.Element(ns + "MultipleInstancesPolicy")!.Value);
        Assert.Equal("false", s.Element(ns + "DisallowStartIfOnBatteries")!.Value);
        Assert.Equal("false", s.Element(ns + "StopIfGoingOnBatteries")!.Value);
        Assert.Equal("true", s.Element(ns + "StartWhenAvailable")!.Value);
        Assert.Equal("PT6H", s.Element(ns + "ExecutionTimeLimit")!.Value);
        var p = x.Root.Element(ns + "Principals")!.Element(ns + "Principal")!;
        Assert.Equal("InteractiveToken", p.Element(ns + "LogonType")!.Value);
        Assert.Equal("LeastPrivilege", p.Element(ns + "RunLevel")!.Value);
        Assert.Equal("2026-01-01T12:00:00", x.Descendants(ns + "CalendarTrigger").Single().Element(ns + "StartBoundary")!.Value);
    }

    [Fact]
    public void Build_WithoutRunAtLogon_HasNoLogonTrigger()
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.Empty(XDocument.Parse(TaskXml.Build(D with { RunAtLogon = false }, "S-1-5-21-1")).Descendants(ns + "LogonTrigger"));
    }

    [Fact]
    public void Build_UsesInvariantTime_UnderJapaneseCalendar()
    {
        CultureInfo.CurrentCulture = new CultureInfo("ja-JP") { DateTimeFormat = { Calendar = new JapaneseCalendar() } };
        Assert.Contains("2026-01-01T03:05:00", TaskXml.Build(D with { DailyAt = new TimeOnly(3, 5) }, "S-1-5-21-1"));
    }

    [Theory] [InlineData("<Task/>")] [InlineData("not xml")]
    public void TryParse_Garbage_ReturnsNull(string xml) => Assert.Null(TaskXml.TryParse(xml));
}

[Trait("Category", "Integration")]
public class ComTaskSchedulerTests
{
    [Fact]
    public void Register_Query_Unregister_RoundTrip()
    {
        var name = "TND Backup Test " + Guid.NewGuid().ToString("N");
        var s = new ComTaskScheduler(new NullLogger(), name);
        var d = new TaskDefinition(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit 0", new TimeOnly(4, 30), false);
        try
        {
            Assert.Equal(TaskStatusKind.NotRegistered, s.Query().Kind);
            var reg = s.Register(d);
            Assert.Equal(TaskStatusKind.Registered, reg.Kind);
            Assert.Equal(d, reg.Definition);
            Assert.NotNull(reg.NextRun);
            Assert.Equal(TaskStatusKind.NotRegistered, s.Unregister().Kind);
            Assert.Equal(TaskStatusKind.NotRegistered, s.Query().Kind);
        }
        finally { try { s.Unregister(); } catch { } }
    }
}
```

- [ ] **Step 2: 失敗を確認**: `--filter "FullyQualifiedName~TaskXmlTests|FullyQualifiedName~ComTaskSchedulerTests"`。期待: コンパイルエラー。
- [ ] **Step 3: 実装する** (`dynamic` の COM 呼び出しは `ComTaskScheduler` の中だけに閉じる。`TryParse` は `XDocument.Parse` の `XmlException` を捕まえて null)。
- [ ] **Step 4: 成功を確認**: 同じフィルター (統合テストは実際にタスクを作って消す。`schtasks /Query /TN "TND Backup Test*"` に残っていないことも目で見る)。期待: PASS。
- [ ] **Step 5: コミット**: `git commit -am "feat: 予約の定義 XML と Schedule.Service (COM) による登録・読み戻し・解除"`

---

### Task 5: 保存先の選択の判定と、対象から外れた複製の整理 (Core)

**Files:**
- Create: `src/TNDBackup.Core/Destination/DestinationSetup.cs`, `src/TNDBackup.Core/Destination/MirrorCleanup.cs`, `src/TNDBackup.Core/Run/SafeDelete.cs` (Retention から抜き出し)
- Modify: `src/TNDBackup.Core/Run/Retention.cs` (削除の実体を `SafeDelete` に委譲。公開の署名は変えない)
- Test: `tests/TNDBackup.Core.Tests/DestinationSetupTests.cs`, `tests/TNDBackup.Core.Tests/MirrorCleanupTests.cs`

**Interfaces:**
- Produces: `namespace TNDBackup.Core.Destination`
  - `public enum DestinationInspection { Unreachable, NotAFolder, MarkerCorrupt, HasMarker, EmptyFolder, NonEmptyFolder }`
  - `public sealed record DestinationInspected(DestinationInspection Kind, MarkerFile? Marker, bool HasThisMachine)` (`HasThisMachine` は `Marker.Machines` に machineName が入っている (OrdinalIgnoreCase)、または `<path>\<machineName>` が有る)。
  - `public static class DestinationSetup { public const string SubfolderName = "TND Backup"; public static DestinationInspected Inspect(string path, string machineName); public static DestinationSettings Adopt(string path, MarkerFile marker); public static DestinationSettings CreateHere(string path, string machineName, string appVersion); public static DestinationSettings CreateSubfolder(string parent, string machineName, string appVersion); }`
    - `Inspect`: `File.GetAttributes` が FNF/DNF → `Unreachable` (フォルダー選択ダイアログから来るので「無い」も作り直さない。設計書 §6.3 の保存先の扱いと同じ)、ほかの例外 → `Unreachable`、`Directory` 属性が無い → `NotAFolder`。`DestinationMarker.TryRead` が `MarkerCorruptException` → `MarkerCorrupt`、目印あり → `HasMarker`。無ければ `Directory.EnumerateFileSystemEntries(path).Any()` で `EmptyFolder` / `NonEmptyFolder` (列挙の例外は `Unreachable`)。
    - `Adopt`: `new DestinationSettings(path, marker.Id)`。`CreateHere`: `DestinationMarker.Create(path, machineName, appVersion)` → settings。`CreateSubfolder`: `Path.Combine(parent, SubfolderName)` を `Directory.CreateDirectory` してから `CreateHere`。既にその名前のフォルダーが有って空でない・目印がある場合は `Inspect` し直すのは呼び出し側 (UI) の責務。
  - `public sealed record CleanupResult(int Deleted, IReadOnlyList<(string Path, string Error)> Failures)`
  - `public sealed class MirrorCleanup(ILogger log) { public IReadOnlyList<string> FindOrphans(DestinationLayout layout, IEnumerable<string> knownDisplayNames); public IReadOnlyList<string> FindExcludedRemnants(string sourceRoot, string mirrorRoot, IReadOnlyList<string> excludeDirNames, IReadOnlyList<string> excludePaths, CancellationToken ct = default); public CleanupResult Delete(DestinationLayout layout, IReadOnlyList<string> directories, CancellationToken ct = default); }`
    - `FindOrphans`: `layout.OrphanMirrors(known)` を完全パスにして返す。
    - `FindExcludedRemnants`: `excludePaths` のうち `sourceRoot` 配下のものを `mirrorRoot` 側のパスに写し、属性で有ることを確かめたものを返す。`excludeDirNames` は `mirrorRoot` を自前で再帰 (`\\?\`、`IgnoreInaccessible`、再解析ポイントは入らない) し、名前が一致 (OrdinalIgnoreCase) したフォルダーを返して、その下には入らない。
    - `Delete`: すべてのパスが `layout.MachineRoot` の直下か配下で、`_deleted` / `.tndbackup` を含まないことを先に確かめ (1 つでも違えば `ArgumentException`、何も消さない)、`SafeDelete.Directory(path)` で消す。消した後に `File.GetAttributes` が DNF/FNF を投げることを確かめてから `Deleted` に数える (§7-5)。失敗は `Failures` に (例外のメッセージ)。
- Produces: `namespace TNDBackup.Core.Run`: `internal static class SafeDelete { public static void Directory(string path, CancellationToken ct = default); }` (`\\?\` 前置、再解析ポイントはたどらず自身だけ消す、読み取り専用を解除)。`Retention` の既存の再帰削除をここへ移す。

- [ ] **Step 1: 失敗するテストを書く**

```csharp
public class DestinationSetupTests
{
    [Fact] public void Inspect_MissingPath_IsUnreachable();
    [Fact] public void Inspect_File_IsNotAFolder();
    [Fact] public void Inspect_EmptyFolder();
    [Fact] public void Inspect_NonEmptyFolder();
    [Fact] public void Inspect_WithMarker_ReturnsMarker_AndThisMachine_FromMarkerList();
    [Fact] public void Inspect_WithMarker_ThisMachine_FromExistingFolder();   // Machines に無いが <path>\PC-A が有る
    [Fact] public void Inspect_CorruptMarker();   // marker.json に "{" を書く
    [Fact] public void CreateHere_WritesMarker_AndSettingsPointToIt();   // DestinationMarker.Verify(path, settings.MarkerId) == Match
    [Fact] public void CreateSubfolder_CreatesTNDBackup_UnderParent();
}

public class MirrorCleanupTests
{
    [Fact] public void FindOrphans_ReturnsFullPaths_ExcludingDeletedAndKnown();
    [Fact] public void FindExcludedRemnants_MapsExcludePaths_AndFindsNamesAtAnyDepth_WithoutDescending();
    [Fact] public void Delete_OutsideMachineRoot_Throws_AndDeletesNothing();   // 1 つだけ外のパスを混ぜる
    [Fact] public void Delete_DeletedDir_Throws();
    [Fact] public void Delete_RemovesReadOnlyFiles_AndLongPaths();   // 270 文字のパス、読み取り専用ファイル
    [Fact] public void Delete_DoesNotFollowJunction();   // Fakes/Junction.cs でミラーの中にジャンクションを作り、先のフォルダーの中身が残ること
}
```

- [ ] **Step 2: 失敗を確認**: `--filter "FullyQualifiedName~DestinationSetupTests|FullyQualifiedName~MirrorCleanupTests"`。期待: コンパイルエラー。
- [ ] **Step 3: `SafeDelete` を抜き出す**: Retention の削除の実体を移し、Retention は呼ぶだけに。`RetentionTests` が変わらず PASS することを確かめる。
- [ ] **Step 4: `DestinationSetup` と `MirrorCleanup` を実装する。**
- [ ] **Step 5: 成功を確認**: 同じフィルター + `RetentionTests`。期待: PASS。
- [ ] **Step 6: コミット**: `git commit -am "feat: 保存先の選択の判定 (DestinationSetup) と対象から外れた複製の整理 (MirrorCleanup)"`

---

### Task 6: 既知フォルダーと概算サイズ (Core)

**Files:**
- Create: `src/TNDBackup.Core/Sources/KnownFolders.cs`, `src/TNDBackup.Core/Sources/FolderSizeEstimator.cs`
- Test: `tests/TNDBackup.Core.Tests/KnownFoldersTests.cs`, `tests/TNDBackup.Core.Tests/FolderSizeEstimatorTests.cs`

**Interfaces:**
- Produces: `namespace TNDBackup.Core.Sources`
  - `public enum KnownFolderKind { Documents, Desktop, Pictures, Videos, Music, Downloads, Contacts, Favorites }` (この順で一覧に出す)
  - `public sealed record KnownFolder(KnownFolderKind Kind, string Path)`
  - `public static class KnownFolders { public static IReadOnlyList<KnownFolder> Resolve(); internal static IReadOnlyList<KnownFolder> Resolve(Func<Guid, string?> getPath); }`。`SHGetKnownFolderPath(ref Guid, 0, IntPtr.Zero, out IntPtr)` を P/Invoke し、失敗 (HRESULT が負) やパスが空のものは一覧から外す。GUID: Documents `FDD39AD0-238F-46AF-ADB4-6C85480369C7`、Desktop `B4BFCC3A-DB2C-424C-B029-7FE99A87C641`、Pictures `33E28130-4E1E-4676-835A-98395C3BC3BB`、Videos `18989B1D-99B5-455B-841C-AB7C74E4DDFC`、Music `4BD8D571-6D19-48D3-BE97-422220080E43`、Downloads `374DE290-123F-4565-9164-39C4925E467B`、Contacts `56784854-C6CB-462B-8169-88E350ACB882`、Favorites `1777F761-68AD-4D8A-87BD-30B759FA33DD`。
  - `public sealed record FolderSizeEstimate(long Bytes, long Files, bool Truncated)`
  - `public static class FolderSizeEstimator { public static FolderSizeEstimate Estimate(string path, IReadOnlyList<string> excludeDirNames, TimeSpan budget, CancellationToken ct = default); }`。`\\?\` 前置、`EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = ReparsePoint }`、`excludeDirNames` と `RobocopyArgs.VolumeSystemDirNames` の名前のフォルダーには入らない (自前の再帰)。`budget` を超えたら途中までの値で `Truncated = true`。取り消しは `OperationCanceledException`。

- [ ] **Step 1: 失敗するテストを書く**

```csharp
[Fact] public void Resolve_SkipsFailedAndEmpty_KeepsOrder();   // 偽の getPath: Documents と Pictures だけ返す → 2 件、順序は enum の順
[Fact] public void Resolve_Real_ReturnsAtLeastDocumentsAndDesktop_AsFullyQualifiedPaths();
[Fact] public void Estimate_SumsFiles_SkipsExcludedNames_AndReparsePoints();   // 3 ファイル + .venv の中の 1 ファイル + ジャンクション先の 1 ファイル → Files 3
[Fact] public void Estimate_ZeroBudget_IsTruncated();   // TimeSpan.Zero → Truncated true
[Fact] public void Estimate_Cancelled_Throws();
```

- [ ] **Step 2: 失敗を確認** → **Step 3: 実装** → **Step 4: 成功を確認** (`--filter "FullyQualifiedName~KnownFoldersTests|FullyQualifiedName~FolderSizeEstimatorTests"`)。
- [ ] **Step 5: コミット**: `git commit -am "feat: 既知フォルダーの実際の場所と概算サイズ"`

---

### Task 7: 設定の入力検証 (Core。Runner の門と同じ規則を 1 か所に)

**Files:**
- Create: `src/TNDBackup.Core/Settings/SettingsGate.cs` (BackupRunner から抜き出し)、`src/TNDBackup.Core/Settings/SettingsEditor.cs`
- Modify: `src/TNDBackup.Core/Run/BackupRunner.cs` (設定の矛盾の判定を `SettingsGate.FindIssues(settings, paths.DataRoot)` の先頭 1 件に置き換える。無ければ従来どおり進む)
- Test: `tests/TNDBackup.Core.Tests/SettingsGateTests.cs`, `tests/TNDBackup.Core.Tests/SettingsEditorTests.cs`

**Interfaces:**
- Produces: `public static class SettingsGate { public static IReadOnlyList<SettingsIssue> FindIssues(BackupSettings s, string dataRoot); }`。順序と条件は現在の BackupRunner と同じ (`MissingId` → `DuplicateId` → `DuplicateDisplayName` → `DataRootOverlap`。有効な対象だけを見る。既存の `BackupRunnerTests` の期待値が変わらないこと)。
- Produces: `namespace TNDBackup.Core.Settings`
  - `public enum SettingsProblemKind { NoDestination, NoEnabledSources, InvalidSourcePath, InvalidDisplayName, DuplicatePath, NestedSources, SourceNestedWithDestination, MissingId, DuplicateId, DuplicateDisplayName, DataRootOverlap }`
  - `public sealed record SettingsProblem(SettingsProblemKind Kind, Guid? SourceId, bool Blocking)` (`Blocking` が true のものがあれば画面の「今すぐバックアップ」「予約を登録」を無効にする。`NestedSources` と `SourceNestedWithDestination` は警告 (false)。それ以外は true)
  - `public static class SettingsEditor { public static IReadOnlyList<SettingsProblem> Validate(BackupSettings s, string dataRoot); public static bool CanAddPath(BackupSettings s, string path, out SettingsProblemKind? reason); public static SourceSettings NewSource(string path, BackupSettings s); public static string DisplayNameFor(string path); }`
    - `Validate`: `Destination` が null → `NoDestination`。有効な対象 0 → `NoEnabledSources`。各対象: パスが空・完全修飾でない (Clamp が黙って落とすもの) → `InvalidSourcePath`。`DestinationLayout.ValidateFolderName` が通らない表示名 → `InvalidDisplayName`。パスが大文字小文字を区別せず正規化して同じ対象が 2 つ → `DuplicatePath`。`PathRelation.IsSameOrNested` で別の対象の中にある → `NestedSources` (警告)。`Destination.Path` と `IsSameOrNested` → `SourceNestedWithDestination` (警告。Runner は飛ばして警告にする)。最後に `SettingsGate.FindIssues` の結果を `MissingId` / `DuplicateId` / `DuplicateDisplayName` / `DataRootOverlap` に写す。
    - `CanAddPath`: 完全修飾でない → `InvalidSourcePath`、既存 (無効を含む) と同じパス → `DuplicatePath`、それ以外は true (入れ子は追加を許し、`Validate` が警告する)。
    - `DisplayNameFor`: 末尾の区切りを除いた最後の要素を `DisplayNames.Normalize`。ドライブの根 (`D:\`) は `Drive D`。UNC の共有の根 (`\\nas\share\`) は共有名。
    - `NewSource`: `Guid.NewGuid()`、`DisplayNames.MakeUnique` で既存 (無効を含む) と一意にした表示名、`Enabled = true`、除外は空。

- [ ] **Step 1: 失敗するテストを書く**

```csharp
public class SettingsGateTests
{
    [Fact] public void FindIssues_ReturnsInRunnerOrder();   // id 無しと表示名重複を同時に → [MissingId, DuplicateDisplayName]
    [Fact] public void FindIssues_IgnoresDisabledSources();
    [Fact] public void FindIssues_DataRootOverlap();
}

public class SettingsEditorTests
{
    [Fact] public void Validate_NoDestination_IsBlocking();
    [Fact] public void Validate_NoEnabledSources_IsBlocking();
    [Fact] public void Validate_InvalidSourcePath_IsBlocking();   // Path = "Documents" (相対)
    [Fact] public void Validate_DuplicatePath_IsRejected();   // Review Focus 4: C:\u\Docs と c:\U\DOCS\ → DuplicatePath (Blocking)
    [Fact] public void Validate_NestedSources_Warns();   // Review Focus 4: C:\u と C:\u\Docs → NestedSources、Blocking false
    [Fact] public void Validate_SourceNestedWithDestination_Warns();
    [Fact] public void Validate_MapsGateIssues();   // 表示名重複 → DuplicateDisplayName
    [Fact] public void CanAddPath_SamePath_False_WithReason();
    [Theory] [InlineData(@"C:\Users\u\Documents", "Documents")] [InlineData(@"D:\", "Drive D")] [InlineData(@"\\nas\share\", "share")] [InlineData(@"C:\x\Docs.", "Docs")]
    public void DisplayNameFor_UsesLeaf_NormalizedAndDriveRootNamed(string path, string expected);
    [Fact] public void NewSource_UniqueName_AndNewId();   // 既存 Documents (無効) があっても "Documents (2)"
}
```

- [ ] **Step 2: 失敗を確認** → **Step 3: `SettingsGate` を抜き出し、`BackupRunnerTests` が変わらず PASS することを確かめる** → **Step 4: `SettingsEditor` を実装** → **Step 5: 成功を確認** (`--filter "FullyQualifiedName~SettingsGateTests|FullyQualifiedName~SettingsEditorTests|FullyQualifiedName~BackupRunnerTests"`)。
- [ ] **Step 6: コミット**: `git commit -am "feat: 設定の入力検証 (SettingsEditor) と Runner の門の共通化 (SettingsGate)"`

---

### Task 8: 復元の一覧 (Core)

**Files:**
- Create: `src/TNDBackup.Core/Restore/RestoreEntry.cs`, `RestoreCatalog.cs`, `RestoreFilter.cs`
- Test: `tests/TNDBackup.Core.Tests/RestoreCatalogTests.cs`, `tests/TNDBackup.Core.Tests/RestoreFilterTests.cs`

**Interfaces:**
- Produces: `namespace TNDBackup.Core.Restore`
  - `public sealed record RestoreEntry(DateOnly? Version, string DisplayName, string RelativePath, long Bytes, DateTimeOffset Modified, string FullPath) { public string FileName => Path.GetFileName(RelativePath); public bool IsCurrent => Version is null; }` (`Version` null = 現在の複製、それ以外は `_deleted\yyyyMMdd` の日付。`FullPath` は `\\?\` なしの完全パス)
  - `public sealed record ScanProgress(int Entries, string CurrentRoot)`
  - `public sealed class RestoreCatalog(ILogger log) { public Task<IReadOnlyList<RestoreEntry>> ScanAsync(DestinationLayout layout, IProgress<ScanProgress>? progress, CancellationToken ct); }`。`MachineRoot` 直下の `_deleted` と `.` で始まる名前以外のフォルダーを現在の複製 (表示名 = フォルダー名)、`_deleted\<yyyyMMdd>\<表示名>` を旧版として歩く。日付が `yyyyMMdd` (InvariantCulture) で読めないフォルダーは Warn して飛ばす。列挙は `\\?\`、`IgnoreInaccessible`、再解析ポイントには入らない。500 件ごとに `progress.Report`。`MachineRoot` が無い (DNF) なら空。それ以外の例外は投げる。
  - `public sealed record RestoreQuery(string? Text, bool IncludeCurrent, DateOnly? Day, string? DisplayName)` (`Day` が非 null なら旧版はその日だけ。`Text` はファイル名と相対パスの部分一致、OrdinalIgnoreCase)
  - `public static class RestoreFilter { public static IReadOnlyList<RestoreEntry> Apply(IReadOnlyList<RestoreEntry> all, RestoreQuery q); public static IReadOnlyList<DateOnly> Days(IReadOnlyList<RestoreEntry> all); }` (`Days` は降順、重複なし)

- [ ] **Step 1: 失敗するテストを書く**

```csharp
[Fact] public async Task Scan_ListsCurrentAndDeleted_WithVersionsAndRelativePaths();   // PC-A\Documents\a\b.txt、PC-A\_deleted\20261020\Documents\a\b.txt、PC-A\_deleted\20261021\Pictures\c.jpg → 3 件、Version null / 10-20 / 10-21
[Fact] public async Task Scan_SkipsUnparsableDayFolder_AndDotFolders_AndJunctions();
[Fact] public async Task Scan_MissingMachineRoot_IsEmpty();
[Fact] public async Task Scan_ReportsProgress_Every500();   // 1200 ファイル → Report が 2 回以上
[Fact] public async Task Scan_LongPaths();   // 270 文字
[Fact] public void Apply_Text_IsCaseInsensitive_OnNameAndPath();
[Fact] public void Apply_Day_FiltersDeletedOnly_IncludeCurrentKeepsCurrent();
[Fact] public void Days_Descending_Distinct();
```

- [ ] **Step 2: 失敗を確認** → **Step 3: 実装** → **Step 4: 成功を確認** (`--filter "FullyQualifiedName~RestoreCatalogTests|FullyQualifiedName~RestoreFilterTests"`)。
- [ ] **Step 5: コミット**: `git commit -am "feat: 復元の一覧 (現在の複製と退避の走査) と絞り込み"`

---

### Task 9: 復元の実行 (Core)

**Files:**
- Create: `src/TNDBackup.Core/Restore/RestoreRunner.cs`
- Test: `tests/TNDBackup.Core.Tests/RestoreRunnerTests.cs`

**Interfaces:**
- Produces: `namespace TNDBackup.Core.Restore`
  - `public enum RestoreMode { Extract, ToOriginal }`、`public enum ConflictPolicy { Overwrite, SkipExisting }`
  - `public sealed record RestoreResult(int Restored, int Skipped, IReadOnlyList<(RestoreEntry Entry, string Error)> Failures)`
  - `public sealed class RestoreRunner(ILogger log)`:
    - `public static string ExtractRoot(string desktopPath, DateTimeOffset now)` → `<desktop>\復元\yyyyMMdd-HHmmss` (InvariantCulture)。
    - `public int CountConflicts(IReadOnlyList<RestoreEntry> entries, IReadOnlyDictionary<string, string> sourcePathsByDisplayName)` → 元の場所に既にあるファイルの数 (`File.GetAttributes` が投げなければ有る。見に行けないものも「有る」に数える: 上書きの確認を出す側に倒す)。
    - `public Task<RestoreResult> RestoreAsync(IReadOnlyList<RestoreEntry> entries, RestoreMode mode, string? extractRoot, IReadOnlyDictionary<string, string> sourcePathsByDisplayName, ConflictPolicy conflicts, IProgress<int>? progress, CancellationToken ct)`。
    - Extract: 先は `<extractRoot>\<DisplayName>\<RelativePath>`。`extractRoot` は呼び出し側が作っていなくてもここで作る。
    - ToOriginal: 先は `<sourcePaths[DisplayName]>\<RelativePath>`。表示名が辞書に無い → その項目は失敗「元の場所が設定にありません」。元の根 (`sourcePaths[...]`) の属性が読めない・Directory でない → その表示名の項目はすべて失敗「元フォルダーが見つかりません」で、**フォルダーを作らない** (Review Focus 3)。
    - 共通: 先の親フォルダーの鎖のうち既にあるものに再解析ポイントがあれば失敗「再解析ポイント」。先が有って `SkipExisting` → `Skipped`。`File.Copy(\\?\src, \\?\dst, overwrite: true)` の後、先の `FileInfo.Length` が元と一致することを確かめて `Restored` に数える (一致しなければ失敗「コピー後の確認で大きさが一致しません」。§7-5)。1 件ごとに `progress.Report(処理済み件数)`。取り消しは項目の境界で確認し、`OperationCanceledException` を投げる (途中までの復元は残す)。
    - `internal RestoreRunner(ILogger log, Action<string, string, bool> copy)` (テストでコピーを差し替える)。

- [ ] **Step 1: 失敗するテストを書く**

```csharp
[Fact] public async Task Extract_CopiesUnderDisplayNameAndRelativePath_AndVerifies();
[Fact] public async Task ToOriginal_Overwrite_ReplacesExisting();
[Fact] public async Task ToOriginal_SkipExisting_CountsSkipped();
[Fact] public async Task ToOriginal_SourceRootMissing_FailsWithoutCreating();   // Review Focus 3: 根の無いドライブ文字 (存在しないフォルダー名でよい) → Failures に全件、Directory が作られない
[Fact] public async Task ToOriginal_UnknownDisplayName_Fails();
[Fact] public async Task Restore_ReparsePointInTargetChain_Fails();   // Fakes/Junction.cs
[Fact] public async Task Restore_LongPath_270Chars();
[Fact] public async Task Restore_CopyProducesWrongSize_IsFailure_NotRestored();   // 差し込んだ copy が短いファイルを書く
[Fact] public void CountConflicts_CountsExistingOnly();
[Fact] public void ExtractRoot_IsInvariant_UnderJapaneseCalendar();
```

- [ ] **Step 2: 失敗を確認** → **Step 3: 実装** → **Step 4: 成功を確認** (`--filter "FullyQualifiedName~RestoreRunnerTests"`)。
- [ ] **Step 5: 変異確認**: 大きさの照合を外してテスト `Restore_CopyProducesWrongSize_IsFailure_NotRestored` が落ちることを見せ、戻す。
- [ ] **Step 6: コミット**: `git commit -am "feat: 復元の実行 (取り出す / 元の場所に戻す、上書きの方針、効果の確認)"`

---

### Task 10: WinUI 3 アプリの骨組み (1 本の exe、自前の Main、単一起動、ナビゲーション、テーマ、文字列リソース)

**Files:**
- Create: `src/TNDBackup.App/TNDBackup.App.csproj`, `app.manifest`, `Program.cs`, `App.xaml`, `App.xaml.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`, `Assets/app.ico` (仮のアイコンでよい。日本語ファイル名は作らない)、`Strings/ja/Resources.resw`, `Strings/en/Resources.resw`, `Strings/Strings.cs`, `Services/AppServices.cs`, `Services/SingleInstance.cs`, `Services/HeadlessLock.cs`, `Services/ThemeService.cs`, `Views/StatusPage.xaml(.cs)`, `Views/SettingsPage.xaml(.cs)`, `Views/RestorePage.xaml(.cs)` (この Task では見出しだけの空ページ)
- Modify: `TNDBackup.sln`
- Test: `tests/TNDBackup.Core.Tests/StringsReswParityTests.cs`

**Interfaces:**
- csproj: TND Shuttle の `TNDShuttle.App.csproj` を手本に。`OutputType WinExe`、`TargetFramework net10.0-windows10.0.19041.0`、`TargetPlatformMinVersion 10.0.17763.0`、`AssemblyName TNDBackup`、`RootNamespace TNDBackup.App`、`ApplicationManifest app.manifest`、`ApplicationIcon Assets\app.ico`、`RuntimeIdentifier win-x64`、`UseWinUI true`、`EnableMsixTooling true`、`WindowsPackageType None`、`WindowsAppSDKSelfContained true`、`SelfContained true`、`<DefineConstants>$(DefineConstants);DISABLE_XAML_GENERATED_MAIN</DefineConstants>`、PackageReference 3 つ (Global Constraints)。`Core` と `Headless` を参照。`Assets\app.ico` を出力にコピー。
- `app.manifest`: Shuttle と同じ (supportedOS 5 つ、PerMonitorV2、`longPathAware true`、`asInvoker`)。
- `Program.cs`: `[STAThread] static int Main(string[] args)`。
  - `args` に `--run` または `--dry-run` があれば: `HeadlessLock.TryAcquire()` (下) を握り、`Console.OutputEncoding = UTF8` (IOException は無視)、`HeadlessRun.RunAsync(args, Console.Out, observer: null)` (Task 11 で `ToastObserver` に差し替える) の終了コードを返す。
  - `--unregister-task` → `new ComTaskScheduler(NullLogger).Unregister()`。例外は `Debug.WriteLine` して 0 を返す (アンインストールを止めない)。
  - `--unregister-notifications` → Task 11 で実装 (この Task では 0 を返す)。
  - 上のどれでもなく引数があれば `HeadlessArguments.Usage("TNDBackup.exe")` を標準出力に出して 2。
  - 引数なし: `WinRT.ComWrappersSupport.InitializeComWrappers(); Application.Start(_ => { SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread())); new App(); }); return 0;`
- `Services/SingleInstance.cs`: Shuttle の `SingleInstance` をコピーして名前を変える。GUID は Task 15 で採番する AppId と同じ値にする (この Task では `TODO` でなく仮の GUID を 1 つ生成して入れ、Task 15 で AppId に採用する)。錠 `Local\TNDBackup.SingleInstance.<GUID>`、前面化のイベント `Local\TNDBackup.Activate.<GUID>`。2 つ目の起動はイベントを叩いて 0 で終わる。1 つ目はイベントを待つスレッドで `MainWindow.Activate()` を UI スレッドに載せる。
- `Services/HeadlessLock.cs`: `Local\TNDBackup.Headless.<GUID>` の `Mutex` を `--run` / `--dry-run` の間だけ握る (インストーラーの `AppMutex` 用。排他には使わない: 排他は Core の `RunLock`)。
- `Services/AppServices.cs`: `AppPaths.Default`、フォルダー作成、`DailyFileLogger`、`SettingsStore.Load` (壊れていれば起動時に 1 行の案内と「設定ファイルを開く」ボタンのダイアログを出し、既定の設定で続ける。上書き保存はしない)、`StateStore.Load` (壊れていれば Warn して `RunState.Empty`)。初回起動 (`settings.json` の属性が FNF) を `IsFirstRun` に持つ (Unreachable なら false で、状態画面に案内を出す)。
- `Services/ThemeService.cs`: `settings.Theme` (`system` / `light` / `dark`) を `RootGrid.RequestedTheme` に写す。`system` は `ElementTheme.Default`。キャプション ボタンの色は Shuttle の `ApplyCaptionButtonColors` と同じ。
- `MainWindow.xaml`: Shuttle と同じ構成 (`AppTitleBar` + `NavigationView` `PaneDisplayMode=LeftCompact`、`IsSettingsVisible=False`)。項目は 状態 (`&#xE946;`) / 設定 (`&#xE713;`) / 復元 (`&#xE777;`)、`x:Uid` で文字列。初回起動なら最初に `FirstRunPage` (Task 13)、そうでなければ `StatusPage`。最小サイズ 900×600。
- 文字列: `Strings/ja/Resources.resw` と `Strings/en/Resources.resw` (同じキー、値は日本語のコピー)。XAML は `x:Uid="Nav_Status"` + キー `Nav_Status.Content` の形。コードは `Strings.Get("Key")` (`Microsoft.Windows.ApplicationModel.Resources.ResourceLoader`)。キーの命名は `<画面>_<要素>` (`Status_Title`、`Settings_DestinationPick`、`Restore_Extract`)。
- `StringsReswParityTests` (TNDrop の `StringsResxParityTests` の方式。sln まで上って `src/TNDBackup.App` を見つける):
  - ja と en の `<data name>` の集合が一致する。
  - `Views/**/*.xaml` と `Controls/**/*.xaml` の `x:Uid="X"` ごとに、`X.` で始まるキーが ja に 1 つ以上ある。
  - `**/*.cs` の `Strings.Get("K")` の `K` が ja にある。
  - 比較関数が実際に差を検出することを合成データで確かめる (TNDrop と同じ 2 件)。

- [ ] **Step 1: TND Shuttle の `TNDShuttle.App.csproj`、`app.manifest`、`Program` 相当 (`App.xaml.cs` の冒頭)、`SingleInstance.cs`、`MainWindow.xaml(.cs)`、`ThemeService.cs` を読む** (流用元。読むだけ)。
- [ ] **Step 2: `StringsReswParityTests` を書き、ja/en の resw が無い状態で FAIL することを確かめる。**
- [ ] **Step 3: プロジェクト一式を作る** (上の Interfaces どおり。ページは見出しだけ)。`dotnet build TNDBackup.sln -c Debug -p:Platform=x64` が通ること。
- [ ] **Step 4: 単体テストを実行**: `dotnet test tests/TNDBackup.Core.Tests -c Debug --filter "FullyQualifiedName~StringsReswParityTests"`。期待: PASS。
- [ ] **Step 5: 手動確認 (Debug の exe)**:
  - `TNDBackup.exe --dry-run --data-root %TEMP%\tndb-app` → 標準出力に「実行しませんでした (保存先が設定されていません)」、終了コード 2、`%TEMP%\tndb-app\logs\app-*.log` ができる。
  - `TNDBackup.exe --bogus` → 使い方が出て終了コード 2。
  - `TNDBackup.exe` → ウインドウが開き、左に 状態 / 設定 / 復元。もう 1 回 `TNDBackup.exe` → 2 つ目は開かず、1 つ目が前面に出る。
  - Windows の設定でダーク テーマにすると追従する。
- [ ] **Step 6: コミット**: `git add -A && git commit -m "feat: WinUI 3 アプリの骨組み (自前の Main、単一起動、ナビゲーション、テーマ、文字列リソースの一致テスト)"`

---

### Task 11: トースト通知 (登録、送信、クリックで前面化、アンインストール時の解除)

**Files:**
- Create: `src/TNDBackup.App/Services/Notifications/ToastSender.cs`, `ToastObserver.cs`, `NotificationRegistration.cs`, `src/TNDBackup.App/Vendor/WindowsAppRuntime/Microsoft.WindowsAppRuntime.Insights.Resource.dll`, `src/TNDBackup.App/Vendor/WindowsAppRuntime/README.md`
- Modify: `src/TNDBackup.App/Program.cs` (`--run` に `ToastObserver` を渡す。`--unregister-notifications`)、`TNDBackup.App.csproj` (Vendor の DLL を `None Include` + `Link` + `CopyToOutputDirectory=PreserveNewest`)、`App.xaml.cs` (起動時に登録、クリックで前面化と状態画面)

**Interfaces:**
- `ToastSender`: `bool IsSupported => AppNotificationManager.IsSupported()`、`void Register(Action? onInvoked)` (`NotificationInvoked` の購読を `Register("TND Backup", app.ico の Uri)` より**前**に行う)、`void Show(string title, string body)` (`AppNotificationBuilder().AddText(title).AddText(body)`)。
- `ToastObserver : IRunObserver`: `Completed` で `NotificationPolicy.Decide(settings, report, stateAfter, DateOnly.FromDateTime(DateTimeOffset.Now.LocalDateTime))` → 各 `Alert` を `ToastText.For` で文にして `Show`。`IsSupported` が false なら何もしないでログに Warn 1 行。`Register(null)` は `Show` の前に 1 回 (画面なしプロセスでも登録が要る。`Unregister` は呼ばない: 登録を消すとクリックで起動できない)。
- `NotificationRegistration.UnregisterAll()`: Shuttle の `--unregister-notifications` の処理 (exe パスの `AppUserModelId` キーが有るときだけ `UnregisterAll()` を呼んでからキーを消す。無いときは何もしない: 無い状態で `UnregisterAll()` を呼ぶと空のキーが増える)。
- `App.xaml.cs`: 通常起動の最初に `ToastSender.Register(onInvoked: () => UI スレッドで MainWindow を前面化し 状態 に移動)`。
- Vendor の DLL: Shuttle の `src/TNDShuttle.App/Vendor/WindowsAppRuntime/` から同じ版 (2.5.1、SHA-256 `FD3B03BE01FCEC958CFABADCA9E1A301B4D15392DFB9B7C56A9907051D9A30BE`) をコピーし、README も写して「出所・版・外す条件」を書く。

- [ ] **Step 1: Shuttle の `AppNotificationToastSender.cs`、`App.xaml.cs` の `--unregister-notifications`、Vendor の README を読む** (読むだけ)。
- [ ] **Step 2: 実装する** (上の Interfaces)。`Get-FileHash` で DLL の SHA-256 が一致することを確かめる。
- [ ] **Step 3: 手動確認 (Debug の exe、`--data-root %TEMP%\tndb-app`)**:
  - `settings.json` に `destination` を架空の目印 id (`markerId` を別の GUID) で書き、保存先は目印つきで作っておく → `TNDBackup.exe --run --data-root ...` → トースト「バックアップを実行できません / 保存先の目印が違います」。終了コード 2。
  - `notifications.onDestinationMissingDays` を 1 にして保存先を存在しないドライブに → `--run` → トースト「保存先が見つかりません / 1 日間、…」。
  - トーストをクリック: アプリが閉じているとき → 起動して状態画面。アプリが開いているとき → 2 つ目を出さず前面化 (Review Focus 1)。
  - `TNDBackup.exe --unregister-notifications` → `HKCU\Software\Classes\AppUserModelId\<exe パスの \ を . にした名前>` が消える。もう 1 回呼んでもキーが増えない。
  - `--dry-run` ではトーストが出ない。
- [ ] **Step 4: コミット**: `git add -A && git commit -m "feat: トースト通知 (画面なし実行からの送信、クリックで前面化、アンインストール時の解除)"`

---

### Task 12: 設定画面

**Files:**
- Create: `src/TNDBackup.App/ViewModels/SettingsViewModel.cs`, `SourceItemViewModel.cs`, `Formatters.cs` (サイズ・日時の表示。`ReportText.Size` を使う)、`Controls/DestinationPicker.xaml(.cs)`, `Controls/SourceList.xaml(.cs)`, `Controls/SchedulePanel.xaml(.cs)`, `Services/FolderPickers.cs` (`FolderPicker` + `WinRT.Interop.InitializeWithWindow`)
- Modify: `Views/SettingsPage.xaml(.cs)`, `Strings/*/Resources.resw`

**Interfaces:**
- `SettingsViewModel` (`ObservableObject`): `BackupSettings Current` を保持し、変更のたびに `SettingsStore.Save(paths.SettingsPath, SettingsStore.Clamp(next))` → 成功したら `Current = next`。保存に失敗したら InfoBar「設定を保存できませんでした。詳細はログ (…) を確認してください」で `Current` は戻す。`IReadOnlyList<SettingsProblem> Problems` (`SettingsEditor.Validate`) と `bool CanRun` (`Blocking` なし)。
  - 保存先: `PickDestinationAsync()`: フォルダー選択 → `DestinationSetup.Inspect(path, Environment.MachineName)` →
    - `HasMarker` → ダイアログ「この保存先を使う」(HasThisMachine なら「この PC の複製を引き継ぎます」を添える) → `Adopt`。
    - `EmptyFolder` → `CreateHere`。
    - `NonEmptyFolder` → ダイアログ「空ではないので、中に『TND Backup』フォルダーを作って使います」(OK / やめる) → `CreateSubfolder`。作った先が既に有って空でない・目印がある場合は、その先をもう 1 回 `Inspect` して同じ分岐に通す。
    - `Unreachable` / `NotAFolder` / `MarkerCorrupt` → InfoBar (「保存先に届きません」「フォルダーではありません」「保存先の目印が壊れています (`.tndbackup\marker.json`)。別のフォルダーを選ぶか、目印のフォルダーを取り除いてください」)。
    - 置き場の重なり: 選んだパスが `PathRelation.IsSameOrNested(paths.DataRoot, path)` なら拒否「設定とログの置き場 (…) と重なるフォルダーは保存先にできません」(Core の門が二重に守る)。
  - 対象: 既知フォルダー (`KnownFolders.Resolve()`) をチェック付きで並べ、チェック = `SettingsEditor.NewSource` で追加 / 外す = その対象を削除 (複製は残り、状態画面に「対象から外れた複製」として出る)。「フォルダーを追加」= フォルダー選択 → `CanAddPath` が false なら InfoBar (理由別の文) → `NewSource`。各対象の行: 有効のトグル、表示名 (編集不可)、パス、概算サイズ (`FolderSizeEstimator.Estimate(path, excludeDirNames, 60 秒)` をバックグラウンドで。計算中は「計算中」、`Truncated` なら「X GB 以上」)、除外の編集 (名前の一覧はテキスト、パスはフォルダー選択で対象の中だけ)、削除。
  - 保持日数 (`NumberBox` 1〜365)、実行時刻 (`TimePicker`、分単位)、ログオン時に実行 (トグル)、通知 (失敗を通知 / 続いたら通知する日数 1〜30)、テーマ (`ComboBox`: Windows の設定に従う / ライト / ダーク → `ThemeService`)。`minHoursBetweenRuns` と `bigChangeGuard` は画面に出さない (JSON で変えられる)。
  - 予約 (`SchedulePanel`): `ComTaskScheduler.Query()` の表示 (登録済み + 次回予定 / 未登録 / 確かめられませんでした)。「予約を登録」= `Register(new TaskDefinition(Environment.ProcessPath!, "--run", TimeOnly.Parse(DailyAt), RunAtLogon))` → 読み戻しが一致したときだけ「登録しました」。「予約を解除」= `Unregister`。実行時刻 / ログオン時を変えたとき、登録済みなら自動で再登録し、結果を InfoBar に出す。`CanRun` が false のとき「予約を登録」は無効 (理由を横に表示)。
- コントロール (`DestinationPicker` / `SourceList` / `SchedulePanel`) は設定画面と Task 13 の初回の案内の両方から使えるよう、`SettingsViewModel` を受け取る `UserControl` にする。
- 文言の例 (resw): 「保存先を選ぶ」「空のフォルダーか、以前この PC で使った保存先を選んでください」「対象を選ぶ」「毎日の予約を登録する」。

- [ ] **Step 1: 実装する** (上の Interfaces。文字列は resw に、`StringsReswParityTests` が PASS し続けること)。
- [ ] **Step 2: ビルドと単体テスト**: `dotnet build TNDBackup.sln -c Debug -p:Platform=x64` と `dotnet test tests/TNDBackup.Core.Tests -c Debug`。
- [ ] **Step 3: 手動確認 (Debug、`%LOCALAPPDATA%\TND\TNDBackup` を一時的に退避してから)**:
  - 空のフォルダーを保存先に選ぶ → `.tndbackup\marker.json` ができる。中身のあるフォルダー → `TND Backup` サブフォルダーが作られる。目印のあるフォルダー → 「この保存先を使う」。
  - Documents をチェック → 対象に入り、概算サイズが出る。同じフォルダーを「フォルダーを追加」で選ぶ → 拒否の案内。Documents の中のフォルダーを追加 → 警告 (入れ子)。
  - 実行時刻を 03:05 にして「予約を登録」→ `schtasks /Query /TN "TND Backup" /XML` に `03:05:00` と `--run`、`InteractiveToken`。時刻を変えると再登録される。「予約を解除」で消える。
  - 対象を全部外す → 「今すぐバックアップ」「予約を登録」が無効になり理由が出る。
  - `settings.json` を壊す (`{`) → 起動時に 1 行の案内、既定で続く、上書きされない。
- [ ] **Step 4: コミット**: `git add -A && git commit -m "feat: 設定画面 (保存先・対象・除外・予約・通知・テーマ)"`

---

### Task 13: 状態画面 (結果、今すぐ / お試し / 中止、保存先の状態、対象から外れた複製) と初回の案内

**Files:**
- Create: `src/TNDBackup.App/ViewModels/StatusViewModel.cs`, `Services/StateWatcher.cs`, `Views/FirstRunPage.xaml(.cs)`
- Modify: `Views/StatusPage.xaml(.cs)`, `MainWindow.xaml.cs` (初回は `FirstRunPage`)、`Strings/*/Resources.resw`

**Interfaces:**
- `StatusViewModel`:
  - 表示: 最終成功 (`state.LastSuccess` を「N 時間前」/「N 日前」。48 時間を超えたら赤)、今回の結果 (`state.LastReport` を `ReportText.SourceLines` + `FinalLine` で。`GuardOverrideCommand` の代わりに「このまま実行」ボタン)、次回予定 (`ComTaskScheduler.Query().NextRun`。未登録なら「予約が登録されていません」)、保存先 (パス、`DestinationProbe.Check` の結果: 接続中 / 見つからない (`DestinationMissingSince` からの日数つき) / 目印が違う、空き容量 `FreeBytes` が -1 なら「不明」)、`_deleted` の日数 (`DeletedRoot` 直下の `yyyyMMdd` フォルダー数) と容量 (バックグラウンドで `FolderSizeEstimator.Estimate(DeletedRoot, [], 60 秒)`)、対象ごとの前回集計 (`LastReport.Sources` と `state.Sources` の `ConsecutiveSkips` → 「Documents は 3 回続けてバックアップされていません」)、対象から外れた複製 (`MirrorCleanup.FindOrphans`) と「除外の残りを調べる」(`FindExcludedRemnants` を全対象で)。
  - 実行: `RunNowAsync()` = `RunOptions(DryRun:false, Force:true, OverrideGuard:false, Environment.MachineName, AppVersion)`。`ContinueDespiteGuardAsync()` = `OverrideGuard:true` (前回の報告に `GuardBlocked` があるときだけ表示)。`DryRunAsync()` = `DryRun:true`。いずれも: `SettingsStore.Load` → `StateStore.Load` → `new BackupRunner(paths, new RealFileSystemProbe(), new ProcessRobocopyRunner(log), log, () => DateTimeOffset.Now).RunAsync(settings, state, options, progress, cts.Token)` → 表示 → `report.DryRun == false && report.NotRun != AnotherRunInProgress` のときだけ `StateStore.Save(paths.StatePath, StateStore.Apply(state, report))` (失敗したら「実行の結果を記録できませんでした」)。`OperationCanceledException` → 「中断しました」、記録しない。`RobocopyStopFailedException` → 「robocopy を停止できませんでした。タスク マネージャーで robocopy.exe を確認してください」。ほかの例外 → 「処理に失敗しました。詳細はログ (…)」。実行中はボタンを無効にして進捗 (`IProgress<string>`) と「中止」を出す。画面からの実行はトーストを出さない。
  - `StateWatcher`: `FileSystemWatcher` で `state.json` の変更を 500 ms デバウンスして再読み込み (予約の実行が終わったら画面が更新される)。ウインドウのアクティブ化でも再読み込み。
  - ボタン: 保存先を開く (`explorer.exe <MachineRoot>`。無ければ `Destination.Path`)、ログを開く (`explorer.exe <LogDir>`)、対象から外れた複製を削除 (ContentDialog に名前を列挙して確認 → `MirrorCleanup.Delete` → 結果の件数。失敗はログの案内)。
  - 保存先未設定のとき: 「保存先が設定されていません」(設計書 §6.3 の `NoDestinationConfigured` の 2 通りを `settings.Destination is null` で言い分ける) と設定へのリンク。
- `FirstRunPage`: 4 段 (保存先 → 対象 → お試し実行 → 予約登録) を縦の段で出し、各段は Task 12 の `DestinationPicker` / `SourceList` / `StatusViewModel.DryRunAsync` の結果表示 / `SchedulePanel` を使い回す (別の画面を作り込まない)。「あとで」で状態画面へ。完了したら以後は出さない (`AppServices.IsFirstRun` = settings.json の属性が FNF)。文言の例: 「お試し実行で、何が複製されるかを確かめる」。

- [ ] **Step 1: 実装する。**
- [ ] **Step 2: ビルドと単体テスト** (Task 12 と同じコマンド)。
- [ ] **Step 3: 手動確認 (架空の元と目印つき保存先)**:
  - `%LOCALAPPDATA%\TND\TNDBackup` を一時的に退避して起動 → 初回の案内が出る。4 段を通すと `settings.json` と予約ができ、次の起動では状態画面になる。「あとで」で抜けられる。
  - 「お試し実行」→ コピー件数と退避件数が出て、保存先に何も書かれない (`_deleted` ができない、`state.json` が変わらない)。
  - 「今すぐバックアップ」→ 進捗が流れ、完了後に対象ごとの行と「完了 (すべて成功)」、最終成功が「0 分前」。保存先に複製がある。
  - 実行中に「中止」→ 「中断しました」、`state.json` は変わらない、robocopy.exe が残っていない。
  - 画面の実行中に `TNDBackup.exe --run --data-root <同じ>` を別のコンソールで → 後者は「別の実行が進行中です」、終了コード 2、トーストなし、`state.json` は前者の結果 (Review Focus 2)。
  - 対象を設定から外す → 「対象から外れた複製: 1 個」→ 削除 → 確認ダイアログ → 消える。`.venv` を除外に足して再実行 → 「除外の残りを調べる」で複製側の `.venv` が見つかる → 削除。
  - 外付け (または保存先フォルダーの改名) で保存先が見つからない状態 → 黄色で「見つかりません (1 日)」。
  - `_deleted` に 12 件の日付フォルダーを作って表示が「12 日分」。
- [ ] **Step 4: コミット**: `git add -A && git commit -m "feat: 状態画面 (今すぐ / お試し / 中止、保存先と対象の状態、対象から外れた複製の整理) と初回の案内"`

---

### Task 14: 復元画面 (設定ありと設定なし)

**Files:**
- Create: `src/TNDBackup.App/ViewModels/RestoreViewModel.cs`, `RestoreEntryViewModel.cs`
- Modify: `Views/RestorePage.xaml(.cs)`, `Strings/*/Resources.resw`

**Interfaces:**
- `RestoreViewModel`:
  - 走査元: 既定は設定の保存先と `Environment.MachineName` (`new DestinationLayout(settings.Destination.Path, machineName)`)。「別の保存先を開く」= フォルダー選択 → `DestinationSetup.Inspect` が `HasMarker` のときだけ受け付け、PC 名は `Marker.Machines` と保存先直下のフォルダー名 (`_deleted` と `.` 始まりを除く) の和集合から `ComboBox` で選ぶ。この「設定なし」のときは「元の場所に戻す」を無効にする (理由を横に: 元のパスが分からない)。
  - 走査: `RestoreCatalog.ScanAsync(layout, progress, ct)` をバックグラウンドで。進捗 (件数) と「中止」。結果は `ObservableCollection` でなく、`IReadOnlyList<RestoreEntry>` を持って `RestoreFilter.Apply` の結果を `ListView.ItemsSource` に差し替える (数万件。`ListView` の仮想化に任せ、1 件ずつの追加はしない)。
  - 絞り込み: 検索欄 (`Text`、300 ms デバウンス)、版 (`すべて` / `現在` / `RestoreFilter.Days` の各日付)、対象 (表示名)。
  - 列: 版 (「現在」/ `yyyy-MM-dd` は利用者のロケールの短い日付)、対象、ファイル名、相対パス、サイズ (`ReportText.Size`)、更新日時 (ロケール)。複数選択。
  - 取り出す: `RestoreRunner.ExtractRoot(Environment.GetFolderPath(SpecialFolder.DesktopDirectory), DateTimeOffset.Now)` → `RestoreAsync(selected, Extract, root, sourcePaths, Overwrite, progress, ct)` → 結果 (復元 / 飛ばした / 失敗の件数。失敗はログの案内) → `explorer.exe <root>`。
  - 元の場所に戻す: `sourcePaths` = 設定の有効・無効を問わない対象の `DisplayName → Path`。`CountConflicts` が 0 なら確認なしで実行、1 以上なら ContentDialog「同名のファイルが N 件あります」(上書き / 既にあるものは飛ばす / やめる) の 1 回だけ。
- 空状態の文言: 「保存先に複製がありません」「検索に一致するものがありません」。

- [ ] **Step 1: 実装する。**
- [ ] **Step 2: ビルドと単体テスト。**
- [ ] **Step 3: 手動確認**:
  - 複製と `_deleted\20261020` に同じ相対パスのファイルを置く → 一覧に 2 行 (現在 / 2026-10-20)。検索で絞れる。版で絞れる。
  - 2 件選んで「取り出す」→ `デスクトップ\復元\yyyyMMdd-HHmmss\<対象>\<相対パス>` にできて、エクスプローラーが開く。
  - 「元の場所に戻す」で同名が有る → ダイアログ → 「飛ばす」で件数が「飛ばした 1」。
  - 元の対象フォルダーを改名して「元の場所に戻す」→ 失敗「元フォルダーが見つかりません」、フォルダーが作られない。
  - 「別の保存先を開く」で目印のあるフォルダー → PC 名を選んで一覧が出る。「元の場所に戻す」が無効。目印の無いフォルダー → 受け付けない案内。
  - 3 万ファイルのフォルダー (スクリプトで生成) を走査しても画面が固まらず、進捗が進む。
- [ ] **Step 4: コミット**: `git add -A && git commit -m "feat: 復元画面 (一覧・検索・取り出す・元の場所に戻す・設定なしの復元)"`

---

### Task 15: インストーラー、第三者ライセンス、README、版 1.0.0、文書

**Files:**
- Create: `installer/setup.iss`, `installer/build.ps1`, `THIRD-PARTY-NOTICES.txt`, `docs/releases/v1.0.0.md`, `docs/manual-test-checklist.md`
- Modify: `Directory.Build.props` (`Version` 1.0.0)、`README.md`、`CLAUDE.md` (配布方式・publish コマンド・文書ポインタ)、`docs/HANDOFF.md`、`src/TNDBackup.App/Services/SingleInstance.cs` (GUID を AppId に揃える)、`.gitignore` (`dist/` は既にある)

**Interfaces:**
- `setup.iss` (UTF-8 BOM + CRLF。Shuttle の `setup.iss` を手本に): `#define MyAppName "TND Backup"`、`MyAppSlug "TNDBackup"`、`MyAppVersion` は `/D` で渡されなければ `0.0.0-dev`、Publisher / Copyright は Global Constraints の表記、`MyAppExeName "TNDBackup.exe"`。`[Setup]`: `AppId={{<新規 GUID>}` (この Task で `[guid]::NewGuid()` を 1 回だけ実行し、コメントに採番日を書く。**以後変更しない**)、`DefaultDirName={localappdata}\Programs\TND Backup`、`PrivilegesRequired=lowest`、`ArchitecturesAllowed=x64compatible`、`ArchitecturesInstallIn64BitMode=x64compatible`、`AppMutex=Local\TNDBackup.SingleInstance.<GUID>,Local\TNDBackup.Headless.<GUID>` (Review Focus 5。値は `SingleInstance.cs` / `HeadlessLock.cs` と完全一致)、`OutputDir=..\dist`、`OutputBaseFilename={#MyAppSlug}-Setup-{#MyAppVersion}`、`Compression=lzma2`、`SolidCompression=yes`、`WizardStyle=modern`、`DisableProgramGroupPage=yes`、`SetupIconFile` / `UninstallDisplayIcon`。`[Languages]` japanese + english。`[Files]`: `..\dist\publish\*` を `{app}` へ `recursesubdirs createallsubdirs ignoreversion`。`[Icons]` スタート メニューとデスクトップ (Task)。`[Run]` 起動 (postinstall)。`[UninstallRun]`: `--unregister-task` (RunOnceId `UnregisterTask`) → `--unregister-notifications` (RunOnceId `UnregisterNotifications`)、どちらも `runhidden waituntilterminated skipifdoesntexist`。`[UninstallDelete]` は置かない (コメントで理由: 保存先と設定は残す)。`[Code]` は書かない。
- `build.ps1` (UTF-8 BOM + CRLF。Shuttle の `build.ps1` の 0〜3 段を写す。説明書の段は無い): `Directory.Build.props` の `Version` を読む → `dotnet publish src\TNDBackup.App -c Release -r win-x64 --self-contained -p:Platform=x64 -o dist\publish` → `TNDBackup.exe` と `Microsoft.WindowsAppRuntime.Insights.Resource.dll` が publish 出力にあることを確かめる (無ければ中止) → `ISCC /DMyAppVersion=<ver> installer\setup.iss` → `dist\TNDBackup-Setup-<ver>.exe` の存在とサイズ。
- `THIRD-PARTY-NOTICES.txt`: .NET ランタイム (MIT)、Windows App SDK (MIT。`Microsoft.WindowsAppRuntime.Insights.Resource.dll` の同梱を明記)、CommunityToolkit.Mvvm (MIT)、Microsoft.Windows.SDK.BuildTools (Microsoft Software License)、Inno Setup (ビルドにのみ使用)。
- README (日本語。設計書 §8 の章立て): できること / 必要環境 (Windows 10 1809 以降 x64、管理者権限不要) / インストール (SmartScreen の警告が出ること、署名なし) / 使い方 (初回の 4 段、状態、設定) / 復元 (取り出す・元の場所に戻す・別の PC の複製) / 安全性の考え方 (§7 を利用者の言葉で: 目印、退避、元には書かない、歯止め) / 制限事項 (既存 + Task 1 の既定の除外 + PC 名を変えると別のフォルダーになる) / ビルドとテスト (`installer\build.ps1`) / ライセンス。作者の環境固有の値を書かない。
- `docs/manual-test-checklist.md`: 設計書 §9 の手動テスト一覧 (外付けを抜いた実行、NAS の切断、元フォルダーを空に、目印を消す、長いパス、非 ASCII パス、ダーク テーマ、動きを減らす、アンインストール後に保存先が残る) + 受け入れ確認 (下の Task 16) + Review Focus 1 / 2 / 5 の手順。各項目は「手順 / 期待 / 確認日 / 結果」の表。
- `docs/releases/v1.0.0.md`: 利用者向けの変更点 (初版)、必要環境、既知の制限、SHA-256 (Task 16 で埋める)。
- CLAUDE.md: 「採用 UI 形態」「配布方式」を現状に、ビルドの節に `powershell -File installer\build.ps1` と App の publish、文書ポインタに計画 2 と手動テスト一覧。HANDOFF: 「いまの状態」「次にやること」を計画 2 の進み方に書き換える (作業の最後にもう 1 回更新する)。

- [ ] **Step 1: `inno-setup-packaging` スキルを読み直し、Shuttle の `setup.iss` / `build.ps1` を読む。**
- [ ] **Step 2: ファイルを作る。** `SingleInstance.cs` / `HeadlessLock.cs` の GUID を AppId に揃える。`git ls-files --eol` で `.iss` / `.ps1` が `w/crlf`、先頭 3 バイトが `EF BB BF` であること。
- [ ] **Step 3: `ISCC installer\setup.iss` を 1 回通して構文を確かめる** (`0.0.0-dev` で出力。`dist\publish` が無いと `[Files]` で止まるので、先に Step 4 を 1 回走らせてもよい)。
- [ ] **Step 4: `powershell -File installer\build.ps1`** → `dist\TNDBackup-Setup-1.0.0.exe` ができる。`dist\publish` に `TNDBackup.exe`、`Microsoft.WindowsAppRuntime.Insights.Resource.dll`、`Assets\app.ico` がある。`TNDBackup.Cli.exe` が**無い**。
- [ ] **Step 5: 手動確認 (開発機)**: インストーラーを利用者権限で実行 → `%LOCALAPPDATA%\Programs\TND Backup` に入る。起動 → 初回の案内。予約を登録 → `schtasks /Query /TN "TND Backup" /XML` の `Command` がインストール先の exe。トースト登録後にアンインストール → タスクが消え (`schtasks /Query` でエラー)、`AppUserModelId` のキーが消え、保存先と `%LOCALAPPDATA%\TND\TNDBackup` は残る。予約の `--run` を長い対象で走らせている最中にインストーラーをもう 1 回実行 → 「終了してから続行」が出る (Review Focus 5)。
- [ ] **Step 6: 全テスト**: `dotnet test tests/TNDBackup.Core.Tests -c Debug` と `--filter "Category=Integration"`。
- [ ] **Step 7: コミット**: `git add -A && git commit -m "build: Inno Setup 7 のインストーラー、第三者ライセンス、README、版 1.0.0、手動テスト一覧"`

---

### Task 16: 受け入れ確認と公開

**Files:**
- Modify: `docs/manual-test-checklist.md` (結果を記入)、`docs/releases/v1.0.0.md` (SHA-256)、`docs/HANDOFF.md`、`README.md` (確認で分かった制限)

受け入れ確認 (計画 1 からの申し送り。実機で行い、結果を checklist に書く):

1. **NAS (SMB) と割り当てたドライブでの `FinalPath`**: 保存先を `\\nas\share\TND Backup` と `Z:\TND Backup` (同じ共有) にして `--dry-run` → どちらも対象が「失敗 (16)」にならず一覧が出る。`logs\app-*.log` に実体のパス (`\\?\UNC\...`) が出る。失敗する NAS があれば、その機種名と症状を README の制限事項と HANDOFF に書く。
2. **ルートがジャンクションの対象と `/XJ`**: `D:\Alias` → `E:\Data` のジャンクションを対象にする → 設計どおりその対象は失敗 (鎖の再解析ポイント) で、文言が利用者に分かること。対象の中のジャンクションは複製されない (`/XJ`) ことを `robocopy` のログで確かめる。
3. **ドライブの根 (`D:\`) を対象**: `System Volume Information` / `$RECYCLE.BIN` で失敗しない (Task 1)。表示名 `Drive D`。
4. §9 の手動テスト一覧の残り (ダーク テーマ、動きを減らす、長いパス、非 ASCII パス、外付けを抜く、保存先の目印を消す、元を空にする)。
5. 復元の 3 万件の走査と、`_deleted` の 30 日分がある状態の状態画面の表示速度 (3 秒以内に最初の表示。超えるなら数値を HANDOFF に書く)。

- [ ] **Step 1: 上の 1〜5 を行い、結果を checklist に記入する。** 直すものが出たら、その Task のテストを足して直し、`fix:` でコミットする。
- [ ] **Step 2: `installer\build.ps1` でインストーラーを作り直し、`Get-FileHash` の SHA-256 を `docs/releases/v1.0.0.md` に書く。**
- [ ] **Step 3: HANDOFF を「計画 2 完了」に更新し、CLAUDE.md の文書ポインタを確かめる。コミット: `docs: 受け入れ確認の結果と v1.0.0 のリリース ノート`。**
- [ ] **Step 4: 公開は利用者の操作・確認を経て行う**: ブランチの仕上げ (main へのマージ) → 公開リポジトリへの push → タグ `v1.0.0` → GitHub Releases に `TNDBackup-Setup-1.0.0.exe` を添付。**push とリリースの作成は利用者の明示の指示があったときだけ**。履歴に作者の環境固有の値 (ユーザー名、ドライブ構成、共有名) が無いことを `git log --all -p | grep` で確かめてから。

---

## 要確認 (未決。計画の実行中に利用者へ)

- 版数 `1.0.0` でよいか (設計者の案。`0.9.0` のような試用版の番号にするなら Task 15 で変える)。
- 公開リポジトリ名 (設計書 §8 は `HTanoda/TNDBackup`) と、公開のタイミング (Task 16 Step 4)。
- アイコン (`Assets/app.ico`) の絵。Task 10 では仮のアイコンで進め、Task 15 までに決める。

## 自己点検 (計画を書いた時点)

- 設計書 §6.5 (復元) → Task 8 / 9 / 14。§6.6 (画面) → Task 10 / 12 / 13、初回の案内 → Task 13。§6.7 (予約) → Task 4 / 12、アンインストール時の解除 → Task 10 / 15。§6.8 (多言語) → Task 10 (resw と一致テスト)。§6.9 (コマンドライン) → Task 10 (`--run` / `--dry-run` / `--unregister-*`、終了コードは Headless のまま)。§6.2 の保存先の選択・引き継ぎ・対象から外れた複製 → Task 5 / 12 / 13。§6.1 の既知フォルダーと概算サイズ → Task 6 / 12。§6.3 の通知の表 → Task 3 / 11。§7-5 (効果の確認) → Task 4 (読み戻し)、Task 5 (削除後の不在)、Task 9 (大きさの照合)。§8 (配布) → Task 15 / 16。§9 (品質) → 各 Task のテストと Task 15 の checklist。HANDOFF の保留 (既定の除外、起動失敗の理由、Clamp の黙った落とし、受け入れ確認) → Task 1 / 7 / 16。
- Core の既存の公開 API の署名は変えていない (Task 1 の ctor は既定値つきの追加、Task 5 / 7 は内部の抜き出し)。

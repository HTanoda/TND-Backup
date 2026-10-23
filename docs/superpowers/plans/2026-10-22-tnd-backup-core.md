# TND Backup Core 実装計画 (計画 1/2: Core と画面なし実行)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 設計書 §6.1〜6.4、6.9、§7 の「実行の中身」を、UI に依存しない `TNDBackup.Core` と、それを `--run` / `--dry-run` で呼ぶ小さなコンソール `TNDBackup.Cli` として完成させ、xUnit と実 robocopy の統合テストで固める。

**Architecture:** Core は「設定 → 保存先の目印と階層 → 元フォルダーの判定 → robocopy の一覧 (`/L`) で変更集合を得る → 歯止め → 退避 → robocopy 本番 → 整理 → 状態と結果区分」を純粋な C# で組み、robocopy の起動 (`IRobocopyRunner`) とファイルシステムの到達性 (`IFileSystemProbe`) は差し込み口にして単体テストで偽物を使う。Cli は引数を解釈して `BackupRunner` を呼び、終了コードを返すだけ。計画 2 (WinUI 3 の画面、予約登録、通知、インストーラー) はこの Core をそのまま使う。

**Tech Stack:** .NET 10 (`net10.0-windows`)、C# (Nullable / ImplicitUsings 有効、LangVersion latest)、System.Text.Json、xUnit 2.9.3 + Microsoft.NET.Test.Sdk 17.14.1 + xunit.runner.visualstudio 3.1.4、robocopy.exe (Windows 標準)。

**Spec:** `docs/superpowers/specs/2026-10-22-tnd-backup-design.md`

## Global Constraints

- 製作者 / 著作権: `Directory.Build.props` に `Authors` / `Company` = `HIROKI TANODA (TND)`、`Copyright` = `Copyright (c) 2026 HIROKI TANODA (TND). All rights reserved.`、`Product` = `TND Backup`、`Version` = `0.1.0` (版数の唯一の正)。
- ソースは UTF-8 (BOM なし) LF。`.ps1` / `.iss` / `.cmd` は UTF-8 BOM + CRLF (`.gitattributes` 済み)。日本語ファイル名を作らない。
- 実行時にネットワークへ出ない。NuGet はテスト基盤と後の計画 2 の WinUI 以外に増やさない。
- データの置き場: `%LOCALAPPDATA%\TND\TNDBackup\` に `settings.json` / `state.json` / `logs\app-YYYYMMDD.log` / `logs\robocopy\`。
- ログ書式: `yyyy-MM-dd HH:mm:ss [LEVEL] module: message`、UTF-8 BOM なし、日次、`logRetentionDays` (既定 30) で削除。ファイルの内容とパスワードはログに出さない (ファイル名は可)。
- 設定の既定と範囲: `retentionDays` 30 (1〜365)、`logRetentionDays` 30 (1〜365)、`schedule.dailyAt` `12:00`、`schedule.runAtLogon` true、`schedule.minHoursBetweenRuns` 20 (0〜168)、`bigChangeGuard.ratio` 0.5 (0〜1、0 で無効)、`bigChangeGuard.minFiles` 100、`notifications.onFailure` true、`notifications.onDestinationMissingDays` 3、`schemaVersion` 1。
- 保存先の階層: `<保存先>\.tndbackup\marker.json`、`<保存先>\<PC名>\<displayName>\...`、`<保存先>\<PC名>\_deleted\YYYYMMDD\<displayName>\...`。
- robocopy 本番引数: `/MIR /XJ /R:1 /W:1 /NP /NDL /NFL /NJH /MT:8 /XA:SO /FFT /DST /UNILOG:<log>` + `/XD <除外...>`。一覧は `/L /MIR /XJ /R:1 /W:1 /NP /NJH /NDL /FP /BYTES /XA:SO /FFT /DST /UNILOG:<log>` + `/XD <除外...>` (`/R:1 /W:1` は実装時に追加: 無いと名前解決できない UNC で 30 秒ごとの再試行が延々続く)。終了コード 0〜7 成功、8 以上失敗。
- 終了コード (Cli): 0 成功 / 成功 (警告あり)、1 失敗、2 実行せず。
- 日付フォルダー名とログファイル名は `CultureInfo.InvariantCulture` で整形する (和暦 PC 対策)。
- 不変条件 (§7): 削除・上書きしてよいのは目印が一致した保存先の自分の PC 名フォルダーの中だけ。元フォルダーへは書かない。元が「無い / 見に行けない / 空」のときミラーを変更しない。存在確認の false を「無い」と読まない。

## Review Focus

仕様が暗に要求するが、どのタスクのテストも直接は踏まない入力。各行のテストは、その行の末尾に書いたタスクに追加してある。

1. **元フォルダーが保存先の中、または保存先が元フォルダーの中にある** (例: 保存先 `D:\Backup`、対象 `D:\`)。ミラーが自分自身を再帰的に複製し、退避が無限に膨らむ。実行前に拒否して「実行せず」で終わること。→ Task 3
2. **260 文字を超えるパスの退避** (robocopy はコピーできるが、`File.Move` は `\\?\` 無しでは失敗する)。退避が失敗して robocopy が上書きし、旧版が失われる。`\\?\` 前置で移動できること。→ Task 6
3. **displayName に Windows で使えない文字・末尾のドットや空白が入る** (対象フォルダー名が `Docs.` や `a:b` の場合)。保存先に作れずに毎回失敗する。作れる名前に正規化して一意化すること。→ Task 4
4. **実行が日付をまたぐ** (23:59 開始)。退避フォルダーの日付が途中で変わり、同じ実行の退避が 2 つに割れる。日付は実行開始時に 1 回だけ決めること。→ Task 8
5. **robocopy が起動できない、またはログが空** (終了コード 16、`/UNILOG` のファイルが無い)。集計が読めず「成功」に化ける。ログが無い・集計行が無いときは失敗として扱うこと。→ Task 5

---

## ファイル構成

```
TNDBackup.sln
Directory.Build.props
src/TNDBackup.Core/
  AppPaths.cs                     データの置き場。テスト用にルートを差し替え可
  Logging/ILogger.cs              Shuttle と同じ最小インターフェース
  Logging/DailyFileLogger.cs      日次ファイル、書式固定 (Shuttle からコピーして名前空間を変える)
  Settings/BackupSettings.cs      settings.json の型 (record)
  Settings/SettingsStore.cs       読み書き、原子的保存、値の丸め、既定値
  Destination/DestinationMarker.cs  marker.json の型と Create / Read / Verify
  Destination/DestinationLayout.cs  保存先の階層のパス計算、対象から外れた複製の列挙
  Destination/DestinationProbe.cs   保存先の到達性 (目印の読み取りまで)
  Sources/IFileSystemProbe.cs     到達性の差し込み口
  Sources/SourceProbe.cs          元フォルダーの判定 (Ok / Missing / Unreachable / Empty)
  Sources/DisplayNames.cs         表示名の正規化と一意化
  Sources/PathRelation.cs         元と保存先の包含関係の判定
  Robocopy/RobocopyArgs.cs        引数の組み立て (一覧 / 本番)
  Robocopy/IRobocopyRunner.cs     起動の差し込み口
  Robocopy/ProcessRobocopyRunner.cs  robocopy.exe を起動する実装
  Robocopy/RobocopyListParser.cs  一覧ログ → ChangeSet
  Robocopy/RobocopySummaryParser.cs  集計行 → RobocopySummary
  Robocopy/RobocopyExitCode.cs    終了コードの判定
  Run/ChangeSet.cs                退避対象 (消える / 上書き) の一覧
  Run/BigChangeGuard.cs           歯止め
  Run/Staging.cs                  退避 (移動、長いパス、別ボリューム)
  Run/Retention.cs                _deleted とログの整理
  Run/Throttle.cs                 間引き
  Run/RunReport.cs                結果 (RunOutcome と対象ごとの集計)
  Run/BackupRunner.cs             手順の司令塔 (本番と dry run)
  State/RunState.cs               state.json の型
  State/StateStore.cs             読み書き
src/TNDBackup.Cli/Program.cs      --run / --force / --dry-run
tests/TNDBackup.Core.Tests/       各ファイルに対応する *Tests.cs、Fakes/、Integration/
docs/HANDOFF.md, CLAUDE.md, README.md
```

---

### Task 1: ソリューションの骨組み、ログ、データの置き場

**Files:**
- Create: `TNDBackup.sln`, `Directory.Build.props`, `src/TNDBackup.Core/TNDBackup.Core.csproj`, `src/TNDBackup.Cli/TNDBackup.Cli.csproj`, `src/TNDBackup.Cli/Program.cs` (空の Main)、`tests/TNDBackup.Core.Tests/TNDBackup.Core.Tests.csproj`
- Create: `src/TNDBackup.Core/AppPaths.cs`, `src/TNDBackup.Core/Logging/ILogger.cs`, `src/TNDBackup.Core/Logging/DailyFileLogger.cs`
- Test: `tests/TNDBackup.Core.Tests/AppPathsTests.cs`, `tests/TNDBackup.Core.Tests/DailyFileLoggerTests.cs`

**Interfaces:**
- Produces: `AppPaths(string dataRoot)` with `static AppPaths Default` (`%LOCALAPPDATA%\TND\TNDBackup`), properties `DataRoot`, `SettingsPath`, `StatePath`, `LogDir`, `RobocopyLogDir`; `static string LogFileName(DateTime localNow)` → `app-yyyyMMdd.log` (InvariantCulture)。
- Produces: `interface ILogger { void Info(string module, string message); void Warn(string module, string message); void Error(string module, string message, Exception? ex = null); }`、`sealed class DailyFileLogger : ILogger` (ctor `(string logDir, Func<DateTime>? clock = null)`)、`sealed class NullLogger : ILogger`。

- [x] **Step 1: 作者の別プロジェクト (TND Shuttle) の `Directory.Build.props`、Core の csproj、テストの csproj、同名クラス `DailyFileLogger` を読む** (流用元。読むだけ)
- [x] **Step 2: `Directory.Build.props` を作る**: Nullable / ImplicitUsings enable、LangVersion latest、`Version` 0.1.0、Authors / Company / Product / Copyright は Global Constraints の値、Platforms x64。
- [x] **Step 3: 3 プロジェクトと sln を作る**: Core は `net10.0-windows` のクラスライブラリ (PackageReference なし)、Cli は `net10.0-windows` の Exe (`AssemblyName` TNDBackup.Cli、Core を参照)、Tests は xUnit (版は Tech Stack のとおり、`<Using Include="Xunit" />`、IsPackable false、Core を参照)。`dotnet build` が通ること。
- [x] **Step 4: 失敗するテストを書く**

```csharp
public class AppPathsTests
{
    [Fact]
    public void LogFileName_UsesInvariantGregorianDate()
    {
        var jaJp = new CultureInfo("ja-JP") { DateTimeFormat = { Calendar = new JapaneseCalendar() } };
        CultureInfo.CurrentCulture = jaJp;
        Assert.Equal("app-20261022.log", AppPaths.LogFileName(new DateTime(2026, 10, 22, 9, 0, 0)));
    }

    [Fact]
    public void Paths_AreUnderDataRoot()
    {
        var p = new AppPaths(@"C:\x\data");
        Assert.Equal(@"C:\x\data\settings.json", p.SettingsPath);
        Assert.Equal(@"C:\x\data\state.json", p.StatePath);
        Assert.Equal(@"C:\x\data\logs", p.LogDir);
        Assert.Equal(@"C:\x\data\logs\robocopy", p.RobocopyLogDir);
    }
}

public class DailyFileLoggerTests
{
    [Fact]
    public void Info_WritesFixedFormatLine_Utf8NoBom()
    {
        var dir = TestDir.New();
        var clock = () => new DateTime(2026, 10, 22, 12, 34, 56);
        var log = new DailyFileLogger(dir, clock);
        log.Info("run", "開始");
        var path = Path.Combine(dir, "app-20261022.log");
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("2026-10-22 12:34:56 [INFO] run: 開始", File.ReadAllLines(path)[0]);
    }
}
```

`TestDir.New()` は `tests/.../Fakes/TestDir.cs` に作る: `%TEMP%\TNDBackup.Tests\<GUID>` を作って返す静的ヘルパー。

- [x] **Step 5: テストを実行して失敗を確認**: `dotnet test tests/TNDBackup.Core.Tests -c Debug`。期待: コンパイルエラー (型が無い)。
- [x] **Step 6: `AppPaths`、`ILogger`、`DailyFileLogger`、`NullLogger` を実装する**: DailyFileLogger は Shuttle のものをコピーし、名前空間を `TNDBackup.Core.Logging` に変える。例外は HResult と StackTrace を 4 スペース字下げで続ける。
- [x] **Step 7: テストを実行して成功を確認**: 同じコマンド。期待: 3 件 PASS。
- [x] **Step 8: コミット**: `git add -A && git commit -m "feat: ソリューション骨組み、AppPaths、日次ログ"`

---

### Task 2: 設定の型と読み書き

**Files:**
- Create: `src/TNDBackup.Core/Settings/BackupSettings.cs`, `src/TNDBackup.Core/Settings/SettingsStore.cs`
- Test: `tests/TNDBackup.Core.Tests/SettingsStoreTests.cs`

**Interfaces:**
- Produces (すべて `sealed record`、JSON のキーは camelCase):
  - `BackupSettings(int SchemaVersion, string Language, string Theme, DestinationSettings? Destination, IReadOnlyList<SourceSettings> Sources, int RetentionDays, int LogRetentionDays, BigChangeGuardSettings BigChangeGuard, ScheduleSettings Schedule, NotificationSettings Notifications)` with `static BackupSettings Default`。
  - `DestinationSettings(string Path, Guid MarkerId)`、`SourceSettings(Guid Id, string Path, string DisplayName, bool Enabled, IReadOnlyList<string> ExcludeDirNames, IReadOnlyList<string> ExcludePaths)`、`BigChangeGuardSettings(double Ratio, int MinFiles)`、`ScheduleSettings(string DailyAt, bool RunAtLogon, int MinHoursBetweenRuns)`、`NotificationSettings(bool OnFailure, int OnDestinationMissingDays)`。
  - `static class SettingsStore { static BackupSettings Load(string path); static void Save(string path, BackupSettings s); static BackupSettings Clamp(BackupSettings s); }`。`Load` はファイルが無ければ `Default`、壊れていれば `SettingsLoadException` (内側に元の例外) を投げる。

- [x] **Step 1: 作者の別プロジェクト (TNDrop) の同名クラス `SettingsStore` を読む** (原子的保存と丸めの作法を流用。読むだけ)
- [x] **Step 2: 失敗するテストを書く**

```csharp
public class SettingsStoreTests
{
    [Fact]
    public void Load_MissingFile_ReturnsDefault()
    {
        var s = SettingsStore.Load(Path.Combine(TestDir.New(), "settings.json"));
        Assert.Equal(1, s.SchemaVersion);
        Assert.Equal(30, s.RetentionDays);
        Assert.Equal("12:00", s.Schedule.DailyAt);
        Assert.Equal(20, s.Schedule.MinHoursBetweenRuns);
        Assert.Equal(0.5, s.BigChangeGuard.Ratio);
        Assert.Equal(100, s.BigChangeGuard.MinFiles);
        Assert.Equal(3, s.Notifications.OnDestinationMissingDays);
        Assert.Null(s.Destination);
        Assert.Empty(s.Sources);
    }

    [Fact]
    public void Save_ThenLoad_RoundTrips_AndLeavesNoTmp()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        var s = BackupSettings.Default with { RetentionDays = 45,
            Destination = new DestinationSettings(@"E:\TND Backup", Guid.NewGuid()) };
        SettingsStore.Save(path, s);
        Assert.Equal(s, SettingsStore.Load(path));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Contains("\"retentionDays\": 45", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(0, 1)] [InlineData(366, 365)] [InlineData(30, 30)]
    public void Clamp_RetentionDays(int given, int expected)
        => Assert.Equal(expected, SettingsStore.Clamp(BackupSettings.Default with { RetentionDays = given }).RetentionDays);

    [Fact]
    public void Clamp_Ratio_And_MinHours()
    {
        var c = SettingsStore.Clamp(BackupSettings.Default with {
            BigChangeGuard = new(1.5, -1), Schedule = BackupSettings.Default.Schedule with { MinHoursBetweenRuns = 200 } });
        Assert.Equal(1.0, c.BigChangeGuard.Ratio);
        Assert.Equal(0, c.BigChangeGuard.MinFiles);
        Assert.Equal(168, c.Schedule.MinHoursBetweenRuns);
    }

    [Fact]
    public void Load_CorruptJson_ThrowsSettingsLoadException()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        File.WriteAllText(path, "{ not json");
        Assert.Throws<SettingsLoadException>(() => SettingsStore.Load(path));
    }
}
```

- [x] **Step 3: テストを実行して失敗を確認** (コンパイルエラー)
- [x] **Step 4: 型と `SettingsStore` を実装する**: `JsonSerializerOptions` は camelCase、`WriteIndented`、`JsonStringEnumConverter`、`DefaultIgnoreCondition = WhenWritingNull`。保存は `path + ".tmp"` に書いてから `File.Move(tmp, path, overwrite: true)`。`Load` は読み込み後に `Clamp` を通す。
- [x] **Step 5: テストを実行して成功を確認**
- [x] **Step 6: コミット**: `git commit -m "feat: 設定の型と SettingsStore"`

---

### Task 3: 保存先の目印、階層、到達性、包含関係の拒否

**Files:**
- Create: `src/TNDBackup.Core/Destination/DestinationMarker.cs`, `src/TNDBackup.Core/Destination/DestinationLayout.cs`, `src/TNDBackup.Core/Destination/DestinationProbe.cs`, `src/TNDBackup.Core/Sources/IFileSystemProbe.cs`, `src/TNDBackup.Core/Sources/PathRelation.cs`
- Test: `tests/TNDBackup.Core.Tests/DestinationMarkerTests.cs`, `DestinationLayoutTests.cs`, `DestinationProbeTests.cs`, `PathRelationTests.cs`, `tests/TNDBackup.Core.Tests/Fakes/FakeFileSystemProbe.cs`

**Interfaces:**
- Produces: `interface IFileSystemProbe { DirectoryProbe ProbeDirectory(string path); }`、`enum DirectoryProbe { Exists, Missing, Unreachable }`、`sealed class RealFileSystemProbe : IFileSystemProbe` (実装は `File.GetAttributes(path)` を読み、`DirectoryNotFoundException` / `FileNotFoundException` のみ Missing、それ以外の例外は Unreachable。`Directory.Exists` を使わない。注: `DirectoryInfo.Attributes` は不在時に例外ではなく -1 を返すので使えない。実装時に判明)。
- Produces: `sealed record MarkerFile(Guid Id, DateTimeOffset CreatedAt, string CreatedBy, string AppVersion, IReadOnlyList<string> Machines)`；`static class DestinationMarker { const string DirName = ".tndbackup"; const string FileName = "marker.json"; static string PathFor(string destinationRoot); static MarkerFile Create(string destinationRoot, string machineName, string appVersion); static MarkerFile? TryRead(string destinationRoot); static MarkerVerification Verify(string destinationRoot, Guid expectedId); static void AddMachine(string destinationRoot, string machineName); }`、`enum MarkerVerification { Ok, Missing, Mismatch }`。
- Produces: `sealed class DestinationLayout(string destinationRoot, string machineName)`: `MachineRoot`、`MirrorPath(string displayName)`、`DeletedRoot`、`DeletedDayPath(DateOnly day)` (`yyyyMMdd`、InvariantCulture)、`IReadOnlyList<string> OrphanMirrors(IEnumerable<string> knownDisplayNames)` (MachineRoot 直下の、`_deleted` でも既知の displayName でもないフォルダー名)。
- Produces: `sealed record DestinationCheck(DestinationStatus Status, MarkerFile? Marker, long FreeBytes)`、`enum DestinationStatus { Ok, Unreachable, MarkerMissing, MarkerMismatch }`、`sealed class DestinationProbe(IFileSystemProbe fs) { DestinationCheck Check(DestinationSettings d); }`。
- Produces: `static class PathRelation { static bool IsSameOrNested(string a, string b); }` (正規化: `Path.GetFullPath`、末尾区切りを揃え、`OrdinalIgnoreCase`)。

- [x] **Step 1: 失敗するテストを書く**

```csharp
public class DestinationMarkerTests
{
    [Fact]
    public void Create_ThenVerify_Ok_AndAddMachine()
    {
        var root = TestDir.New();
        var m = DestinationMarker.Create(root, "PC-A", "0.1.0");
        Assert.True(File.Exists(Path.Combine(root, ".tndbackup", "marker.json")));
        Assert.Equal(MarkerVerification.Ok, DestinationMarker.Verify(root, m.Id));
        DestinationMarker.AddMachine(root, "PC-B");
        Assert.Equal(new[] { "PC-A", "PC-B" }, DestinationMarker.TryRead(root)!.Machines);
    }

    [Fact] public void Verify_NoMarker_Missing() => Assert.Equal(MarkerVerification.Missing, DestinationMarker.Verify(TestDir.New(), Guid.NewGuid()));

    [Fact]
    public void Verify_OtherId_Mismatch()
    {
        var root = TestDir.New();
        DestinationMarker.Create(root, "PC-A", "0.1.0");
        Assert.Equal(MarkerVerification.Mismatch, DestinationMarker.Verify(root, Guid.NewGuid()));
    }
}

public class DestinationLayoutTests
{
    [Fact]
    public void Paths_FollowSpecLayout()
    {
        var l = new DestinationLayout(@"E:\TND Backup", "PC-A");
        Assert.Equal(@"E:\TND Backup\PC-A", l.MachineRoot);
        Assert.Equal(@"E:\TND Backup\PC-A\Documents", l.MirrorPath("Documents"));
        Assert.Equal(@"E:\TND Backup\PC-A\_deleted\20261022", l.DeletedDayPath(new DateOnly(2026, 10, 22)));
    }

    [Fact]
    public void OrphanMirrors_ListsUnknownFoldersOnly()
    {
        var root = TestDir.New();
        var l = new DestinationLayout(root, "PC-A");
        foreach (var d in new[] { "Documents", "Old", "_deleted" }) Directory.CreateDirectory(Path.Combine(l.MachineRoot, d));
        Assert.Equal(new[] { "Old" }, l.OrphanMirrors(new[] { "Documents" }));
    }
}

public class DestinationProbeTests
{
    [Fact]
    public void Check_Unreachable_WhenProbeSaysSo()
    {
        var fs = new FakeFileSystemProbe { [@"Z:\nas\TND Backup"] = DirectoryProbe.Unreachable };
        var c = new DestinationProbe(fs).Check(new DestinationSettings(@"Z:\nas\TND Backup", Guid.NewGuid()));
        Assert.Equal(DestinationStatus.Unreachable, c.Status);
    }

    [Fact]
    public void Check_MarkerMismatch_WhenIdDiffers()
    {
        var root = TestDir.New();
        DestinationMarker.Create(root, "PC-A", "0.1.0");
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(root, Guid.NewGuid()));
        Assert.Equal(DestinationStatus.MarkerMismatch, c.Status);
    }
}

public class PathRelationTests
{
    [Theory]
    [InlineData(@"D:\Backup", @"D:\", true)]
    [InlineData(@"D:\", @"D:\Backup", true)]
    [InlineData(@"d:\backup\", @"D:\Backup", true)]
    [InlineData(@"D:\Backup", @"D:\Backup2", false)]
    [InlineData(@"C:\Users\a\Documents", @"E:\TND Backup", false)]
    public void IsSameOrNested(string a, string b, bool expected) => Assert.Equal(expected, PathRelation.IsSameOrNested(a, b));
}
```

`FakeFileSystemProbe`: `Dictionary<string, DirectoryProbe>` のインデクサーで設定し、未設定のパスは実ファイルシステムの有無で `Exists` / `Missing` を返す。

- [x] **Step 2: テストを実行して失敗を確認**
- [x] **Step 3: 実装する**: `RealFileSystemProbe` は `Directory.Exists` を**使わない** (rules: 存在確認の false は不在の証拠にならない)。`DestinationProbe.Check` は Probe → `Unreachable` なら即返し、`Exists` なら `Verify` の結果を `MarkerMissing` / `MarkerMismatch` / `Ok` に写し、`Ok` のとき `DriveInfo` または `GetDiskFreeSpaceEx` で空きを取る (UNC でも取れる方法を選ぶ)。
- [x] **Step 4: テストを実行して成功を確認**
- [x] **Step 5: コミット**: `git commit -m "feat: 保存先の目印・階層・到達性と包含関係の判定"`

---

### Task 4: 元フォルダーの判定と表示名

**Files:**
- Create: `src/TNDBackup.Core/Sources/SourceProbe.cs`, `src/TNDBackup.Core/Sources/DisplayNames.cs`
- Test: `tests/TNDBackup.Core.Tests/SourceProbeTests.cs`, `DisplayNamesTests.cs`

**Interfaces:**
- Consumes: `IFileSystemProbe`, `DirectoryProbe` (Task 3)。
- Produces: `enum SourceStatus { Ok, Missing, Unreachable, Empty }`、`sealed class SourceProbe(IFileSystemProbe fs) { SourceStatus Check(string sourcePath, bool mirrorHasFiles); }` — `Empty` は「元にファイルが 1 つも無く (サブフォルダーを含めて)、かつ `mirrorHasFiles` が true」のときだけ。
- Produces: `static class DisplayNames { static string Normalize(string folderName); static IReadOnlyList<string> MakeUnique(IEnumerable<string> names); }` — `Normalize` は `Path.GetInvalidFileNameChars()` を `_` に置換、末尾のドットと空白を除去、空になれば `Folder`、Windows の予約名 (`CON` `PRN` `AUX` `NUL` `COM1`〜`COM9` `LPT1`〜`LPT9`、大文字小文字無視) は末尾に `_` を付ける。`MakeUnique` は重複に ` (2)`、` (3)` を付ける (大文字小文字無視で比較)。

- [x] **Step 1: 失敗するテストを書く**

```csharp
public class SourceProbeTests
{
    [Fact] public void Missing_WhenProbeMissing()
        => Assert.Equal(SourceStatus.Missing, new SourceProbe(new FakeFileSystemProbe { [@"C:\gone"] = DirectoryProbe.Missing }).Check(@"C:\gone", mirrorHasFiles: true));
    [Fact] public void Unreachable_WhenProbeUnreachable()
        => Assert.Equal(SourceStatus.Unreachable, new SourceProbe(new FakeFileSystemProbe { [@"\\nas\s"] = DirectoryProbe.Unreachable }).Check(@"\\nas\s", true));
    [Fact]
    public void Empty_OnlyWhenMirrorHasFiles()
    {
        var src = TestDir.New();
        var p = new SourceProbe(new RealFileSystemProbe());
        Assert.Equal(SourceStatus.Empty, p.Check(src, mirrorHasFiles: true));
        Assert.Equal(SourceStatus.Ok, p.Check(src, mirrorHasFiles: false));
    }
    [Fact]
    public void Ok_WhenNestedFileExists()
    {
        var src = TestDir.New();
        Directory.CreateDirectory(Path.Combine(src, "a"));
        File.WriteAllText(Path.Combine(src, "a", "f.txt"), "x");
        Assert.Equal(SourceStatus.Ok, new SourceProbe(new RealFileSystemProbe()).Check(src, true));
    }
}

public class DisplayNamesTests
{
    [Theory]
    [InlineData("Documents", "Documents")]
    [InlineData("Docs.", "Docs")]
    [InlineData("a:b", "a_b")]
    [InlineData("  ", "Folder")]
    [InlineData("con", "con_")]
    [InlineData("大事な書類 ", "大事な書類")]
    public void Normalize(string given, string expected) => Assert.Equal(expected, DisplayNames.Normalize(given));

    [Fact]
    public void MakeUnique_AppendsCounter_CaseInsensitive()
        => Assert.Equal(new[] { "Documents", "documents (2)", "Documents (3)" }, DisplayNames.MakeUnique(new[] { "Documents", "documents", "Documents" }));
}
```

- [x] **Step 2: テストを実行して失敗を確認**
- [x] **Step 3: 実装する**: `SourceProbe.Check` の「ファイルが 1 つも無い」は `Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any()` を try で包み、列挙中の例外は `Unreachable`。
- [x] **Step 4: テストを実行して成功を確認**
- [x] **Step 5: コミット**: `git commit -m "feat: 元フォルダーの判定と表示名の正規化"`

---

### Task 5: robocopy の引数、一覧の読み取り、集計、終了コード

**Files:**
- Create: `src/TNDBackup.Core/Robocopy/RobocopyArgs.cs`, `IRobocopyRunner.cs`, `ProcessRobocopyRunner.cs`, `RobocopyListParser.cs`, `RobocopySummaryParser.cs`, `RobocopyExitCode.cs`, `src/TNDBackup.Core/Run/ChangeSet.cs`
- Test: `tests/TNDBackup.Core.Tests/RobocopyArgsTests.cs`, `RobocopyListParserTests.cs`, `RobocopySummaryParserTests.cs`, `RobocopyExitCodeTests.cs`, `tests/TNDBackup.Core.Tests/Fakes/FakeRobocopyRunner.cs`

**Interfaces:**
- Produces: `sealed record RobocopyJob(string Source, string Mirror, IReadOnlyList<string> ExcludeDirNames, IReadOnlyList<string> ExcludePaths, string LogPath)`；`static class RobocopyArgs { static IReadOnlyList<string> ForList(RobocopyJob j); static IReadOnlyList<string> ForMirror(RobocopyJob j); }` (Global Constraints の引数。`/XD` の後に ExcludeDirNames と ExcludePaths を並べる。パスは引用せず配列の要素として渡す)。
- Produces: `interface IRobocopyRunner { Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct); }`、`sealed class ProcessRobocopyRunner : IRobocopyRunner` (`%SystemRoot%\System32\robocopy.exe` を `ProcessStartInfo.ArgumentList` で起動、`UseShellExecute=false`、`CreateNoWindow=true`、標準出力は読み捨て。起動できなければ 16 を返す)。
- Produces: `sealed record ChangeItem(string FullPath, string RelativePath, long Bytes, ChangeKind Kind)`、`enum ChangeKind { Extra, Newer, Older, Changed }`、`sealed record ChangeSet(IReadOnlyList<ChangeItem> Extras, IReadOnlyList<ChangeItem> Overwrites, int NewFiles, long NewBytes, int Unclassified = 0)`；`static class RobocopyListParser { static ChangeSet Parse(IEnumerable<string> logLines, string sourceRoot, string mirrorRoot); }` — 行の形式は `\t<class>\t\t<bytes>\t<fullpath>`。**実装時の訂正 (2026-10-23)**: robocopy はクラス名と集計見出しをコンソールのコードページに応じて日本語化する (CP932 では `新しい` / `ファイル:`) ため、**クラス名で分類しない**。パスが `mirrorRoot` 配下 → Extras、`sourceRoot` 配下 → ミラー側の対応パスを `File.GetAttributes` で見て、FNF/DNF なら New、属性が取れれば Overwrites、それ以外の例外も Overwrites (安全側)。どちらの配下でもない行は `Unclassified` に数え、Task 8 で `> 0` はその対象の失敗とする。末尾が `\` の行は無視。`Extras` の `RelativePath` は `mirrorRoot` から、`Overwrites` は `sourceRoot` から相対化する。
- Produces: `sealed record RobocopySummary(long FilesTotal, long FilesCopied, long FilesSkipped, long FilesFailed, long FilesExtras, long BytesTotal, long BytesCopied)`；`static class RobocopySummaryParser { static RobocopySummary? Parse(IEnumerable<string> logLines); }` (`Files :` / `ファイル:`、`Bytes :` / `バイト:` の行を、ラベル (ja/en) または区切り線後の固定順で読む。`/BYTES` 無しの `15.347 g` 形式も `k` `m` `g` 倍率で読む。どちらでも読めなければ null)。
- Produces: `static class RobocopyExitCode { static bool IsSuccess(int code) => code is >= 0 and < 8; }`。

- [x] **Step 1: 失敗するテストを書く** (一覧の固定文字列は実機出力そのまま)

```csharp
public class RobocopyListParserTests
{
    const string Src = @"C:\u\src", Mir = @"E:\b\PC-A\Docs";
    static readonly string[] Lines =
    {
        "",
        "\t                   2\tC:\\u\\src\\",
        "\t*EXTRA Dir        -1\tE:\\b\\PC-A\\Docs\\gone\\",
        "\t  *EXTRA File \t\t       3\tE:\\b\\PC-A\\Docs\\gone\\old.txt",
        "\t  *EXTRA File \t\t       3\tE:\\b\\PC-A\\Docs\\extra.txt",
        "\t    Newer     \t\t       4\tC:\\u\\src\\newer.txt",
        "\t    Older     \t\t       9\tC:\\u\\src\\a\\older.txt",
        "\t    Changed   \t\t       5\tC:\\u\\src\\changed.txt",
        "\t  New Dir          1\tC:\\u\\src\\sub\\",
        "\t    New File  \t\t       3\tC:\\u\\src\\sub\\new.txt",
        "------------------------------------------------------------------------------",
        "   Files :         3         2         1         0         0         2",
    };

    [Fact]
    public void Parse_SplitsExtrasAndOverwrites_WithRelativePaths()
    {
        var cs = RobocopyListParser.Parse(Lines, Src, Mir);
        Assert.Equal(new[] { @"gone\old.txt", "extra.txt" }, cs.Extras.Select(e => e.RelativePath));
        Assert.Equal(new[] { ("newer.txt", ChangeKind.Newer), (@"a\older.txt", ChangeKind.Older), ("changed.txt", ChangeKind.Changed) },
                     cs.Overwrites.Select(o => (o.RelativePath, o.Kind)));
        Assert.Equal(1, cs.NewFiles);
        Assert.Equal(3, cs.NewBytes);
        Assert.Equal(4, cs.Overwrites[0].Bytes);
    }
}

public class RobocopySummaryParserTests
{
    [Fact]
    public void Parse_BytesRow_WithUnits()
    {
        var s = RobocopySummaryParser.Parse(new[] {
            "   Files :       782         0       782         0         0         0",
            "   Bytes :  15.347 g         0  15.347 g         0         0         0" })!;
        Assert.Equal(782, s.FilesTotal);
        Assert.Equal(0, s.FilesCopied);
        Assert.InRange(s.BytesTotal, 16_477_000_000, 16_479_000_000);
    }
    [Fact] public void Parse_NoSummary_ReturnsNull() => Assert.Null(RobocopySummaryParser.Parse(new[] { "", "garbage" }));
}

public class RobocopyArgsTests
{
    [Fact]
    public void ForMirror_HasSpecSwitches_AndExcludes()
    {
        var j = new RobocopyJob(@"C:\u\Documents", @"E:\b\PC-A\Documents", new[] { ".venv" }, new[] { @"C:\u\Documents\big" }, @"C:\l\r.log");
        var a = RobocopyArgs.ForMirror(j);
        Assert.Equal(new[] { @"C:\u\Documents", @"E:\b\PC-A\Documents", "/MIR", "/XJ", "/R:1", "/W:1", "/NP", "/NDL", "/NFL", "/NJH", "/MT:8", "/XA:SO", "/FFT", "/DST", @"/UNILOG:C:\l\r.log", "/XD", ".venv", @"C:\u\Documents\big" }, a);
    }
    [Fact]
    public void ForList_IsListOnly_WithFullPathsAndBytes()
    {
        var a = RobocopyArgs.ForList(new RobocopyJob(@"C:\s", @"E:\m", Array.Empty<string>(), Array.Empty<string>(), @"C:\l\l.log"));
        Assert.Contains("/L", a); Assert.Contains("/FP", a); Assert.Contains("/BYTES", a);
        Assert.DoesNotContain("/NFL", a); Assert.DoesNotContain("/MT:8", a);
    }
}

public class RobocopyExitCodeTests
{
    [Theory] [InlineData(0, true)] [InlineData(3, true)] [InlineData(7, true)] [InlineData(8, false)] [InlineData(16, false)]
    public void IsSuccess(int code, bool expected) => Assert.Equal(expected, RobocopyExitCode.IsSuccess(code));
}
```

`FakeRobocopyRunner`: `Queue<(int exitCode, string[] logLines)>` を持ち、`RunAsync` で引数を記録し、`/UNILOG:` の先のパスに logLines を UTF-16 で書いてから exitCode を返す。logLines が null のときはファイルを書かない (Review Focus 5 用)。

- [x] **Step 2: テストを実行して失敗を確認**
- [x] **Step 3: 実装する**: `ForList` は Global Constraints の一覧引数 (`/L /MIR /XJ /NP /NJH /NDL /FP /BYTES /XA:SO /FFT /DST /UNILOG:` + `/XD`)。パーサーは行を `\t` で分割し、2 番目の要素を Trim してクラス、末尾をパスにする。
- [x] **Step 4: テストを実行して成功を確認**
- [x] **Step 5: コミット**: `git commit -m "feat: robocopy の引数・一覧と集計の読み取り・終了コード"`

---

### Task 6: 歯止め、退避、整理

**Files:**
- Create: `src/TNDBackup.Core/Run/BigChangeGuard.cs`, `src/TNDBackup.Core/Run/Staging.cs`, `src/TNDBackup.Core/Run/Retention.cs`
- Test: `tests/TNDBackup.Core.Tests/BigChangeGuardTests.cs`, `StagingTests.cs`, `RetentionTests.cs`

**Interfaces:**
- Consumes: `ChangeSet`, `ChangeItem` (Task 5)、`BigChangeGuardSettings` (Task 2)、`DestinationLayout` (Task 3)。
- Produces: `sealed record GuardVerdict(bool Blocked, int StagedCount, int MirrorFiles, double Ratio)`；`static class BigChangeGuard { static GuardVerdict Evaluate(ChangeSet cs, int mirrorFileCount, BigChangeGuardSettings g, bool overrideGuard); }` — `Blocked` は `!overrideGuard && g.Ratio > 0 && staged > g.MinFiles && mirrorFileCount > 0 && staged > g.Ratio * mirrorFileCount` (staged = Extras + Overwrites の件数)。
- Produces: `sealed record StagingResult(int Moved, IReadOnlyList<(string RelativePath, string Error)> Failures)`；`sealed class Staging(ILogger log) { StagingResult Stage(ChangeSet cs, string mirrorRoot, string deletedDayPathForDisplayName); }` — 各 `ChangeItem` を `mirrorRoot\RelativePath` から `deletedDayPathForDisplayName\RelativePath` へ移動。`\\?\` 前置、`File.Move(..., overwrite: true)`、`IOException` で別ボリュームなら `Copy` + `Delete`。移動後に移動先の存在を確かめて数える (確かめられなければ Failures)。
- Produces: `static class Retention { static IReadOnlyList<string> PurgeDeleted(string deletedRoot, DateOnly today, int retentionDays); static IReadOnlyList<string> PurgeLogs(string logDir, DateOnly today, int logRetentionDays); }` — `_deleted` は `yyyyMMdd` 名のフォルダーのうち `today - name > retentionDays` を削除。ログは `app-yyyyMMdd.log` と `logs\robocopy\yyyyMMdd-*.log` の名前の日付で判定 (更新時刻ではなく)。削除したパスを返す。

- [x] **Step 1: 失敗するテストを書く**

```csharp
public class BigChangeGuardTests
{
    static ChangeSet Cs(int extras, int overwrites) => new(
        Enumerable.Range(0, extras).Select(i => new ChangeItem($@"E:\m\e{i}", $"e{i}", 1, ChangeKind.Extra)).ToList(),
        Enumerable.Range(0, overwrites).Select(i => new ChangeItem($@"C:\s\o{i}", $"o{i}", 1, ChangeKind.Newer)).ToList(), 0, 0);
    static readonly BigChangeGuardSettings G = new(0.5, 100);

    [Fact] public void Blocked_WhenOverRatioAndOverMinFiles() => Assert.True(BigChangeGuard.Evaluate(Cs(60, 41), 200, G, false).Blocked);
    [Fact] public void NotBlocked_AtExactlyMinFiles() => Assert.False(BigChangeGuard.Evaluate(Cs(100, 0), 10, G, false).Blocked);
    [Fact] public void NotBlocked_AtExactlyRatio() => Assert.False(BigChangeGuard.Evaluate(Cs(101, 0), 202, G, false).Blocked);
    [Fact] public void NotBlocked_WhenOverride() => Assert.False(BigChangeGuard.Evaluate(Cs(500, 0), 10, G, true).Blocked);
    [Fact] public void NotBlocked_WhenRatioZero() => Assert.False(BigChangeGuard.Evaluate(Cs(500, 0), 10, new(0, 100), false).Blocked);
    [Fact] public void NotBlocked_WhenMirrorEmpty() => Assert.False(BigChangeGuard.Evaluate(Cs(500, 0), 0, G, false).Blocked);
}

public class StagingTests
{
    [Fact]
    public void Stage_MovesExtrasAndOverwrites_KeepingRelativePaths()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "a"));
        File.WriteAllText(Path.Combine(mirror, "a", "x.txt"), "old");
        File.WriteAllText(Path.Combine(mirror, "y.txt"), "old");
        var cs = new ChangeSet(
            new[] { new ChangeItem(Path.Combine(mirror, "a", "x.txt"), @"a\x.txt", 3, ChangeKind.Extra) },
            new[] { new ChangeItem(@"C:\s\y.txt", "y.txt", 3, ChangeKind.Newer) }, 0, 0);
        var r = new Staging(new NullLogger()).Stage(cs, mirror, deleted);
        Assert.Equal(2, r.Moved);
        Assert.Empty(r.Failures);
        Assert.Equal("old", File.ReadAllText(Path.Combine(deleted, "a", "x.txt")));
        Assert.False(File.Exists(Path.Combine(mirror, "y.txt")));
    }

    [Fact]
    public void Stage_HandlesPathLongerThan260()
    {
        var root = TestDir.New();
        var deep = Path.Combine(root, "Docs", new string('a', 120), new string('b', 120));
        Directory.CreateDirectory(@"\\?\" + deep);
        var file = Path.Combine(deep, new string('c', 40) + ".txt");
        File.WriteAllText(@"\\?\" + file, "v");
        Assert.True(file.Length > 260);
        var rel = file.Substring(Path.Combine(root, "Docs").Length + 1);
        var r = new Staging(new NullLogger()).Stage(new ChangeSet(new[] { new ChangeItem(file, rel, 1, ChangeKind.Extra) }, Array.Empty<ChangeItem>(), 0, 0),
                                                    Path.Combine(root, "Docs"), Path.Combine(root, "_deleted", "20261022", "Docs"));
        Assert.Equal(1, r.Moved);
        Assert.True(File.Exists(@"\\?\" + Path.Combine(root, "_deleted", "20261022", "Docs", rel)));
    }
}

public class RetentionTests
{
    [Fact]
    public void PurgeDeleted_RemovesOlderThanRetention_ByFolderName()
    {
        var root = TestDir.New();
        foreach (var d in new[] { "20260901", "20260922", "20261022", "notadate" }) Directory.CreateDirectory(Path.Combine(root, d));
        var removed = Retention.PurgeDeleted(root, new DateOnly(2026, 10, 22), 30);
        Assert.Equal(new[] { Path.Combine(root, "20260901") }, removed);   // 09-22 はちょうど 30 日で残す
        Assert.True(Directory.Exists(Path.Combine(root, "notadate")));
    }
}
```

- [x] **Step 2: テストを実行して失敗を確認**
- [x] **Step 3: 実装する**: 長いパスは `path.StartsWith(@"\\?\") ? path : @"\\?\" + path` のヘルパーで統一 (UNC は `\\?\UNC\server\share`)。
- [x] **Step 4: テストを実行して成功を確認**
- [x] **Step 5: 変異確認**: `BigChangeGuard` の `>` を `>=` に変えて `NotBlocked_AtExactlyMinFiles` が落ちることを確認し、戻す。
- [x] **Step 6: コミット**: `git commit -m "feat: 歯止め・退避・整理"`

---

### Task 7: 状態、結果の区分、間引き

**Files:**
- Create: `src/TNDBackup.Core/State/RunState.cs`, `src/TNDBackup.Core/State/StateStore.cs`, `src/TNDBackup.Core/Run/RunReport.cs`, `src/TNDBackup.Core/Run/Throttle.cs`
- Test: `tests/TNDBackup.Core.Tests/StateStoreTests.cs`, `RunReportTests.cs`, `ThrottleTests.cs`

**Interfaces:**
- Produces: `enum RunOutcome { Success, SuccessWithWarnings, Failed, NotRun }`、`enum SkipReason { None, SourceMissing, SourceUnreachable, SourceEmpty, GuardBlocked, NestedWithDestination }`、`enum NotRunReason { None, DestinationUnreachable, MarkerMissing, MarkerMismatch, Throttled, InsufficientSpace, NoDestinationConfigured }`。
- Produces: `sealed record SourceReport(Guid SourceId, string DisplayName, SkipReason Skip, int RobocopyExitCode, RobocopySummary? Summary, int StagedExtras, int StagedOverwrites, GuardVerdict? Guard)`、`sealed record RunReport(RunOutcome Outcome, NotRunReason NotRun, DateTimeOffset StartedAt, DateTimeOffset EndedAt, IReadOnlyList<SourceReport> Sources, long DestinationFreeBytes, bool DryRun)` with `int ExitCode => Outcome switch { Failed => 1, NotRun => 2, _ => 0 }`、`static RunOutcome Classify(IReadOnlyList<SourceReport> sources)` (いずれか `!RobocopyExitCode.IsSuccess` → Failed、いずれか `Skip != None` → SuccessWithWarnings、他 → Success)。
- Produces: `sealed record SourceState(Guid SourceId, DateTimeOffset? LastSuccess, int ConsecutiveSkips, SkipReason LastSkip)`、`sealed record RunState(DateTimeOffset? LastSuccess, DateTimeOffset? LastRun, RunOutcome? LastOutcome, DateTimeOffset? DestinationMissingSince, int DestinationMissingRuns, IReadOnlyList<SourceState> Sources, RunReport? LastReport)`；`static class StateStore { static RunState Load(string path); static void Save(string path, RunState s); static RunState Apply(RunState prev, RunReport r); }` — `Apply` の規則は設計書 §6.3 手順 8 の表: Success / SuccessWithWarnings は `LastSuccess = r.EndedAt`、Failed / NotRun は据え置き。対象ごとに `Skip == None` かつ成功なら `LastSuccess` 更新・`ConsecutiveSkips = 0`、飛ばしたら `ConsecutiveSkips + 1`。`NotRun == DestinationUnreachable` なら `DestinationMissingSince` を初回のみ設定し `DestinationMissingRuns + 1`、保存先に到達できた実行で両方リセット。
- Produces: `static class Throttle { static bool ShouldSkip(RunState s, DateTimeOffset now, int minHoursBetweenRuns, bool force); }`。

- [x] **Step 1: 失敗するテストを書く**

```csharp
public class RunReportTests
{
    static SourceReport Ok(string n) => new(Guid.NewGuid(), n, SkipReason.None, 1, null, 0, 0, null);
    [Fact] public void Classify_AllOk_Success() => Assert.Equal(RunOutcome.Success, RunReport.Classify(new[] { Ok("a"), Ok("b") }));
    [Fact] public void Classify_OneSkipped_Warnings() => Assert.Equal(RunOutcome.SuccessWithWarnings, RunReport.Classify(new[] { Ok("a"), Ok("b") with { Skip = SkipReason.SourceEmpty } }));
    [Fact] public void Classify_OneFailed_Failed_EvenWithSkips() => Assert.Equal(RunOutcome.Failed, RunReport.Classify(new[] { Ok("a") with { RobocopyExitCode = 8 }, Ok("b") with { Skip = SkipReason.SourceMissing } }));
    [Theory] [InlineData(RunOutcome.Success, 0)] [InlineData(RunOutcome.SuccessWithWarnings, 0)] [InlineData(RunOutcome.Failed, 1)] [InlineData(RunOutcome.NotRun, 2)]
    public void ExitCode(RunOutcome o, int code) => Assert.Equal(code, (new RunReport(o, NotRunReason.None, DateTimeOffset.Now, DateTimeOffset.Now, Array.Empty<SourceReport>(), 0, false)).ExitCode);
}

public class StateStoreTests
{
    [Fact]
    public void Apply_WarningsUpdateGlobalButNotSkippedSource()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var t = new DateTimeOffset(2026, 10, 22, 12, 9, 0, TimeSpan.FromHours(9));
        var r = new RunReport(RunOutcome.SuccessWithWarnings, NotRunReason.None, t.AddMinutes(-9), t,
            new[] { new SourceReport(a, "A", SkipReason.None, 1, null, 0, 0, null), new SourceReport(b, "B", SkipReason.SourceEmpty, 0, null, 0, 0, null) }, 0, false);
        var s = StateStore.Apply(StateStore.Load(Path.Combine(TestDir.New(), "none.json")), r);
        Assert.Equal(t, s.LastSuccess);
        Assert.Equal(t, s.Sources.Single(x => x.SourceId == a).LastSuccess);
        Assert.Null(s.Sources.Single(x => x.SourceId == b).LastSuccess);
        Assert.Equal(1, s.Sources.Single(x => x.SourceId == b).ConsecutiveSkips);
    }

    [Fact]
    public void Apply_DestinationUnreachable_CountsRuns_AndResetsWhenBack()
    {
        var t = DateTimeOffset.Now;
        RunReport NotRun(DateTimeOffset at) => new(RunOutcome.NotRun, NotRunReason.DestinationUnreachable, at, at, Array.Empty<SourceReport>(), 0, false);
        var s = StateStore.Apply(StateStore.Apply(new RunState(null, null, null, null, 0, Array.Empty<SourceState>(), null), NotRun(t)), NotRun(t.AddDays(1)));
        Assert.Equal(t, s.DestinationMissingSince); Assert.Equal(2, s.DestinationMissingRuns);
        var back = StateStore.Apply(s, new RunReport(RunOutcome.Success, NotRunReason.None, t.AddDays(2), t.AddDays(2), Array.Empty<SourceReport>(), 0, false));
        Assert.Null(back.DestinationMissingSince); Assert.Equal(0, back.DestinationMissingRuns);
    }

    [Fact]
    public void SaveLoad_RoundTrip()
    {
        var p = Path.Combine(TestDir.New(), "state.json");
        var s = new RunState(DateTimeOffset.Now, DateTimeOffset.Now, RunOutcome.Success, null, 0, Array.Empty<SourceState>(), null);
        StateStore.Save(p, s);
        Assert.Equal(s, StateStore.Load(p));
    }
}

public class ThrottleTests
{
    static RunState At(DateTimeOffset? last) => new(last, null, null, null, 0, Array.Empty<SourceState>(), null);
    static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.FromHours(9));
    [Fact] public void Skip_WhenWithinMinHours() => Assert.True(Throttle.ShouldSkip(At(Now.AddHours(-19.5)), Now, 20, false));
    [Fact] public void Run_WhenPastMinHours() => Assert.False(Throttle.ShouldSkip(At(Now.AddHours(-20.5)), Now, 20, false));
    [Fact] public void Run_WhenNeverSucceeded() => Assert.False(Throttle.ShouldSkip(At(null), Now, 20, false));
    [Fact] public void Run_WhenForced() => Assert.False(Throttle.ShouldSkip(At(Now), Now, 20, true));
}
```

- [x] **Step 2: テストを実行して失敗を確認**
- [x] **Step 3: 実装する** (`StateStore` の JSON 設定と原子的保存は `SettingsStore` と同じヘルパーを共有する。共通部分は `Settings/JsonFile.cs` に `static T? Read<T>(path)` / `static void WriteAtomic<T>(path, value)` として切り出し、`SettingsStore` もそれを使うように直す)
- [x] **Step 4: テストを実行して成功を確認** (Task 2 のテストも引き続き通ること)
- [x] **Step 5: コミット**: `git commit -m "feat: 状態・結果の区分・間引き"`

---

### Task 8: BackupRunner (司令塔) と dry run

**Files:**
- Create: `src/TNDBackup.Core/Run/BackupRunner.cs`, `src/TNDBackup.Core/Run/RunOptions.cs`
- Test: `tests/TNDBackup.Core.Tests/BackupRunnerTests.cs`

**Interfaces:**
- Consumes: Task 2〜7 のすべて。
- Produces: `sealed record RunOptions(bool DryRun, bool Force, bool OverrideGuard, string MachineName, string AppVersion)`；`sealed class BackupRunner(AppPaths paths, IFileSystemProbe fs, IRobocopyRunner robocopy, ILogger log, Func<DateTimeOffset> clock) { Task<RunReport> RunAsync(BackupSettings settings, RunState state, RunOptions o, IProgress<string>? progress, CancellationToken ct); }`。

手順 (設計書 §6.3 をそのまま):
1. `settings.Destination == null` → `NotRun(NoDestinationConfigured)`。
2. `!o.Force && Throttle.ShouldSkip(...)` → `NotRun(Throttled)` (dry run は間引かない)。
3. `DestinationProbe.Check` → Unreachable / MarkerMissing / MarkerMismatch を `NotRun` に写す。Ok なら `DestinationMarker.AddMachine` (未登録なら)。
4. `today = DateOnly.FromDateTime(clock().LocalDateTime)` を**ここで 1 回だけ**決める (Review Focus 4)。
5. 各 `Enabled` な対象について順に: `PathRelation.IsSameOrNested(source, destination)` → `Skip = NestedWithDestination`；`SourceProbe.Check(source, mirrorHasFiles)` が Ok 以外 → 対応する `Skip`；一覧 robocopy (`RobocopyArgs.ForList`) → ログが無い・集計が無い・終了コード ≥ 8 → その対象は `RobocopyExitCode = 16` で失敗扱い；`RobocopyListParser.Parse` → **`Unclassified > 0` または `Errors > 0` (robocopy のエラー行: 一覧時に複製先へ届かなくても終了コードは 0/1 のまま) ならその対象は失敗扱い (黙って退避を飛ばさない)**；**退避先の根の鎖を 1 回確かめる (実装時の追加規則): `MachineRoot` から `MirrorPath` まで、および `MachineRoot` → `_deleted` → `yyyyMMdd` → 表示名 までの各フォルダーのうち存在するものを `File.GetAttributes` で見て、`ReparsePoint` が立っていればその対象は失敗扱い (Stage は保存先の根を知らないため runner が確かめる)**；**一覧の直後に保存先をもう一度確かめる: `DestinationProbe.Check` が Ok で、かつ `IFileSystemProbe.ProbeDirectory(MirrorPath)` が Exists (初回で複製フォルダーが無い場合は親の MachineRoot が Exists) でなければ、その対象は失敗扱い** (共有だけが消えた場合は robocopy がエラー行を出さず exit 1・全件新規になるため)；`BigChangeGuard.Evaluate` (Blocked → `Skip = GuardBlocked`)；**空き容量の判定は `DestinationCheck.FreeBytes < 0` (不明) のとき飛ばす**；`PathRelation.IsSameOrNested` と `DestinationLayout.MirrorPath` の `ArgumentException` は捕まえて `Skip = NestedWithDestination` / 失敗に写す (例外を上に漏らさない)；dry run ならここで集計して次へ；`Staging.Stage` (`DeletedDayPath(today)` + displayName)；**`StagingResult.Failures` が 1 件でもあれば、その対象の本番 robocopy は実行せず失敗扱い** (退避できなかった旧版を `/MIR` で失わないため。実装時の追加規則)；本番 robocopy (`ForMirror`) → 集計と終了コード。
6. (本番のみ) `Retention.PurgeDeleted` と `PurgeLogs`。
7. `RunReport` を組み立て、空き容量は手順 3 の値。途中の `progress` には対象名と段階 (`一覧を確認中` / `退避中 N 件` / `複製中`) を報告する。
- 空き容量の判定 (**実装時に変更**): 前提確認での「前回の `BytesCopied` 合計」による見込みは、初回の全量コピー直後に誤って止まるため廃止。代わりに対象ごとに一覧の直後、再確認で得た `FreeBytes` に対して `cs.NewBytes + Overwrites のバイト合計 > FreeBytes` なら **Skip `InsufficientSpace`** (`SkipReason` に追加)。`FreeBytes < 0` (不明) なら判定しない。`NotRunReason.InsufficientSpace` は Runner からは使わない。**最終レビューの修正 (F8) で、Skip ではなくその対象の失敗 (終了コード 16、`SourceReport.Space` に必要量と空き) に変更し、`SkipReason.InsufficientSpace` は削除した** (設計書 6.3 手順 8 の「赤」に合わせる)。
- 最終レビューの修正で足した前提確認と規則 (正は設計書 6.3): 有効な対象 0 件 → `NotRun(NoSourcesConfigured)`、id が無い・id の重複・大文字小文字だけ違う表示名・データの置き場と保存先の重なり (置き場が対象の中にあるのは許す) → `NotRun(InvalidSettings)` (`RunReport.SettingsIssue`)、保存先の PC 名フォルダーごとの名前付き Mutex (`RunLock`) が取れなければ `NotRun(AnotherRunInProgress)`、`SourceProbe` の後に実体のパス (`GetFinalPathNameByHandleW`) でも重なりを確かめる、本番の集計のコピーが一覧の新規 + 上書きを超えた分と、本番の削除 (一覧の消える分は退避済みなので全部) を `SourceReport.UnstagedChanges` に数えて警告。
- 取り消し (**実装時に追加**): 各対象の前後・`AddMachine` 前・整理前・報告を返す前に `ct` を確認する。`Staging.Stage` にも `ct` を渡す。`RobocopyStopFailedException` は取り消し経路でしか発生しないので、`RunAsync` からそのまま投げ直す (整理も報告もしない)。
- 本番 robocopy のログが無い・集計が読めないときは、終了コードが 8 未満でも `RobocopyExitCode = 16` の失敗にする (効果を確かめられないものを成功と言わない)。`DestinationLayout` の生成が ArgumentException なら `NotRun(NoDestinationConfigured)`。

- [x] **Step 1: 失敗するテストを書く** (`FakeRobocopyRunner` と `FakeFileSystemProbe` を使い、実ディレクトリは TestDir で作る)

```csharp
public class BackupRunnerTests
{
    // 共通: dest に目印、settings に 1 対象 "Docs" (src は TestDir、mirror は dest\PC-A\Docs)。robocopy は偽物。
    [Fact] public async Task NoDestination_NotRun()
    [Fact] public async Task Throttled_NotRun_UnlessForce()
    [Fact] public async Task DestinationUnreachable_NotRun_AndNothingWritten()
    [Fact] public async Task MarkerMismatch_NotRun()
    [Fact] public async Task NestedSource_SkippedWithReason_AndNoRobocopyCall()      // Review Focus 1
    [Fact] public async Task EmptySourceWithFilledMirror_Skipped_MirrorUntouched()
    [Fact] public async Task ListLogMissing_SourceFailed_Code16()                    // Review Focus 5
    [Fact] public async Task GuardBlocked_Skipped_NoStaging_NoMirrorRun()
    [Fact] public async Task GuardOverride_Proceeds()
    [Fact] public async Task HappyPath_StagesThenMirrors_InThatOrder_AndReportsSummary()
    [Fact] public async Task DryRun_CallsListOnly_WritesNothing_NotThrottled()
    [Fact] public async Task TodayIsFixedAtStart_EvenIfClockCrossesMidnightDuringRun()  // Review Focus 4: clock は呼ぶたびに 1 日進む偽物。退避フォルダー名が開始時の日付であること
}
```

各テストの主張は Interfaces の手順どおり。`HappyPath` は FakeRobocopyRunner の呼び出し順が `[一覧 args, 本番 args]` で、退避先に旧版が存在し、`SourceReport.Summary.FilesCopied` が偽ログの値であることを主張する。

- [x] **Step 2: テストを実行して失敗を確認**
- [x] **Step 3: `BackupRunner` を実装する**
- [x] **Step 4: テストを実行して成功を確認**
- [x] **Step 5: 変異確認**: 手順 5 の `Staging.Stage` 呼び出しを本番 robocopy の後ろへ動かし、`HappyPath_StagesThenMirrors_InThatOrder` が落ちることを確認して戻す。
- [x] **Step 6: コミット**: `git commit -m "feat: BackupRunner と dry run"`

---

### Task 9: Cli と実 robocopy の統合テスト

**Files:**
- Modify: `src/TNDBackup.Cli/Program.cs`
- Test: `tests/TNDBackup.Core.Tests/Integration/RealRobocopyTests.cs`, `tests/TNDBackup.Core.Tests/Integration/CliTests.cs`

**Interfaces:**
- Consumes: `BackupRunner`, `SettingsStore`, `StateStore`, `AppPaths`, `DailyFileLogger`, `ProcessRobocopyRunner`, `RealFileSystemProbe`。
- Produces: `TNDBackup.Cli.exe [--run [--force] [--override-guard] | --dry-run] [--data-root <dir>]`。終了コードは `RunReport.ExitCode`。`--dry-run` は結果を標準出力に 1 対象 1 行 (`Docs: コピー 12 件 3.4 MB / 退避 2 件 (消える 1、書き換え 1)`) で出し、警告と歯止めも出す。標準出力は UTF-8 (`Console.OutputEncoding = Encoding.UTF8`)。引数が無い・不明なら使い方を出して 2。

- [x] **Step 1: 失敗する統合テストを書く** (実 robocopy。`[Trait("Category","Integration")]`)

```csharp
public class RealRobocopyTests
{
    [Fact]
    public async Task EndToEnd_FirstRun_ThenChange_ThenDelete_StagesPreviousVersions()
    {
        // 1) src に a.txt("v1"), sub\b.txt("v1")。dest を作って目印。settings を組む。
        // 2) RunAsync(本番) → Outcome Success、mirror に a.txt / sub\b.txt、_deleted は無い。
        // 3) a.txt を "v2" に書き換え、sub\b.txt を削除、c.txt を追加。clock は翌日。
        // 4) RunAsync(本番) → mirror の a.txt は "v2"、sub\b.txt は無い、c.txt あり。
        //    _deleted\<翌日>\Docs\a.txt == "v1"、_deleted\<翌日>\Docs\sub\b.txt == "v1"。
        //    SourceReport: StagedOverwrites 1, StagedExtras 1, Summary.FilesCopied 2。
        // 5) RunAsync(dry run) → 何も変わらず、ChangeSet は空 (Extras 0, Overwrites 0)。
    }

    [Fact]
    public async Task EndToEnd_ExcludeDirName_IsNotMirrored()  // src\.venv\x.txt が mirror に現れない
}

public class CliTests
{
    [Fact] public async Task DryRun_PrintsOneLinePerSource_AndExit0()
    [Fact] public async Task Run_WithoutDestination_Exit2()
    [Fact] public async Task UnknownArgs_PrintsUsage_Exit2()
}
```

CliTests は `Program.Main(string[])` を `public static Task<int>` にして直接呼ぶ (プロセス起動しない)。`--data-root` で TestDir を指す。

- [x] **Step 2: テストを実行して失敗を確認**
- [x] **Step 3: `Program.cs` を実装する**: 引数解釈は手書き (ライブラリを足さない)。`AppPaths` は `--data-root` があればそれ、無ければ `Default`。ログは `DailyFileLogger(paths.LogDir)`。実行後に `StateStore.Apply` → `Save`。
- [x] **Step 4: テストを実行して成功を確認**: `dotnet test tests/TNDBackup.Core.Tests -c Debug`。期待: 全件 PASS (統合テストを含む)。
- [x] **Step 5: 手動確認**: `dotnet run --project src/TNDBackup.Cli -- --dry-run --data-root %TEMP%\tndb-manual` で「保存先が設定されていません」相当の出力と終了コード 2。
- [x] **Step 6: コミット**: `git commit -m "feat: Cli と実 robocopy の統合テスト"`

---

### Task 10: プロジェクト文書

**Files:**
- Create: `CLAUDE.md` (プロジェクト固有、作者の業務アプリ開発ガイドの雛形 (プロジェクト用 CLAUDE.md) の見出し構成に従う)、`docs/HANDOFF.md`、`README.md` (骨子のみ: 名前、1 行の説明、状態「開発中 (計画 1/2 完了)」、ビルドとテストのコマンド、ライセンス)
- Modify: `docs/superpowers/plans/2026-10-22-tnd-backup-core.md` (完了したタスクのチェック)

- [x] **Step 1: `CLAUDE.md` を書く**: §9 の 7 項目 (プロジェクト名 TND Backup / 想定利用者: 作者・同僚・不特定 / 設置先: 利用者の PC / ランタイム: .NET 10 self-contained / UI: WinUI 3 (計画 2) / DB: なし (JSON) / 配布: Inno Setup 7 + GitHub Releases)、ビルド・テスト・publish のコマンド、「壊しやすいところ」(robocopy の一覧形式に依存、`\\?\` 前置、InvariantCulture の日付)、リポジトリ構成、文書ポインタ (設計書と計画 1)。
- [x] **Step 2: `docs/HANDOFF.md` を書く**: いまの状態 (Core と Cli が動く、UI 未着手)、検証手順 (`dotnet test`、`--dry-run` の手動確認)、計画 2 で使う Core のエントリ (`BackupRunner.RunAsync`、`SettingsStore`、`StateStore`、`RunReport`)、落とし穴。
- [x] **Step 3: `README.md` の骨子を書く**
- [x] **Step 4: コミット**: `git add -A && git commit -m "docs: プロジェクト CLAUDE.md、HANDOFF、README 骨子"`

---

## Self-Review (作成時に実施)

- 仕様の対応: §6.1 → Task 2、§6.2 → Task 3 (つなぎ直しの UI は計画 2、`AddMachine` と `OrphanMirrors` はここ)、§6.3 → Task 5〜8、§6.4 → Task 8 (dry run) と Task 9 (出力)、§6.9 → Task 9 (`--run` `--force` `--dry-run`。`--unregister-*` は計画 2)、§7 → Task 3 (包含)、4 (不在と到達不能)、6 (退避の確認)、8 (順序)。§6.5〜6.8 と §8 のインストーラーは計画 2。
- 型の一致: `ChangeSet` / `ChangeItem` / `ChangeKind` (Task 5) を Task 6・8 で同名で使用。`SkipReason` / `NotRunReason` / `RunOutcome` (Task 7) を Task 8・9 で使用。`DirectoryProbe` / `IFileSystemProbe` (Task 3) を Task 4・8 で使用。`GuardVerdict` (Task 6) を `SourceReport` (Task 7) で使用。
- Review Focus: 1 → Task 8 `NestedSource_...` と Task 3 `PathRelationTests`、2 → Task 6 `Stage_HandlesPathLongerThan260`、3 → Task 4 `Normalize`、4 → Task 8 `TodayIsFixedAtStart_...`、5 → Task 8 `ListLogMissing_...`。
- 計画 2 (画面・予約・通知・インストーラー) は、この計画の完了後に `docs/superpowers/plans/2026-MM-DD-tnd-backup-app.md` として書く。

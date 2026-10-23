using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;
using TNDBackup.Core.State;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class BackupRunnerTests
{
    // ---- 共通の準備 ----------------------------------------------------------------------------
    // 保存先 Dest に目印 (PC-A を登録)、対象 "Docs" (元は Src、複製は Dest\PC-A\Docs)。robocopy は偽物。

    /// <summary>開始時刻。ローカル時刻で決めるので、テスト機のタイムゾーンに左右されない。</summary>
    static readonly DateTimeOffset Start = new(new DateTime(2026, 10, 22, 12, 0, 0, DateTimeKind.Local));

    static readonly DateOnly StartDay = new(2026, 10, 22);

    sealed class RecordingLogger : ILogger
    {
        public List<(string Level, string Module, string Message)> Entries { get; } = new();
        public void Info(string module, string message) => Entries.Add(("Info", module, message));
        public void Warn(string module, string message)
        {
            Entries.Add(("Warn", module, message));
            if (ThrowOnWarn?.Invoke(message) == true)
                throw new InvalidOperationException("注入: ログに書けない");
        }
        public void Error(string module, string message, Exception? ex = null) => Entries.Add(("Error", module, message));

        /// <summary>true を返した Warn の後で例外を投げる (ログへの書き込みの失敗の注入)。</summary>
        public Func<string, bool>? ThrowOnWarn { get; set; }
    }

    /// <summary>同期で控える IProgress (Progress&lt;T&gt; は非同期に投げるので使わない)。</summary>
    sealed class RecordingProgress : IProgress<string>
    {
        public List<string> Messages { get; } = new();
        public void Report(string value) => Messages.Add(value);
    }

    sealed class Env
    {
        public string Root { get; } = TestDir.New();
        public string Src { get; }
        public string Dest { get; }

        /// <summary>
        /// データの置き場。元・保存先と重なると実行しないので (BackupRunner の前提確認)、Root の外の別フォルダーに置く
        /// (Root を元にする「保存先が元の中」のテストで、置き場まで元の中に入らないように)。
        /// </summary>
        public string Data { get; set; } = Path.Combine(TestDir.New(), "data");
        public Guid MarkerId { get; }
        public FakeFileSystemProbe Fs { get; } = new();
        public FakeRobocopyRunner Robo { get; } = new();
        public RecordingLogger Log { get; } = new();
        public RecordingProgress Progress { get; } = new();
        public Func<DateTimeOffset> Clock { get; set; } = () => Start;
        public Func<DestinationSettings, DestinationCheck>? CheckDestination { get; set; }
        public Func<string, FileAttributes>? GetAttributes { get; set; }

        /// <summary>実行の排他の Mutex の作成 (既定は new Mutex(false, name))。Global\ を作れない場合の注入に使う。</summary>
        public Func<string, Mutex>? CreateMutex { get; set; }

        /// <summary>実体のパスの解決 (既定は FinalPath.Resolve)。「見に行けなかった」の注入に使う。</summary>
        public Func<string, string>? ResolveFinalPath { get; set; }
        public SourceSettings Source { get; }

        public Env()
        {
            Src = Path.Combine(Root, "src");
            Dest = Path.Combine(Root, "dest");
            Directory.CreateDirectory(Src);
            Directory.CreateDirectory(Dest);
            MarkerId = DestinationMarker.Create(Dest, "PC-A", "1.0.0").Id;
            Source = new SourceSettings(Guid.NewGuid(), Src, "Docs", true, [], []);
        }

        public string MachineRoot => Path.Combine(Dest, "PC-A");
        public string Mirror => Path.Combine(MachineRoot, "Docs");
        public string DeletedRoot => Path.Combine(MachineRoot, "_deleted");
        public string DeletedDocs => Path.Combine(DeletedRoot, "20261022", "Docs");
        public string LogDir => Path.Combine(Data, "logs");

        public string LogPath(string displayName, string kind)
            => Path.Combine(LogDir, "robocopy", $"20261022-120000-{displayName}-{kind}.log");

        public BackupSettings Settings(params SourceSettings[] sources)
            => BackupSettings.Default with
            {
                Destination = new DestinationSettings(Dest, MarkerId),
                Sources = sources.Length == 0 ? [Source] : sources,
            };

        public static RunOptions Options(bool dryRun = false, bool force = false, bool overrideGuard = false, string machine = "PC-A")
            => new(dryRun, force, overrideGuard, machine, "1.0.0");

        public BackupRunner Runner() => new(new AppPaths(Data), Fs, Robo, Log, Clock, CheckDestination, GetAttributes, ResolveFinalPath, CreateMutex);

        public Task<RunReport> Run(RunOptions? o = null, RunState? state = null, BackupSettings? settings = null, CancellationToken ct = default)
            => Runner().RunAsync(settings ?? Settings(), state ?? RunState.Empty, o ?? Options(), Progress, ct);

        public void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        /// <summary>元に a.txt (新) と new.txt、複製に a.txt (旧) と old.txt を置き、一覧と本番の結果を積む。</summary>
        /// <param name="mirrorFilesCopied">本番の集計のコピー件数。一覧の新規 1 + 上書き 1 = 2 より多いと、一覧の後の変更を意味する。</param>
        /// <param name="mirrorFilesExtras">
        /// 本番の集計の削除 (Extras) 件数。一覧の消える分は退避で本番の前に複製側から移してあるので、実機の本番では 0。
        /// 1 以上は一覧の後に元から消えたファイル (旧版を退避せずに消した) を意味する。
        /// </param>
        public void SeedHappy(int mirrorFilesCopied = 2, int mirrorFilesExtras = 0)
        {
            Write(Path.Combine(Src, "a.txt"), "new-a");
            Write(Path.Combine(Src, "new.txt"), "new");
            Write(Path.Combine(Mirror, "a.txt"), "old-a");
            Write(Path.Combine(Mirror, "old.txt"), "old");
            Robo.Results.Enqueue((3, HappyListLog()));
            Robo.Results.Enqueue((3, SummaryLog(mirrorFilesCopied, 8, mirrorFilesExtras)));
        }

        public string[] HappyListLog()
            => ListLog(Extra(Path.Combine(Mirror, "old.txt")), Newer(Path.Combine(Src, "a.txt")), NewFile(Path.Combine(Src, "new.txt")));

        public bool IsListCall(IReadOnlyList<string> args) => args.Contains("/L");

        public IReadOnlyList<string> Machines() => DestinationMarker.TryRead(Dest)!.Machines;
    }

    // ---- 偽ログ (RobocopyListParserTests の英語の形: タブ区切り、/FP の完全パス、区切り線の後ろに集計) ----

    static string Extra(string full, long bytes = 3) => $"\t  *EXTRA File \t\t       {bytes}\t{full}";
    static string Newer(string full, long bytes = 5) => $"\t    Newer     \t\t       {bytes}\t{full}";
    static string NewFile(string full, long bytes = 3) => $"\t    New File  \t\t       {bytes}\t{full}";

    static string[] SummaryRows(long filesCopied, long bytesCopied, long filesExtras = 0) =>
    [
        "",
        "------------------------------------------------------------------------------",
        "",
        "               Total    Copied   Skipped  Mismatch    FAILED    Extras",
        "    Dirs :         1         0         1         0         0         0",
        $"   Files :         {filesCopied}         {filesCopied}         0         0         0         {filesExtras}",
        $"   Bytes :         {bytesCopied}         {bytesCopied}         0         0         0         0",
        "   Times :   0:00:00   0:00:00                       0:00:00   0:00:00",
        "   Ended : Thursday, October 22, 2026 12:00:01 PM",
        "",
    ];

    static string[] ListLog(params string[] rows) => ["", .. rows, .. SummaryRows(rows.Length, 11)];

    static string[] SummaryLog(long filesCopied, long bytesCopied, long filesExtras = 0) => SummaryRows(filesCopied, bytesCopied, filesExtras);

    static RunReport PreviousReport(Guid sourceId, long bytesCopied)
        => new(RunOutcome.Success, NotRunReason.None, Start.AddDays(-1), Start.AddDays(-1),
               [new SourceReport(sourceId, "Docs", SkipReason.None, 1, new RobocopySummary(1, 1, 0, 0, 0, bytesCopied, bytesCopied), 0, 0, null)],
               100, false);

    // ---- 実行せず ----------------------------------------------------------------------------

    [Fact]
    public async Task NoDestination_NotRun()
    {
        var env = new Env();
        var r = await env.Run(settings: env.Settings() with { Destination = null });
        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.NoDestinationConfigured, r.NotRun);
        Assert.Equal(2, r.ExitCode);
        Assert.Empty(r.Sources);
        Assert.Empty(env.Robo.Calls);
    }

    [Fact]
    public async Task Throttled_NotRun_UnlessForce()
    {
        var env = new Env();
        var state = RunState.Empty with { LastSuccess = Start.AddHours(-1) };

        var throttled = await env.Run(state: state);
        Assert.Equal(RunOutcome.NotRun, throttled.Outcome);
        Assert.Equal(NotRunReason.Throttled, throttled.NotRun);
        Assert.Empty(env.Robo.Calls);

        env.SeedHappy();
        var forced = await env.Run(Env.Options(force: true), state);
        Assert.Equal(RunOutcome.Success, forced.Outcome);
        Assert.Equal(NotRunReason.None, forced.NotRun);
        Assert.Equal(2, env.Robo.Calls.Count);
    }

    [Fact]
    public async Task DestinationUnreachable_NotRun_AndNothingWritten()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Mirror, "old.txt"), "old");
        env.Fs[env.Dest] = DirectoryProbe.Unreachable;

        var r = await env.Run(Env.Options(machine: "PC-B"));

        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.DestinationUnreachable, r.NotRun);
        Assert.Equal(DestinationCheck.UnknownFreeBytes, r.DestinationFreeBytes);
        Assert.Empty(env.Robo.Calls);
        Assert.Equal(new[] { "PC-A" }, env.Machines());                      // PC-B を登録しない
        Assert.False(Directory.Exists(env.DeletedRoot));
        Assert.False(Directory.Exists(Path.Combine(env.Dest, "PC-B")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
    }

    [Fact]
    public async Task MarkerMismatch_NotRun()
    {
        var env = new Env();
        var settings = env.Settings() with { Destination = new DestinationSettings(env.Dest, Guid.NewGuid()) };
        var r = await env.Run(settings: settings);
        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.MarkerMismatch, r.NotRun);
        Assert.Empty(env.Robo.Calls);
    }

    [Fact]
    public async Task MarkerMissing_NotRun()
    {
        var env = new Env();
        File.Delete(DestinationMarker.PathFor(env.Dest));
        var r = await env.Run();
        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.MarkerMissing, r.NotRun);
        Assert.Empty(env.Robo.Calls);
    }

    [Theory]
    [InlineData(DestinationStatus.Unreachable)]
    [InlineData(DestinationStatus.MarkerMismatch)]
    public async Task CancelledDuringDestinationCheck_ThrowsInsteadOfNotRun(DestinationStatus status)
    {
        var env = new Env();
        using var cts = new CancellationTokenSource();
        env.CheckDestination = _ =>
        {
            cts.Cancel();   // 保存先の確認の最中に取り消された
            return new DestinationCheck(status, null, DestinationCheck.UnknownFreeBytes);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Run(ct: cts.Token));

        Assert.Empty(env.Robo.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\dest")]
    public async Task DestinationPathEmptyOrRelative_NotRun_NoException(string path)
    {
        var env = new Env();
        var settings = env.Settings() with { Destination = new DestinationSettings(path, env.MarkerId) };

        var r = await env.Run(settings: settings);

        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.NoDestinationConfigured, r.NotRun);
        Assert.Empty(env.Robo.Calls);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Error");
    }

    [Fact]
    public async Task InvalidMachineName_NotRun_NoException()
    {
        var env = new Env();
        var r = await env.Run(Env.Options(machine: @"..\x"));
        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.NoDestinationConfigured, r.NotRun);
        Assert.Empty(env.Robo.Calls);
    }

    // ---- 設定の前提確認 (対象 0 件 / 表示名・Id の衝突 / データの置き場の重なり) -------------------------

    /// <summary>実行しなかったうえに、保存先に何も書いていない (PC 名の登録も、PC 名フォルダーも無い)。</summary>
    static void AssertNothingWritten(Env env)
    {
        Assert.Empty(env.Robo.Calls);
        Assert.Equal(new[] { "PC-A" }, env.Machines());
        Assert.False(Directory.Exists(Path.Combine(env.Dest, "PC-B")));
        Assert.False(Directory.Exists(env.MachineRoot));
    }

    // ---- 実行の排他 (保存先の PC 名フォルダーごとの名前付き Mutex) -------------------------------------

    /// <summary>
    /// 別のプロセスの実行の代わりに、名前付き Mutex を専用のスレッドで握る (Mutex はスレッドに属するので、
    /// 取得と解放を同じスレッドで行う)。Dispose で解放する。abandon = true なら解放せずにスレッドを終える (異常終了の再現)。
    /// </summary>
    sealed class HeldMutex : IDisposable
    {
        readonly ManualResetEventSlim _held = new();
        readonly ManualResetEventSlim _release = new();
        readonly Thread _thread;

        public HeldMutex(string name, bool abandon = false)
        {
            _thread = new Thread(() =>
            {
                var mutex = new Mutex(false, name);
                mutex.WaitOne();
                _held.Set();
                if (abandon) return;   // 解放せずに終わる (Mutex は放棄される)
                _release.Wait();
                mutex.ReleaseMutex();
                mutex.Dispose();
            }) { IsBackground = true };
            _thread.Start();
            Assert.True(_held.Wait(TimeSpan.FromSeconds(10)));
            if (abandon) Assert.True(_thread.Join(TimeSpan.FromSeconds(10)));
        }

        public void Dispose()
        {
            _release.Set();
            _thread.Join(TimeSpan.FromSeconds(10));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherRunHoldsLock_NotRun_AnotherRunInProgress_NothingWritten_ThenRunsAfterRelease(bool dryRun)
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "new.txt"), "new");
        var machineRoot = Path.Combine(env.Dest, "PC-B");

        RunReport blocked;
        using (new HeldMutex(RunLock.NameFor(machineRoot)))
            blocked = await env.Run(Env.Options(dryRun: dryRun, machine: "PC-B"));

        Assert.Equal(RunOutcome.NotRun, blocked.Outcome);
        Assert.Equal(NotRunReason.AnotherRunInProgress, blocked.NotRun);
        Assert.Equal(2, blocked.ExitCode);
        AssertNothingWritten(env);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains("別の実行が進行中です"));

        // 解放された後は通常どおり実行する
        env.Robo.Results.Enqueue((1, ListLog(NewFile(Path.Combine(env.Src, "new.txt")))));
        env.Robo.Results.Enqueue((1, SummaryLog(1, 3)));
        var after = await env.Run(Env.Options(dryRun: dryRun, machine: "PC-B"));
        Assert.Equal(RunOutcome.Success, after.Outcome);
        Assert.NotEmpty(env.Robo.Calls);
    }

    [Fact]
    public async Task Lock_IsReleasedWhenRunEnds_EvenWhenCancelled()
    {
        var env = new Env();
        env.SeedHappy();
        using var cts = new CancellationTokenSource();
        env.Robo.OnCall = args => { if (env.IsListCall(args)) cts.Cancel(); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Run(ct: cts.Token));

        // 取り消された実行の後でも、次の実行 (ここでは別のスレッドの取得) がすぐに取れる
        using var next = new Mutex(false, RunLock.NameFor(env.MachineRoot));
        var t = new Thread(() =>
        {
            Assert.True(next.WaitOne(0));
            next.ReleaseMutex();
        });
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task AbandonedLock_CountsAsAcquired()
    {
        // 前の実行のプロセスが異常終了して Mutex が放棄されていても、待たずに取得できたものとして実行する
        var env = new Env();
        env.SeedHappy();
        using (new HeldMutex(RunLock.NameFor(env.MachineRoot), abandon: true))
        {
            var r = await env.Run();

            Assert.Equal(RunOutcome.Success, r.Outcome);
            Assert.Equal(2, env.Robo.Calls.Count);
        }
    }

    [Theory]
    [InlineData(@"C:\Backup\PC-A", @"c:\backup\pc-a\")]
    [InlineData(@"\\nas\share\PC-A", @"\\NAS\Share\pc-a")]
    public void LockName_IsGlobal_SameForSpellingsOfTheSameFolder_AndHasNoOtherSeparators(string a, string b)
    {
        // Global\ 名前空間: タスク スケジューラ (別のセッション) と対話の起動の同時実行も排他にする
        var name = RunLock.NameFor(a);
        Assert.StartsWith(@"Global\TNDBackup-", name);
        Assert.Equal(name, RunLock.NameFor(b));
        Assert.DoesNotContain('\\', name[@"Global\".Length..]);
        Assert.Equal(name[@"Global\".Length..], RunLock.LocalNameFor(a));
        Assert.NotEqual(name, RunLock.NameFor(a + "2"));
    }

    [Fact]
    public async Task GlobalLockAccessDenied_TreatedAsAnotherRunInProgress_NoFallback()
    {
        // 名前付き Mutex は Global\ でも通常の利用者が作れるので、アクセス拒否は「同名の Mutex を別のアカウント・
        // 別の昇格状態の実行がいま持っている」とき。前置なしの名前に落とすと、その実行と並走してしまう。
        var env = new Env();
        env.SeedHappy();
        var tried = new List<string>();
        env.CreateMutex = name =>
        {
            tried.Add(name);
            return name.StartsWith(@"Global\", StringComparison.Ordinal)
                ? throw new UnauthorizedAccessException("注入: 別のアカウントの Mutex")
                : new Mutex(false, name);
        };

        var r = await env.Run();

        Assert.Equal(new[] { RunLock.NameFor(env.MachineRoot) }, tried);
        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.AnotherRunInProgress, r.NotRun);
        Assert.Empty(env.Robo.Calls);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains(@"Global\"));
    }

    [Fact]
    public async Task GlobalLockIOError_FallsBackToLocalName_WithWarn()
    {
        var env = new Env();
        env.SeedHappy();
        var tried = new List<string>();
        env.CreateMutex = name =>
        {
            tried.Add(name);
            return name.StartsWith(@"Global\", StringComparison.Ordinal)
                ? throw new IOException("注入: Global\\ を作れない")
                : new Mutex(false, name);
        };

        // 前置なしの名前を別の実行が握っていれば、落としたあとの名前で排他が効く
        RunReport blocked;
        using (new HeldMutex(RunLock.LocalNameFor(env.MachineRoot)))
            blocked = await env.Run();

        Assert.Equal(new[] { RunLock.NameFor(env.MachineRoot), RunLock.LocalNameFor(env.MachineRoot) }, tried);
        Assert.Equal(NotRunReason.AnotherRunInProgress, blocked.NotRun);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains(@"Global\"));
        Assert.Empty(env.Robo.Calls);

        // 解放後は前置なしの名前で取れて実行する
        var after = await env.Run();
        Assert.Equal(RunOutcome.Success, after.Outcome);
        Assert.Equal(2, env.Robo.Calls.Count);
    }

    [Fact]
    public async Task LockAcquired_ButFailingBeforeReturn_ReleasesTheMutex()
    {
        // 前置なしの名前で取れた後、RunLock を返す前の Warn が投げても、Mutex を握ったままにしない
        var env = new Env();
        env.SeedHappy();
        env.CreateMutex = name => name.StartsWith(@"Global\", StringComparison.Ordinal)
            ? throw new IOException("注入: Global\\ を作れない")
            : new Mutex(false, name);
        env.Log.ThrowOnWarn = m => m.Contains(@"Global\");

        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Run());

        Assert.Empty(env.Robo.Calls);
        using var next = new Mutex(false, RunLock.LocalNameFor(env.MachineRoot));
        bool? got = null;
        var t = new Thread(() =>
        {
            try { got = next.WaitOne(0); if (got == true) next.ReleaseMutex(); }
            catch (AbandonedMutexException) { got = false; next.ReleaseMutex(); }   // 放棄 = 解放されずに残っていた
        });
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(10)));
        Assert.True(got);
    }

    [Theory]
    [InlineData(false, false)]   // 対象が無い
    [InlineData(true, false)]    // 全対象が無効
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task NoEnabledSources_NotRun_AndLastSuccessDoesNotAdvance(bool allDisabled, bool dryRun)
    {
        var env = new Env();
        var settings = allDisabled ? env.Settings(env.Source with { Enabled = false }) : env.Settings() with { Sources = [] };
        var prev = RunState.Empty with { LastSuccess = Start.AddDays(-2) };

        var r = await env.Run(Env.Options(dryRun: dryRun, machine: "PC-B"), prev, settings);

        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.NoSourcesConfigured, r.NotRun);
        Assert.Equal(2, r.ExitCode);
        Assert.Empty(r.Sources);
        Assert.Equal(prev.LastSuccess, StateStore.Apply(prev, r).LastSuccess);
        AssertNothingWritten(env);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains("対象が設定されていません"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisplayNamesDifferingOnlyInCase_NotRun_InvalidSettings(bool dryRun)
    {
        // Docs と docs は Windows では同じ複製フォルダー・退避フォルダーになる
        var env = new Env();
        env.SeedHappy();
        var src2 = Path.Combine(env.Root, "src2");
        env.Write(Path.Combine(src2, "b.txt"), "b");
        var other = new SourceSettings(Guid.NewGuid(), src2, "docs", true, [], []);

        var r = await env.Run(Env.Options(dryRun: dryRun, machine: "PC-B"), settings: env.Settings(env.Source, other));

        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.InvalidSettings, r.NotRun);
        Assert.Equal(SettingsIssue.DuplicateDisplayName, r.SettingsIssue);
        Assert.Equal(2, r.ExitCode);
        Assert.Empty(r.Sources);
        Assert.Empty(env.Robo.Calls);
        Assert.Equal(new[] { "PC-A" }, env.Machines());
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.False(Directory.Exists(env.DeletedRoot));
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains("Docs") && e.Message.Contains("docs"));
    }

    [Fact]
    public async Task DisabledSourceWithSameDisplayName_DoesNotBlockRun()
    {
        var env = new Env();
        env.SeedHappy();
        var other = new SourceSettings(Guid.NewGuid(), Path.Combine(env.Root, "src2"), "docs", false, [], []);

        var r = await env.Run(settings: env.Settings(env.Source, other));

        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(2, env.Robo.Calls.Count);
    }

    [Fact]
    public async Task DuplicateId_NotRun_InvalidSettings()
    {
        var env = new Env();
        var src2 = Path.Combine(env.Root, "src2");
        env.Write(Path.Combine(src2, "b.txt"), "b");
        var sameId = new SourceSettings(env.Source.Id, src2, "Pics", true, [], []);

        var r = await env.Run(Env.Options(machine: "PC-B"), settings: env.Settings(env.Source, sameId));

        Assert.Equal(NotRunReason.InvalidSettings, r.NotRun);
        Assert.Equal(SettingsIssue.DuplicateId, r.SettingsIssue);
        AssertNothingWritten(env);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains(env.Source.Id.ToString()));
    }

    [Fact]
    public async Task EmptyId_NotRun_InvalidSettings()
    {
        // 手書きの JSON で id を省くと Guid.Empty になり、state.json の対象ごとの状態が 1 件に潰れる
        var env = new Env();
        var source = env.Source with { Id = Guid.Empty };

        var r = await env.Run(Env.Options(machine: "PC-B"), settings: env.Settings(source));

        Assert.Equal(NotRunReason.InvalidSettings, r.NotRun);
        Assert.Equal(SettingsIssue.MissingId, r.SettingsIssue);
        AssertNothingWritten(env);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains("id が無い対象があります"));
    }

    [Theory]
    [InlineData("insideDest", false)]
    [InlineData("insideDest", true)]
    [InlineData("isDest", false)]
    [InlineData("containsDest", false)]
    public async Task DataRootOverlappingDestination_NotRun_InvalidSettings(string where, bool dryRun)
    {
        var env = new Env();
        env.SeedHappy();
        env.Data = where switch
        {
            "insideDest" => Path.Combine(env.Dest, "data"),
            "isDest" => env.Dest,
            _ => env.Root,
        };

        var r = await env.Run(Env.Options(dryRun: dryRun, machine: "PC-B"));

        Assert.Equal(RunOutcome.NotRun, r.Outcome);
        Assert.Equal(NotRunReason.InvalidSettings, r.NotRun);
        Assert.Equal(SettingsIssue.DataRootOverlap, r.SettingsIssue);
        Assert.Empty(env.Robo.Calls);
        Assert.Equal(new[] { "PC-A" }, env.Machines());
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.False(Directory.Exists(env.DeletedRoot));
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains("データの置き場"));
    }

    [Theory]
    [InlineData("insideSource", false)]
    [InlineData("insideSource", true)]
    [InlineData("isSource", false)]
    public async Task DataRootInsideSource_StillRuns(string where, bool dryRun)
    {
        // 利用者フォルダーの根 (C:\Users\<名前>) を対象にすると、既定の置き場 (%LOCALAPPDATA%) はその中に入る。
        // ログと state.json が複製されるだけで、保存先への書き込みは目印の照合の後なので止めない。
        var env = new Env();
        env.SeedHappy();
        env.Data = where == "insideSource" ? Path.Combine(env.Src, "data") : env.Src;

        var r = await env.Run(Env.Options(dryRun: dryRun));

        Assert.Equal(NotRunReason.None, r.NotRun);
        Assert.Equal(SettingsIssue.None, r.SettingsIssue);
        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(dryRun ? 1 : 2, env.Robo.Calls.Count);
    }

    // ---- 空き容量 (対象ごと、一覧の直後の再確認で得た空きで判定) ------------------------------------

    /// <summary>1 回目 (前提確認) は本物、2 回目以降 (一覧後の再確認) は空きを freeBytes に差し替える。</summary>
    static void FreeBytesAfterList(Env env, long freeBytes)
    {
        var probe = new DestinationProbe(env.Fs);
        var calls = 0;
        env.CheckDestination = d => calls++ == 0 ? probe.Check(d) : probe.Check(d) with { FreeBytes = freeBytes };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InsufficientSpace_FailsSource(bool dryRun)
    {
        // 空き容量不足は設計書 6.3 手順 8 の「赤」: 飛ばした (警告) ではなく、その対象の失敗 (16)。最終成功を進めない。
        var env = new Env();
        env.SeedHappy();                         // 新規 3 バイト + 上書き 5 バイト = 8 バイト書く
        FreeBytesAfterList(env, 7);
        var prev = RunState.Empty with { LastSuccess = Start.AddDays(-2) };

        var r = await env.Run(Env.Options(dryRun: dryRun), prev);

        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.None, s.Skip);
        Assert.Equal(RobocopyExitCode.Fatal, s.RobocopyExitCode);
        Assert.Equal(new SpaceShortage(8, 7), s.Space);
        Assert.Equal(RunOutcome.Failed, r.Outcome);
        Assert.Equal(1, r.ExitCode);
        Assert.Equal(prev.LastSuccess, StateStore.Apply(prev, r).LastSuccess);
        Assert.Single(env.Robo.Calls);                                         // 一覧だけ
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.False(Directory.Exists(env.DeletedRoot));
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Error" && e.Message.Contains("Docs") && e.Message.Contains("GB"));
    }

    [Fact]
    public async Task SpaceExactlyEnough_Proceeds()
    {
        var env = new Env();
        env.SeedHappy();
        FreeBytesAfterList(env, 8);

        var r = await env.Run();

        Assert.Equal(SkipReason.None, Assert.Single(r.Sources).Skip);
        Assert.Equal(2, env.Robo.Calls.Count);
    }

    [Fact]
    public async Task FreeBytesUnknown_SkipsSpaceCheck()
    {
        var env = new Env();
        env.SeedHappy();
        FreeBytesAfterList(env, DestinationCheck.UnknownFreeBytes);

        var r = await env.Run();

        Assert.Equal(SkipReason.None, Assert.Single(r.Sources).Skip);
        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(2, env.Robo.Calls.Count);
    }

    [Fact]
    public async Task LargePreviousCopy_DoesNotStopRun()
    {
        // 初回の全量コピーの直後 (前回の BytesCopied が空きより大きい) でも止めない
        var env = new Env();
        env.SeedHappy();
        var state = RunState.Empty with { LastReport = PreviousReport(env.Source.Id, long.MaxValue / 2) };

        var r = await env.Run(state: state);

        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(NotRunReason.None, r.NotRun);
        Assert.Equal(2, env.Robo.Calls.Count);
    }

    // ---- 対象を飛ばす ----------------------------------------------------------------------------

    [Theory]
    [InlineData("inside")]   // 元が保存先の中
    [InlineData("parent")]   // 保存先が元の中
    [InlineData("relative")] // 完全修飾でない (判定できない) 元
    public async Task NestedSource_SkippedWithReason_AndNoRobocopyCall(string kind)
    {
        var env = new Env();
        var path = kind switch
        {
            "inside" => Path.Combine(env.Dest, "inner"),
            "parent" => env.Root,
            _ => @"relative\src",
        };
        if (kind == "inside") env.Write(Path.Combine(path, "f.txt"), "x");
        var source = env.Source with { Path = path };

        var r = await env.Run(settings: env.Settings(source));

        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.NestedWithDestination, s.Skip);
        Assert.Equal(RunOutcome.SuccessWithWarnings, r.Outcome);
        Assert.Empty(env.Robo.Calls);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains("Docs"));
        Assert.StartsWith("Docs: 飛ばしました (", Assert.Single(env.Progress.Messages));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceAliasThroughJunction_ContainingDestination_SkippedNested_NothingWritten(bool dryRun)
    {
        // 元 Root\alias は Root (保存先 Root\dest を含む) へのジャンクション。文字列では無関係に見えるが、実体では保存先が元の中。
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        env.Write(Path.Combine(env.Mirror, "old.txt"), "old");
        var alias = Path.Combine(TestDir.New(), "alias");
        Junction.Create(alias, env.Root);
        try
        {
            Assert.False(PathRelation.IsSameOrNested(alias, env.Dest));          // 文字列の判定では見逃す形
            var source = env.Source with { Path = alias };

            var r = await env.Run(Env.Options(dryRun: dryRun), settings: env.Settings(source));

            var s = Assert.Single(r.Sources);
            Assert.Equal(SkipReason.NestedWithDestination, s.Skip);
            Assert.Equal(RunOutcome.SuccessWithWarnings, r.Outcome);
            Assert.Empty(env.Robo.Calls);
            Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
            Assert.False(Directory.Exists(env.DeletedRoot));
            Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains("実体"));
        }
        finally
        {
            Junction.Remove(alias);
        }
    }

    [Theory]
    [InlineData("source")]
    [InlineData("destination")]
    public async Task FinalPathUnresolvable_FailsSource_NotSkip(string which)
    {
        var env = new Env();
        env.SeedHappy();
        var target = which == "source" ? env.Src : env.Dest;
        var calls = 0;
        env.ResolveFinalPath = p =>
        {
            if (string.Equals(p, target, StringComparison.OrdinalIgnoreCase))
            {
                calls++;
                throw new IOException("見に行けませんでした");
            }
            return FinalPath.Resolve(p);
        };

        var r = await env.Run();

        Assert.Equal(1, calls);
        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.None, s.Skip);
        Assert.Equal(RobocopyExitCode.Fatal, s.RobocopyExitCode);
        Assert.Equal(RunOutcome.Failed, r.Outcome);
        Assert.Empty(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
    }

    [Fact]
    public async Task SourceMissing_SkipsBeforeFinalPathCheck()
    {
        var env = new Env();
        env.Fs[env.Src] = DirectoryProbe.Missing;
        var calls = 0;
        env.ResolveFinalPath = _ => { calls++; throw new IOException("呼ばれてはいけない"); };

        var r = await env.Run();

        Assert.Equal(SkipReason.SourceMissing, Assert.Single(r.Sources).Skip);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task MirrorPathInvalidName_SkippedNested()
    {
        var env = new Env();
        var source = env.Source with { DisplayName = "_deleted" };
        var r = await env.Run(settings: env.Settings(source));
        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.NestedWithDestination, s.Skip);
        Assert.Empty(env.Robo.Calls);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Error" && e.Message.Contains("_deleted"));
    }

    [Fact]
    public async Task EmptySourceWithFilledMirror_Skipped_MirrorUntouched()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Mirror, "keep.txt"), "keep");

        var r = await env.Run();

        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.SourceEmpty, s.Skip);
        Assert.Equal(RunOutcome.SuccessWithWarnings, r.Outcome);
        Assert.Empty(env.Robo.Calls);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(env.Mirror, "keep.txt")));
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Message.Contains("Docs"));
    }

    [Theory]
    [InlineData(DirectoryProbe.Missing, SkipReason.SourceMissing)]
    [InlineData(DirectoryProbe.Unreachable, SkipReason.SourceUnreachable)]
    public async Task SourceMissingOrUnreachable_Skipped(DirectoryProbe probe, SkipReason expected)
    {
        var env = new Env();
        env.Fs[env.Src] = probe;
        var r = await env.Run();
        Assert.Equal(expected, Assert.Single(r.Sources).Skip);
        Assert.Empty(env.Robo.Calls);
    }

    [Fact]
    public async Task DisabledSource_NotReported()
    {
        var env = new Env();
        env.SeedHappy();
        var other = Path.Combine(env.Root, "other");
        Directory.CreateDirectory(other);
        var disabled = new SourceSettings(Guid.NewGuid(), other, "Other", false, [], []);

        var r = await env.Run(settings: env.Settings(env.Source, disabled));

        var s = Assert.Single(r.Sources);
        Assert.Equal(env.Source.Id, s.SourceId);
        Assert.Equal(2, env.Robo.Calls.Count);
        Assert.DoesNotContain(env.Robo.Calls, c => c[0] == other);
    }

    // ---- 対象の失敗 (終了コード 16 など) ----------------------------------------------------------

    [Fact]
    public async Task ListLogMissing_SourceFailed_Code16()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        env.Write(Path.Combine(env.Mirror, "old.txt"), "old");
        env.Robo.Results.Enqueue((1, null));

        var r = await env.Run();

        var s = Assert.Single(r.Sources);
        Assert.Equal(RobocopyExitCode.Fatal, s.RobocopyExitCode);
        Assert.Equal(SkipReason.None, s.Skip);
        Assert.Equal(RunOutcome.Failed, r.Outcome);
        Assert.Equal(1, r.ExitCode);
        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.False(Directory.Exists(env.DeletedRoot));
    }

    [Fact]
    public async Task StaleListLogFromEarlierRun_NotReadAsThisRunsLog()
    {
        var env = new Env();
        env.SeedHappy();
        env.Robo.Results.Clear();
        env.Robo.Results.Enqueue((1, null));                                     // 今回は何も書かない
        Directory.CreateDirectory(Path.Combine(env.LogDir, "robocopy"));
        File.WriteAllLines(env.LogPath("Docs", "list"), env.HappyListLog(), System.Text.Encoding.Unicode); // 同名の古いログ

        var r = await env.Run();

        Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
    }

    [Fact]
    public async Task ListLogWithoutSummary_SourceFailed_Code16()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        env.Write(Path.Combine(env.Mirror, "old.txt"), "old");
        env.Robo.Results.Enqueue((1, ["", Extra(Path.Combine(env.Mirror, "old.txt"))]));

        var r = await env.Run();

        Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
    }

    [Fact]
    public async Task ListExitCodeAtLeast8_SourceFailed_WithThatCode()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        env.Write(Path.Combine(env.Mirror, "old.txt"), "old");
        env.Robo.Results.Enqueue((9, ListLog(Extra(Path.Combine(env.Mirror, "old.txt")))));

        var r = await env.Run();

        Assert.Equal(9, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Equal(RunOutcome.Failed, r.Outcome);
        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
    }

    [Fact]
    public async Task UnclassifiedRows_FailSource()
    {
        var env = new Env();
        env.SeedHappy();
        env.Robo.Results.Clear();
        env.Robo.Results.Enqueue((1, ListLog(Extra(Path.Combine(env.Mirror, "old.txt")), NewFile(@"Z:\elsewhere\x.txt"))));

        var r = await env.Run();

        Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.False(Directory.Exists(env.DeletedRoot));
    }

    [Fact]
    public async Task ErrorRows_FailSource()
    {
        var env = new Env();
        env.SeedHappy();
        env.Robo.Results.Clear();
        env.Robo.Results.Enqueue((1, ListLog(
            "2026/10/22 12:00:00 ERROR 53 (0x00000035) Accessing Destination Directory " + env.Mirror + "\\",
            NewFile(Path.Combine(env.Src, "a.txt")))));

        var r = await env.Run();

        Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
    }

    [Fact]
    public async Task DestinationLostAfterList_FailSource()
    {
        var env = new Env();
        env.SeedHappy();
        env.Robo.OnCall = args => { if (env.IsListCall(args)) env.Fs[env.Dest] = DirectoryProbe.Unreachable; };

        var r = await env.Run();

        Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.False(Directory.Exists(env.DeletedRoot));
    }

    [Fact]
    public async Task MirrorVanishedAfterList_FailSource()
    {
        var env = new Env();
        env.SeedHappy();
        env.Robo.OnCall = args => { if (env.IsListCall(args)) env.Fs[env.Mirror] = DirectoryProbe.Missing; };

        var r = await env.Run();

        Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Single(env.Robo.Calls);
        Assert.False(Directory.Exists(env.DeletedRoot));
    }

    [Fact]
    public async Task MirrorUnreachable_FailSource_NotTreatedAsEmpty()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        env.Fs[env.Mirror] = DirectoryProbe.Unreachable;

        var r = await env.Run();

        var s = Assert.Single(r.Sources);
        Assert.Equal(RobocopyExitCode.Fatal, s.RobocopyExitCode);
        Assert.Equal(SkipReason.None, s.Skip);
        Assert.Empty(env.Robo.Calls);
    }

    [Fact]
    public async Task MirrorNotListable_FailSource()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        env.Write(env.Mirror, "a file where the mirror folder should be");
        env.Fs[env.Mirror] = DirectoryProbe.Exists;  // 見えたが列挙できない

        var r = await env.Run();

        Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Empty(env.Robo.Calls);
    }

    [Theory]
    [InlineData("machine")]
    [InlineData("deleted")]
    [InlineData("day")]
    [InlineData("mirror")]
    public async Task ReparsePointInChain_FailSource(string which)
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        var outside = Path.Combine(env.Root, "outside");
        env.Write(Path.Combine(outside, "20200101", "keep.txt"), "keep");
        env.Write(Path.Combine(outside, "_deleted", "20200101", "keep.txt"), "keep");
        env.Write(Path.Combine(outside, "keep.txt"), "keep");
        var link = which switch
        {
            "machine" => env.MachineRoot,
            "deleted" => env.DeletedRoot,
            "day" => Path.Combine(env.DeletedRoot, "20261022"),
            _ => env.Mirror,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Junction.Create(link, outside);
        try
        {
            var r = await env.Run();

            Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
            Assert.Equal(RunOutcome.Failed, r.Outcome);
            Assert.Empty(env.Robo.Calls);
            Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
            Assert.True(File.Exists(Path.Combine(outside, "20200101", "keep.txt"))); // 整理もジャンクションをたどらない
            Assert.True(File.Exists(Path.Combine(outside, "_deleted", "20200101", "keep.txt")));
        }
        finally
        {
            Junction.Remove(link);
        }
    }

    [Fact]
    public async Task ChainUnreadable_FailSource()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        env.GetAttributes = p => string.Equals(p, env.MachineRoot, StringComparison.OrdinalIgnoreCase)
            ? throw new UnauthorizedAccessException(p)
            : File.GetAttributes(p);

        var r = await env.Run();

        Assert.Equal(RobocopyExitCode.Fatal, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Empty(env.Robo.Calls);
    }

    [Fact]
    public async Task StagingFailure_SkipsMirror_AndFailsSource()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "a.txt"), "a");
        env.Write(Path.Combine(env.Mirror, "old.txt"), "old");
        // ghost.txt は複製側に無いので退避に失敗する
        env.Robo.Results.Enqueue((1, ListLog(Extra(Path.Combine(env.Mirror, "ghost.txt")), Extra(Path.Combine(env.Mirror, "old.txt")))));

        var r = await env.Run();

        var s = Assert.Single(r.Sources);
        Assert.Equal(RobocopyExitCode.Fatal, s.RobocopyExitCode);
        Assert.Equal(1, s.StagingFailures);
        Assert.Equal(1, s.StagedExtras);
        Assert.Equal(RunOutcome.Failed, r.Outcome);
        Assert.Single(env.Robo.Calls);                                         // 本番は実行しない
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.DeletedDocs, "old.txt")));
    }

    [Fact]
    public async Task StopFailed_OnCancel_Propagates_NoNextSource_NoPurge()
    {
        var env = new Env();
        env.SeedHappy();
        env.Write(Path.Combine(env.DeletedRoot, "20200101", "Docs", "x.txt"), "x");
        env.Write(Path.Combine(env.LogDir, "app-20200101.log"), "x");
        var src2 = Path.Combine(env.Root, "src2");
        env.Write(Path.Combine(src2, "p.txt"), "p");
        var pics = new SourceSettings(Guid.NewGuid(), src2, "Pics", true, [], []);
        env.Robo.Results.Enqueue((1, ListLog(NewFile(Path.Combine(src2, "p.txt")))));   // 呼ばれてはいけない
        env.Robo.Results.Enqueue((1, SummaryLog(1, 1)));
        using var cts = new CancellationTokenSource();
        // ProcessRobocopyRunner と同じく、取り消された本番の robocopy を止められなかった形
        env.Robo.OnCall = args =>
        {
            if (env.IsListCall(args)) return;
            cts.Cancel();
            throw new RobocopyStopFailedException("止められませんでした", null);
        };

        await Assert.ThrowsAsync<RobocopyStopFailedException>(() => env.Run(settings: env.Settings(env.Source, pics), ct: cts.Token));

        Assert.Equal(2, env.Robo.Calls.Count);                                 // Docs の一覧と本番だけ。Pics は呼ばない
        Assert.DoesNotContain(env.Robo.Calls, c => c[0] == src2);
        Assert.True(Directory.Exists(Path.Combine(env.DeletedRoot, "20200101")));  // 整理しない
        Assert.True(File.Exists(Path.Combine(env.LogDir, "app-20200101.log")));
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Error" && e.Message.Contains("Docs"));
    }

    [Fact]
    public async Task CancelledAfterLastSource_NoPurge_NoReport()
    {
        var env = new Env();
        env.SeedHappy();
        env.Write(Path.Combine(env.DeletedRoot, "20200101", "Docs", "x.txt"), "x");
        env.Write(Path.Combine(env.LogDir, "app-20200101.log"), "x");
        using var cts = new CancellationTokenSource();
        // 最後の対象の本番の最中に取り消された (robocopy 自体は終わって終了コードを返した)
        env.Robo.OnCall = args => { if (!env.IsListCall(args)) cts.Cancel(); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Run(ct: cts.Token));

        Assert.Equal(2, env.Robo.Calls.Count);
        Assert.True(Directory.Exists(Path.Combine(env.DeletedRoot, "20200101")));
        Assert.True(File.Exists(Path.Combine(env.LogDir, "app-20200101.log")));
    }

    [Fact]
    public async Task CancelledAfterList_NoStaging_MirrorNotRun()
    {
        var env = new Env();
        env.SeedHappy();
        using var cts = new CancellationTokenSource();
        env.Robo.OnCall = args => { if (env.IsListCall(args)) cts.Cancel(); };   // 一覧が返った直後に取り消し

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Run(ct: cts.Token));

        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.False(Directory.Exists(env.DeletedRoot));
    }

    [Theory]
    [InlineData(false)] // ログが無い
    [InlineData(true)]  // ログはあるが集計が無い
    public async Task MirrorSummaryMissing_FailsSource_EvenWithSuccessExitCode(bool logWithoutSummary)
    {
        var env = new Env();
        env.SeedHappy();
        env.Robo.Results.Clear();
        env.Robo.Results.Enqueue((3, env.HappyListLog()));
        env.Robo.Results.Enqueue((1, logWithoutSummary ? ["", "  some line"] : null));

        var r = await env.Run();

        var s = Assert.Single(r.Sources);
        Assert.Equal(RobocopyExitCode.Fatal, s.RobocopyExitCode);
        Assert.Null(s.Summary);
        Assert.Equal(RunOutcome.Failed, r.Outcome);
        Assert.Equal(2, env.Robo.Calls.Count);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Error" && e.Message.Contains("本番の集計を確認できません"));
    }

    [Fact]
    public async Task MirrorExitCodeAtLeast8_FailsWithThatCode()
    {
        var env = new Env();
        env.SeedHappy();
        env.Robo.Results.Clear();
        env.Robo.Results.Enqueue((3, env.HappyListLog()));
        env.Robo.Results.Enqueue((8, SummaryLog(1, 1)));

        var r = await env.Run();

        Assert.Equal(8, Assert.Single(r.Sources).RobocopyExitCode);
        Assert.Equal(RunOutcome.Failed, r.Outcome);
    }

    [Fact]
    public async Task Cancelled_Propagates_AndMirrorNotRun()
    {
        var env = new Env();
        env.SeedHappy();
        env.Robo.OnCall = args => { if (env.IsListCall(args)) throw new OperationCanceledException(); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Run());

        Assert.Single(env.Robo.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.False(Directory.Exists(env.DeletedRoot));
    }

    [Fact]
    public async Task AlreadyCancelled_Throws_BeforeAnything()
    {
        var env = new Env();
        env.SeedHappy();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => env.Run(ct: cts.Token));
        Assert.Empty(env.Robo.Calls);
    }

    // ---- 歯止め ----------------------------------------------------------------------------

    static (Env Env, BackupSettings Settings) GuardSetup()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "keep.txt"), "k");
        for (var i = 1; i <= 4; i++) env.Write(Path.Combine(env.Mirror, $"f{i}.txt"), $"v{i}");
        env.Robo.Results.Enqueue((3, ListLog(
            Extra(Path.Combine(env.Mirror, "f1.txt")), Extra(Path.Combine(env.Mirror, "f2.txt")), Extra(Path.Combine(env.Mirror, "f3.txt")),
            NewFile(Path.Combine(env.Src, "keep.txt")))));
        var settings = env.Settings() with { BigChangeGuard = new BigChangeGuardSettings(0.5, 1) };
        return (env, settings);
    }

    [Fact]
    public async Task GuardBlocked_Skipped_NoStaging_NoMirrorRun()
    {
        var (env, settings) = GuardSetup();

        var r = await env.Run(settings: settings);

        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.GuardBlocked, s.Skip);
        Assert.NotNull(s.Guard);
        Assert.True(s.Guard!.Blocked);
        Assert.Equal(3, s.Guard.StagedCount);
        Assert.Equal(4, s.Guard.MirrorFiles);
        Assert.Equal(RunOutcome.SuccessWithWarnings, r.Outcome);
        Assert.Single(env.Robo.Calls);
        Assert.False(Directory.Exists(env.DeletedRoot));
        for (var i = 1; i <= 4; i++) Assert.True(File.Exists(Path.Combine(env.Mirror, $"f{i}.txt")));
    }

    [Fact]
    public async Task GuardOverride_Proceeds()
    {
        var (env, settings) = GuardSetup();
        env.Robo.Results.Enqueue((3, SummaryLog(1, 1)));

        var r = await env.Run(Env.Options(overrideGuard: true), settings: settings);

        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.None, s.Skip);
        Assert.False(s.Guard!.Blocked);
        Assert.Equal(3, s.StagedExtras);
        Assert.Equal(2, env.Robo.Calls.Count);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(env.DeletedDocs, "f1.txt")));
        Assert.False(File.Exists(Path.Combine(env.Mirror, "f1.txt")));
    }

    // ---- 本番 ----------------------------------------------------------------------------

    [Fact]
    public async Task HappyPath_StagesThenMirrors_InThatOrder_AndReportsSummary()
    {
        var env = new Env();
        env.SeedHappy(mirrorFilesCopied: 2);
        bool? stagedWhenMirrorStarted = null;
        env.Robo.OnCall = args =>
        {
            if (!env.IsListCall(args))
                stagedWhenMirrorStarted = File.Exists(Path.Combine(env.DeletedDocs, "old.txt"))
                                          && File.Exists(Path.Combine(env.DeletedDocs, "a.txt"));
        };

        var r = await env.Run();

        var job = new RobocopyJob(env.Src, env.Mirror, [], [], env.LogPath("Docs", "list"));
        Assert.Equal(2, env.Robo.Calls.Count);
        Assert.Equal(RobocopyArgs.ForList(job), env.Robo.Calls[0]);
        Assert.Equal(RobocopyArgs.ForMirror(job with { LogPath = env.LogPath("Docs", "mirror") }), env.Robo.Calls[1]);
        Assert.True(stagedWhenMirrorStarted);                                   // 退避は本番の前に済んでいる
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.DeletedDocs, "old.txt")));
        Assert.Equal("old-a", File.ReadAllText(Path.Combine(env.DeletedDocs, "a.txt")));
        Assert.False(File.Exists(Path.Combine(env.Mirror, "old.txt")));

        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.None, s.Skip);
        Assert.Equal(3, s.RobocopyExitCode);
        Assert.Equal(2, s.Summary!.FilesCopied);
        Assert.Equal(8, s.Summary.BytesCopied);
        Assert.Equal(1, s.StagedExtras);
        Assert.Equal(1, s.StagedOverwrites);
        Assert.Equal(0, s.StagingFailures);
        Assert.False(s.Guard!.Blocked);
        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(NotRunReason.None, r.NotRun);
        Assert.False(r.DryRun);
        Assert.Equal(Start, r.StartedAt);
        Assert.True(r.DestinationFreeBytes >= 0);
        Assert.Equal(new[] { "Docs: 一覧を確認中", "Docs: 退避中 2 件", "Docs: 複製中" }, env.Progress.Messages);
    }

    // ---- 一覧の後の変更 (一覧と本番の間に元が変わり、旧版を退避しないまま本番が上書き・削除した可能性) ----------

    [Theory]
    [InlineData(3, 0, 1)]   // 一覧の新規 + 上書きは 2 件なのに、本番は 3 件コピーした
    [InlineData(2, 1, 1)]   // 一覧の消える 1 件は退避済みなので、本番が消した 1 件は一覧の後に元から消えた分
    [InlineData(4, 3, 5)]   // 両方 (コピーの超過 2 + 削除 3)
    public async Task MirrorDidMoreThanList_SourceWarns_UnstagedChangesCounted(int copied, int extras, int expected)
    {
        var env = new Env();
        env.SeedHappy(mirrorFilesCopied: copied, mirrorFilesExtras: extras);

        var r = await env.Run();

        var s = Assert.Single(r.Sources);
        Assert.Equal(SkipReason.None, s.Skip);
        Assert.Equal(3, s.RobocopyExitCode);
        Assert.Equal(expected, s.UnstagedChanges);
        Assert.Equal(RunOutcome.SuccessWithWarnings, r.Outcome);
        Assert.Equal(0, r.ExitCode);
        Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Warn" && e.Message.Contains("Docs")
                                              && e.Message.Contains($"一覧の後に {expected} 件"));
    }

    [Fact]
    public async Task MirrorMatchesList_NoUnstagedChanges_Success()
    {
        var env = new Env();
        env.SeedHappy(mirrorFilesCopied: 2, mirrorFilesExtras: 0);

        var r = await env.Run();

        Assert.Equal(0, Assert.Single(r.Sources).UnstagedChanges);
        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.DoesNotContain(env.Log.Entries, e => e.Level == "Warn");
    }

    [Fact]
    public async Task MirrorDidLessThanList_NoWarning()
    {
        // 少ないのは旧版を失う方向ではない (失敗は終了コードと FAILED で別に見る)
        var env = new Env();
        env.SeedHappy(mirrorFilesCopied: 1, mirrorFilesExtras: 0);

        var r = await env.Run();

        Assert.Equal(0, Assert.Single(r.Sources).UnstagedChanges);
        Assert.Equal(RunOutcome.Success, r.Outcome);
    }

    [Fact]
    public async Task FirstRun_NoMachineFolderYet_Mirrors()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "new.txt"), "new");
        env.Robo.Results.Enqueue((1, ListLog(NewFile(Path.Combine(env.Src, "new.txt")))));
        env.Robo.Results.Enqueue((1, SummaryLog(1, 3)));

        var r = await env.Run();

        var s = Assert.Single(r.Sources);
        Assert.Equal(1, s.RobocopyExitCode);
        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(2, env.Robo.Calls.Count);
    }

    [Fact]
    public async Task NewMachine_RegisteredInMarker()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "new.txt"), "new");
        env.Robo.Results.Enqueue((1, ListLog(NewFile(Path.Combine(env.Src, "new.txt")))));
        env.Robo.Results.Enqueue((1, SummaryLog(1, 3)));

        var r = await env.Run(Env.Options(machine: "PC-B"));

        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(new[] { "PC-A", "PC-B" }, env.Machines());
        Assert.Equal(Path.Combine(env.Dest, "PC-B", "Docs"), env.Robo.Calls[0][1]);
    }

    [Fact]
    public async Task MachineRegistrationFails_LoggedAndRunContinues()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "new.txt"), "new");
        env.Robo.Results.Enqueue((1, ListLog(NewFile(Path.Combine(env.Src, "new.txt")))));
        env.Robo.Results.Enqueue((1, SummaryLog(1, 3)));
        var marker = DestinationMarker.PathFor(env.Dest);
        File.SetAttributes(marker, FileAttributes.ReadOnly);
        try
        {
            var r = await env.Run(Env.Options(machine: "PC-B"));

            Assert.Equal(RunOutcome.Success, r.Outcome);
            Assert.Equal(2, env.Robo.Calls.Count);
            Assert.Equal(new[] { "PC-A" }, env.Machines());
            Assert.Contains(env.Log.Entries, e => e.Module == "run" && e.Level == "Error" && e.Message.Contains("PC-B"));
        }
        finally
        {
            File.SetAttributes(marker, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task RealRun_PurgesOldDeletedFoldersAndLogs()
    {
        var env = new Env();
        env.SeedHappy();
        env.Write(Path.Combine(env.DeletedRoot, "20200101", "Docs", "x.txt"), "x");
        env.Write(Path.Combine(env.LogDir, "app-20200101.log"), "x");
        env.Write(Path.Combine(env.LogDir, "robocopy", "20200101-000000-Docs-list.log"), "x");

        var r = await env.Run();

        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.False(Directory.Exists(Path.Combine(env.DeletedRoot, "20200101")));
        Assert.False(File.Exists(Path.Combine(env.LogDir, "app-20200101.log")));
        Assert.False(File.Exists(Path.Combine(env.LogDir, "robocopy", "20200101-000000-Docs-list.log")));
        Assert.True(File.Exists(Path.Combine(env.DeletedDocs, "old.txt")));
        Assert.True(File.Exists(env.LogPath("Docs", "mirror")));
    }

    [Fact]
    public async Task DryRun_CallsListOnly_WritesNothing_NotThrottled()
    {
        var env = new Env();
        env.SeedHappy();
        env.Write(Path.Combine(env.DeletedRoot, "20200101", "Docs", "x.txt"), "x");
        env.Write(Path.Combine(env.LogDir, "app-20200101.log"), "x");
        var state = RunState.Empty with { LastSuccess = Start.AddHours(-1) };   // 本番なら間引かれる

        var r = await env.Run(Env.Options(dryRun: true, machine: "PC-A"), state);

        Assert.True(r.DryRun);
        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(NotRunReason.None, r.NotRun);
        var call = Assert.Single(env.Robo.Calls);
        Assert.Equal(RobocopyArgs.ForList(new RobocopyJob(env.Src, env.Mirror, [], [], env.LogPath("Docs", "list"))), call);
        var s = Assert.Single(r.Sources);
        Assert.Equal(0, s.RobocopyExitCode);
        Assert.Equal(3, s.Summary!.FilesCopied);                               // 一覧の集計
        Assert.Equal(1, s.StagedExtras);
        Assert.Equal(1, s.StagedOverwrites);
        Assert.False(s.Guard!.Blocked);
        // 何も書かない: 複製はそのまま、退避なし、整理なし
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.Mirror, "old.txt")));
        Assert.Equal("old-a", File.ReadAllText(Path.Combine(env.Mirror, "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(env.DeletedRoot, "20261022")));
        Assert.True(Directory.Exists(Path.Combine(env.DeletedRoot, "20200101")));
        Assert.True(File.Exists(Path.Combine(env.LogDir, "app-20200101.log")));
        Assert.Equal(new[] { "Docs: 一覧を確認中" }, env.Progress.Messages);
    }

    [Fact]
    public async Task DryRun_DoesNotRegisterMachine()
    {
        var env = new Env();
        env.Write(Path.Combine(env.Src, "new.txt"), "new");
        env.Robo.Results.Enqueue((1, ListLog(NewFile(Path.Combine(env.Src, "new.txt")))));

        var r = await env.Run(Env.Options(dryRun: true, machine: "PC-B"));

        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Single(env.Robo.Calls);
        Assert.Equal(new[] { "PC-A" }, env.Machines());
        Assert.False(Directory.Exists(Path.Combine(env.Dest, "PC-B")));
    }

    [Fact]
    public async Task TodayIsFixedAtStart_EvenIfClockCrossesMidnightDuringRun()
    {
        var env = new Env();
        env.SeedHappy();
        var calls = 0;
        env.Clock = () => Start.AddDays(calls++);   // 呼ぶたびに 1 日進む

        var r = await env.Run();

        Assert.Equal(RunOutcome.Success, r.Outcome);
        Assert.Equal(Start, r.StartedAt);
        Assert.True(calls >= 2);                                               // 開始と終了で少なくとも 2 回は読んでいる
        Assert.Equal(new[] { "20261022" }, Directory.GetDirectories(env.DeletedRoot).Select(Path.GetFileName));
        Assert.Equal("old", File.ReadAllText(Path.Combine(env.DeletedDocs, "old.txt")));
        Assert.Contains("/UNILOG:" + env.LogPath("Docs", "list"), env.Robo.Calls[0]);
        Assert.Contains("/UNILOG:" + env.LogPath("Docs", "mirror"), env.Robo.Calls[1]);
        Assert.Equal(StartDay, DateOnly.FromDateTime(Start.LocalDateTime));
    }
}

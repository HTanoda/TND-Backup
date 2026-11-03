using System.Reflection;
using TNDBackup.Core;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Settings;
using TNDBackup.Core.State;

namespace TNDBackup.App.Services;

/// <summary>設定ファイルの読み込みの結果。</summary>
public enum SettingsLoadOutcome
{
    /// <summary>読めた (ファイルが無くて既定の設定になった場合も含む)。</summary>
    Loaded,

    /// <summary>壊れていて読めない。既定の設定で続け、ファイルは上書きしない。起動時にダイアログで知らせる。</summary>
    Corrupt,

    /// <summary>見に行けない (権限・使用中など)。既定の設定で続け、ファイルは上書きしない。状態画面で知らせる (後の Task)。</summary>
    Unreadable,
}

/// <summary>
/// 画面を出す起動で使う部品を 1 か所で組み立てて保持する (DI コンテナは使わない)。
/// 順序: データの置き場とログ → 初回起動かどうか → 設定 → 状態 → 配色。
/// <para>
/// <b>この段階では何も保存しない</b> (settings.json / state.json を書かない)。設定が壊れていても
/// 既定の設定で続けるだけで、壊れたファイルを既定で上書きしない (利用者が直せる余地を残す)。
/// </para>
/// </summary>
public sealed class AppServices : IDisposable
{
    private const string Module = "app";

    private readonly DailyFileLogger _log;

    private AppServices(AppPaths paths, DailyFileLogger log)
    {
        Paths = paths;
        _log = log;
    }

    public AppPaths Paths { get; }

    public ILogger Log => _log;

    /// <summary>
    /// 同じ日次ログ。書けたファイルを返す TryError が要るところ (画面からの実行で「詳細はログ (…)」に実際に書けたファイルを示す) で使う。
    /// 状態画面の実行は BackupRunner にもこれを渡す (別プロセスと共有して書ける)。
    /// </summary>
    public DailyFileLogger FileLog => _log;

    /// <summary>
    /// settings.json が「無い」と言われた (FileNotFound / DirectoryNotFound) とき true。DirectoryNotFound も「無い」と扱うのは
    /// JsonFile.Read (SettingsStore.Load) と同じ規則 (どちらかだけが初回と言わないように)。
    /// 見に行けなかったとき (権限など) は false (無いとは言えない。状態画面で案内する)。
    /// </summary>
    public bool IsFirstRun { get; private set; }

    public BackupSettings Settings { get; private set; } = BackupSettings.Default;

    public SettingsLoadOutcome SettingsOutcome { get; private set; }

    /// <summary>
    /// 設定画面が保存に成功した設定で置き換える (UI スレッドから。保存そのものは SettingsViewModel が行う)。
    /// 以後の画面がこの値を読む。
    /// </summary>
    public void ReplaceSettings(BackupSettings settings)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public RunState State { get; private set; } = RunState.Empty;

    /// <summary>画面の中の実行・整理の削除・復元を同時に 1 つにする錠 (状態の画面と復元の画面が共有する)。</summary>
    public OperationGate Operations { get; } = new();

    public ThemeService Theme { get; private set; } = new(null);

    public static string Version
    {
        get
        {
            var v = typeof(AppServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return v is null ? "?" : v.Split('+')[0];
        }
    }

    /// <summary>
    /// 既定のデータの置き場 (<see cref="AppPaths.Default"/>) で組み立てる。
    /// 置き場かログを作れなければ例外のまま投げる (ログが無いので、呼び出し側が 1 行の案内だけを出す)。
    /// </summary>
    public static AppServices Create()
    {
        var paths = AppPaths.Default;
        Directory.CreateDirectory(paths.DataRoot);
        Directory.CreateDirectory(paths.LogDir);
        var log = new DailyFileLogger(paths.LogDir);

        var services = new AppServices(paths, log);
        try
        {
            services.Load();
        }
        catch (Exception e)
        {
            // 想定外の失敗。呼び出し側は 1 行の案内しか出さないので、原因はここでログに残してから投げ直す。
            log.Error(Module, "起動の準備 (設定と状態の読み込み) に失敗しました。", e);
            log.Dispose();
            throw;
        }

        return services;
    }

    private void Load()
    {
        _log.Info(Module, $"TND Backup {Version} を起動しました。");

        IsFirstRun = ProbeFirstRun(Paths.SettingsPath);

        try
        {
            Settings = SettingsStore.Load(Paths.SettingsPath);
            SettingsOutcome = SettingsLoadOutcome.Loaded;
        }
        catch (SettingsLoadException e)
        {
            _log.Error(Module, "設定ファイルが壊れているため、既定の設定で続けます (ファイルは上書きしません)。", e);
            Settings = BackupSettings.Default;
            SettingsOutcome = SettingsLoadOutcome.Corrupt;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Error(Module, "設定ファイルを読めないため、既定の設定で続けます (ファイルは上書きしません)。", e);
            Settings = BackupSettings.Default;
            SettingsOutcome = SettingsLoadOutcome.Unreadable;
        }

        try
        {
            State = StateStore.Load(Paths.StatePath);
        }
        catch (Exception e) when (e is StateLoadException or IOException or UnauthorizedAccessException)
        {
            _log.Warn(Module, $"状態ファイルを読めないため、空の状態で続けます: {e.GetType().Name}: {e.Message}");
            State = RunState.Empty;
        }

        Theme = new ThemeService(Settings.Theme);
    }

    /// <summary>
    /// 初回起動か。存在確認の false を「無い」と読まないため、例外の種類で判定する:
    /// FileNotFound と DirectoryNotFound だけが「無い」(JsonFile.Read と同じく DirectoryNotFound も無いと扱う)。
    /// それ以外 (権限・使用中・届かない) は「見に行けなかった」なので初回とは扱わない。
    /// </summary>
    private bool ProbeFirstRun(string settingsPath)
    {
        try
        {
            File.GetAttributes(settingsPath);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e)
        {
            _log.Warn(Module, $"設定ファイルを確かめられませんでした: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    public void Dispose() => _log.Dispose();
}

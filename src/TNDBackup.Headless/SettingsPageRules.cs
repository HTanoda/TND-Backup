using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Scheduling;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;

namespace TNDBackup.Headless;

/// <summary>保存先に選ばれたフォルダーの状態 (<see cref="DestinationInspection"/>) に対して、設定画面がすること。</summary>
public enum DestinationAction
{
    /// <summary>目印がある: 「この保存先を使う」を確かめてから Adopt。</summary>
    ConfirmAdopt,

    /// <summary>空のフォルダー: 確認なしでここに目印を作る (CreateHere)。</summary>
    CreateHere,

    /// <summary>中身がある: 「中に『TND Backup』フォルダーを作って使います」を確かめてから、そのサブフォルダーで同じ判定をやり直す。</summary>
    ConfirmSubfolder,

    /// <summary>見に行けない (無い場合を含む): 案内だけ。</summary>
    RefuseUnreachable,

    /// <summary>フォルダーではない: 案内だけ。</summary>
    RefuseNotAFolder,

    /// <summary>目印が壊れている: 案内だけ (上書きしない)。</summary>
    RefuseMarkerCorrupt,
}

/// <summary>保存先に選ばれたパスを、フォルダーを見に行く前に確かめた結果。</summary>
public enum DestinationPathCheck
{
    Ok,

    /// <summary>設定とログの置き場 (AppPaths.DataRoot) と同じか入れ子 (Core の門も止めるが、画面で先に断る)。</summary>
    OverlapsDataRoot,

    /// <summary>完全なパスでない・比べられない表記。</summary>
    InvalidPath,
}

/// <summary>予約の状態の表示の区分。</summary>
public enum ScheduleDisplay
{
    /// <summary>登録されていて、読み戻した内容が今の設定と一致する。</summary>
    Registered,

    /// <summary>登録されているが、読み戻した内容が今の設定と違う (または読めない形)。</summary>
    RegisteredDiffers,

    NotRegistered,

    /// <summary>スケジューラに問い合わせられなかった (登録の有無は分からない)。</summary>
    Unavailable,
}

/// <summary>
/// 設定画面の判断のうち、画面 (WinUI) に依存しない純粋なもの。画面のプロジェクトはテストから参照できないため、
/// 分岐と文言キーの対応をここに置いて単体テストで固定する。ファイルシステムは見ない。
/// </summary>
public static class SettingsPageRules
{
    /// <summary>除外するフォルダー名の区切り (半角・全角のカンマ、読点、セミコロン、改行)。</summary>
    private static readonly char[] NameSeparators = [',', '，', '、', ';', '；', '\r', '\n'];

    public static DestinationAction ForInspection(DestinationInspection kind) => kind switch
    {
        DestinationInspection.HasMarker => DestinationAction.ConfirmAdopt,
        DestinationInspection.EmptyFolder => DestinationAction.CreateHere,
        DestinationInspection.NonEmptyFolder => DestinationAction.ConfirmSubfolder,
        DestinationInspection.Unreachable => DestinationAction.RefuseUnreachable,
        DestinationInspection.NotAFolder => DestinationAction.RefuseNotAFolder,
        DestinationInspection.MarkerCorrupt => DestinationAction.RefuseMarkerCorrupt,
    };

    /// <summary>保存先の候補が、設定とログの置き場と重ならない完全なパスか。</summary>
    public static DestinationPathCheck CheckDestinationPath(string dataRoot, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return DestinationPathCheck.InvalidPath;
        try
        {
            return PathRelation.IsSameOrNested(dataRoot, path)
                ? DestinationPathCheck.OverlapsDataRoot
                : DestinationPathCheck.Ok;
        }
        catch (ArgumentException)
        {
            return DestinationPathCheck.InvalidPath;
        }
    }

    /// <summary>設定の問題 1 件を画面に出す文の resw キー (Strings/ja/Resources.resw)。</summary>
    public static string ProblemKey(SettingsProblemKind kind) => kind switch
    {
        SettingsProblemKind.NoDestination => "Settings_Problem_NoDestination",
        SettingsProblemKind.NoEnabledSources => "Settings_Problem_NoEnabledSources",
        SettingsProblemKind.InvalidSourcePath => "Settings_Problem_InvalidSourcePath",
        SettingsProblemKind.InvalidDisplayName => "Settings_Problem_InvalidDisplayName",
        SettingsProblemKind.DuplicatePath => "Settings_Problem_DuplicatePath",
        SettingsProblemKind.NestedSources => "Settings_Problem_NestedSources",
        SettingsProblemKind.SourceNestedWithDestination => "Settings_Problem_SourceNestedWithDestination",
        SettingsProblemKind.MissingId => "Settings_Problem_MissingId",
        SettingsProblemKind.DuplicateId => "Settings_Problem_DuplicateId",
        SettingsProblemKind.DuplicateDisplayName => "Settings_Problem_DuplicateDisplayName",
        SettingsProblemKind.DataRootOverlap => "Settings_Problem_DataRootOverlap",
    };

    /// <summary>
    /// 「フォルダーを追加」を断るときの文の resw キー。CanAddPath が返すのは InvalidSourcePath と DuplicatePath だけで、
    /// それ以外は返らない想定だが、来ても空白にならないよう一般の文にする。
    /// </summary>
    public static string AddRefusalKey(SettingsProblemKind reason) => reason switch
    {
        SettingsProblemKind.InvalidSourcePath => "Settings_AddRefused_InvalidPath",
        SettingsProblemKind.DuplicatePath => "Settings_AddRefused_Duplicate",
        SettingsProblemKind.NoDestination => "Settings_AddRefused_Other",
        SettingsProblemKind.NoEnabledSources => "Settings_AddRefused_Other",
        SettingsProblemKind.InvalidDisplayName => "Settings_AddRefused_Other",
        SettingsProblemKind.NestedSources => "Settings_AddRefused_Other",
        SettingsProblemKind.SourceNestedWithDestination => "Settings_AddRefused_Other",
        SettingsProblemKind.MissingId => "Settings_AddRefused_Other",
        SettingsProblemKind.DuplicateId => "Settings_AddRefused_Other",
        SettingsProblemKind.DuplicateDisplayName => "Settings_AddRefused_Other",
        SettingsProblemKind.DataRootOverlap => "Settings_AddRefused_Other",
    };

    /// <summary>実行を止める問題のうち最初の 1 件 (無ければ null = 実行できる)。「予約を登録」の横に理由として出す。</summary>
    public static SettingsProblem? FirstBlocking(IReadOnlyList<SettingsProblem> problems)
        => problems.FirstOrDefault(p => p.Blocking);

    /// <summary>
    /// child が parent の「中」にあるか (同じフォルダーは含めない)。大文字小文字と末尾の区切りを無視する。
    /// 除外するフォルダーは対象の中からだけ選べる。比べられないパスは false。
    /// </summary>
    public static bool IsStrictlyInside(string? parent, string? child)
    {
        if (PathKey(parent) is not { } p || PathKey(child) is not { } c)
            return false;
        return c.Length > p.Length && c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>同じフォルダーを指すか (大文字小文字と末尾の区切りを無視)。比べられないパスは false。</summary>
    public static bool SamePath(string? a, string? b)
        => PathKey(a) is { } x && PathKey(b) is { } y && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 除外するフォルダー名の入力を一覧にする。区切りはカンマ・読点・セミコロン・改行。前後の空白を除き、空は捨て、
    /// 同じ名前 (大文字小文字を区別しない) は最初の 1 つだけ残す。フォルダー名に使えない文字 (\ / : * ? " &lt; &gt; | など)
    /// を含むもの、"." と ".." は <paramref name="invalid"/> に入れて一覧には入れない (ワイルドカードも受け付けない。
    /// 概算サイズと複製の除外が同じ名前の一致で動くようにする)。
    /// </summary>
    public static IReadOnlyList<string> ParseExcludeNames(string? text, out IReadOnlyList<string> invalid)
    {
        var names = new List<string>();
        var bad = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalidChars = Path.GetInvalidFileNameChars();

        foreach (var raw in (text ?? string.Empty).Split(NameSeparators))
        {
            var name = raw.Trim();
            if (name.Length == 0)
                continue;
            if (name is "." or ".." || name.IndexOfAny(invalidChars) >= 0)
            {
                bad.Add(name);
                continue;
            }
            if (seen.Add(name))
                names.Add(name);
        }

        invalid = bad;
        return names;
    }

    /// <summary>除外するフォルダー名の一覧を入力欄に戻す形 (ParseExcludeNames で同じ一覧に戻る)。</summary>
    public static string FormatExcludeNames(IReadOnlyList<string>? names)
        => string.Join(", ", names ?? []);

    /// <summary>
    /// 予約に登録する内容。時刻は settings の HH:mm (InvariantCulture) を分まで使う (秒は 0)。
    /// 読めない時刻は SettingsStore.Clamp と同じ既定 (12:00) にする。
    /// </summary>
    public static TaskDefinition BuildTaskDefinition(string exePath, ScheduleSettings schedule)
    {
        var defaultTime = BackupSettings.Default.Schedule.DailyAt;
        if (!TimeOnly.TryParseExact(schedule.DailyAt, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            at = TimeOnly.ParseExact(defaultTime, "HH:mm", CultureInfo.InvariantCulture);
        return new TaskDefinition(exePath, "--run", new TimeOnly(at.Hour, at.Minute), schedule.RunAtLogon);
    }

    public static ScheduleDisplay DescribeSchedule(ScheduledTaskStatus status, TaskDefinition expected) => status.Kind switch
    {
        TaskStatusKind.Registered => status.Definition == expected ? ScheduleDisplay.Registered : ScheduleDisplay.RegisteredDiffers,
        TaskStatusKind.NotRegistered => ScheduleDisplay.NotRegistered,
        TaskStatusKind.Unavailable => ScheduleDisplay.Unavailable,
    };

    /// <summary>
    /// 「登録されているが内容が違う」の文のキー。登録できる (実行を止める問題が無い) ときは「毎日の予約を登録する」で登録し直すよう
    /// 案内し、登録できないとき (ボタンが無効) は違うことだけを言う (押せないボタンを指さない。押せない理由はボタンの横に出る)。
    /// </summary>
    public static string ScheduleDiffersKey(bool canRegister)
        => canRegister ? "Schedule_Status_Differs" : "Schedule_Status_DiffersBlocked";

    /// <summary>
    /// 壊れていた設定ファイルを、画面からの最初の保存の前に残しておく先 (settings.json と同じフォルダー)。
    /// 日時は InvariantCulture で整形する (和暦の PC 対策)。
    /// </summary>
    public static string BrokenSettingsCopyPath(string settingsPath, DateTime localNow)
    {
        var dir = Path.GetDirectoryName(settingsPath) ?? string.Empty;
        return Path.Combine(dir, $"settings-broken-{localNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.json");
    }

    /// <summary>比べるための鍵 (GetFullPath で正規化し、末尾の区切りを 1 つに揃える)。使えないパスは null。</summary>
    private static string? PathKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return null;
        try
        {
            return Path.GetFullPath(path.Replace('/', '\\')).TrimEnd('\\') + "\\";
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}

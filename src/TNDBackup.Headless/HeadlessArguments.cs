namespace TNDBackup.Headless;

/// <summary>
/// 画面なし実行 (--run / --dry-run) の引数。開発用の TNDBackup.Cli.exe と配布物の TNDBackup.exe が同じ規則で読む。
/// 案内の文 (使い方、歯止めの実行し直し) は起動した exe の名前で組み立てる。
/// </summary>
/// <param name="DryRun">--dry-run (お試し実行)。false なら --run。</param>
/// <param name="Force">--force (間引きを無視)。--run のときだけ。</param>
/// <param name="OverrideGuard">--override-guard (大量の変更の歯止めを外す)。--run のときだけ。</param>
/// <param name="DataRoot">--data-root の値。null なら既定の置き場。</param>
public sealed record HeadlessArguments(bool DryRun, bool Force, bool OverrideGuard, string? DataRoot)
{
    /// <param name="exeName">起動した exe のファイル名 (TNDBackup.exe など)。</param>
    public static string Usage(string exeName) =>
        $"""
        使い方: {exeName} --run [--force] [--override-guard] [--data-root <フォルダー>]
                {exeName} --dry-run [--data-root <フォルダー>]
          --run             バックアップを実行します (前回の成功から間もなければ実行しません)
          --force           間引きを無視して実行します
          --override-guard  大量の変更の歯止めを外して実行します
          --dry-run         お試し実行の結果を表示します (保存先には何も書きません)
          --data-root       設定・状態・ログの置き場 (既定: %LOCALAPPDATA%\TND\TNDBackup)
        終了コード: 0 成功、1 失敗あり、2 実行せず
        """;

    /// <summary>
    /// 引数を読む。読めなければ null (呼び出し側が使い方を出して 2 で終わる)。
    /// --run と --dry-run のどちらか 1 つが必須。--force / --override-guard は --run とだけ組み合わせられる。
    /// 同じ引数の重複と、値の無い --data-root も null。--data-root の直後が "--" で始まるときも値とは見なさない
    /// (「--run --data-root --dry-run」を、.\--dry-run を置き場にした本番実行にしない)。
    /// </summary>
    public static HeadlessArguments? Parse(IReadOnlyList<string> args)
    {
        bool run = false, dryRun = false, force = false, overrideGuard = false;
        string? dataRoot = null;

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--run" when !run:
                    run = true;
                    break;
                case "--dry-run" when !dryRun:
                    dryRun = true;
                    break;
                case "--force" when !force:
                    force = true;
                    break;
                case "--override-guard" when !overrideGuard:
                    overrideGuard = true;
                    break;
                case "--data-root" when dataRoot is null && i + 1 < args.Count && IsValue(args[i + 1]):
                    dataRoot = args[++i];
                    break;
                default:
                    return null;
            }
        }

        if (run == dryRun) return null;
        if (dryRun && (force || overrideGuard)) return null;
        return new HeadlessArguments(dryRun, force, overrideGuard, dataRoot);
    }

    /// <summary>トーストのクリックで Windows が付ける引数の頭 (後ろは通知の識別情報)。</summary>
    public const string NotificationActivatedPrefix = "----AppNotificationActivated:";

    /// <summary>
    /// アプリが閉じているときにトーストがクリックされて起動されたか (配布物の exe は画面を出す)。
    /// 通知のアクティベーターは <c>CLSID\{…}\LocalServer32</c> に <c>"&lt;exe&gt;" ----AppNotificationActivated:</c> として
    /// 登録され、COM が LocalServer32 を起動するときは <c>-Embedding</c> を足すことがある。そのため
    /// 「頭の引数が 1 つ以上あり、ほかはすべて頭の引数か -Embedding / /Embedding (大文字小文字を問わない)」を真とする。
    /// 頭そのものは Windows が付ける綴りどおりに序数比較する。
    /// </summary>
    public static bool IsNotificationLaunch(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var sawPrefix = false;
        foreach (var arg in args)
        {
            if (arg.StartsWith(NotificationActivatedPrefix, StringComparison.Ordinal))
            {
                sawPrefix = true;
            }
            else if (!string.Equals(arg, "-Embedding", StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(arg, "/Embedding", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return sawPrefix;
    }

    static bool IsValue(string arg) => !string.IsNullOrWhiteSpace(arg) && !arg.StartsWith("--", StringComparison.Ordinal);

    /// <summary>
    /// 歯止めで止めた対象を、確かめたうえで実行し直すためのコマンド。歯止めで飛ばした実行も「成功 (警告あり)」で
    /// 最終成功が進むので、--force が無いと直後の再実行は間引かれる。--data-root で起動していたら
    /// その置き場 (完全パス) も付ける。先頭は起動した exe の名前 (開発用の Cli と配布物の exe で打つ名前が違う)。
    /// </summary>
    /// <param name="exeName">起動した exe のファイル名 (TNDBackup.exe など)。</param>
    public static string GuardOverrideCommand(string exeName, string? dataRoot)
        => dataRoot is null
            ? $"{QuoteArg(exeName)} --run --force --override-guard"
            : $"{QuoteArg(exeName)} --run --force --override-guard --data-root {QuoteArg(dataRoot)}";

    /// <summary>空白を含む値を、コマンドラインの 1 つの引数として引用する。</summary>
    internal static string QuoteArg(string value)
    {
        if (!value.Any(char.IsWhiteSpace)) return value;
        // 閉じの " の直前の \ は " を打ち消すので 2 つにする (Windows の引数の分け方。パスに " は含まれない)。
        var trimmed = value.TrimEnd('\\');
        return "\"" + trimmed + new string('\\', (value.Length - trimmed.Length) * 2) + "\"";
    }
}

namespace TNDBackup.Cli;

/// <param name="DryRun">--dry-run (お試し実行)。false なら --run。</param>
/// <param name="Force">--force (間引きを無視)。--run のときだけ。</param>
/// <param name="OverrideGuard">--override-guard (大量の変更の歯止めを外す)。--run のときだけ。</param>
/// <param name="DataRoot">--data-root の値。null なら既定の置き場。</param>
internal sealed record CliArguments(bool DryRun, bool Force, bool OverrideGuard, string? DataRoot)
{
    public const string Usage =
        """
        使い方: TNDBackup.Cli.exe --run [--force] [--override-guard] [--data-root <フォルダー>]
                TNDBackup.Cli.exe --dry-run [--data-root <フォルダー>]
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
    public static CliArguments? Parse(IReadOnlyList<string> args)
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
        return new CliArguments(dryRun, force, overrideGuard, dataRoot);
    }

    static bool IsValue(string arg) => !string.IsNullOrWhiteSpace(arg) && !arg.StartsWith("--", StringComparison.Ordinal);

    /// <summary>
    /// 歯止めで止めた対象を、確かめたうえで実行し直すための引数。歯止めで飛ばした実行も「成功 (警告あり)」で
    /// 最終成功が進むので、--force が無いと直後の再実行は間引かれる。--data-root で起動していたら
    /// その置き場 (完全パス) も付ける。
    /// </summary>
    public static string GuardOverrideCommand(string? dataRoot)
        => dataRoot is null
            ? "--run --force --override-guard"
            : $"--run --force --override-guard --data-root {QuoteArg(dataRoot)}";

    /// <summary>空白を含む値を、コマンドラインの 1 つの引数として引用する。</summary>
    internal static string QuoteArg(string value)
    {
        if (!value.Any(char.IsWhiteSpace)) return value;
        // 閉じの " の直前の \ は " を打ち消すので 2 つにする (Windows の引数の分け方。パスに " は含まれない)。
        var trimmed = value.TrimEnd('\\');
        return "\"" + trimmed + new string('\\', (value.Length - trimmed.Length) * 2) + "\"";
    }
}

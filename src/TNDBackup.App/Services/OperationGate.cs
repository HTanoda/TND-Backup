namespace TNDBackup.App.Services;

/// <summary>画面の中で同時に 1 つしか進めない操作の種類。</summary>
public enum OperationKind
{
    None,

    /// <summary>実行 (今すぐ / お試し / このまま実行)。</summary>
    Run,

    /// <summary>整理の削除 (確認のダイアログから削除の終わりまで)。</summary>
    Cleanup,

    /// <summary>復元 (取り出す / 元の場所に戻す。数え上げ・確認・コピー)。</summary>
    Restore,
}

/// <summary>
/// 画面の中の実行・整理の削除・復元を同時に 1 つにする錠 (アプリに 1 つ。<see cref="AppServices.Operations"/>)。
/// 実行中に「元の場所に戻す」で、robocopy が書き換えている複製を読んで元のファイルを置き換えないため。
/// 予約の実行 (別のプロセス) との排他は、元の場所に戻すときに Core の RunLock で取る (この錠は同じプロセスの中だけ)。
/// UI スレッドからだけ使う (取るのも放すのも同期。押した瞬間に取る)。
/// </summary>
public sealed class OperationGate
{
    /// <summary>いま進んでいる操作 (無ければ None)。</summary>
    public OperationKind Busy { get; private set; }

    /// <summary>Busy が変わった (ボタンの押せる・押せないを合わせ直す)。</summary>
    public event EventHandler? Changed;

    /// <summary>kind を始めてよいか (ほかの操作が進んでいない)。</summary>
    public bool CanEnter(OperationKind kind) => Busy == OperationKind.None || Busy == kind;

    /// <summary>何も進んでいなければ kind を取って true。進んでいれば何もせず false (待たない)。</summary>
    public bool TryEnter(OperationKind kind)
    {
        if (kind == OperationKind.None)
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if (Busy != OperationKind.None)
        {
            return false;
        }

        Busy = kind;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>取った操作を放す (TryEnter が true を返した側が、終わりに 1 回だけ呼ぶ)。</summary>
    public void Exit()
    {
        if (Busy == OperationKind.None)
        {
            return;
        }

        Busy = OperationKind.None;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

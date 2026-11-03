using System.Globalization;
using TNDBackup.Core.Restore;
using TNDBackup.Headless;

namespace TNDBackup.App.ViewModels;

/// <summary>
/// 復元の一覧の 1 行 (表示用の薄い包み)。数万件になるので、作るのは絞り込んだ一覧の分だけで、
/// 列の文字は行が画面に出たとき (x:Bind が読んだとき) に初めて作る。値は変わらないので変更の通知は持たない。
/// </summary>
public sealed class RestoreEntryViewModel(RestoreEntry entry, string currentLabel)
{
    public RestoreEntry Entry { get; } = entry;

    /// <summary>版: 「現在」または利用者のロケールの短い日付。</summary>
    public string VersionText => RestorePageRules.VersionText(Entry.Version, currentLabel, CultureInfo.CurrentCulture);

    public string DisplayName => Entry.DisplayName;

    public string FileName => Entry.FileName;

    public string RelativePath => Entry.RelativePath;

    public string SizeText => Formatters.Size(Entry.Bytes);

    public string ModifiedText => Formatters.DateTime(Entry.Modified);

    /// <summary>読み上げと UI オートメーションの名前 (ListViewItem は既定で項目の ToString を使う)。</summary>
    public override string ToString() => $"{VersionText} {DisplayName}\\{RelativePath}";
}

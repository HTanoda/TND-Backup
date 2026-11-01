namespace TNDBackup.Core.Destination;

/// <summary>
/// 削除の直前に保存先の目印を照合したが、settings の markerId と一致しなかった (無い・別の id・壊れている)。
/// 投げた時点では何も消していない。Result は照合の結果 (Ok にはならない)。
/// </summary>
public sealed class MarkerVerificationException(string destinationPath, MarkerVerification result)
    : Exception($"保存先の目印が一致しないため、削除を行いませんでした ({result}): {destinationPath}")
{
    public string DestinationPath { get; } = destinationPath;

    public MarkerVerification Result { get; } = result;
}

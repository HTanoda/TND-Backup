using TNDBackup.Core.Notifications;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Headless;

namespace TNDBackup.Core.Tests;

/// <summary>トースト通知の見出しと本文 (ToastText)。理由の文は ReportText と同じ文を使う。</summary>
public class ToastTextTests
{
    static readonly DateTimeOffset At = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    static SourceReport Src(string name, SkipReason skip = SkipReason.None)
        => new(Guid.NewGuid(), name, skip, 0, null, 0, 0, null);

    static RunReport Report(NotRunReason notRun = NotRunReason.None, params SourceReport[] sources)
        => new(RunOutcome.SuccessWithWarnings, notRun, At, At, sources, 100, false);

    static Alert AlertOf(AlertKind kind, string[] names, int days = 0, NotRunReason reason = NotRunReason.None)
        => new(kind, reason, names, days);

    static readonly BackupSettings WithDestination = BackupSettings.Default with
    {
        Destination = new DestinationSettings(@"E:\Backup", Guid.NewGuid()),
    };

    [Fact]
    public void Failed_Text()
    {
        var (title, body) = ToastText.For(AlertOf(AlertKind.Failed, ["Documents", "Pictures"]), Report(), WithDestination);

        Assert.Equal("バックアップに失敗しました", title);
        Assert.Equal("Documents、Pictures が失敗しました。アプリを開いて結果を確認してください", body);
    }

    [Fact]
    public void GuardBlocked_Text()
    {
        var (title, body) = ToastText.For(AlertOf(AlertKind.GuardBlocked, ["Documents"]), Report(), WithDestination);

        Assert.Equal("変更が大きすぎるため止めました", title);
        Assert.Equal("Documents の変更が大きすぎます。元フォルダーを確かめてから、状態画面の『このまま実行』で続けてください", body);
    }

    [Fact]
    public void SetupProblem_Text_UsesReportTextNotRunWording()
    {
        var alert = AlertOf(AlertKind.SetupProblem, [], reason: NotRunReason.MarkerMismatch);
        var report = Report(NotRunReason.MarkerMismatch);

        var (title, body) = ToastText.For(alert, report, WithDestination);

        Assert.Equal("バックアップを実行できません", title);
        Assert.Equal("保存先の目印が違います", body);
    }

    [Fact]
    public void SetupProblem_NoDestination_DistinguishesUnsetFromInvalid()
    {
        var alert = AlertOf(AlertKind.SetupProblem, [], reason: NotRunReason.NoDestinationConfigured);
        var report = Report(NotRunReason.NoDestinationConfigured);

        Assert.Equal("保存先が設定されていません", ToastText.For(alert, report, BackupSettings.Default).Body);
        Assert.Equal("保存先の設定が正しくありません", ToastText.For(alert, report, WithDestination).Body);
    }

    [Fact]
    public void DestinationMissing_Text()
    {
        var (title, body) = ToastText.For(AlertOf(AlertKind.DestinationMissing, [], days: 3), Report(NotRunReason.DestinationUnreachable), WithDestination);

        Assert.Equal("保存先が見つかりません", title);
        Assert.Equal("3 日間、保存先に届いていません。外付けドライブや NAS の接続を確かめてください", body);
    }

    [Fact]
    public void SourcesSkipped_Text_UsesSkipReasonFromReport()
    {
        var report = Report(sources: [Src("Documents", SkipReason.SourceMissing), Src("Pictures")]);

        var (title, body) = ToastText.For(AlertOf(AlertKind.SourcesSkipped, ["Documents"], days: 3), report, WithDestination);

        Assert.Equal("バックアップされていない対象があります", title);
        Assert.Equal("Documents は 3 回続けてバックアップされていません (元フォルダーがありません)", body);
    }

    [Fact]
    public void SourcesSkipped_Text_ListsEachDistinctReasonOnce()
    {
        var report = Report(sources:
        [
            Src("Documents", SkipReason.SourceMissing),
            Src("Pictures", SkipReason.SourceMissing),
            Src("Music", SkipReason.SourceUnreachable),
        ]);

        var (_, body) = ToastText.For(AlertOf(AlertKind.SourcesSkipped, ["Documents", "Pictures", "Music"], days: 4), report, WithDestination);

        Assert.Equal("Documents、Pictures、Music は 4 回続けてバックアップされていません (元フォルダーがありません、元フォルダーを見に行けません)", body);
    }
}

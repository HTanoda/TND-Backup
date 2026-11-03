using TNDBackup.Headless;

namespace TNDBackup.Core.Tests;

public class HeadlessArgumentsTests
{
    private const string Prefix = "----AppNotificationActivated:";

    // トーストのクリックで COM がアクティベーター (LocalServer32 の "<exe> ----AppNotificationActivated:") を起動するときは
    // -Embedding が足されることがある。それ以外の引数が混ざれば通知からの起動とは見なさない。
    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { Prefix }, true)]
    [InlineData(new[] { Prefix + "action=open" }, true)]
    [InlineData(new[] { Prefix, "-Embedding" }, true)]
    [InlineData(new[] { Prefix, "/embedding" }, true)]
    [InlineData(new[] { "-Embedding", Prefix }, true)]
    [InlineData(new[] { Prefix, "--bogus" }, false)]
    [InlineData(new[] { Prefix, "--run" }, false)]
    [InlineData(new[] { "-Embedding" }, false)]
    [InlineData(new[] { "----appnotificationactivated:" }, false)]
    public void IsNotificationLaunch(string[] args, bool expected)
        => Assert.Equal(expected, HeadlessArguments.IsNotificationLaunch(args));
}

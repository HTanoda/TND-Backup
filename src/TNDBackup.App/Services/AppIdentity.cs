namespace TNDBackup.App.Services;

/// <summary>
/// アプリを見分ける GUID の唯一の置き場 (<see cref="SingleInstance"/> と <see cref="HeadlessLock"/> の名前付きオブジェクトが使う)。
/// インストーラー (<c>installer\setup.iss</c>) の <c>AppId</c> に採用済み。インストーラーの <c>AppMutex</c> もこの GUID で
/// 2 つの錠の名前を書いているので、以後変えない (変えると既存のインストールが孤立し、実行中の上書きも止められなくなる)。
/// </summary>
internal static class AppIdentity
{
    public const string Guid = "2455A3C7-AF68-42B1-92B5-1786BEB6AD21";
}

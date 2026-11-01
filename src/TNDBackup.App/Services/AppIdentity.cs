namespace TNDBackup.App.Services;

/// <summary>
/// アプリを見分ける GUID の唯一の置き場 (<see cref="SingleInstance"/> と <see cref="HeadlessLock"/> の名前付きオブジェクトが使う)。
/// Task 15 でインストーラーの <c>AppId</c> に採用する (インストーラーの <c>AppMutex</c> と名前をそろえるため、以後変えない)。
/// </summary>
internal static class AppIdentity
{
    public const string Guid = "2455A3C7-AF68-42B1-92B5-1786BEB6AD21";
}

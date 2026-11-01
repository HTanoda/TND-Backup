# Microsoft.WindowsAppRuntime.Insights.Resource.dll

- 出所: NuGet `microsoft.windowsappsdk.runtime` 2.5.1 の `tools\MSIX\win10-x64\Microsoft.WindowsAppRuntime.2.msix` (zip として展開) 直下にあるもの。作者の別プロジェクト (TND Shuttle) で同じ手順で抽出したファイルを、そのまま写した。
- 版: FileVersion 2.5.1.0 / Microsoft Corporation (SHA-256: `FD3B03BE01FCEC958CFABADCA9E1A301B4D15392DFB9B7C56A9907051D9A30BE`)。写したあと `Get-FileHash` で一致を確認済み。
- 理由: Windows App SDK 2.5.1 の self-contained・Unpackaged 構成では、この DLL が出力フォルダーに入らず、`AppNotificationManager.Register()` が 0x8007007E で失敗する (microsoft/WindowsAppSDK #6071 / #6774)。トースト通知 (画面なしの実行からの送信と、画面を出す起動での登録) がこれに依存する。
- 同梱方法: `TNDBackup.App.csproj` の `None Include` + `Link` で exe と同じフォルダーにコピーする (`CopyToOutputDirectory=PreserveNewest`)。publish の出力にも同じ場所に入る。
- 外す条件: SDK がこの版情報リソースの同梱漏れを直した版に上がったら、この DLL と csproj の該当エントリを消す。SDK の版を上げるときは、先にこの DLL も同じ版へ差し替えてから (または不要になったことを確かめてから) トーストの動作を確認すること。

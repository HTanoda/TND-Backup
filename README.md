# TND Backup

Windows のファイル履歴の置き換えを目指す、robocopy ベースのバックアップツール。元フォルダーを保存先へミラー複製し、上書き・削除される前の旧版を保存先の `<保存先>\<PC名>\_deleted\<yyyyMMdd>\<表示名>` に退避します。

## 状態

開発中 (計画 1/2 完了)。Core ライブラリと画面なしのコマンドライン (`--run` / `--dry-run`) までができています。画面 (WinUI 3)、タスク スケジューラへの登録、通知、インストーラーはこれからです。まだ配布物はありません。

## ビルドとテスト

必要なもの: Windows (x64)、.NET 10 SDK。

```
dotnet build TNDBackup.sln -c Debug
dotnet test tests/TNDBackup.Core.Tests -c Debug
```

統合テストは Windows 標準の `robocopy.exe` を実際に使います (`--filter "Category=Integration"` で絞れます)。

コマンドラインの動作確認 (保存先が未設定のデータ置き場なら「実行しませんでした」で終了コード 2):

```
dotnet run --project src/TNDBackup.Cli -- --dry-run --data-root %TEMP%\tndb-manual
```

## 制限事項

- 保存先での、属性の確認から旧版の移動までの間にジャンクションが差し替えられる競合 (TOCTOU) は、脅威モデルの外としています。保存先は利用者自身のものという前提です。
- データ重複除去や OneDrive のプレースホルダーのファイルにも `FileAttributes.ReparsePoint` が付くため、そのような保存先では旧版が退避されず、その対象のミラー複製は失敗として止まります。判定を `LinkTarget` に絞り込むことを計画 2 で検討します。
- 変更の一覧 (robocopy の `/L`) を取ってから本番の複製を始めるまでの短い時間に元のファイルが変更・削除されると、そのファイルの旧版は退避されずに上書き・削除されることがあります。本番の集計が一覧より多くコピー・削除したときはこれを検知し、その対象を警告 (「一覧の後に N 件が変更され、旧版を退避できなかった可能性があります」) にします。
- 実行の排他 (同じ保存先への多重起動の防止) は同じ Windows のログオン セッションの中だけで効きます。同じ共有を別の綴り (割り当てたドライブ文字と UNC など) で指した実行どうしも排他になりません。

## 開発者向け

設計書は `docs/superpowers/specs/`、実装計画は `docs/superpowers/plans/`、引き継ぎは `docs/HANDOFF.md` にあります。

## ライセンス

MIT。`LICENSE` を参照してください。Copyright (c) 2026 HIROKI TANODA (TND)

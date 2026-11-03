<#
    build.ps1

    TND Backup の配布物一式をビルドする:
      0. Directory.Build.props の <Version> を読み取る
      1. dotnet publish (Release, win-x64, self-contained) を dist\publish に出力し、
         配布に要るファイルがあること・開発用の TNDBackup.Cli.exe が無いことを確かめる
      2. ISCC (Inno Setup 7) に /DMyAppVersion で版数を渡してインストーラーを dist に出力
      3. 生成された dist\TNDBackup-Setup-<version>.exe の存在とサイズを確認

    バージョンは Directory.Build.props を唯一の正とする (setup.iss には埋め込まない)。
    開発機でのみ使う (dotnet SDK と Inno Setup 7 が要る)。利用者の PC では実行しない。
    実行: powershell -File installer\build.ps1

    構成 (Release) とランタイム (win-x64) は定数で、引数では変えられない。
    setup.iss は publish 出力を本番の名前 (TNDBackup-Setup-<version>.exe) で包むので、
    Debug をここから作れると、開発用の出力が本番の名前で配布されうる。
#>

[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"

# 配布物は必ずこの組み合わせで作る (引数では変えられない)。
$Configuration = "Release"
$RuntimeIdentifier = "win-x64"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$AppProject = Join-Path $RepoRoot "src\TNDBackup.App"
$PublishDir = Join-Path $RepoRoot "dist\publish"
$DistDir = Join-Path $RepoRoot "dist"
$IsccPath = "C:\Program Files\Inno Setup 7\ISCC.exe"
$SetupIss = Join-Path $PSScriptRoot "setup.iss"
$BuildPropsPath = Join-Path $RepoRoot "Directory.Build.props"

Write-Host "=== 0/3: Directory.Build.props からバージョンを読み取り ===" -ForegroundColor Cyan
if (-not (Test-Path $BuildPropsPath)) {
    throw "Directory.Build.props が見つかりません: $BuildPropsPath (バージョンの取得元が無いため中止します)。"
}

[xml]$buildProps = Get-Content -Raw -Encoding UTF8 $BuildPropsPath
$versionNode = $buildProps.Project.PropertyGroup.Version
$AppVersion = if ($versionNode -is [System.Array]) { $versionNode | Where-Object { $_ } | Select-Object -First 1 } else { $versionNode }

if ([string]::IsNullOrWhiteSpace($AppVersion)) {
    throw "Directory.Build.props に <Version> が見つかりません ($BuildPropsPath)。インストーラーのバージョンを決められないため中止します。"
}

Write-Host "バージョン: $AppVersion (Directory.Build.props より)" -ForegroundColor Green

Write-Host "=== 1/3: dotnet publish ($Configuration, $RuntimeIdentifier, self-contained) ===" -ForegroundColor Cyan
if (Test-Path $PublishDir) {
    Remove-Item -Recurse -Force $PublishDir
}

# PublishTrimmed は使わない (有効にしないこと): 予約の登録はタスク スケジューラの COM (Schedule.Service) を
# dynamic で呼んでおり、trimming は dynamic の呼び出し先を静的に辿れないため、実行時に壊れる。
# Platform=x64 はソリューションの構成 (Platforms=x64) と WinUI 3 のビルドに合わせて明示する。
dotnet publish $AppProject `
    -c $Configuration `
    -r $RuntimeIdentifier `
    --self-contained `
    -p:Platform=x64 `
    -o $PublishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish が失敗しました (終了コード $LASTEXITCODE)。"
}

# 配布に要るファイル。どれかが無ければインストーラーを作らない。
#   TNDBackup.exe  : 配布する唯一の実行ファイル (画面と予約の --run を兼ねる)
#   TNDBackup.pri  : 画面の文字列リソース。無いと画面に文字列の代わりにキー名が出る
#   Assets\app.ico : ウインドウとショートカットのアイコン (setup.iss の [Icons] が参照する)
# (Microsoft.WindowsAppRuntime.Insights.Resource.dll は Windows App SDK 2.5.1 以前の同梱漏れの回避として
#  要求していたが、2.6.4 では無くてもトースト通知の登録が成功することを確かめたので外した。TNDBackup.App.csproj のコメント参照)
# self-contained の印 (publish の出力が self-contained でなくなったことを検出する。
# そうなると利用者の PC に .NET や Windows App SDK のランタイムが要り、オフラインの PC で起動できない):
#   coreclr.dll                     : .NET ランタイム本体。実際の publish が framework-dependent になったことを検出する。
#                                     .NET の self-contained は上の dotnet publish の --self-contained と csproj の
#                                     SelfContained=true の二重の指定なので、片方が外れただけではこの印は反応しない
#                                     (2026-11-02 に確認: --self-contained を外した publish では csproj の指定で入る。
#                                     --no-self-contained の publish では入らない)
#   Microsoft.UI.Xaml.dll           : WinUI 3。csproj の WindowsAppSDKSelfContained が外れたことを検出する
#   Microsoft.WindowsAppRuntime.dll : Windows App SDK のランタイム (同上)
#   (2026-11-02 に確認: -p:WindowsAppSDKSelfContained=false の publish では Microsoft.UI.Xaml.dll と
#    Microsoft.WindowsAppRuntime.dll が出力に入らない。coreclr.dll と Microsoft.WindowsAppRuntime.Bootstrap.dll は
#    入るので、Bootstrap.dll は印にしない)
$RequiredFiles = @(
    "TNDBackup.exe",
    "TNDBackup.pri",
    "Assets\app.ico",
    "coreclr.dll",
    "Microsoft.UI.Xaml.dll",
    "Microsoft.WindowsAppRuntime.dll"
)
foreach ($relative in $RequiredFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $PublishDir $relative) -PathType Leaf)) {
        throw "publish 出力に $relative が見つかりません: $PublishDir (インストーラーを作らずに中止します)。"
    }
}

# 開発用の入口 (TNDBackup.Cli.exe) は配布物に入れない (設計書 §12: 配布する実行ファイルは TNDBackup.exe 1 本)。
$StrayCli = Get-ChildItem -LiteralPath $PublishDir -Recurse -File -Filter "TNDBackup.Cli*"
if ($StrayCli) {
    throw "publish 出力に開発用の TNDBackup.Cli が入っています: $($StrayCli.FullName -join ', ') (インストーラーを作らずに中止します)。"
}

Write-Host "publish 完了: $PublishDir (必要なファイル $($RequiredFiles.Count) 個を確認、TNDBackup.Cli なし)" -ForegroundColor Green

Write-Host "=== 2/3: ISCC でインストーラーをビルド ===" -ForegroundColor Cyan
if (-not (Test-Path $IsccPath)) {
    throw "ISCC.exe が見つかりません: $IsccPath (Inno Setup 7 が未インストールの可能性)。"
}

& $IsccPath "/DMyAppVersion=$AppVersion" $SetupIss
if ($LASTEXITCODE -ne 0) {
    throw "ISCC のビルドが失敗しました (終了コード $LASTEXITCODE)。"
}

Write-Host "=== 3/3: 生成物の確認 ===" -ForegroundColor Cyan
$ExpectedExe = Join-Path $DistDir "TNDBackup-Setup-$AppVersion.exe"
if (-not (Test-Path $ExpectedExe)) {
    throw "期待するインストーラーが見つかりません: $ExpectedExe (バージョン不一致、または ISCC の OutputBaseFilename 設定を確認してください)。"
}

$exeSizeBytes = (Get-Item $ExpectedExe).Length
$exeSizeMb = [Math]::Round($exeSizeBytes / 1MB, 1)
Write-Host "インストーラーのビルドが完了しました: $ExpectedExe ($exeSizeBytes bytes, ${exeSizeMb} MB)" -ForegroundColor Green

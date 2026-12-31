更新日時: 2026-12-31 17:26 JST

# ctrader-automate-api-diff

ローカルの cTrader Automate API と、NuGet で配布される API を比べるための個人用ツールである。

`cAlgo.API.dll` と `cAlgo.API.xml` を読み、API の一覧と、DLL と XML ドキュメントの食い違いを Markdown に出力する。

## 処理の流れ

1. 実行ファイルの場所から上へたどり、`appsettings.json` と `CTraderAutomateApiDiff.csproj` があるフォルダーをツールのフォルダーとする。
2. `appsettings.json` を読み、`appsettings.local.json` があれば上書きする。
3. `LocalSourceDir` のファイルを `local/` に取り込む。
4. NuGet.org に `cTrader.Automate` の最新の安定版の番号を問い合わせる。取得済みの版と違うときだけパッケージを取得し、`lib/net6.0` のファイルを `nuget/` に置く。
5. 対象ごとに API の一覧と不一致レポートを `out/` に出力する。
6. 取得元、バージョン、ハッシュ、レポートの指紋を `out/artifact-manifest.json` に記録する。

ファイルは SHA256 が変わったときだけ書き換える。DLL、XML、ツール自身のどれも前回と同じなら、レポートの作成を省く（`STATUS: up to date` と表示する）。

NuGet.org に接続できないときは、取得済みのファイルがあれば警告を出して続行する。取得済みのファイルがなければ失敗する。

## 必要なもの

- .NET 10 SDK。実行時にも、.NET の標準 DLL を型の解決に使う。
- NuGet.org への接続（更新を確認するとき）
- ローカルの `cAlgo.API.dll` と `cAlgo.API.xml`
- C++ ビルドツール（Native AOT で発行するときだけ）

.NET の標準 DLL は、`DOTNET_ROOT`、`C:\Program Files\dotnet` の順に探す。

## 使い方

### そのまま実行する

C++ ビルドツールがなくても使える。

```powershell
dotnet run --project CTraderAutomateApiDiff.csproj
```

オプションは `--` の後に書く。

```powershell
dotnet run --project CTraderAutomateApiDiff.csproj -- --skip-update
```

### Native AOT で発行して実行する

起動直後のコンパイルがなくなるため、速く動く。

```powershell
dotnet publish CTraderAutomateApiDiff.csproj -c Release -r win-x64 -o artifacts/aot
artifacts\aot\CTraderAutomateApiDiff.exe
```

発行時には、解析用ライブラリの内部から IL2026 と IL3001 の警告が出る。ライブラリを更新したときは、`dotnet run` の出力と同じかを確かめる。

実行ファイルは、このフォルダーの中に置いたまま使う。外へ移すと、設定と出力先を見つけられない。

### オプション

| オプション | 動作 |
|---|---|
| `--skip-update` | 更新を確認せず、`local/` と `nuget/` にあるファイルを使う |
| `--force` | 変更がなくても、レポートを作り直す |
| `--help` | 使い方を表示する |

## C++ ビルドツールの準備

Native AOT の発行には、MSVC のリンカーと Windows SDK が必要である。Visual Studio 本体は不要で、Build Tools for Visual Studio 2022 に次の 2 つを入れれば足りる。

- MSVC v143 - VS 2022 C++ x64/x86 build tools
- Windows 11 SDK

```powershell
winget install --id Microsoft.VisualStudio.2022.BuildTools --exact --override "--passive --wait --norestart --add Microsoft.VisualStudio.Component.VC.Tools.x86.x64 --add Microsoft.VisualStudio.Component.Windows11SDK.26100"
```

## 出力

```text
out/api_LocalDocuments-net40.md
out/api_NuGet-net6.0.md
out/doc_mismatch_LocalDocuments-net40.md
out/doc_mismatch_NuGet-net6.0.md
out/artifact-manifest.json
out/HOW_TO_DIFF.txt
```

- `api_*.md`: 公開 API の一覧。enum や定数の値、引数の既定値、`override` の区別も含む。
- `doc_mismatch_*.md`: DLL と XML ドキュメントの片方にしかない項目
- `artifact-manifest.json`: 取得元とハッシュの記録。PC 固有の絶対パスは含めない。

2 つの一覧は、次のように比べる。

```powershell
git diff --no-index out/api_LocalDocuments-net40.md out/api_NuGet-net6.0.md
```

## 設定

`appsettings.json` の `ApiDiff` に書く。相対パスは、すべてツールのフォルダーを基準にする。

| 項目 | 内容 |
|---|---|
| `OutputDir` | 出力先 |
| `ArtifactUpdate:LocalSourceDir` | ローカルの API ファイルがあるフォルダー。既定は `../../../API` |
| `Targets` | 比較する対象の名前（`Name`）、DLL（`DllPath`）、XML（`XmlPath`） |

PC ごとに変えたい設定は、`appsettings.local.json` に書く。このファイルは Git の対象外である。

```json
{
  "ApiDiff": {
    "ArtifactUpdate": {
      "LocalSourceDir": "relative/path/to/API"
    }
  }
}
```

対象の名前に `net40` とあるのは、ローカルの DLL が .NET Framework 4.0 向けのためである。

## 公開時の注意

このリポジトリにはツールのソースだけを置く。次のものはコミットしない。

- `local/`、`nuget/`、`out/`、`bin/`、`obj/`、`artifacts/`
- `.nupkg`、`.snupkg`
- `appsettings.local.json`

`cAlgo.API.dll`、`cAlgo.API.xml`、NuGet パッケージの中身、生成した Markdown には、Spotware の成果物やドキュメントが含まれることがある。ライセンスで再配布が認められていない限り、手元だけに置く。

## ビルドの確認

```powershell
dotnet build CTraderAutomateApiDiff.csproj --nologo
```

警告とエラーが 0 件であることを確かめる。

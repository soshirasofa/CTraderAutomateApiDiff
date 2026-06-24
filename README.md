# ctrader-automate-api-diff

Personal utility for comparing the local cTrader Automate API reference against the NuGet-distributed API reference.

The tool reads `cAlgo.API.dll` and `cAlgo.API.xml`, generates Markdown API indexes, and reports mismatches between reflected API members and XML documentation entries.

## What It Does

When executed, the tool performs these steps:

1. Locates the tool root from the compiled application path.
2. Loads `appsettings.json` and optional `appsettings.local.json`.
3. Updates local API artifacts from `ArtifactUpdate:LocalSourceDir` when hashes differ.
4. Restores/builds `NuGetProbe` to resolve the latest stable `cTrader.Automate` package.
5. Updates NuGet API artifacts from `lib/net6.0` when hashes differ.
6. Writes API index Markdown files and XML mismatch reports to `out/`.
7. Writes `out/artifact-manifest.json` with package version, target framework, hashes, sizes, and update status.

## Requirements

- .NET SDK capable of building the tool project.
- Network access to restore `cTrader.Automate` from NuGet.
- Local `cAlgo.API.dll` and `cAlgo.API.xml` files.

By default, local API files are expected at:

```text
../../../API/cAlgo.API.dll
../../../API/cAlgo.API.xml
```

The path is relative to this tool directory.

## Usage

From this directory:

```powershell
dotnet run --project CTraderAutomateApiDiff.csproj
```

From a parent workspace directory:

```powershell
dotnet run --project Sources/Tools/ApiDiff/CTraderAutomateApiDiff.csproj
```

All configured relative paths are resolved from the tool directory, not from the current shell directory.

## Outputs

Generated files are written to `out/`:

```text
out/api_LocalDocuments-net40.md
out/api_NuGet-net6.0.md
out/doc_mismatch_LocalDocuments-net40.md
out/doc_mismatch_NuGet-net6.0.md
out/artifact-manifest.json
out/HOW_TO_DIFF.txt
```

`artifact-manifest.json` intentionally stores relative destination paths and sanitized source labels. It should not contain machine-specific absolute paths.

## Artifact Sources

### LocalDocuments-net40

Uses the local `cAlgo.API.dll` and `cAlgo.API.xml` from:

```json
{
  "ApiDiff": {
    "ArtifactUpdate": {
      "LocalSourceDir": "../../../API"
    }
  }
}
```

The output name includes `net40` because the currently observed local DLL targets .NET Framework 4.0.

### NuGet-net6.0

Uses the latest stable `cTrader.Automate` package resolved by `NuGetProbe`.

The compared files are:

```text
lib/net6.0/cAlgo.API.dll
lib/net6.0/cAlgo.API.xml
```

`cTrader.Automate.SourceGenerators` is not used by this tool because it does not provide the compared `cAlgo.API.dll` / `cAlgo.API.xml` artifacts.

## Updating Behavior

Artifacts are copied into `local/` and `nuget/` only when SHA256 hashes differ.

If the source and destination hashes are identical, the file is treated as `current` and is not overwritten. This avoids unnecessary timestamp-only changes.

## Local Overrides

Committed configuration should remain portable. If your local API directory is different, create `appsettings.local.json` next to `appsettings.json`:

```json
{
  "ApiDiff": {
    "ArtifactUpdate": {
      "LocalSourceDir": "relative/path/to/API"
    }
  }
}
```

`appsettings.local.json` is ignored by Git and may contain machine-specific paths.

## GitHub / Redistribution Notes

This repository is intended to store the tool source, not copied API artifacts or generated documentation.

Do not commit:

- `local/`
- `nuget/`
- `out/`
- `bin/`
- `obj/`
- `.nupkg` / `.snupkg`
- `appsettings.local.json`

`cAlgo.API.dll`, `cAlgo.API.xml`, NuGet package contents, and generated Markdown may contain Spotware/cTrader artifacts or documentation. Keep them local unless the relevant license terms explicitly permit redistribution.

## Build Check

```powershell
dotnet build CTraderAutomateApiDiff.csproj --nologo
```

Expected result:

```text
0 Warning(s)
0 Error(s)
```

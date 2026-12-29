# Flora CLI — Feature Plan

Agreed plan. Implementation has not started. This document describes the intended command-line interface for headless Flora workflows: game profiles, asset extraction (skeletal meshes, textures, audio), blueprint extraction (pseudo C++ and clipboard T3D), and pack building.

The CLI is a separate console application (`Flora.Cli`, executable name `flora`). It never reads or writes the GUI's `AppSettings.json` / `AppSettings_Debug.json`, and it does not launch WPF.

---

## 1. Design principles

- **Automation first:** predictable exit codes, stable output paths, machine-readable summaries, no interactive prompts.
- **Profiles by filename:** `--profile PAYDAY3` means `<profiles-dir>/PAYDAY3.json` (case-insensitive). No profile index/manifest.
- **Lean, hand-editable profiles:** only the settings the CLI needs; relative paths resolve against the profile JSON's directory.
- **Explicit overrides:** command-line flags override profile values (`--output`, `--game-dir`, `--usmap`, ...).
- **No GUI state:** CLI behavior must not depend on saved Flora UI settings.
- **Reuse existing engines:** CUE4Parse for assets/blueprints, UAssetAPI fallback for pseudo C++, `FModel.BlueprintGraph` for T3D, and Flora's existing pack builder.

---

## 2. Command overview

```text
flora [global options] <command> [command options]

Profiles
  flora profile list
  flora profile show <NAME>
  flora profile validate <NAME> [--deep]

Asset extraction (requires --profile)
  flora --profile <NAME> extract mesh    <source>... --output <dir> [options]
  flora --profile <NAME> extract texture <source>... --output <dir> [options]
  flora --profile <NAME> extract audio   <source>... --output <dir> [options]

Blueprints (requires --profile)
  flora --profile <NAME> blueprint pseudo <source>... [options]
  flora --profile <NAME> blueprint t3d    <source>... [--output <path>]

Packing (does not require a profile)
  flora pack build <project.florapack> [--output <pak>]
```

### Global options

| Option | Meaning |
| --- | --- |
| `-p, --profile <NAME>` | Profile name; loads `<profiles-dir>/<NAME>.json` case-insensitively. |
| `--profiles-dir <DIR>` | Override the profiles directory. |
| `-o, --output <PATH>` | Output file or directory (meaning depends on command). |
| `--json` | Emit a machine-readable result summary on stdout. |
| `--cache-dir <DIR>` | Cache/staging directory for mapping conversions and UAssetAPI temp files. |
| `-q, --quiet` | Suppress progress output. |
| `-v, --verbose` | Verbose diagnostics. |

Profile-backed settings can be overridden for one run without editing the profile:

```text
--game-dir <DIR>
--ue-version <EGame>
--texture-platform <ETexturePlatform>
--usmap <FILE>
--jmap <FILE>
```

`--profile` and `--profiles-dir` are global options and may appear before or after the subcommand.

### Stream and exit-code contract

- **stdout** is reserved for the requested payload or `--json` summary. Blueprint text defaults to stdout for one input.
- **stderr** carries progress, warnings, and errors, so piping stdout is safe.
- Logs/progress are plain text; colors only when attached to a terminal.

Exit codes:

| Code | Meaning |
| --- | --- |
| `0` | Success; everything requested was produced. |
| `1` | Unexpected/runtime failure. |
| `2` | Invalid command line, missing/invalid profile, or configuration error. |
| `3` | Partial failure; some matched assets/graphs failed or were skipped. |
| `4` | Nothing matched the requested selector. |

Batches continue after per-asset failures by default and report them in the summary (`--fail-fast` stops at the first failure).

---

## 3. Profiles

### 3.1 Resolution

Lookup order for the profiles directory:

1. `--profiles-dir <DIR>`
2. `FLORA_PROFILES` environment variable (if non-empty)
3. `%USERPROFILE%\.tarek\Flora\profiles` (`Environment.SpecialFolder.UserProfile`)

Given `--profile PAYDAY3`, the CLI looks for a file whose name matches `PAYDAY3.json` case-insensitively. If multiple files differ only by case, that is an error listing the matches. Profile names containing directory separators are rejected.

### 3.2 File layout

```json
{
  "gameDirectory": "D:/Games/PAYDAY3/PAYDAY3/Content",
  "ueVersion": "GAME_UE4_27",
  "texturePlatform": "DesktopMobile",
  "usmap": "../mappings/PAYDAY3.usmap",
  "jmap": "../mappings/PAYDAY3.jmap",
  "aesKeys": {
    "main": "0x<64 hex characters>",
    "dynamic": {
      "<guid>": "0x<64 hex characters>"
    }
  }
}
```

| Field | Required | Notes |
| --- | --- | --- |
| `gameDirectory` | Yes | Folder that CUE4Parse scans recursively for paks, IoStore containers, etc. Relative paths resolve against the profile JSON's folder. |
| `ueVersion` | Yes | CUE4Parse `EGame` enum name, e.g. `GAME_UE4_27`. Parsed case-insensitively. |
| `texturePlatform` | No | CUE4Parse `ETexturePlatform` name: `DesktopMobile` (default), `XboxAndPlaystation`, `NintendoSwitch`. |
| `usmap` | No | Path to `.usmap` or `.jmap` used as the game's property mappings. |
| `jmap` | No | Path to `.jmap` used for blueprint signature coverage. If `usmap` is omitted and `jmap` is present, the jmap is also used for property mappings. |
| `aesKeys` | No | Object with optional `main` key and optional `dynamic` map of GUID → key. Keys are 64 hex characters, with optional `0x` prefix. |

Rules:

- Unknown fields are rejected with a clear error (catches typos in hand-edited files). `$schema` is allowed and ignored.
- The profile filename is the game/profile name (e.g. `PAYDAY3`); it is used for provider selection heuristics that Flora's GUI currently keys off `GameName`.
- Internally the loader maps this schema onto the existing `DirectorySettings` model with `IsManual = true` and no endpoints/directories/AES fetching. The CLI never contacts game web endpoints for keys.
- `profile show` redacts AES key material by default; `--show-secrets` prints values.
- `profile validate` checks JSON, field types/enums, key formats, and existence of `gameDirectory`, `usmap`, and `jmap`. `--deep` additionally mounts the provider and reports the resolved project/mapping status.

### 3.3 Provider construction

Reuse the logic of `GameProviderFactory` without any WPF dependencies:

- Build `VersionContainer` from `ueVersion` and `texturePlatform`.
- Construct the appropriate file provider for the game directory (including the existing provider special cases).
- Set `ReadScriptData = true`, `ReadNaniteData = true`, initialize, submit parsed AES keys, and post-mount.
- Load mappings with `FileUsmapTypeMappingsProvider` or `FileJmapTypeMappingsProvider` depending on the mapping file.
- Reject the same live-service targets the GUI rejects (Fortnite/VALORANT) and never fetch remote data.

---

## 4. Asset extraction

```text
flora --profile <NAME> extract mesh    <source>... --output <dir> [options]
flora --profile <NAME> extract texture <source>... --output <dir> [options]
flora --profile <NAME> extract audio   <source>... --output <dir> [options]
```

### 4.1 Asset selectors

Each `<source>` can be:

- An exact package path: `/Game/Characters/Heroes/SK_Hero`
- An object path: `/Game/Characters/Heroes/SK_Hero.SK_Hero`
- A folder prefix: `/Game/Characters/Heroes` (recursively selects packages beneath it)

Additional selection flags:

| Option | Meaning |
| --- | --- |
| `--include <glob>` | Repeatable; package path must match at least one include glob. |
| `--exclude <glob>` | Repeatable; drop matching package paths. |
| `--from-file <file>` | Newline-separated extra sources (`#` comments allowed). |
| `--dry-run` | Resolve and print matched packages/exports without exporting. |
| `--jobs <n>` | Bounded worker count; default from CPU count, capped conservatively. |
| `--manifest <file>` | Write a JSON run manifest (also implied by `--json` to stdout). |
| `--fail-fast` | Stop at the first per-asset failure. |

Sources are normalized to `/Game/...` style paths and matched case-insensitively. If an exact package/object is given, it must exist; otherwise the command exits with no-match/config error rather than silently guessing.

### 4.2 Shared behavior

- Mount the provider once per command, enumerate matching packages, load each package, and select matching exports.
- Preserve package hierarchy under the output directory so two assets with the same name in different folders do not collide. Resolve filesystem names using the exporter label/package path and record the exact file in the manifest.
- Do not overwrite unrelated files; if an output path already exists, overwrite only files produced by this run (or add `--no-overwrite` in a later iteration).
- Per-asset failures do not abort the batch unless `--fail-fast`; they are reported with package, export, and reason.
- Exports are written directly to `--output` (created if missing). Temporary work goes under `--cache-dir` (default under the user local app data folder), never into the game directory or output tree, except the manifest.

### 4.3 Skeletal meshes

```text
flora --profile PAYDAY3 extract mesh /Game/Characters/Heroes --output ./out \
  --format gltf --lod first
```

Target export type: `USkeletalMesh`.

| Option | Values / default |
| --- | --- |
| `--format` | `gltf` (default), `ueformat`, `fbx`, `obj`, `actorx` |
| `--lod` | `first` (default) or `all` |
| `--materials` / `--no-materials` | Export material dependencies; default matches Flora's default (`--materials`) |
| `--morph-targets` / `--no-morph-targets` | Default enabled, matching Flora's default |

Implementation reuses `CUE4Parse_Conversion.Exporter` with `ExporterOptions` (`MeshFormat`, `LodFormat`, `ExportMaterials`, `ExportMorphTargets`, `Platform`, formats). It calls `TryWriteToDir` and reports the returned saved path/label. Referenced textures/materials produced by the exporter are included in the manifest. Static meshes are not part of the first CLI scope; the same pipeline can add `extract staticmesh` later.

### 4.4 Textures

```text
flora --profile PAYDAY3 extract texture /Game/UI --output ./out --format png
```

Target export type: `UTexture` subclasses (at minimum `UTexture2D`; cube/array textures follow the existing decode helpers).

| Option | Values / default |
| --- | --- |
| `--format` | `png` (default), `jpeg`, `tga`, `dds` |
| `--hdr` | Export HDR textures in HDR-compatible form where supported; default matches Flora's default (enabled) |

Decode using the profile's `texturePlatform` and write the chosen format: SkiaSharp encoding for PNG/JPEG/TGA, raw/mip data for DDS, and the existing path for HDR textures. Texture array layers are emitted with the existing layer suffix (`_0`, `_1`, ...); cubemaps use the existing panorama export.

### 4.5 Audio

```text
flora --profile PAYDAY3 extract audio /Game/Audio --output ./out
```

Target export types: `USoundWave` and `UAkMediaAssetData` (and the existing provider-specific sound exports where applicable).

| Option | Meaning |
| --- | --- |
| `--raw` | Write the native provider-decoded audio bytes with the extension returned by `Decode` instead of converting to WAV. |

Default behavior converts audio to WAV using Flora's existing conversion path (built-in Bink, Criware, and optional vgmstream/rada converters). If conversion is unavailable or fails, keep the native output and emit a warning; `--raw` skips conversion entirely. Converter lookup follows Flora's existing tool resolution; missing converters are reported clearly, not downloaded automatically in v1.

### 4.6 Manifest / `--json` result

```json
{
  "ok": false,
  "command": "extract.mesh",
  "profile": "PAYDAY3",
  "output": "E:/out",
  "summary": { "matched": 3, "exported": 2, "failed": 1, "warnings": 1 },
  "items": [
    {
      "package": "/Game/Characters/Heroes/SK_Hero",
      "object": "SK_Hero",
      "type": "USkeletalMesh",
      "status": "exported",
      "files": ["Game/Characters/Heroes/SK_Hero.gltf"]
    },
    {
      "package": "/Game/Characters/Heroes/SK_Broken",
      "object": "SK_Broken",
      "type": "USkeletalMesh",
      "status": "failed",
      "error": "…"
    }
  ],
  "warnings": []
}
```

Status values: `exported`, `skipped`, `failed`, `matched` (dry-run). The schema is versioned with a top-level `schemaVersion: 1` once implemented.

---

## 5. Blueprints

Blueprints are extracted from blueprint packages into one of two text forms:

- **Pseudo C++** — readable decompiled class/function source, as shown/exported by Flora.
- **T3D clipboard text** - Unreal's blueprint clipboard (T3D) text; the CLI writes all graphs of a blueprint into one long `.t3d` file, with each graph's slice using the same payload Flora copies to the clipboard.

### 5.1 Pseudo C++

```text
flora --profile PAYDAY3 blueprint pseudo <source>... [options]
```

| Option | Meaning |
| --- | --- |
| `--output <path>` | Single input: file path, or `-` for stdout (default stdout). Multiple inputs: directory (required). |
| `--no-parents` | Do not expand parent blueprint classes; default matches existing GUI output (parents included). |
| `--no-uassetapi` | Disable the UAssetAPI fallback augmentation; default enabled. |
| `--jobs <n>` | Bounded concurrency for multiple inputs. |
| `--manifest <file>` | JSON summary including per-package warnings/failures. |
| `--dry-run` | Resolve inputs and list which are blueprints without decompiling. |

Behavior:

- Reuse the existing headless-capable pipeline currently behind `CUE4ParseViewModel.DecompileBlueprintPseudo` / `TryDecompileBlueprintToPseudo` / `TryAugmentPseudoWithUAssetApi`.
- CUE4Parse produces the main pseudo C++ text. UAssetAPI then loads a staged copy of the package (with sidecars) and appends fallback blocks for functions missing from the CUE4Parse result. Staging and any jmap→usmap cache live under `--cache-dir`.
- Non-blueprint packages are reported as skipped (or an error for an explicitly named single package); in directory/batch selection they are skipped quietly and counted.
- Unversioned packages without a usable usmap fall back to CUE4Parse output with a clear warning rather than failing silently.
- If a function cannot be decompiled, the output keeps the existing `DECOMPILE FAILED` marker and the run reports warnings; a package only counts as failed if no text could be produced at all.
- Batch output names mirror package paths under the output directory, ending in `.cpp`. Single-input stdout output contains only the pseudo text.

### 5.2 T3D clipboard text

Each blueprint is exported as **one `.t3d` file containing all of its graphs** (events and functions) as one long T3D text. There is no per-graph selection step.

```text
# single blueprint -> one combined file (or stdout by default)
flora --profile PAYDAY3 blueprint t3d /Game/Blueprints/BP_Foo \
  --output ./out/BP_Foo.t3d

# multiple blueprints / folder selection -> one .t3d per blueprint
flora --profile PAYDAY3 blueprint t3d /Game/Blueprints --output ./out/t3d
```

| Option | Meaning |
| --- | --- |
| `--output <path>` | Single input: file path, or `-` for stdout (default stdout). Multiple inputs: directory (required); preserves package hierarchy and writes `<package>.t3d`. |
| `--manifest <file>` | JSON summary (graphs included per blueprint, output files, warnings/failures). |
| `--dry-run` | Resolve inputs and list which are blueprints without decompiling. |

Behavior:

- Require `ReadScriptData = true` on the provider.
- Load the package, construct the blueprint `Asset`, load all properties, enumerate all functions and events, and decompile every graph with `FunctionDecompiler` using the same `BlueprintGraphContext` options the GUI uses by default.
- For each graph call `BlueprintClipboardExporter.Export(graph, nodes: null, new BlueprintClipboardOptions { BlueprintClassPath = ..., ParentClassPath = ..., FunctionName = ... })`, matching `BlueprintViewerWindow.CopyGraphNodes` with no node selection. Concatenate every graph's payload into the blueprint's single `.t3d` in a deterministic order (events then functions, each sorted by name), separated by one blank line. No synthetic comments or headers are added inside the T3D text.
- Each graph slice is the exact pasteable clipboard text for that graph. The combined file is a concatenation of per-graph payloads, not a single UE-native multi-graph clipboard object.
- Graph context creation must not read `UserSettings`. Refactor `BlueprintGraphContextFactory` to accept an explicit options object; the GUI passes values from settings, the CLI passes stable defaults.
- Load `jmap` when provided to improve signature coverage; missing signature mappings produce warnings from the existing pipeline.
- If a graph has critical decompile errors or is incomplete, still emit any available text, record a warning, and summarize on stderr/manifest. If a blueprint has no exportable graphs, report it as skipped/failed; a package only counts as failed if no text could be produced at all.

---

## 6. Pack building

```text
flora pack build <project.florapack> [--output <pak>]
```

- Uses the existing `PackProject.Load` + `PackBuildService.Build` logic (pure packing core moved to the shared headless library).
- `--output` overrides the project's saved `OutputPath`; otherwise the project setting is used. The resolved output path is printed/summarized.
- Validation/errors mirror the GUI: empty project, invalid pak paths, missing workspace files, etc.
- No profile is loaded, and no game settings are touched.
- Writes via the existing temp-then-move behavior; on failure, cleans up the temp file.

This is the cheapest initial command and can serve as the first end-to-end CLI vertical slice.

---

## 7. Architecture

### 7.1 Projects

- **`Flora.Cli`** (`net8.0`, console, `AssemblyName=flora`)
  - Argument parsing (`System.CommandLine` or equivalent), help/version, global option handling.
  - Command handlers that validate options, invoke shared services, format stdout/stderr/JSON, and map results to exit codes.
  - No WPF references; must be buildable/runnable independently of `FModel.exe`.

- **`Flora.Core`** (`net8.0`, new shared library)
  - Headless profile model/loader/validation and mapping to `DirectorySettings`.
  - Headless provider/session factory (extracted from `GameProviderFactory` where needed; remove UI dependencies).
  - Asset catalog/selector and extraction services (mesh/texture/audio).
  - Pseudo C++ decompile service (extracted from `CUE4ParseViewModel`).
  - Blueprint graph/T3D service and explicit graph-context options (refactored `BlueprintGraphContextFactory`).
  - Pure packing load/build logic extracted from FModel's packing folder (GUI workspace/drag-drop stays in FModel).

- **`FModel`** (existing WPF app)
  - References `Flora.Core` and existing `FModel.BlueprintGraph`.
  - Supplies GUI preferences (export options, blueprint context settings, output directory) as explicit option objects to shared services.
  - Keeps all existing behavior and UI; refactoring should be behavior-preserving.

- **`FModel.BlueprintGraph`** (existing pure library)
  - Remains the graph/decompiler/clipboard implementation; no GUI dependency.

Add both projects to the solution and to CI (restore/build/test `Flora.Cli`, `Flora.Core`, existing tests).

### 7.2 Important refactoring seams

1. **`BlueprintGraphContextFactory` currently reads `UserSettings`.** Split into a pure factory taking a `BlueprintGraphOptions` object. FModel maps its settings into that object; CLI uses fixed defaults.
2. **Pseudo C++ export lives in `CUE4ParseViewModel`.** Move text generation, parent expansion, mapping resolution, and UAssetAPI staging/fallback into a service that takes provider/session/cache-dir/options and returns text + warnings. Keep the GUI batch `.cpp` + `.json` packaging as a thin caller.
3. **Provider factory and settings coupling.** `GameProviderFactory` already depends mostly on `DirectorySettings`; move/adapt the mount logic so it can be called with a CLI-built settings object without initializing GUI settings.
4. **Packing.** Keep the UAssetAPI pak creation and project loading in the shared library; leave WPF-specific workspace UI in FModel.
5. **No global static settings in shared code.** Any log/progress callbacks are passed in by the caller (CLI writes to stderr; GUI uses its existing notifications).

### 7.3 Concurrency and lifecycle

- One provider per command; mounted once and disposed at the end.
- Package selection is done before exporting; output dry-run lists selection first.
- Batches use bounded parallelism around package loading/export with a configurable `--jobs`. If CUE4Parse's provider cannot safely load packages concurrently, serialize loading while parallelizing CPU-bound conversion, or mount per-worker if required; verify before enabling parallel defaults.
- All outputs are deterministic for a given selection/version; ordering in stdout/manifest follows sorted package paths, even when exported in parallel.
- Warnings/errors include package path and export/function name; no silent skips for explicitly requested single assets.

---

## 8. Testing plan

- **Profile tests:** directory precedence (`--profiles-dir` > `FLORA_PROFILES` > default), case-insensitive filename lookup, duplicate-case detection, relative path resolution, required fields, enum parsing, AES key formats, unknown-field failure, redaction.
- **CLI contract tests:** parsing, defaults, flag overrides, stdout/stderr separation, exit codes, JSON manifest schema, no-match/partial-failure behavior.
- **Headless unit tests:** selectors/globs, output path mapping, manifest generation, option mapping to `ExporterOptions`.
- **Parity tests:** shared pseudo C++ service output vs current GUI pipeline; CLI T3D graph slices vs `BlueprintClipboardExporter.Export` on the same fixture, including deterministic ordering and concatenation into one file; mesh/texture/audio extraction vs existing GUI export paths where test data exists.
- **No GUI-state tests:** run CLI against a temp profile directory with no `AppSettings*.json` present; verify no dependency on `%USERPROFILE%\.tarek\Flora\AppSettings*.json`.
- **Integration/smoke tests:** opt-in against a local game profile (e.g. `PAYDAY3`) for one skeletal mesh, one texture, one sound, one pseudo C++ package, and one whole-blueprint T3D file. CI uses unit/fixture tests only unless a game fixture is available.
- **Regression:** existing 104 `FModel.BlueprintGraph.Tests` and the GUI build continue to pass; build/test sequentially because the app and test projects share CUE4Parse output locks.

---

## 9. Implementation phases

1. **Foundation + packing (quick win)**
   - Create `Flora.Core` and `Flora.Cli`; argument parsing, logging/streams, exit codes.
   - Implement profile resolution/schema/validation and `profile list|show|validate`.
   - Move pure packing build/load into shared code and implement `pack build`.
2. **Pseudo C++ extraction**
   - Extract the pseudo decompile + UAssetAPI fallback pipeline out of `CUE4ParseViewModel`.
   - Implement `blueprint pseudo` with batch output, warnings, and manifest.
3. **T3D blueprint extraction**
   - Refactor blueprint graph context options away from `UserSettings`.
   - Implement whole-blueprint T3D export: all graphs concatenated into one `.t3d` per blueprint via `BlueprintClipboardExporter`.
4. **Asset extraction**
   - Implement selectors (`--include`/`--exclude`/`--from-file`/`--dry-run`) and manifest.
   - Texture extraction first, then audio, then skeletal mesh via `CUE4Parse_Conversion.Exporter`.
   - Add bounded `--jobs`, failure handling, and converter warnings.
5. **Polish and release**
   - Help text, JSON summaries, docs/samples, CI build/test, Windows publish artifact (`flora.exe`), and end-to-end verification on a real profile.

---

## 10. Decisions

All confirmed:

1. **Executable name** is `flora` (project `Flora.Cli`).
2. **Pseudo C++ default** includes parent blueprint classes and UAssetAPI fallback, matching current GUI output; `--no-parents` and `--no-uassetapi` disable either.
3. **T3D export is whole-blueprint in one file:** one `.t3d` per blueprint containing all of its graphs (events and functions) in deterministic order (events then functions, each sorted by name). No per-graph selection flags (`--list-graphs`, `--graph`, `--all-graphs` are not part of the CLI).
4. **Audio default** converts to WAV; `--raw` writes native provider output instead.
5. **Mesh default format** is `gltf`; `ueformat`/`fbx`/`obj`/`actorx` are available via `--format`.

# UnityAssetExplorer

UnityAssetExplorer (UAE) is a Windows desktop tool for exploring, previewing and exporting
assets from Unity games and AssetBundles. It is a clean-room rewrite of AnimeStudio with a
streaming random-access core, per-asset vertical slices, and compile-time game plugins.

## Features

- Open standalone SerializedFiles, UnityFS AssetBundles, folders, and supported private
  containers such as Genshin `blk`/`mhy0`, Zenless Zone Zero `mhy0/mhy1` (`mhynewec`),
  Honkai: Star Rail `ENCR` `.block`, Arknights: Endfield VFS `.chk`, and Azure Promilia
  UnityCN bundles.
- Browse assets with search, type filters and a virtualized scene hierarchy.
- Preview textures, sprites, text, fonts, audio, video, 3D models and MonoScript source.
- Texture decoding includes BC1–BC7/BC6H, uncompressed formats, DXT Crunch, ETC1/ETC2/EAC,
  ASTC (including HDR), PVRTC, ATC and YUY2; optional `Preserve HDR` writes Radiance `.hdr`.
- Export as PNG, atlas sprites, FSB/WAV audio, TTF/OTF fonts, original video, OBJ meshes,
  JSON materials/MonoBehaviours, reconstructed MonoScript C# from standard managed assemblies,
  ShaderLab, GLB/FBX models, Unity ANIM clips and raw data.
- Export modes: `Export`, `Raw` and `Dump`; type-based or container-based layout.
- Game-specific behaviour is implemented as compile-time plugins: containers, asset types,
  layout hints, exporters and previews. The parser core contains no game-name branches or
  `GameType` switches.
- Optional native components are isolated in `UnityAssetExplorer.Native`: D3DCompiler for
  DXBC disassembly, Ooz for Oodle blocks, ACL for animation decoding, and FBX for binary
  model export.
- Batch export plans output names before parallel work. Only conflicting filenames share an
  ordered commit queue; progress is sampled instead of posting a GUI callback for every asset.
- ACL decoding uses the separate, hidden console tool `UnityAssetExplorer.AclWorker.exe`,
  one process per request to reclaim the native library's private allocations.

## Requirements

- Windows 10 or later (x64).
- [.NET 10 SDK](https://dotnet.microsoft.com/) to build from source.
- Microsoft Edge WebView2 Runtime for video preview (normally included with Windows 10/11).

## Build and run

```powershell
dotnet build UnityAssetExplorer.slnx -c Release
dotnet run --project src/UnityAssetExplorer.App
```

Create a framework-dependent, non-single-file release:

```powershell
.\publish.ps1
# or double-click / run publish.cmd
```

The publish script reads the version from `Directory.Build.props`, publishes to
`dist/UnityAssetExplorer-<version>`, copies `README.md`, retains all license files under
`licenses/`, and creates `dist/UnityAssetExplorer-<version>-win-x64.zip`.
Use `-NoZip` or `-Version <version>` when needed. The script performs no tests; publishing
and testing are separate operations.
Build and publish automatically include the ACL console host and its manifests next to the
main executable. Both hosts share the existing dependencies; keep these files together.

## Usage

1. Use **File → Load file** or **File → Load folder** to load an asset set. Opening the whole
   game data folder resolves dependent files and MonoScripts.
2. Browse the **Asset List**, **Scene Hierarchy** or **Asset Classes** tabs.
3. Select an asset to preview it, or use **Export**, **Raw** and **Dump**.
4. Configure decoding/export behaviour under **Options**.

Asset List shows supported asset types by default. Enable
`Options → Show unsupported asset types` to show every serialized object; the
**Filter Type** menu follows the same setting. **Export → All assets** skips unsupported
types, while **Selected/Filtered** export exactly the current selection.

For 3D assets, choose **Animator** for the complete hierarchy/skin, or **Mesh** for a
standalone OBJ. Animator textures are written next to the model by default; embedded
textures are available in Options. FBX output is optional and binary-only.

### Memory reclaim

After loading, hierarchy building and large exports, UAE can schedule a managed-GC cleanup
when `Options → Auto reclaim` is enabled; it is off by default. Enable
`Options → Aggressive reclaim` to additionally ask Windows to trim the process working set.
The manual **Options → Reclaim memory** command always performs the thorough cleanup.
This only releases temporary decode buffers; it does not impose any data/cache quota.

### Live2D

Live2D and Spine scans/exports use the **Options** parallelism setting. Model folder names
are assigned before parallel export, so duplicate names still receive deterministic ` (1)`
suffixes.

Use **Advanced Export → Cubism L2D → Export All** (or **Export From Selected MonoBehaviour**)
to reconstruct a Cubism folder from a Unity Live2D asset set. The checkable **Prefer existing
TextAssets** option is on by default: matching original `model3`/`motion3`/`cdi3` files are
reused and only missing files are generated. Models are written under `CubismL2D/<model>/`;
a second model with the same display name gets `CubismL2D/<model> (1)/`. The exporter writes
`moc3`, `model3.json`, `physics3.json`, `cdi3.json`, motions, expressions, poses (when the
data contains `CubismPosePart`) and textures. Cubism 3 and Cubism 4/5 serialized layouts are
handled; the original MOC3 version is preserved. The exporter does not require the Managed
assembly folder.

### Spine

**Advanced Export → Spine → Export All** (or **Export From Selected MonoBehaviour**) follows
Spine's own serialized asset graph (`SkeletonDataAsset → atlasAssets → AtlasAsset`) and writes
one folder per model under `Spine/<model>/`: the skeleton (JSON or binary `.skel`), the
`.atlas`, and the page PNGs referenced by it. Plain TextAsset skel/atlas files can still be
exported normally. GI Live's inline atlas (`Spine.Unity.SpineAtlasAsset.atlasText`) is handled
as a named layout; binary `.skel` files are detected from their version header. Other embedded
MonoBehaviour variants are read through an exact TypeTree or the game's Managed assembly layout
when available; no filename or payload-sniffing guesses are used.

### Texture preview channels

In an image preview, use the **Channels** context menu or `Ctrl+B`, `Ctrl+G`, `Ctrl+R`,
`Ctrl+A` to toggle blue, green, red and alpha. The top-left overlay shows dimensions, format,
filter mode, anisotropic level, mip bias, wrap mode, mip count and the current channels.
Text-only previews do not draw this overlay.

## Settings and data

- Settings: `<application directory>/storage/settings.json`.
- A Managed assembly directory selected in Options is session-only and is not persisted.
  It is used read-only for MonoBehaviour layouts and MonoScript source reconstruction.
- MonoScript source is decompiled from standard managed IL; IL2CPP or protected builds have
  no usable managed assembly and fall back to the original object bytes.
- Temporary bundle/preview data is stored under the configured cache directory and is not
  reused across sessions.

UnityAssetExplorer does not impose its own size, depth or object-count quotas. Large inputs
are streamed or routed to disk; only real platform/format limits or malformed data are
reported as errors.

## Architecture

```text
src/UnityAssetExplorer.Core/
  IO/            random-access source, slices, VFS/temp cache, stream utilities
  Diagnostics/   diagnostics and traces (no custom error-code layer)
  Formats/       standard Unity containers, SerializedFile and TypeTree
  Plugins/       IAssetTypePlugin registry, dispatch and AssetExtensionBag
  Games/         logical game plugins (Standard, Genshin, Honkai: Star Rail, Arknights: Endfield,
                 Zenless Zone Zero, Azure Promilia)
  Assets/        per-type vertical slices and default Unity readers
  Export/        export orchestration, naming and path policy
  Preview/       UI-independent preview documents
  Session/       AssetSession, catalog and lifecycle
src/UnityAssetExplorer.App/        WinForms shell + WPF 3D/NAudio/WebView2 preview
src/UnityAssetExplorer.Native/     optional native codec adapters
src/UnityAssetExplorer.AclWorker/  console-only ACL host and build/publish integration
licenses/                          project and third-party license files
native/                            native binaries and their source/build notes
docs/                              design, format and maintenance documentation
```

The parser core never references the desktop app or the native project. A game plugin may
replace a container or a whole serialized type, returning the standard typed asset; private
fields are exposed only through a string-keyed extension bag. Plugins are compile-time
modules, not dynamically loaded DLLs.

See [`docs/00-context-recovery.md`](docs/00-context-recovery.md) for the documentation index.

## Licenses

UnityAssetExplorer is MIT-licensed. Third-party components and their retained license texts
are listed in [`licenses/THIRD-PARTY-NOTICES.md`](licenses/THIRD-PARTY-NOTICES.md).
AnimeStudio/Studio/AssetStudio, ACL, BCnEncoder.Net, AssetRipper.TextureDecoder, SmolV and
the SPIR-V disassembler are MIT/BSD-compatible; Ooz is GPL-3.0-or-later with its corresponding
source archive; FBX SDK is subject to Autodesk terms; D3DCompiler is a Windows SDK
redistributable; KevInc.CrnLib is Zlib-licensed.

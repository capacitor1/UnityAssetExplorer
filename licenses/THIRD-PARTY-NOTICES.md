# Third-Party Notices

UnityAssetExplorer is distributed under the MIT License. See [LICENSE](LICENSE).

This notice lists third-party components used by the application. The retained
license files in this folder are authoritative; this summary does not replace them.
No game assets, encryption keys, or private game DLLs are included.

## Application references and derived implementations

- **AnimeStudio** / **AssetStudio** (MIT). Format field order, container facts and  selected small algorithms were referenced or reimplemented; I/O, lifetimes, caches
  and export orchestration are original.
  License: [AnimeStudio/LICENSE.txt](AnimeStudio/LICENSE.txt)
  Upstream: <https://github.com/Escartem/AnimeStudio> · <https://github.com/Perfare/AssetStudio>
- **AnimeStudio.ACL.DB.dll** / **AnimeStudio.ACL.SR.dll** /
  **AnimeStudio.ACL.ZZZV2.dll** — MIT; see the ACL entries above.
  `AnimeStudio.ACL.DB.dll` is the database/tracks decoder,
  `AnimeStudio.ACL.SR.dll` is the HSR uniformly-sampled ACL 1.x path, and
  `AnimeStudio.ACL.ZZZV2.dll` is the split transform/scalar decoder used by the
  ZZZ plugin; all run in isolated single-request worker processes.
  Licenses: [acl/LICENSE-ACL.txt](acl/LICENSE-ACL.txt),
  [acl/LICENSE-RTM.txt](acl/LICENSE-RTM.txt),
  [acl/LICENSE-AnimeStudio-ACL.txt](acl/LICENSE-AnimeStudio-ACL.txt)
  Retained source: [acl/DatabaseSource.zip](acl/DatabaseSource.zip),
  [acl/ZzzV2Source.zip](acl/ZzzV2Source.zip). ZZZV2 build/source notes:
  [acl/README-ZZZV2.txt](acl/README-ZZZV2.txt).
- **AssetRipper.Disassembly.SpirV** (BSD-2-Clause). Managed SPIR-V disassembly;
  derived from CSspv (BSD-2-Clause, Copyright (c) 2017 Matthäus G. Chajdas).
  License: [SpirV/LICENSE.txt](SpirV/LICENSE.txt) · <https://github.com/AssetRipper/AssetRipper.Disassembly.SpirV>
- **SmolV** (MIT or Unlicense; MIT selected). Compact SPIR-V algorithm/opcode facts.
  License: [SmolV/LICENSE.txt](SmolV/LICENSE.txt) · <https://github.com/aras-p/smol-v>

## Managed NuGet dependencies

Versions are pinned by the project files. Each package's license and notices remain
in its NuGet package metadata; the links below point to the original license.

- **BCnEncoder.Net** 2.3.0 — MIT — <https://github.com/Nominom/BCnEncoder.NET>
- **AssetRipper.TextureDecoder** 2.7.0 — MIT. Managed ETC1/ETC2/EAC, ASTC, PVRTC,
  ATC and YUY2 decoding. Includes derived notices for bcdec and uTinyRipper.
  Licenses: [AssetRipper.TextureDecoder/LICENSE.txt](AssetRipper.TextureDecoder/LICENSE.txt),
  [AssetRipper.TextureDecoder/LICENSE-bcdec.md](AssetRipper.TextureDecoder/LICENSE-bcdec.md),
  [AssetRipper.TextureDecoder/LICENSE-uTinyRipper.md](AssetRipper.TextureDecoder/LICENSE-uTinyRipper.md)
  — <https://github.com/AssetRipper/TextureDecoder>
- **CommunityToolkit.HighPerformance** 8.4.0 — MIT — <https://github.com/CommunityToolkit/dotnet>
- **LZMA-SDK** 22.1.1 — Public Domain (7-Zip LZMA SDK) — <https://www.7-zip.org/sdk.html>
- **K4os.Compression.LZ4** 1.3.8, **K4os.Compression.LZ4.Streams** 1.3.8 — MIT —
  raw block and streaming LZ4 decode (replaces the former hand-written decoders) —
  <https://github.com/MiloszKrajewski/K4os.Compression.LZ4>
- **ZstdSharp.Port** 0.8.8 — MIT — <https://github.com/oleg-st/ZstdSharp>
- **KevInc.CrnLib** 0.2.4 — Zlib — <https://github.com/MrKev312/KevInc.Texture>
- **Fmod5Sharp** 3.1.0 — MIT — <https://github.com/SamboyCoding/Fmod5Sharp>
- **NAudio** 2.2.1, **NAudio.Vorbis** 1.5.0, **NVorbis** 0.10.4 — MIT —
  <https://github.com/naudio/NAudio> · <https://github.com/ioctlLR/NVorbis>
- **StbImageSharp** 2.30.15 — MIT / Public Domain (stb) — <https://github.com/StbSharp/StbImageSharp>
- **ICSharpCode.Decompiler** 11.2.0.10050 (ILSpy) — MIT — managed IL decompilation for
  optional MonoScript source reconstruction; no code is executed.
  <https://github.com/icsharpcode/ILSpy>
- **Microsoft.Web.WebView2** 1.0.4314.35 — Microsoft package terms; the runtime uses
  the installed Microsoft Edge WebView2 runtime —
  <https://learn.microsoft.com/microsoft-edge/webview2/>
- **System.Reflection.MetadataLoadContext** 10.0.15, **Microsoft.Bcl.Memory** 10.0.15,
  **System.Collections.Immutable** 9.0.0, **System.Reflection.Metadata** 9.0.0 —
  MIT (.NET) — <https://github.com/dotnet/runtime>

Transitive package dependencies retain their own NuGet license metadata. .NET runtime
assemblies are covered by the MIT-licensed .NET runtime.

## Native binaries

All native binaries are self-contained under `native/win-x64/`; no runtime download,
PATH probing, or borrowing from a game installation is used.

- **d3dcompiler_47.dll** — Microsoft Windows SDK Redist (official D3DCompiler).
  License: [D3DCompiler/sdk_license.rtf](D3DCompiler/sdk_license.rtf)
  ([D3DCompiler/LICENSE.txt](D3DCompiler/LICENSE.txt) is a UTF-8 extraction; the RTF prevails).
  Redistribution list: <https://learn.microsoft.com/en-us/legal/windows-sdk/redist>
- **AnimeStudio.Ooz.dll** — **GPL-3.0-or-later** (open-source Ooz, not proprietary Oodle).
  License: [Ooz/LICENSE.txt](Ooz/LICENSE.txt)
  Corresponding source and build notices: [Ooz/OozCorrespondingSource.zip](Ooz/OozCorrespondingSource.zip)
  Upstream: <https://github.com/Escartem/AnimeStudio> (commit `992274f94307a69c7ad89cc00ec3f4de8b84abcc`)
- **AnimeStudio.FBXNative.dll** — AnimeStudio wrapper MIT; FBX SDK 2020.3.7 is subject
  to Autodesk terms. See [FBX/README.md](FBX/README.md).
- **AnimeStudio.ACL.DB.dll** / **AnimeStudio.ACL.SR.dll** /
  **AnimeStudio.ACL.ZZZV2.dll** — MIT; see the ACL entries above.
- **libwinpthread-1.dll** — MinGW-w64 runtime (WinPthreads), permissive
  runtime license/exception. Needed only by the MinGW-built
  `AnimeStudio.ACL.ZZZV2.dll`.
  Licenses: [acl/winpthreads/COPYING](acl/winpthreads/COPYING),
  [acl/winpthreads/COPYING.MinGW-w64-runtime.txt](acl/winpthreads/COPYING.MinGW-w64-runtime.txt),
  [acl/winpthreads/COPYING.MinGW-w64.txt](acl/winpthreads/COPYING.MinGW-w64.txt)

The Ooz component is the only GPL-3.0-or-later component. Its corresponding source is
shipped as a single archive; do not redistribute a build without that archive and the
GPL notice. The other native components keep their upstream license terms.

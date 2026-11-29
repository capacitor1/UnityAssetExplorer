# Native runtime dependencies

本文件记录 `native/win-x64/` 的原生二进制、来源、许可与运行时边界。所有文件随发布包
自包含分发；不运行时下载，不查 `PATH`，不借用游戏安装目录中的 DLL。

## 1. Microsoft D3DCompiler

- 文件：`win-x64/d3dcompiler_47.dll`。
- 版本：**10.0.26100.7705**；4,741,488 bytes；AMD64。
- 来源：Microsoft Windows SDK 安装目录
  `Windows Kits/10/Redist/D3D/x64/d3dcompiler_47.dll`。
- SHA-256：`A05F99734F7C4822FEFC12B367AF21FD0976ED6608752FB1E1E80B6ECE7ECBBB`。
- 官方许可：`../licenses/D3DCompiler/sdk_license.rtf`，从
  `Windows Kits/10/Licenses/10.0.26100.0/` 原样复制；`../licenses/D3DCompiler/LICENSE.txt`
  是机械提取的 UTF-8 文本副本，RTF 为权威版本。
- 再分发列表：<https://go.microsoft.com/fwlink/?LinkId=524842>。
- 运行时用途：仅 `D3DDisassemble`；不打开图形设备、音频设备或游戏进程。
- 托管适配器：`src/UnityAssetExplorer.Native/Assets/Shader/D3DCompilerDisassembler.cs`。

Native 项目把 DLL 与许可传递复制到宿主 build/publish 输出。加载是惰性的，使用显式路径，
检查 PE 架构、版本资源和导出符号；`SafeHandle` 在并发调用期间保持模块存活，并在所有者
Dispose 时释放。DLL 仅限 Windows；Core 不引用 Native，缺失后端时只让受影响的
Direct3D Shader 失败并给出完整诊断，GLSL/Metal/SPIR-V 仍走托管路径。

## 2. 宿主注册示例

```csharp
using var shaders = new D3DCompilerDisassembler();
var exporters = BuiltInExporters.CreateRegistry(shaders);
var export = new AssetExportSession(catalog, options, exporters, diagnostics);
var result = export.Run(entries, cancellationToken);
```

宿主拥有 provider；Shader 解析与 ShaderLab 重建仍在 Core 的 Shader 切片。
`D3DCompilerOptions` 可覆盖库路径；`ExportOptions.Cache` 控制大 Shader blob 的落盘，
解码后的 Shader 缓存不跨运行保留。

## 3. Ooz / Oodle 块解压（GPLv3+）

- 文件：`win-x64/AnimeStudio.Ooz.dll`，从只读 AnimeStudio 工作区逐字节复制。
- 实际版本：**1.0.0.0**，202,240 bytes，AMD64 / PE32+。参考源码 `.rc` 声明的 1.0.0.1
  与交付文件不一致；不把源码声明版本冒充二进制版本。
- SHA-256：`C4BDB9DF0EF484E5E17EE1D32359769662055DA7460569CB10AA9F303D706D27`。
- 许可：**GPL-3.0-or-later**，不是 AnimeStudio 顶层 MIT，也不是专有 Oodle 许可。
  用户已明确接受该 Native 组件的 GPLv3+ 义务。完整许可见
  `../licenses/Ooz/LICENSE.txt`；对应源码、SIMDe 逐文件许可、固定提交/hash 与重建脚本
  打包在单一 `../licenses/Ooz/OozCorrespondingSource.zip`。
- API：`UnityAssetExplorer.Native.Formats.Oodle.OozBlockDecoder : IBundleBlockDecoder, IDisposable`。
  `Name = "Ooz (AnimeStudio.Ooz)"`，`Compression = BundleCompression.Oodle`。
  `OozOptions.LibraryPath` 为明确完整本地路径；不查 `PATH`、网络或游戏安装目录。
- 第一次实际解压才检查 Windows x64、原生 PE、版本、固定 SHA-256 和 `Ooz_Decompress` 导出
  并加载。缺失/错误后端记录完整诊断，由 Core/宿主隔离受影响的输入；正常托管路径无需加载。
- `Ooz_Decompress` 是 **14 参数**的 C 导出；第 4/9/13 参数是 `size_t`，内部累计偏移和返回
  值却是 `int`。CLR/native 无法表示当前块时直接 `SystemCapacityException`，无 UAE 配额。
- 每次只缓冲一个压缩/解压块；目标另有源码明确要求的 **64 字节 SAFE_SPACE**，不写入
  逻辑输出。Native 返回必须精确长度，再以 64 KiB 循环写入调用方缓存；不收集整个 bundle。
- 输入/输出借用，不释放/flush/重定位；`SafeHandle` 保护并发调用与 Dispose。取消在输入
  读取、输出复制和 native 前后检查，不提供 native 内部强行中断或 managed callback。
- 不初始化声音/图形，不调用游戏私有 DLL，不调用专有 `OodleLZ_Decompress`，只调用公开 Ooz。

宿主创建并登记算法后端，负责生命周期；游戏压缩 byte/flags 映射留在 Core 的游戏插件能力：

```csharp
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Native.Formats.Oodle;

using var ooz = new OozBlockDecoder();
IBundleBlockDecoder decoder = ooz; // Register this instance in the host's block-decoder registry.
decoder.Decode(compressedBlockSource, bundleCacheWriter, declaredBlockLength, cancellationToken);
```

GI 宿主示例：

```csharp
var ooz = new OozBlockDecoder();
using var session = AssetSession.Create(plugin: GamePluginRegistry.Resolve("gi-live", ooz));
session.AddOwnedResource(ooz); // Source/cache owners are disposed before the provider.
session.Open(inputPath, cancellationToken);
```

默认 Standard 插件不会构造/加载 Ooz；GI 的非 Oodle 包也不触发加载。

Native 项目的 Content 项把 DLL 和 `licenses/**` **传递复制**到引用它的宿主 build/publish
输出，无需宿主 csproj 另写 Ooz 文件复制项；宿主仍须引用 Native 并显式注册 decoder。
完整宿主发布仍须按 GPL 提供必要的 UAE/组合作品 Corresponding Source；复制许可不是合规的
替代。

**安全/测试边界**：原 Ooz 明确不是 fuzz safe；包络检查只能防止明显截断/坏范围，不能保证
原生所有损坏 entropy/LZ 输入或内部 malloc 失败都变成 managed 诊断。无回调/跨边界异常，
但进程内 native 访问违例仍可能致命；完整恶意输入隔离要另行 worker。`Kraken_GetCrc` 仍为
TODO，不能声称具备 Oodle CRC 校验。

## 4. FBX Binary

- 文件：`win-x64/AnimeStudio.FBXNative.dll`；4,653,056 bytes；AMD64。
- SHA-256：`E2D34781E397370E86B46C1000678E61319AA8B4C0C9CA3DC83C6F38174E26D0`。
- 来源：AnimeStudio；wrapper MIT，FBX SDK 2020.3.7 受 Autodesk 条款约束。
  见 `../licenses/FBX/README.md`。仅导出 Binary FBX；显式选项、惰性加载。
- 缺失 DLL 或 hash/length 不匹配只让选中的 Animator 失败；GLB/OBJ 路径仍可用。

## 5. ACL / 动画解压（MIT，D-064）

- 文件：`win-x64/AnimeStudio.ACL.DB.dll`，147,456 bytes，AMD64 PE32+，
  File/ProductVersion **1.0.0.1**。
- SHA-256：`72F3835A44590DE65E4D20DB1F80D1B66B6C849983FBCB4CC39B1598515A80EF`。
- 导出：`DecompressTracks`、`Dispose`；输出 times/values 由 DLL 分配，必须调用 Dispose。
- 源码/许可：AnimeStudio ACL 2.1.99 fork + RTM 2.3.0，ACL/RTM/wrapper 三份 MIT；
  对应源码与 identity 打包在单一 `../licenses/acl/DatabaseSource.zip`，许可在
  `../licenses/acl/`。
- DLL 有文件级静态分配器和未公开释放的私有 context/streamer，不能进程内并发或长期复用；
  每次解码由一次性 worker 进程隔离，退出时由 OS 回收。原生内部不可中断，取消在管道/等待/
  复制边界杀死并 reap 子进程。
- 独立 Console 宿主：`src/UnityAssetExplorer.AclWorker/`，命令为
  `UnityAssetExplorer.AclWorker.exe <libraryPath>`。不引用 App/WinForms/WPF，不兼用 GUI EXE。
  GUI 导出/预览只构造 `AnimeStudioAclDecoder(cacheOptions)`；worker 路径/参数、启动、协议
  与 kill/reap 在 Native，GUI 源码中无 worker 专用代码。Console 用 `CreateNoWindow` 隐藏，
  不产生旧 WinExe 的启动鼠标反馈。
- parent 每 decoder 只验证一次 DLL，持有只读、不允许写入/替换的 lease；worker 的独立
  DLL/输入校验和 shape 核对仍保留。Console 宿主 exe/dll/deps/runtimeconfig 随 build/publish
  放在主程序旁，共享 Core/Native/runtime 和许可目录，不分发第二套依赖。
  宿主自身也验证为 AMD64 PE32+ Console 并保持只读 lease，不能误配回 GUI 主程序。
- 已验证 v8 QVV、v100 scalar/database、external bulk；独立 Console 宿主用最小 v8 scalar
  buffer 复测解码/取消/清理。其他 ACL 版本/内联 database 仍保持原有已验证范围，不由宿主
  拆分扩展。
- HSR 追加 `win-x64/AnimeStudio.ACL.SR.dll`，118,272 bytes，AMD64 PE32+，
  File/ProductVersion **1.0.0.1**，SHA-256
  `6A779270427D2BA3E557462C9D3E55D08E1B4D345C22BB5E464DADC6B06046CD`；导出
  `DecompressClip`/`Dispose`，输入要求 16 字节对齐，输出 times/values 由 DLL 分配。
  同一 AclWorker 按请求 magic `UAEACL03` 选择该 DLL；与 DB/raw-tracks 模式一样每请求一个
  进程。许可沿用 AnimeStudio ACL 的 MIT 文件。
- Honkai Impact 3rd 追加 `win-x64/AnimeStudio.ACL.MHY.dll`，120,320 bytes，AMD64 PE32+，
  File/ProductVersion **1.0.0.1**，SHA-256
  `8CEAA1B21E9D0312AD029D60B77686F676830EC41B2A1ADF94BE48BC334476AF`；导出
  `DecompressClip`/`Dispose`，输出 times/values 由 DLL 分配。AclWorker 按 `UAEACL05`
  选择该 DLL，每请求一个进程；同一进程连续解码多个 clip 会出现状态性空结果，因此不复用。
  许可沿用 AnimeStudio ACL 的 MIT 文件。
- ZZZ 追加 `win-x64/AnimeStudio.ACL.ZZZV2.dll`，560,290 bytes，AMD64 PE32+，SHA-256
  `6D6EDD8CBC9BFBD34357554AAA909BE298E8946E9ED2875983DC9969B5EB4523`；导出
  `DecompressTracksZZZ`/`GetLastDecompressError`/`Dispose`。它由 reference 中的
  `AnimeStudio.ACL.ZZZV2` 源码用 MinGW-w64 GCC 15.2 重新构建，源与构建说明见
  `../licenses/acl/ZzzV2Source.zip` 和 `../licenses/acl/README-ZZZV2.txt`。
  自包含构建只额外依赖 `win-x64/libwinpthread-1.dll`（MinGW-w64 runtime，许可见
  `../licenses/acl/winpthreads/`）。AclWorker 用 magic `UAEACL04` 处理 split
  transform/scalar；v100 走该 DLL，v8 经典路径由同目录的 DB DLL 分别解码。
  旧预编译 ZZZV2 DLL 的 scalar database 分支会访问冲突，不能替换为本构建。

# 07 — 原生库与编解码

> 原生代码只允许在 `UnityAssetExplorer.Native`；Core 通过接口/注册表调用。
> 禁止 FMOD、游戏私有 DLL、未知来源或依赖未公开接口的库。原生失败只影响当前资源。

## 1. 边界

| 组件 | 类型 | 处理 |
|---|---|---|
| D3DCompiler `d3dcompiler_47.dll` | Windows SDK Redist，x64 | 官方 DXBC 反汇编 |
| Ooz / `AnimeStudio.Ooz.dll` | GPL-3.0-or-later | Oodle 块解码；自包含 + 对应源码 |
| `AnimeStudio.ACL.DB.dll` / `AnimeStudio.ACL.SR.dll` / `AnimeStudio.ACL.MHY.dll` / `AnimeStudio.ACL.ZZZV2.dll` | MIT | ACL 动画；独立 Console 单请求宿主 |
| `AnimeStudio.FBXNative.dll` + FBX SDK 2020.3.7 | Autodesk 条款 | 可选 FBX Binary |
| 托管 BCn/PNG/LZ4/LZMA/Zstd/FSB/WAV | 纯托管 | 默认路径 |

所有二进制随发布包提供，附 `licenses/` 下的许可/来源/版本/哈希；不在线下载。完整来源见
`native/README.md` 与 `licenses/THIRD-PARTY-NOTICES.md`。
Ooz 只保留 `LICENSE.txt` + 单一 `OozCorrespondingSource.zip`；ACL 保留三份 MIT +
`DatabaseSource.zip` 与 `ZzzV2Source.zip`；MHY 使用许可内同一 ACL 声明，MinGW-w64
WinPthreads runtime 的 COPYING/exception 在 `licenses/acl/winpthreads/`。

## 2. Shader / D3DCompiler

- `IShaderProgramDisassembler` 接入；Core 先解析 ShaderLab、剥离并校验 DXBC 前后缀/chunk。
- `D3DDisassemble` 是**反汇编**，不是 HLSL 反编译；输出 ShaderLab 结构、状态、关键字、
  GPU 程序汇编。
- DLL 延迟加载：完整路径、PE 架构/版本/导出符号检查、SafeHandle；ID3DBlob 在 finally 释放。
- GLSL/Metal 文本托管读取；SMOL-V 有界解码后交给托管 SPIR-V 反汇编。
- 失败记录完整异常，删除半成品；其它资源继续；原始载荷可 Raw 导出。
- PS5 等 opaque 块保留 Base64/哈希并警告，不声称已反汇编。

## 3. Oodle / Ooz

- 版本 `AnimeStudio.Ooz` 1.0.0.0；GPL-3.0-or-later（不是专有 Oodle runtime）。
- Core 定义 `IBundleBlockDecoder`；Native 实现 `OozBlockDecoder`，显式本地路径、
  首次解压延迟加载、PE/架构/版本/SHA-256 检查，不查 PATH/网络/游戏目录。
- ABI 14 参数；只缓冲当前块，目标额外 64-byte SAFE_SPACE 是源码 ABI 要求，不写入逻辑输出；
  返回长度必须精确。
- 输入/输出循环与 Native 前后可取消，Native 本体不可强行中断。
- Ooz 非 fuzz-safe、CRC TODO；恶意输入不保证不崩溃，当前无 worker 隔离。
  性能评估结论：Ooz 按块调用，容器每包可达数千块；逐块进程启动/IPC 远大于
  解码本身，持久 worker 也需共享内存才可能接近且不能保证零损失，因此保持进程内并关闭
  该隔离问题。
- 缺 DLL/坏 PE/短读/取消/Dispose 记录诊断；依赖块失败不阻止其它块。

## 4. ACL

- `AnimeStudio.ACL.DB.dll` 1.0.0.1（MIT），Windows AMD64；导出 `DecompressTracks`/`Dispose`。
- 内部静态分配器无 destroy，因此每次解码启动**独立 Console 单请求进程**，结束由 OS 回收；
  不进程内并发/长期复用。性能评估：复用 worker 会持续泄漏直至耗尽内存；
  隔离仍是唯一安全路径，不把它改回 GUI 进程或持久 worker。一个 clip 有多个 ACL buffer 时
  各 buffer 分别请求解码，并非所有资源或每个 clip 都只启动一个进程。
- Console 工具：`src/UnityAssetExplorer.AclWorker/` → `UnityAssetExplorer.AclWorker.exe`，
  只引用 Native，不引用 App/WinForms/WPF。入口接收一个完整本地 `<libraryPath>`；
  App 无 worker 入口、协议、进程管理或路径/参数配置，预览/导出只调用 Native 解码客户端。
  Native 使用 `UseShellExecute=false`/`CreateNoWindow=true` + 重定向 stdin/stdout。
  Console 隐藏运行，不再触发旧 WinExe 宿主的 Windows “程序启动中”鼠标反馈；不新增 P/Invoke。
- parent 第一次请求验证 DLL 后持有只读、禁止写入/删除共享的 lease；该 decoder 的后续请求
  不再重复读取 DLL 哈希/版本。worker 仍各自校验 DLL 和真实输入，校验边界不减少。
  同时校验宿主为 AMD64 PE32+ Console 并持有只读 lease，拒绝 GUI EXE 误配置。
- `Directory.Build.targets` 导入工具自身的 `BuildHost.targets`，build/publish 自动把
  `UnityAssetExplorer.AclWorker.{exe,dll,deps.json,runtimeconfig.json}` 放在主程序旁；
  共用一套 Core/Native/runtime 依赖与 `licenses/`，不复制第二套依赖目录。
- Core 先验证 tracks/database/bulk header、count/range/FNV/bit stride；worker 返回后核对
  frames/channels/rate；任何不一致失败，不写空 ANIM。
- worker 输入 16-byte 对齐并保留 31-byte 尾部（SIMD ABI）；取消可发生在调用前/管道/等待/
  复制输出，原生内部不可中断，取消时 kill+reap。
- 支持 transform v8 QVV、scalar/database v100、external bulk；其它版本/inline database 明确失败。
- HSR 使用 `AnimeStudio.ACL.SR.dll` 1.0.0.1（MIT），导出 `DecompressClip`/`Dispose`，
  输入要求 16-byte 对齐；worker 以 `UAEACL03` 选择该 DLL，同样每请求一个进程。
- Honkai Impact 3rd 使用 `AnimeStudio.ACL.MHY.dll` 1.0.0.1（MIT），导出相同的
  `DecompressClip`/`Dispose`；worker 以 `UAEACL05` 选择该 DLL，每请求一个进程。
  SHA-256 `8CEAA1B21E9D0312AD029D60B77686F676830EC41B2A1ADF94BE48BC334476AF`。
  该 DLL 在进程内连续解码多个 clip 会出现状态性空结果，单请求进程既符合现有隔离模型，
  也避免 AS `ACLLibs.ACL` 类型初始化/进程内状态问题。
- ZZZ split ACL：`AnimeStudio.ACL.ZZZV2.dll` 提供 `DecompressTracksZZZ`（transform 与
  scalar 分开输入），由 MinGW-w64 从 reference 源码重新构建，SHA-256
  `6D6EDD8CBC9BFBD34357554AAA909BE298E8946E9ED2875983DC9969B5EB4523`；
  blob 版本 v100 走 ZZZV2，v8 经典 transform/scalar 走 `AnimeStudio.ACL.DB.dll`
  两次并在 worker 内按帧合并。split 请求为 `UAEACL04`；v100 由 ZZZV2 载入
  `AnimeStudio.ACL.DB.dll` 同目录的数据库，v8 由 DB DLL 解码。
- Endfield `AnimClipAclCompressedBuffer` 使用独立 raw-tracks 请求：每个 transform/root/float 段是
  自包含 `compressed_tracks`，worker 校验 size/tag/version/algorithm/type/FNV 后以 database=NULL
  调用同一 DLL。transform 段得到每 track 10 floats，scalar 段每 track 1 float；与 GI 的
  database ABI 分开，不共用校验分支。

## 5. FBX

- 仅 **Binary**，不提供 ASCII。
- `AnimatorFbxBuilder` 在 Core 产出 host-neutral 场景/蒙皮/材质/显式 Clip；
  Native `FbxNativeExporter` 只做 C ABI 调用。
- 默认仍 GLB；Options 显式选择 FBX；贴图仍外置 `textures/*.png`。
- 缺失/加载失败只影响该 Animator，GLB 路径不变。
- 坐标约定：X 镜像位置、`(x,-y,-z,w)` 旋转、`S*bind*S` 矩阵。

## 6. 托管编解码

- 容器：CLR 可容纳的 LZ4/LZ4HC 块由 **K4os.Compression.LZ4**（含字典）解码；超过 CLR 数组
  上限的块由 `Lz4StreamDecoder` 的 raw-block 流式 history ring 解码，不用 LZ4 frame。
  LZMA（7z 移植）、ZstdSharp；解压输出长度必须等于块声明。
  Zstd 已有真实样本的两条路径：Shader 压缩元数据的程序段（Petit Planet 2022.3，codec 1，
  含预设字典）与 Endfield 外部程序 blob；UnityFS **标准块**压缩值 5 的 Zstd 仍无本机样本，
  属理论实现。
- 贴图：BC1–BC7/BC6H、RGBA/RGB/R8/R16/RG/RGB565/4444/Half/Float/RGB9e5；
  PNG 编码/解码托管；DXT1/5 Crunched 由托管 `KevInc.CrnLib` 解码；ETC1/ETC2/EAC、
  ASTC（含 HDR）、PVRTC、ATC、YUY2 由托管 `AssetRipper.TextureDecoder` 解码；
  ETC_RGB4Crunched 也走 CrnLib + ETC1；`ETC_RGB4_3DS`/`ETC_RGBA8_3DS` 按 AnimeStudio 的
  普通 ETC1/ETC2A8 块路径解码（理论假设，真实 3DS 样本待复测）。`ETC2_RGBA8Crunched` 未实现：
  `KevInc.CrnLib` 只暴露 DXT/ETC1 的 CrnFormat，AssetRipper.TextureDecoder 无 Crunch；
  没有可靠托管解码器时不引入 native 依赖。平台 swizzle 同样未实现（无 Unity 官方布局文档，
  AnimeStudio 仅做 XBOX360 字节交换，Switch/PS4 等多来源不一致）。
  BCn 默认仍走 `BCnEncoder.Net`；Options 可切换 BC1/3/4/5/7 到 AssetRipper 后端对照。
  `Preserve HDR` 默认开启：独立 Texture2D 的 RGBAHalf/ASTC HDR 写 Radiance `.hdr`，
  关闭时写 8-bit PNG；Model/Spine/Live2D 纹理仍为 PNG。Raw 导出不受影响。
- 音频：Fmod5Sharp 解析 FSB，NAudio/NAudio.Vorbis 转 WAV；额外支持 PCM24/PCMFLOAT
  WAV 重建和 FSB MPEG 帧转 MP3 后解码；VAG/HEVAG/XMA/AAC/AT9/XWMA/CELT/OPUS 无可靠
  托管解码，WAV 转换会明确提示改用原始负载导出。AAC 在 ISOBMFF 中时按原始 `.mp4` 直出，
  并由 WebView2 直接播放，不转码。Core 不开音频设备。
- 模型：glTF/GLB 托管写入；Mesh OBJ 托管。

## 7. 规则

- 只有 Native 程序集允许 `DllImport`/`LibraryImport`。
- `ProcessMemory.TrimWorkingSet` 是唯一非编解码系统调用，仅由 GUI 的激进内存回收调用；
  失败非致命，不影响解析/导出。
- 原生入口做空指针/长度/架构检查；不跨边界抛异常；返回错误转完整 `Exception`/消息诊断。
- 不在 Native 做业务逻辑，只做字节进/字节出。
- 自包含分发；许可不允许再分发时必须先与用户确认，不能静默改为在线下载。

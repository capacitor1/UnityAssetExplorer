# 04 — 游戏插件与扩展机制

> 核心不认识游戏；游戏差异只通过 `Games/` 的逻辑插件模块 + 具名能力/hints 表达。
> 能力顺序显式；新差异先新增具名能力/插件，不在 Formats/Assets 里加 `if (game)`。
> “插件”是编译期模块，不是外挂 DLL；不引入动态加载。

## 1. 当前插件

- `unity.standard`：标准探测/UnityFS/SerializedFile/无解密；作为默认回退。
- `hoyo.gi.live`：GI Live 显式选择；Blb3/Ooz、旧版 `blk → mhy0/mhy1`、私有 metadata/classID、
  Shader/资源 hints、IndexObject 名称、MiHoYoBinData（无 XOR）。
- `hoyo.hsr`：Honkai: Star Rail 显式选择；串接 `ENCR` `.block`、Mr0k 块解密、Oodle/LZ4
  私有 flags、私有 type 名称、AnimationClip/Animator/Renderer hints、Shader platform-info 布局。
- `enc.arknights.endfield`：Arknights: Endfield Live 显式选择；Endfield VFS
  （加密头/块表、VFS AES、LZ4Inv 数据块）、Endfield per-type hint provider、
  `AnimationClip`/`Animator` 类型插件；不接收 CB1/CB2/CB3 推断。
- `hoyo.zzz`：Zenless Zone Zero 显式选择；串接 `mhy0/mhy1` + `mhynewec`
  header/entry 变换、Oodle/LZ4、ZZZ per-type hint provider、split
  transform/scalar ACL；经典 v8 clip 走 DB DLL 合并路径，HoYo v100 scalar 走
  `AnimeStudio.ACL.ZZZV2.dll`。core 不含游戏名。
- `enc.azurepromilia`：Azure Promilia 显式选择（CBT2/Release 通用）；标准 UnityFS +
  通用 UnityCN 加密（固定 key、Manjuu 签名），SerializedFile 版本串被剥空需声明引擎版本。
  无 ACL、无私有资源布局。
- 其它游戏不铺空模块；需要时新增 `Games/<Family>/<Game>Plugin.cs` + 数据。

## 2. 能力目录

| 能力 | 接口/位置 | 用途 |
|---|---|---|
| 容器探测/展开 | `IContainerHandler` / `IAssetContainer` | 显式顺序尝试；头解析、输入变换、块解密/解压和布局由具体容器内部完成 |
| 块解压 | `IBundleBlockDecoder` / `ManagedBundleBlockDecoder` | 宿主提供的 Ooz 等后端；LZ4/LZMA/Zstd 走托管路径 |
| SerializedFile 策略 | `ISerializedFilePolicy` | 版本/平台/classID codec |
| 类型接管 | `IAssetTypePlugin` | 整个 Type 的私有布局/ACL/解码 |
| 私有字段 | `AssetExtensionBag` | 字符串 key，Core 不读取 |
| 资源 hints | `IAssetHintProvider` / `AssetHints` | 字段布局小差异 |
| 内嵌文本槽位 | `IInlineAssetTextProvider` | 非标准 MonoBehaviour 文本字段（如 GI Spine atlas） |
| catalog 补充 | `ICatalogEnricher` / `IFileCatalogEnricher` | 私有名称/元数据 |
| 导出/预览扩展 | `IAssetExporter` / `IAssetPreviewProvider` | 私有资源表示 |
| 宿主组合 | `GamePlugin` | 按固定顺序注册以上能力；`GamePluginRegistry` 只接受显式 ID |

## 3. 组合顺序

```text
Source → GamePlugin.Containers(显式顺序, 递归展开)
  → 容器内部完成头解析/输入变换/块解密/解压/布局
  → SerializedFilePolicy → Index
  → TypePlugins / Hints
  → CatalogEnrichers
  → Exporters / Previews / InlineTextProviders（按需）
```

- 每个对象按 `IAssetTypePlugin.CanRead` 选择最高优先级插件；没有则用 Standard。
- 插件接收原始对象字节，返回标准强类型资产；私有字段放入 `Extensions`，Core 消费者忽略。

### 类型插件优先级规则

`Priority` 只用于**排序能覆盖同一对象的多个插件**，不是给不同类型的插件排座次。

- 约定阶梯：`int.MinValue` = Standard 回退；`100` = 单游戏唯一插件（当前全部插件）；
  `200+` = 未来出现"同类型多版本/窄接管覆盖宽回退"时的专用插件。
- `AssetTypePluginRegistry` 按 `Priority` 降序、再按注册顺序排序，`Resolve` 取第一个
  `CanRead == true` 的插件，因此同优先级时顺序是确定的。
- **同优先级只有在可能命中同一对象时才算歧义。** 两个插件要共享一个优先级，必须都声明
  `IAssetTypePlugin.ClassIds`（它能接管的 ClassId 集合）且集合不相交；任一方未声明则维持
  严格规则——同优先级直接报错。错误信息会指出冲突的两个插件名。
- 例：HSR / Endfield 的 `*.animation-clip` 与 `*.animator` 同为 100，因为分别只声明
  ClassId 74 与 95，互斥而允许共存。
- 新增插件时优先复用 `100`；只有确实与既有同级插件重叠同一类型时才提高优先级，并在
  文档记录该阶梯位置。

- 容器仍按 `GamePlugin.Containers` 顺序尝试；每步失败可诊断，不静默换插件，
  不做不完整解密探测。
- 输入变换、私有头、块解密和压缩 flags 由具体容器 handler 负责；公共 `IBundleBlockDecoder`
  只提供 Ooz 等解压后端。资源模块只接收 hints；游戏名/ID 不进通用 Core。

## 4. GI Live 实际事实

- 四个 Blb3 包：compression 9/Oodle、3/LZ4HC；Blb prefix 只处理前 128 bytes；相对表基准为字段自身起点。
- 原始 Unity 字符串 `2017.4.30f1\n2` 保留；不能抬整包版本；raw/effective classID/平台分离。
- Texture hash `1D52BB98AA5F54C67C22C39E8B2E400F`：streaming mipmap/priority、UInt64 offset。
- Animator stock 56；GI 在 controller 后追加 12-byte PPtr；已知 hash 必读，其它 Animator 仅“恰好
  剩 12 bytes”时读。
- Material hash `E1EE5B1091AC21B95BAED1351F8FB1C2`：每 TexEnv 后 opaque 4 bytes，Base64 保留。
- Renderer 两 hash：23-byte 控制序列/distance/materialLayers/highestMip；24/28-byte opaque 尾段。
- Mesh hash `7CDA0F2E6742C9B0F2A194EDDE97CBE2`：legacy skin/2017 格式/pack-skin/metrics；不读 2019 字段。
- Controller hash `6226663645CFE20F51EFFE2F89DDB650`：BlendTree triangles(96-byte)+behaviour/
  multithreaded；6092/6092 bytes，TOS127/6 Clip refs/3 unique。
- Clip hash `44EDF634BC7A2AE115F3EC43A2B7787A`：size-tagged relative muscle/48-byte XForm/relative offsets；
  ACL v8 QVV+v100 scalar/database+external bulk 由宿主 DLL/worker 解码。
- 私有 ID 1204/1206 仅恢复名称/Raw，不冒充标准 LODGroup；MiHoYoBinData 1208 无 XOR。
- 旧版 Live `blk`：签名 `blk\0`，keySize 后跟 key 与等长跳过段；seedSize 通常 0x800；
  dataOffset 由解析位置得到（样本 0x2A）。key 经 GISBox 替换、GI 预展开 AES 反变换、
  IV XOR 后与 seed 流异或得到 MT19937-64 seed；XOR pad 长 0x1000。解密流以 `mhy0` 开始，
  Mhy 头/块表使用 GI Mhy SBox/shift/key/mul 解扰，块解压为普通 LZ4；一个 `blk` 可包含
  多个串接 `mhy0`，每个 `mhy0` 通常含一个 CAB SerializedFile 和一个 `.resS`。

## 5. Arknights: Endfield 实际事实

- VFS 头为 8-byte 验证 + 大端字段；`flags=0x243`、`encFlags=8` 样本的 blocksInfo 在 0x30，
  数据在 0x480（`encFlags>=7` 基址 48 + 对齐后的 blocksInfo）。
- 头部 `size` 为 `ROL64(joined, 14) ^ 0xA4F1A11747816520`；正常 VFS 的 `size` 等于
  `dataOffset + Σ compressedSize`。旧 ROR18 解出的假长度只影响 `BlocksInfoAtTheEnd`。
- blocksInfo 先 VFS AES 部分解密再标准 LZ4；数据块使用 LZ4Inv（token 位交错、match offset 大端）。
- `flags & 0x80` 的块是受保护加密块：block entry 多一个 uint32，数据区离线不可还原。
  读取时消耗该 uint32、跳过 `compressedSize`、按 `uncompressedSize` 写零占位，
  保证后续块/节点偏移正确；块内对象为空并产生一条 warning。
- VFS 节点样本为 v22 SerializedFile（2021.3.34f5、TypeTree=true）与 `.resS`。
- `CHK` 是**多个独立 VFS 串接**：必须按每个 VFS 的 blocks 表计算消费长度，剩余部分继续
  交给同一 handler；样本 271,830,902 字节 = 11 个 VFS、5,821 GameObject、1,945 Texture2D。
- Texture2D 有 `m_TextureGroup`；Material TexEnv 有 `m_UVSetIndex`、属性表尾有
  `m_SubsurfaceProfile`；Mesh 有 collision 3 bool、metrics2、bonesPerVertex、packed-101010
  normal；Renderer 额外 character/foliage/platform-shadow/shadow-proxy/per-renderer-lighting 字段。
  `ArknightsEndfieldHintProvider` 按 ClassId 提供这些 facts，其他类型保持 Standard。
- Endfield Animator 由 `EndfieldAnimatorPlugin` 接管；它是标准 Unity 之外的扩展布局：
  controller 后还有 `m_StateOverride`、`m_LodBoneMask`、`m_MorphAvatar`；`m_EnableLOD`、
  `m_CurrentLODLevel`、`m_abilityLevel` 与根运动/稳定标志交错；之后才是
  `m_HasTransformHierarchy`。按 stock offset 读取会把 `m_LodBoneMask.m_FileID`（0）误当作
  `m_HasTransformHierarchy`。大样本 5 个 Animator 修正后全部为 `true`，并各剩 52-byte
  约束/LOD/优化字段尾段；私有字段通过 `Extensions` 暴露。
- `m_HasTransformHierarchy=false` 与 Avatar 骨架是 Unity 通用机制，不是 Endfield 私有：
  Core 用标准 `AvatarView` 解析 Skeleton/SkeletonPose/TOS/HumanDescription，并在 Transform
  层级确实缺失时由 `AvatarSkeletonRestorer` 恢复静态骨架；蒙皮 joint 按 Avatar 索引映射。
  Endfield 的 Avatar 本身按标准布局可完整读取（样本 570/522 节点）。
- Endfield Shader 由 TypeTree 字段与 `ArknightsEndfieldHintProvider` 的 Shader hints 共同识别：
  `m_DescriptorSetParams`、`m_HasSRP/HGECSInstancingVariant`、
  `m_DifferentMaterialCbKeywordNames`、`m_EnableShaderLODStreaming`/`subShaderBlobs`、
  `m_CompressionType`，以及 combined player program record。combined record 的固定头保存
  fragment/vertex 两段 bytecode；D3D11 段是 DXBC（Unity 的 offset-only chunk 表），Vulkan
  段是 SMOL-V。LOD-streaming 的顶层 offsets/compressedBlob 为空时使用
  `subShaderBlobs`（优先 LOD 0）的段表。
- 2026-11-25 大版本后的 Shader 在 `subShaderBlobs` 后新增 per-platform 子程序表和外部
  `.resS` 流式引用（段为 Zstd）：插件启用 `HasStreamingProgramBlob` 并声明
  `StreamingProgramBlobCompression=Zstd`；Core 按结构与 platform 数验证，失败回退旧布局。
  外部 blob 通过 `AssetFile.ResolveExternal` 解析，缺失只影响程序导出。
- console（含 PS5/PS5NGGC）没有公开反编译格式，导出保留完整 bytecode 为带原因和长度注释的
  Base64 opaque 文本；不会让整个 Shader 导出失败。
- Endfield AnimationClip 由 `EndfieldAnimationClipPlugin` 接管；它选择
  transfer/alternate-dense/alternate-type/auxiliary-buffer/transition 布局并返回标准
  `AnimationClipData`。非空 alternate dense buffer 按 nibble 展开为普通 samples。
  compressed 标记的 clip 使用 `m_AclCompressedBuffer`：transform/root/float 均为自包含
  ACL `compressed_tracks`；Native raw-tracks worker 解码 transform 与 float，按 binding path
  和顺序映射为普通曲线。transform 与 float 的帧数/采样率可以不同。root track 保留但不绑定。
  旧式 `m_AclCompressedBuffer` 空、`m_CompressedCurveCount=0` 的 clip 仍走 dense/constant。
  大 `.chk` 实测 50,859 个 clip 全部读取成功，1,026 个 compressed clip 全部可解码。
- ACL 研究：GI 的 `GIACLClip` 是“compressed tracks + database + 相对偏移”，由 ACL database
  解码；Endfield 的 `AnimClipAclCompressedBuffer` 是另一套“transform/root/float buffer +
  子轨 mask + constant indices/values”包装，二者都使用 ACL 的 `0xac11ac11` compressed_tracks，
  但序列化布局和调用方式不同，不能直接复用 GI 的 `DecompressTracks`。

## 6. Honkai: Star Rail 实际事实

- `.block` 是多个 `ENCR` 包的首尾串接；每个 `ENCR` 的 `size` 字段界定自身长度，不是根文件长度。
- `ENCR`：`signature`、`i64 size`、`u32 compressedBlocksInfoSize`、
  `u32 uncompressedBlocksInfoSize`、`u32 flags`；version 6 语义，无 uncompressed-data hash，
  SR group 不执行 blocks-info 的 16 字节对齐。
- blocks-info 压缩：flags & 0x3F 的 0/1/2/3 为 None/LZMA/LZ4/LZ4HC，5 为 LZ4+Mr0k。
  数据块 5=LZ4+Mr0k、6=Oodle、7=Oodle+Mr0k；Mr0k 只在块首为 `mr0k` 时解密。
- Mr0k：前 4 字节 magic；key1@4、key2@0x74、key3@0x84；key2 ^= IV；key1/key3 经
  AnimeStudio 的预变换 AES 逆变换后 key1 ^= key3；seed = seed2 ^ seed1 ^ (seed1 + len - 20)；
  block-key 1024 bytes；解出从 0x14 开始。
- 当前 18 个 `.block` 样本：86 Texture2D、39 Sprite、1382 Mesh、121 MeshRenderer、
  3 SkinnedMeshRenderer、7 Material、55 AnimationClip、2 Animator、2 AnimatorController；
  Texture2D/Sprite/Mesh/Material 使用标准布局，读取/导出全部通过。
- AnimationClip：`MHYACLClip` 在 DenseClip 后读取 `int32 wordCount`（×4 字节）、对齐、
  `CurveCount`、`ConstCurveCount`；muscle 后读取 `m_AclClipData`（int32 字节数，无对齐）、
  `m_AclBindings`、`m_AclRange`；`m_IndexArray` 是 Int16。事件表后 4 字节未解释，
  样本恒为 0，按 opaque trailer 保留。50 个 Luocha clip + 5 个 b528 clip 均精确消费。
- Animator：controller 后插入 `m_MotionSkeletonMode`(int32)，之后回到 stock
  culling/update/root-motion/hierarchy 布局；样本 2/2 末尾另有 16 字节，按 opaque tail 保留。
  修正后 `m_HasTransformHierarchy=true`、`m_ApplyRootMotion=false`。
- Renderer：sorting 字段后读 `RenderFlag`(u32)，`7C19C750132203FDCFA2DB7F9424523E`
  （MeshRenderer）与 `3086DE02B7269C6DE7E840C57C244649`（SMR）随后还有
  `m_StreamingMipmapBias`(float)。SMR 末尾固定 13 字节（Vector3(1,1,1)+bool），
  按 opaque trailer 保留。
- AnimatorController 在 clip 表后固定 16 字节（null PPtr + Int32 1）；用
  `HasTailTrailer` 声明后，2/2 精确消费。
- HSR ACL 由 `AnimeStudio.ACL.SR` 的 `DecompressClip` ABI 解码，不是 GI 的 database
  或 Endfield 的 compressed_tracks；插件通过 `IAclDecoder.DecodeUniformlySampled` 使用
  AclWorker 的 SR 单请求模式，Core 按 `[streamed][dense][ACL][constant]` 映射通道。
  当前 55/55 样本 clip 解码并导出 `.anim` 成功。
- Shader 实际布局（803/803 样本）：texture 参数额外 register-space/bind-count 与
  sampler-space，buffer 参数额外 register-space/bind-count，pass 额外 multi-draw bool；
  pass tags 后有关键字状态 mask；platform 数组前 `m_UseExternalBlobs` + LOD 数组；
  platform-info 记录替代 flat tables；非可修改纹理为无名 PPtr；`m_ShaderIsBaked` 后
  还有 Int32。代码段是带 `m_CompressDictionary` 预设字典的 LZ4 block，DXBC 直接反汇编。
  1 个 external-subshader-blob shader 只导出 ShaderLab 元数据并明确提示代码未解码。

## 7. Zenless Zone Zero 实际事实

- 样本 `.blk` 是多个 `mhy1` 串接；文件头 4 字节签名、8 字节 mhy 头、header/entry
  都使用 `mhynewec`，与 GI 的 Mhy S-box 链不同。`mhy1` header 从 0x30 起、entry
  前缀 0x1C；`mhy0` 分别为 0x20/0x0C。blocksInfo 与数据块的 Oodle/LZ4 由首字节
  `0x8C` 决定；所有样本为 Oodle。
- SerializedFile 为标准 2019.4 v22，TypeTree=false，私有布局由 type hash/hint 提供：
  Texture2D `m_IsPreProcessed`/`m_IsCompressed`/external mip index；Mesh metrics/
  compression/BVH 尾段；Material `m_EnabledPassMask`（hash 6BDB…）；Renderer
  Hi-Z/高着色率/光追 mask 与 SMR `m_CullingDistance`；SMR `m_SortingFudge`；
  Avatar `m_UseNextLevelForRootMotionSkeleton`；AnimatorController ZZZ transition
  字段与 hash 986… 的 `m_TypeID`。Animator/Mesh/MeshRenderer 的尾部字节按
  AnimeStudio 的实际消费边界保留为 opaque，不猜语义。
- AnimationClip 的 `m_ClipData` 是 split ACL：transform v8 `qvvf` + 16 字节对齐
  scalar v100 `float1f`，metadata 为 `AC11DB01` v100，bulk 在 `.resS`。经典武器
  clip 为 v8 transform+scalar 且无 database，使用 DB DLL 分别解码后按帧合并。
  ZZZV2 的参考源码补上了 scalar database 分支；旧预编译 DLL 会崩溃。
- Shader 样本 `miHoYo/Scene/Lit` 的 platform 0 是 D3D11、platform 1 id 为 25（2019.4
  枚举外）并携带 PS5NGGC/console 程序；Core 将未知 platform id 25 的 console 程序
  保留为 Base64 opaque，metadata 的 D3D11CombinedStage 记录按实际 stage 类型导出。
- 当前样本 7 个：98 AnimationClip、3 Animator、3 Avatar、4 Texture2D、5 Mesh、10 Material、
  119 Renderer（108 MeshRenderer + 11 SkinnedMeshRenderer）、3 AnimatorController、1 Shader；
  读取/导出通过。Sprite 本批样本没有，保持标准布局。

## 7.1 Azure Promilia 实际事实

- 样本为多 `UnityFS` 串接（单文件 16 个 `.r` 样例，`size` 字段小于文件长度，需按各 bundle
  `size` 依次解析）；header 大端、version 8、`unityVersion='5.x.x'`、`unityRevision='0.0.0'`。
- archive flags 固定 `0x643` = LZ4HC(3) + `BlocksAndDirectoryInfoCombined(0x40)`
  + `BlockInfoNeedPaddingAtStart(0x200)` + `UnityCNEncryption(0x400)`。
- header 之后紧跟 UnityCN 记录（0x46 字节）：`u32` + info(16)+infoKey(16) + 1 + sig(16)+sigKey(16) + 1；
  签名解密为 `#$manjuuunity*!@`（Manjuu 变体）。key 固定
  `7a346c32336268352333356826333231`（CBT2 与 Release 通用）。
- `Index`/`Sub` 由 info 记录经 AES-ECB(key) XOR + nibble 展开得到；实测 `Index` 为恒等表。
- blocksInfo **不加密**，从 UnityCN 记录后 16 字节对齐处（样本 0x80）按 archive 压缩类型
  （LZ4HC）解压；block 表与节点表均为大端。
- 数据块从 blocksInfo 之后 16 字节对齐处（样本 0x100）开始；块 flags 为 `0x103`
  （LZ4HC + `0x100`）或 `0x100`（未压缩）。**仅 LZ4 块执行 UnityCN 解密**，未压缩块原样拷贝。
- 每块解密起点为该块在块表中的序号，`DecryptBlock` 每读一个长度记录就把序号 +1（记录内
  按字节自增不回传）。解密后再 LZ4 解压。
- SerializedFile 为 v22（LargeFilesSupport，48 字节头），`unityVersion` 被剥为 `0.0.0`，
  需声明 `2022.3.62f3`；platform 19、TypeTree 有。
- 样本实测：16/16 bundle、1339 条目（496 AssetBundle、204 AnimationClip、196 Material、
  166 Mesh、155 Texture2D、35 Sprite、9 Cubemap）；155/155 Texture2D 与 166/166 Mesh 读取通过。
- AnimationClip 除标准布局外，在 `m_MuscleClip` 与 `m_ClipBindingConstant` 之间多一组私有
  ACL 头：`m_AclFormatVersion`/`m_AclFlags`/`m_AclTrackCount`/`m_AclSampleCount`（UInt32）、
  `m_AclSampleRate`（float）、`m_AclBlob`、`m_AclTrackPathHashes`（两个字节数组，实测为空）。
  由 hint `animationClip.hasMuscleAclHeader` 声明，Core 只消费固定 20 字节 + 两个数组长度，
  不解码内容。样本中 204/204 clip 精确消费。
- `m_StreamedClip.data` 是 Unity 原生帧编码（每帧 `float time` + `int32 keyCount` +
  每 key `int32 index` + `float[4] coeff`；首帧 time 为哨兵 `FF FF 7F FF`），
  **不是** ACL `compressed_tracks`。`AnimationCurveDecoder.ReadStreamed` 将哨兵帧视为正常
  标记、跳过后继续解码，并产生一条 Warning；不再把 NaN 当作损坏或人为限制。
  布局修正后 204/204 clip 直接解码出曲线（合计 131,979 条）。

## 8. 新增能力流程
1. 用加载诊断/手动加载定位失败阶段；2. 判断属于哪类能力；3. 在 `Games/` 组合/数据化；
4. 用真实/最小样本手动验证；5. 更新 `04/13` 和状态文档。禁止复制 `BundleFile`/加 GameType 分支。

## 9. 边界

- 其余 HoYo/UnityCN/Naraka 等未实现；Endfield CB1/CB2/CB3 未铺插件，不先猜私有差异。
- Avatar 已按标准布局实现；真实 optimized（Transform 被移除）蒙皮模型与 ACL 其它版本/
  私有 LOD 待真实样本复测。

# 13 — Unity / GI / Live2D 格式事实

> 只保留实现当前格式所需事实。未验证项不要当作已支持；不设 UAE 软件级上限（D-047）。

## 1. 字节序与基本约定

- UnityFS 头/块表/目录：大端。
- SerializedFile 头：大端；元数据/对象按 `m_Endianess`（现代通常小端）。
- TypeTree 字符串缓冲：小端；资源数据通常小端。
- 每个 cursor 显式带字节序，不共享 `Position`。
- ObjectInfo `byteStart` 为绝对偏移；v14+ pathID 4-byte 对齐。

## 2. 容器

### 2.1 UnityFS

```text
cstring signature ("UnityFS"/"ENCR")
u32 version (6/7/8)
cstring unityVersion / unityRevision
i64 size
u32 compressedBlocksInfoSize / uncompressedBlocksInfoSize / flags
```

- `flags & 0x3F` blocksInfo 压缩；`0x40` 合并目录；`0x80` blocksInfo 在末尾；
  `0x200` 对齐；`0x400/0x1000` UnityCN 标记。
- blocksInfo：hash + blockCount + (uncompressed,compressed,flags) + nodeCount +
  (offset,size,flags,path)；节点 offset 相对解压后块区。
- 多 bundle/串接用 `header.size` 界定；`size` 大于实际源长度直接报截断，不再回退到源长度。
  支持 header version 6–8；未知版本明确报错。压缩值 0 None、1 LZMA、2 LZ4、3 LZ4HC、
  5 Zstd/私有；Zstd 为理论实现，LZHAM 未实现。压缩值 9 只在 GI Blb3 的独立 handler 中表示
  Oodle，通用 UnityFS 不把它当 Oodle。

### 2.2 GI Live Blb3 / 旧版 blk

- Blb3：`42 6c 62 03`，前缀 metadata/seed/私有变换；Oodle/LZ4HC。
- 旧版 `blk`：`62 6c 6b 00` + i32 keySize + key/key-skip + i16 seedSize；dataOff 通常 0x2A；
  GI SBox + 预展开 AES 反变换 + IV，MT19937-64 生成 0x1000 XOR pad；流首为 `mhy0/mhy1`。
- Mhy0/1：`mhy0|mhy1` + u32 blocksInfoSize；头部 GI Mhy 解扰后从 0x20/0x30 读取
  MhyUInt/MhyInt/MhyString 表；块为 LZ4（或 Oodle），mhy0 块前缀 12、mhy1 前缀 28。
- 一个 `blk` 可包含多个串接 `mhy0`，每个通常含一个 CAB SerializedFile 和一个 `.resS`。

### 2.3 Arknights: Endfield VFS（`.chk`）
- 8-byte 头验证 + 大端指纹字段；`encFlags>=7` 时数据基址 48，否则 40。
- 头部 `size` 为 `ROL64((size1 ^ size2 ^ 0xDAD76848) << 32 | size2, 14) ^
  0xA4F1A11747816520`（原生是 `ror 50`，等价于左旋 14）；旧 ROR18 会得到
  `0xE370...` 的假长度。正常 VFS 的 `size` 等于 `dataOffset + Σ compressedSize`。
- blocksInfo 经 VFS AES 部分解密 + 标准 LZ4；数据块 flags=5 时 LZ4Inv。
- LZ4Inv token：低/高 nibble 交错，match offset 为大端。
- block entry 正常为 10 字节；`flags & 0x80` 的“受保护块”在索引里**多一个 uint32**，
  数据区是加密块，离线无法还原。读取时必须：消耗该 uint32 保持后续 entry/node 对齐；
  跳过 `compressedSize` 字节；按 `uncompressedSize` 写零占位。落在该块内的对象为空。
  实测 `0x1BE9ACD5` 的 3 个受保护块该字段同为 `0xB0C1DD0B`，说明它是每个 VFS 共用的
  标识/种子，不是逐块独立值；AnimeStudio/EndfieldStudio 也只用它对齐、不做解密。
- `.chk` 是多个 VFS 顺序串接；每个 VFS 的消费长度 =
  `dataOffset + Σ compressedSize`，blocksInfoAtEnd 时还取
  `blockInfoOffset + compressedBlocksInfoSize` 的较大值。不能用根 source 长度作为容器长度。

### 2.4 Honkai: Star Rail `.block` / `ENCR`

- `.block` 是多个 `ENCR` 包首尾串接；每个包的 `i64 size` 是自身长度。
- `ENCR`：4/5 字节签名、`i64 size`、`u32 compressedBlocksInfoSize`、
  `u32 uncompressedBlocksInfoSize`、`u32 flags`；version 6 语义，无 uncompressed-data hash，
  blocks-info 不 16 字节对齐。
- blocks-info flags & 0x3F：0 None、1 LZMA、2 LZ4、3 LZ4HC、5 LZ4+Mr0k；blocks-info 可在头后
  或包尾（0x80）。
- blocks-info 内部顺序：`blockCount` + `blockCount × (uncompressedSize, compressedSize, flags)`
  + `nodeCount` + `nodes`；block 表后**直接**是 nodeCount，没有额外的 4-byte block-count。
  多读 4 字节会把 nodeCount 错读成 0，表现为容器成功打开但 0 文件、0 诊断。
- 数据块 flags：0 None、1 LZMA、2/3 LZ4、5 LZ4+Mr0k、6 Oodle、7 Oodle+Mr0k。
- Mr0k：`mr0k` magic；key1/key2/key3 位于 0x04/0x74/0x84；key2 ^= 16-byte IV；
  key1/key3 使用 AnimeStudio 预变换 AES-128 逆变换，key1 ^= key3；
  seed = seed2 ^ seed1 ^ (seed1 + len - 20)，block-key 1024 bytes；返回 0x14 起的 payload。
- 当前样本的 blocks-info 是 LZ4HC，数据块 6/7；Oodle 由宿主注册的 Ooz 解码器处理。

### 2.5 Zenless Zone Zero `mhy0/mhy1` + `mhynewec`

- 文件是多个 `mhy0/mhy1` 串接；每个 mhy 的消费长度 = `8 + blocksInfoSize +
  Σ block.compressedSize`，其后零填充也计入，剩余字节继续作为下一个 mhy。
- 与 GI 旧 Mhy 共享外层签名，但 header/entry 的 scramble 是 `mhynewec`：
  `chunk[4..20)` 先走 GI S-box/GF256 三轮；`[4..12)` 必须是 `mhynewec`；若
  `blockSize > 35`，再解 `[20..36)`，以 `[0..16)` 为 AES-128-ECB key 加密
  `[20..36)`，`[0..4) ^= cipher[0..4)`，再从 `20 + rounded(entrySize,16)` 到
  `blockSize` 做 RC4（key `[20..28)`、operation `[28..36)`）。
- `mhy0` header 从 0x20 读 mhy 长度、entry 前缀 12；`mhy1` 为 0x30/28。
  长度字段是 7 字节 MhyUInt，节点路径字段 0x105。
- blocksInfo 与数据块均由首字节 `0x8C` 判定 Oodle，否则 LZ4；当前样本为 Oodle。
- ZZZ AnimationClip 的 `m_ClipData` 是 split ACL：u32 transform size + transform
  `compressed_tracks`，16 字节对齐后是 u32 scalar size + scalar `float1f`
  `compressed_tracks`，随后是 `m_CurveCount` 与 database metadata byte array；
  bulk 由 StreamingInfo 指向 `.resS`。经典武器 clip 为 v8 transform+scalar 且无
  database；角色 clip 为 v8 transform + v100 scalar + v100 database。
- ZZZ Shader 的 platform id 25 不在 2019.4 枚举中，但携带 PS5NGGC/console 程序；
  导出时按 console opaque 处理。

## 3. SerializedFile / TypeTree

- v22+：旧头字段后覆盖 metadataSize/fileSize/dataOffset（i64 风格）。
- v23（6000.5）：48-byte 大文件头；TypeTree `blobHash[16]+blobSize+"mhtt"+version23+
  nodeCount+stringBufferSize+nodes`，`blobSize` 必须精确。
- 元数据顺序：unityVersion、targetPlatform、enableTypeTree、types、bigID、objects、
  scripts、externals、refTypes、userInformation。
- 无 TypeTree 用版本化内置布局；未知类型 raw + 诊断。
- 对象体精确消耗：不足/多余都失败，不写“看起来合理”的数据。
- TypeTree JSON 的 float/double 若为 NaN/Infinity，数值槽写 0 并追加 `${key}.IsNaN`（或
  `.IsInfinity`）诊断布尔值，不静默丢失非有限值。

## 4. Texture2D

- 有 TypeTree 时按字段存在性判断；无 TypeTree 才按版本。
- `m_ForcedFallbackFormat`/`m_DownscaleFallback`：**2017.2 ≤ version < 2023.2**；
  Unity 5.x 与 2023.2+/6000 不得读取。
- `m_IgnoreMasterTextureLimit`→`m_IgnoreMipmapLimit`、mipmap group name 按版本/TypeTree。
- `imageDataSize==0` 且版本 ≥5.3 时读 StreamingInfo（offset 32/64 位、size、path）；
  否则读 inline 数据。
- top-down 输出：非压缩按行翻转；BCn 先解码逻辑像素再整行翻转；奇数高度按 4×4 填充。
- 支持 BC1–BC7/BC6H、RGBA/RGB/BGRA/ARGB/R8/R16/RG/RGB565/4444/Half/Float/RGB9e5。
- DXT1Crunched/DXT5Crunched：托管 `KevInc.CrnLib` 解码为 DXT1/DXT5 后走现有 BCn 解码。
- ETC1/ETC2/EAC、ASTC（含 HDR）、PVRTC、ATC、YUY2 由托管 `AssetRipper.TextureDecoder`
  解码；ETC_RGB4Crunched 由 CrnLib 得到 ETC1 块后走 ETC1 解码。ETC2_RGBA8Crunched、
  ETC 3DS 布局仍未实现。无真实游戏样本的格式为理论实现，拿到样本后复测。
- BCn 默认仍用 `BCnEncoder.Net`；Options 可切换 BC1/3/4/5/7 到 AssetRipper 后端。
- `Preserve HDR` 默认开启：独立 Texture2D 的 RGBAHalf/ASTC HDR 导出 Radiance `.hdr`；
  关闭时导出 8-bit PNG。Model/Spine/Live2D 纹理引用固定为 PNG。
- GI Texture hash `1D52BB98AA5F54C67C22C39E8B2E400F`：streaming mipmap/priority、UInt64 offset。

## 5. Sprite / SpriteAtlas

- 到 `m_RD.downscaleMultiplier` 停止；后段 Physics/Bones 不影响裁剪。
- `textureRect` bottom-left；top-down `top=H-(y+h)`，floor/ceil 后夹紧。
- packed FlipH/V/Rotate180/Rotate90；top-down Rotate90 = 顺时针 90。
- Tight mask 用 Sprite 几何并集，PPU/pivot/trim 参与；外侧 RGBA=0。
- Atlas key = GUID+localIdentifier；显式优先，空指针反向关联，master 优先，歧义拒绝。

## 6. Mesh

- 顺序：name、legacy 16-bit、submeshes、BlendShape、bindPose/bone hashes、
  bone AABB(v2019+)、compression、index format、index buffer、VertexData/legacy skin、
  CompressedMesh、AABB、碰撞、metrics、StreamingInfo(v2018.3+)、MeshLodInfo(6000.2+)。
- `firstByte` 是字节偏移；16-bit /2，32-bit 再 /2。
- 2018.2 起通道顺序变化；stream 16-byte 对齐；dataSize 是字节。
- 外部 `.resS` 用 offset/size slice；压缩 normal/UV/triangle 可分别覆盖。
- `m_BindPose` 的 16 floats 在文件里是 row-major（e00..e03,e10..e13,...），所有 Unity 版本
  （不区分 GI）都转置为 column-major 后再写 glTF/FBX；不转置会把平移留在矩阵最后一行。
- 6000.2+ 末尾 `MeshLodInfo`：LodSelectionCurve(2 floats)、`m_NumLevels`、
  `m_SubMeshes[].m_Levels[]`（每项 indexStart/indexCount 两个 UInt32）。
- 6000.2+ 可为刚性蒙皮省略全 1 的 BlendWeight 通道；只剩单分量 BlendIndices 时按权重 1 解码。
- OBJ：X 取反、绕序反转、`g name_i`、NaN→0、真实 UV、baseVertex；从 `o <name>` 开始，
  不写工具/版本注释。
- GI Mesh hash `7CDA0F2E6742C9B0F2A194EDDE97CBE2`：legacy skin/CurrentChannels/2017 表格；
  indexFormat 前 pack-skin flag、metrics、对齐 bool；不读 2019 boneAABB/变量权重。
- Endfield Mesh：collision 3 bool、metrics2、bonesPerVertex、packed 10:10:10 normal。

## 7. AudioClip / Font / VideoClip

- AudioClip：5.x 与 2020+ 字段；外部 `.resS`/offset/size 或 inline；默认原样导出 FSB，
  可选 WAV（Fmod5Sharp/NAudio）；预览/播放不初始化导出设备。
  Fmod5Sharp 对部分编码（实测 IMA ADPCM / XBOX 4-bit IMA）重建出的 RIFF/WAVE 把 `RIFF`
  与 `data` 长度字段留为 0（PCM16 则已填好），而 NAudio 用 `RIFF` 长度界定 chunk 扫描范围，
  为 0 时不会进入扫描，直接抛 “No fmt chunk found”。因此重建后按实际 chunk 布局补写为 0 的
  `RIFF`/`data` 长度（非 0 值不动）；`fmt ` 为 18 字节 WAVEFORMATEX 时 NAudio 可正常读取。
  写 WAV 时按 `BlockAlign` 取整读取块大小，满足 NAudio “整块读取”约束。
  ADPCM 由 Fmod5Sharp 展开为 16-bit PCM 输出。
- Font：5.5+ 分组与旧版分支；`m_FontData` slice；OTTO→.otf，否则 .ttf。`m_FontData` 为空但
  `m_CharacterRects` 非空时是自定义位图字体：CharacterInfo 为 41 字节（对齐到 44），
  uv 为图集归一化坐标，vert 为像素矩形；图集优先 `m_Texture`，否则默认 Material 的
  `_MainTex`。导出为图集 PNG + 字形度量 JSON；没有图集时只写 JSON。
- VideoClip：外部 `.resource`/inline；按 `m_OriginalPath` 后缀原样导出。

## 8. GameObject / Transform / Renderer

- GameObject：组件 PPtr 数组→layer→name→tag→active；不以 m_Name 开头。
- Transform：GO→local TRS→children→father；RectTransform 追加 anchor/pivot 等。
- Renderer：版本分支；2023.2+ 两个 mesh stream；GI 已知 hash 有 23-byte 控制序列/
  24/28-byte opaque 尾段，按声明保留。
- `MeshRenderer` 2022.3 player 在 `m_AdditionalVertexStreams` 后还有一个 12-byte PPtr；
  仅当剩余恰好为一个 PPtr（加声明的 opaque trailer）时读取。
- SkinnedMeshRenderer：6000.2 在 `m_SmallMeshCulling` 后插入 `m_ForceMeshLod`(SInt16)+
  `m_MeshLodSelectionBias`(float)；6000.3 在 `m_SortingOrder` 后插入 `m_MaskInteraction`(int)。
- Endfield Renderer：额外 character/foliage/platform-shadow/shadow-proxy/per-renderer-lighting；
  SMR 有 12-byte opaque trailer。

## 9. Material / Shader

- Material：name→Shader PPtr→关键字→tags→TexEnv/Ints/Floats/Colors；
  GI hash `E1EE5B1091AC21B95BAED1351F8FB1C2` 每个 TexEnv 后 4-byte opaque，Base64 保留。
- Shader：≤5.4 script+compressed；5.5+ parsed form；GPU entry i32 版本/类型/关键字/code；
  DXBC 搜索 magic + chunk 校验后交 D3DDisassemble；GLSL/Metal 文本；SMOL-V→SPIR-V 托管反汇编。
  SMOL-V header 的 version 高 8 位是编码版本、低 24 位是 SPIR-V 版本。编码版本 0/1 都使用
  zigzag Decorate 增量与 MemberDecorate 合并记录（`count` + 成员索引/decoration/Offset 增量，
  可选长度），版本 1 的操作码表扩展到 367 项；编码版本 0 还可能是无版本标记的 2016 布局
  （Decorate 原始增量、无合并记录），解码器先按现代布局精确长度校验，失败再回退。
  PS5/console 没有公开格式：完整 Base64 + 原因注释，绝不因不可反编译而中断导出。
- Endfield Shader（TypeTree/hints）：descriptor-set 参数、额外 pass 布尔、
  `m_DifferentMaterialCbKeywordNames`、`m_EnableShaderLODStreaming` + `subShaderBlobs`
  （LOD 0 优先）、`m_CompressionType`。combined player program 在关键字后是固定头：
  `[codeLength][flags][secondOffset][secondSize][firstOffset][firstSize]`，随后是
  fragment/vertex 两段 bytecode（D3D11=DXBC，Vulkan=SMOL-V）；offset 相对 code payload。
  DXBC 的 chunk 表可为 Unity 的 offset-only 形式（`32 + i*4`）。
- Endfield 2026-11 新版 Shader tail：`subShaderBlobs` 后依次是
  `uint32 count` + `count × (uint32 length + byte[length])` per-platform 子程序表
  （每表 `uint32 count` + 12-byte `{offset,length,segment}`，offset/length 指向解压后的段），
  然后 `{uint64 offset; uint32 size; string path}` 指向 `.resS` 中的程序 blob；
  之后才是 platforms/offsets/compressedLengths/decompressedLengths/compressedBlob/
  stageCounts/`m_CompressionType`/dependencies/nonModifiableTextures/baked。LOD 模式下
  顶层段表为空，程序段表来自 `subShaderBlobs`，段数据为 **Zstd** 帧
  （`28 B5 2F FD`；2 个平台=2 帧）。旧版没有这段前缀，`subShaderBlobs` 后直接 platforms。
- GI Shader hash `8EA866E8248B6A3228054C208F671D38`：split/additional、24-byte SubProgram、
  12-byte Pass、36-byte opaque footer。
- Endfield Material：TexEnv `m_UVSetIndex`，属性表尾 `m_SubsurfaceProfile`。
- HSR Shader（803/803 实测）：texture 参数在 index 后加 register-space/bind-count，
  在 sampler index 后加 sampler-space；buffer 参数加 register-space/bind-count；
  pass 在 instancing flags 后加 multi-draw bool，tags 后加 UInt16 keyword-state mask；
  shader 在 platform 数组前有 `m_UseExternalBlobs`(bool+align) + `m_SubShaderBinaryDataLODs`
  数组；platform 段是 `ShaderPlatformInfos`（info/code offsets/lengths、compress
  dictionary/mask、blobs）；非可修改纹理是无名 PPtr；`m_ShaderIsBaked` 后还有一个 Int32。
  代码段为 LZ4 block，匹配可引用 `m_CompressDictionary` 预设字典；DXBC 段交 D3DCompiler。
  1 个 external-subshader-blob shader 只导出 ShaderLab 元数据并提示代码未解码。

## 10. MonoBehaviour / MonoScript

- 对象体：GO PPtr→enabled+align→Script PPtr→m_Name；editor prefix 另加 HideFlags+2 PPtr。
- 布局优先级：TypeTree→Managed 程序集只读元数据→raw `.bytes`。
- 程序集不执行代码；`consumed==size` 才输出 JSON；`[SerializeReference]`/未知容器失败 + raw。
- 缺失程序集/布局不符固定 raw；不提供关闭开关。
- 游戏插件可以整类型接管 MonoBehaviour，返回标准 JSON/扩展字段。

### 10.1 MonoScript（ClassID 115）

- 对象体：`m_Name`（源资产名/文件名）→`m_ExecutionOrder`（Unity ≥3.4）→
  `Hash128 m_PropertiesHash`（Unity ≥5.0，之前 4 bytes）→`m_ClassName`→
  `m_Namespace`（Unity ≥3.0）→`m_AssemblyName`；Unity <3.0 另有 `m_PathName`。
- 不包含源码正文、源码路径、行号或方法信息；`m_PropertiesHash` 只用于变更检测。
- 源码重建：按 `m_AssemblyName` + `m_Namespace`.`m_ClassName` 在用户显式选择的 Managed
  程序集中找类型，用 ILSpy 反编译整个类型。结果是重建 C#，注释/格式/局部变量名不再是原样。
- IL2CPP/保护构建没有可用的托管 IL；仅元数据、没有方法体的引用程序集也会被识别并拒绝。
  不按名称/内容猜测，也不扫描全盘或自动查找相邻/父级 `Managed`、`*_Data` 目录；
  没有用户选择时明确诊断后 raw。
- 程序集读取只读、不执行代码；MonoScript 与 MonoBehaviour 共享同一个用户选择的 Managed
  目录，但布局缓存仍属于 MonoBehaviour。

## 11. 动画：Animator / Avatar / Controller / Clip / ACL

### 11.1 Animator

- 标准：Behaviour prefix→GO→enabled→Avatar/controller→culling/update→root motion；
  stock 2017.4 56 bytes；GI 在 controller 后加 12-byte PPtr。
- 6000.2/6000.3 的 Animator 类布局与 6000.0 相同；模型拉伸来自 Mesh bind pose 顺序，
  不是 Animator 字段变化。
- Endfield 扩展布局（2021.3 样本 TypeTree 实测）：controller 后
  `m_StateOverride`/`m_LodBoneMask`/`m_MorphAvatar` 三个 PPtr；随后 culling/update；
  root motion 后 `m_EnableLOD`，再 linear-velocity/stabilize；之后
  `m_CurrentLODLevel`(uint)+`m_abilityLevel`(int)；`m_HasTransformHierarchy` 在 0x60。
  其后还有 LOD/rig/skeleton-constraint 向量、opt-binding/job/corrective/pose-driver 字段。
  按 stock offset 会误读 `m_HasTransformHierarchy`。

### 11.2 Avatar

- 标准：name→AvatarSize→AvatarConstant（Skeleton、SkeletonPose、DefaultPose、
  SkeletonNameIDArray、Human、index arrays、root-motion skeleton）→align→
  TOS(hash→path)→2019+ HumanDescription。
- `Skeleton.m_ID` 与 TOS key 对应；`m_AvatarSkeletonPose` 的 XForm 是 local TRS。
- `m_HasTransformHierarchy=false` 时可用它恢复被“Optimize Game Objects”移除的骨架；
  蒙皮 joint 按 Avatar 索引映射。

### 11.3 AnimatorController

- name→runtime ControllerSize→state arrays→TOS→Clip PPtr；2023.2+ trailer。
- GI hash `6226663645CFE20F51EFFE2F89DDB650` 在 BlendDirectData 后有 triangles/behaviour/
  multithreaded 尾。

### 11.4 AnimationClip

- name/flags/curves→packed rotations→TRS/float→PPtr curves→sample/wrap/bounds→muscle→
  bindings→events→streaming；`MuscleClipSize` 是运行时大小。
- GI Clip hash `44EDF634BC7A2AE115F3EC43A2B7787A`：size-tagged relative muscle、48-byte XForm、
  相对 offset、固定头/块头；完整保留未解释区段。
- Endfield Clip 额外字段：`m_TransferCompressed`、`m_aclType`、`m_AclCompressedBuffer`、
  clip-tag/transition tail、`m_CompressedCurveCount`。由插件选择布局。

### 11.5 ACL 三种不同结构

| 结构 | 出现位置 | 语义 |
|---|---|---|
| `GIACLClip` | GI | tracks offset + database offset + curve count；ACL database 解码 |
| `ACLDenseClip` | Endfield/ExAstris | base DenseClip 后 `m_ACLType`、ACL byte array、4 factor、4 count；nibble 展开 |
| `AnimClipAclCompressedBuffer` | Endfield | transform/root/float buffers、sub-track masks、constant indices/values；transform/float 为自包含 ACL `compressed_tracks`，raw worker 解码 |

- `ACLDenseClip` 规则：`type>>2` 个 nibble/值，nibble 高位在前；值 0 → -1；
  其余 `((raw/factor)-0.5)*2`；`m_CompressedCurveCount` 随其后。
- ACL 原生：transform v8/type12 QVV 10 channels；scalar/database v100/type0；database tag
  `0xAC11DB01`；external `.resS` bulk；不支持版本明确失败，不写空 ANIM。
- GI ACL 与 Endfield ACL 不是同一封装，不能混用解码器。
- Endfield raw tracks：header `size/hash/tag 0xAC11AC11/version/algorithm/type`；
  hash 为 FNV-1a over `[8,size)`；Unity 数组可带尾部 padding，declared size 可小于数组长度。
  transform type 12 解码为每 track 10 floats（quat4+trans3+scale3），scalar type 0 为 1 float/track。
  transform 与 float 的 frames/rate 可不同；root track 保留但不参与 binding 曲线。
- ACL 的格式/校验/输出语义不因独立 Console 宿主改变：Native 客户端启动
  `UnityAssetExplorer.AclWorker.exe`，GUI 不包含 worker 入口或协议；仍每请求隔离与退出回收。

### 11.6 HSR AnimationClip / Animator / Renderer

- AnimationClip `Clip`：StreamedClip → DenseClip → `MHYACLClip`（int32 wordCount ×4、对齐、
  CurveCount、ConstCurveCount）→ ConstantClip。
- HSR `ClipMuscleConstant` 的 `m_IndexArray` 是 Int16（样本 hash
  `AC7ACA4D7AF2D1C1A4498E0FC82DA456` 等）；无 TypeTree 时优先按已知 hash，未知 hash
  只做两种宽度的精确消费重试。
- muscle 后：`m_AclClipData`（int32 字节数，无对齐）、`m_AclBindings`（GenericBinding）、
  `m_AclRange`（2 floats），然后才是标准 binding table。
- 事件表后固定 4 字节（样本恒 0）；参考实现未读取，按 opaque trailer 保留。
- Animator：controller 后为 `m_MotionSkeletonMode`(int32)，再 culling/update；
  样本末尾 16 字节按 opaque tail。
- Renderer：sorting 后 `RenderFlag`(u32)，`7C19...`/`3086...` 后还有
  `StreamingMipmapBias`(float)；SMR 末尾 13 字节保留。
- 含有非空 HSR ACL 的 clip 由 `AnimeStudio.ACL.SR` uniformly-sampled ABI 解码；Core 的
  通道顺序为 `[streamed][dense][ACL][constant]`，与 GI/Endfield 不同。55/55 本地 clip
  已解码并导出 `.anim`。

## 12. Live2D / Cubism

- Unity 6000.4 样本无 TypeTree；`Live2D.Cubism.dll` 只用于类型名识别，不执行。
- `CubismMoc._bytes` 是完整 MOC3；`CubismFadeMotionData.ParameterCurves` 是 motion3 唯一
  参数曲线来源；Keyframe 7×4 bytes，AnimationCurve 后跟 pre/post infinity + rotation order。
- `CubismDisplayInfoParameterName.Name` 是 display name，id 取 GameObject 名；
  `CubismHitDrawable.Name` 可空，回退 GameObject 名。
- `model3.json` FileReferences 必须引用 Moc/Physics/DisplayInfo/Textures/Motions/Expressions。
- `Groups` 必须是数组 `[{Target,Name,Ids}]`；`exp3.Blend` 是字符串；
  `motion3` 必须带 Version 且数量统计与实际 Curves/Segments 一致。
- 名称/ID 写 UTF-8 原文；Cubism 读取器不解析 `\uXXXX`。
- MOC3 版本跟随原始数据：样本 v6 需要 Cubism 5.3+；5.0/5.1 Core 会拒绝。
- `pose3.json` 只能由 `CubismPosePart`（GroupIndex/PartIndex/Link）重建；只有
  `CubismPoseController.defaultPoseIndex` 时明确报告，不伪造。
- 版本布局（按结构事实，不做 offset 尝试）：`CubismModel` 12 bytes = 仅 PPtr，16 bytes =
  PPtr + `_isOverriddenParameterRepeat`；`CubismRenderController` 60（Cubism 3）/
  124（Cubism 4，无 renderer array）/124+array（Cubism 5）；`CubismRenderer` 52（texture at
  20）/92（texture at 56）/其它按已发布 v6 布局 texture at 60。未知尺寸直接诊断。
- `CubismFadeMotionData`：MOC3 version <4 为旧布局（无 ModelFadeIn/Out），>=4 含两字段；
  用 MOC3 header 第 5 字节确定，不试读。
- 旧布局无 renderer array 时，纹理改从模型层级内的 `CubismRenderer` 组件读取；Cubism 3 样本
  的 `_mainTexture` 可为空，此时只导出可恢复的模型数据并保留警告。
- Cubism 3 旧布局与 Cubism 4/5 均有真实样本；v6 renderer offset 60 已在 v0.1.0
  发布样本中使用，后续未再独立复测。
- 原始 `*.model3` 优先：用 `FileReferences.Moc` 的 basename 与 `CubismMoc` 名/entry 名匹配
  （大小写不敏感），不使用目录/游戏名猜测。匹配后直接写原始 model3、motion3、cdi3、
  physics3、pose3、exp3，并按 FileReferences 的相对路径写 MOC 和纹理。
- 纹理：原始 model3 的 `Textures[i]` 是显式游戏文件引用；Unity 侧只接受与 model3 同一
  SerializedFile 或同一 ContainerPath 的唯一 Texture2D。多于一个候选时 warning 并跳过，
  不按尺寸/目录/名字强行匹配。

## 13. Spine

- **发现路径不使用文件名/扩展名/内容嗅探**：只沿 Unity 序列化引用链
  `Spine.Unity.SkeletonDataAsset.skeletonJSON` + `atlasAssets[]` →
  `Spine.Unity.AtlasAsset.atlasFile`。这是 Spine runtime 自身的加载路径。
- skel 是 JSON 或 Spine binary（开头为 varint hash、varint version）；该判别只发生在资产已被
  引用链确认之后，用于选择 `.json`/`.skel` 后缀与格式说明。
- atlas 页名是“页图片名 + size:/format:/filter:/repeat:”块；导出按页名相对路径写 PNG，
  保持 atlas 内引用不改写。
- 纹理优先取 `AtlasAsset.materials` 的 `_MainTex`；否则按 atlas 页名匹配 Texture2D，
  同名时优先同一 SerializedFile，其次同一容器路径。
- GI Live 特例（真实 block `blocks/00/12817198.blk` 已验证）：
  `Spine.Unity.SpineAtlasAsset` 的布局是 `m_Name`、`atlasText:string`、
  `materials:PPtr<Material>[]`；没有 `atlasFile` TextAsset。atlas 正文直接在该字符串里。
  该布局实现在 `Games/Genshin/Assets/GenshinInlineAssetTextProvider.cs`，通过
  `IInlineAssetTextProvider` 注册；Core Spine 只传入 `spine.atlasText` 语义槽位。
  `SkeletonDataAsset` 仍指向 `.skel` TextAsset，内容是 **binary skel**（不是 JSON）。
- Spine binary 字符串长度规则是 `count = readVarint(true)`，`count-1` 字节才是内容；
  `count=1` 为空字符串。GI binary 头有两种已见形态：8-byte 固定 hash / 4-byte 固定 hash，
  后跟 Spine version 字符串（如 `07 "4.0.17"`）。
- 其它内嵌 MonoBehaviour 变体：先使用对象 TypeTree 精确读字段；无 TypeTree 时用 Managed
  程序集生成的精确布局，找 `atlasText`/`skeleton...Text` 字符串字段；两者都不可用则明确
  报告，不扫描载荷字符串猜测。该路径仍为理论实现，待其它游戏样本复测。
- 输出 `root/Spine/<model>/`，同名模型目录 ` (n)`；Standard Unity Spine 3.6 样本 25 个
  模型（JSON skel）已通过；GI Live 真实 block 6 个模型（binary skel + 内嵌 atlas）已通过。

## 14. glTF / GLB / FBX

- Animator 默认 `<Name>/<Name>.glb` + `textures/<真实名>.png`；GameObject 默认内嵌。
- 材质只绑定已确认 base-color/PBR；其它 TexEnv 保留 PNG/JSON/raw。
- 非 glTF 播放语义（脚本/UI/人形/事件）完整保留并诊断，不伪造空动画。
- FBX Binary 使用 AnimeStudio 坐标约定，与 GLB 同源；只做 Binary。
  glTF 逆绑定矩阵是 column-major，FBX native ABI 是 row-major，在 native 边界转置一次。

## 15. 外部资源

- `.resS`/`.resource` 解析顺序：容器完整路径/文件名 → 当前目录 → 父目录 →
  session 已打开输入文件名索引。
- 只索引已打开输入，不做全盘递归扫描；缺失/越界显式诊断。

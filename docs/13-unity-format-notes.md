# 13 — Unity / 游戏容器与资源格式事实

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
  5 Zstd/私有；标准块 Zstd 为理论实现（Shader 程序段的 Zstd 已有真实样本，见 §9），
  LZHAM 未实现。压缩值 9 只在 GI Blb3 的独立 handler 中表示 Oodle，通用 UnityFS 不把它当
  Oodle。
- `header.size` 是**相对签名处**的包长度（签名前若另有私有前缀不计入其中）。标准
  `unity.standard` 要求签名在 offset 0；`unity.fsfakeheader` 显式扫描第一个 `UnityFS`
  再切片，切片长度按 `file.Length - offset`，block/节点偏移仍相对切片起点（`04` §4.2）。

### 2.1.1 UnityCN 记录

- 记录紧跟 header flags 之后、version 7 的 16 字节对齐之前，固定 0x46 字节：
  `u32` + `info[16]` + `infoKey[16]` + `u8` + `signature[16]` + `signatureKey[16]` + `u8`。
- 用 16-byte AES-ECB key 对两个 `*Key` 做加密后与 `info`/`signature` 异或：
  signature 必须是 `#$unity3dchina!@` 或 `#$manjuuunity*!@`；info 展开 nibble 得到 `Index`
  与转置后的 `Sub` 表。数据块 `flags & 0x100` 且压缩为 LZ4/LZ4HC 时，先按块序号走
  长度记录解密，再 LZ4 解压；未压缩块不解密。
- 记录是否存在取决于 `unityRevision`：2020 及更早、2020.3.34 及更早、2021.3.2 及更早、
  2022.3.1 及更早使用 `0x200`（该位此时是加密，不是 padding）；更新版本使用 `0x400`，
  `0x1000` 也接受。`0.0.0`/空版本且只有 `0x200` 时先尝试记录签名，识别失败则按 padding
  处理。该规则来自 AnimeStudio 的版本表。

### 2.1.2 GuiLongChao 私有记录与链接 LZ4（`enc.guilongchao`）

- `.dab` 是多个独立 UnityFS unit 首尾串接；`header.size` 界定每个 unit，剩余部分继续解析。
  样本 version 8、`unityVersion=5.x.x`、`unityRevision=2021.3.31f1`、flags `0x643`。
- header flags 后为 12-byte 私有记录：`u32` + 8 payload bytes；随后相对 unit 起点对齐 4，
  version ≥ 7 再对齐 16 后读 blocks-info。payload 的 16 个 nibble 以
  `rot[(i % 4) * 4 + i / 4]` 转置成 16 项旋转表；没有 UnityCN 的 `Index`/`Sub`/签名。
- blocks-info 与数据块属于一条链接 LZ4 流：64 KiB 历史初始为**全零**，blocks-info 是流的
  第一块，开头的 match 可以指向流起点之前的零；每个数据块以前序解压结果的 64 KiB 尾部为
  字典。未压缩块原样拷贝并计入历史。
- 数据块 `flags & 0x100` 且压缩为 LZ4/LZ4HC 时，仅旋转**每块前 20 个 LZ4 chunk** 的
  token、长度扩展与 2-byte match offset；literal 不变。rotate 量为
  `(rot[((idx>>2)&3)+4] + rot[idx&3] + rot[((idx>>4)&3)+8] + rot[(byte)idx>>6 + 12]) & 7`，
  `byte.RotateLeft`；每个 chunk 的 `idx` 从该块在块表中的序号开始，chunk 内每处理一个控制
  字节 +1。超出 20 个 chunk 的字节保持原样。
- 解压后表结构与标准 UnityFS 相同；`dataOffset = align16(blocksInfoEnd)`。AssetBundle 的
  `m_PathFlags` 位于 `m_ExplicitDataLayout` 之后，插件声明 `assetBundle.noPathFlagsAfterName=true`。

### 2.1.3 标准 GZIP 与 UnityWebData（`unity.standard`）

- GZIP：`1F 8B`。解压走 `GZipStream`，多 member 可连接；member 之后的尾随字节被忽略。
  UAE 流式解压到 `TempCache`（未知长度写入），返回单个 `gzip` 节点，再由 session 重新探测，
  因此可套 UnityWebData / UnityFS / SerializedFile / 另一层 gzip。
- `UnityWebData1.0`（WebGL `.data` / `*.data.unityweb` 解压后）：

```text
u8[16]  "UnityWebData1.0\0"
u32     headerSize      // 块内绝对偏移，等于首个文件数据的起点
repeat while pos < headerSize:
    u32 offset          // 相对块起点
    u32 size
    u32 pathLength
    u8[pathLength] path // UTF-8
data at offset, size    // 首个条目通常 offset == headerSize
```

- 块长度 = `max(headerSize, 所有 offset+size)`；多块首尾串接时，session 以第一个块的
  `InputLength` 切出余量再交给同一 handler。节点数据只做懒切片，只有头表被解析。
  实测 `samples/game.data`：`headerSize=0xF0`、6 条目、`data.unity3d` 为 UnityFS v6、
  `sharedassets0.resource` 与 `data.unity3d` 同级。

### 2.2 Genshin Impact Blb3 / 旧版 blk

- Blb3：`42 6c 62 03`，前缀 metadata/seed/私有变换；Oodle/LZ4HC；Blb prefix 只处理前
  128 bytes，相对表基准为字段自身起点。
- 原始 Unity 字符串 `2017.4.30f1\n2` 保留；不能抬整包版本；raw/effective classID/平台分离。
- 旧版 `blk`：`62 6c 6b 00` + i32 keySize + key/key-skip + i16 seedSize；dataOff 通常 0x2A；
  GI SBox + 预展开 AES 反变换 + IV，MT19937-64 生成 0x1000 XOR pad；流首为 `mhy0/mhy1`。
- Mhy0/1：`mhy0|mhy1` + u32 blocksInfoSize；头部 GI Mhy 解扰后从 0x20/0x30 读取
  MhyUInt/MhyInt/MhyString 表；块为 LZ4（或 Oodle），mhy0 块前缀 12、mhy1 前缀 28。
- 一个 `blk` 可包含多个串接 `mhy0`，每个通常含一个 CAB SerializedFile 和一个 `.resS`。
- 私有 classID：1204/1206 只恢复名称/Raw，不当成 Unity LODGroup；1208 MiHoYoBinData 无 XOR。

### 2.2.1 Arknights 普通 UnityFS（`enc.arknights`）

- 标准 UnityFS v8 头；样本 `5.x.x` / `2021.3.39f1`、flags `0x243`。blocks-info 使用标准
  LZ4HC，节点为 v22 SerializedFile 与 `.resS`。
- 数据块 `flags & 0x3F`：0 = 未压缩；4/5 = Arknights 私有 LZ4（AnimeStudio 的 `LZ4Ak`）。
  私有 LZ4 的 token 低 nibble 为 literal 长度、高 nibble 为 match 长度，两字节 match offset
  为大端；literal 扩展、`+4` 最小 match 与重叠拷贝同标准 LZ4。不能用标准 LZ4 或 LZHAM/Zstd
  解释 4/5。
- blocks-info 仍走标准 LZ4/LZ4HC，私有变体只用于数据块。
- Arknights AssetBundle 的 `m_PathFlags` 位于 `m_ExplicitDataLayout` 之后，不在 `m_Name`
  之后；按 `m_Name` 后直接读 preload 表，不能用 TypeTree 字段存在性触发早期 4 字节跳过。

### 2.2.2 Honkai Impact 3rd 加密 UnityFS

- 文件是**多个独立 UnityFS unit 串接**；每个 unit 以 `UnityFS\0` 开始，随后的 `u32 key`
  为大端。`key > 11` 时用 XORShift128（seed=key）解密 header，`key ≤ 11` 时按普通 UnityFS
  处理。unit 内 header 语义固定 version 6，不做 16 字节对齐。
- 解密后的字段顺序：`flags`(u32)、`size`(i64)、`uncompressedBlocksInfoSize`(u32)、
  `compressedBlocksInfoSize`(u32)，字段本身大端读取，解密流按小端字节异或；随后是两个
  ASCII 外观但被忽略的 cstring。
- 样本 archive flags=`0x845`；blocks-info 声明压缩 5（Lz4Mr0k），但没有 `mr0k` magic 时按
  普通 LZ4HC。数据块：0=None、3=LZ4HC、5=Lz4Mr0k。Mr0k 使用 BH3 key 集，并在 key1 上
  执行 `SBox[(i%4*0x100)|key1[i]]` 预变换；payload 从 0x14 开始。
- 2017.4 资源布局：Animator/`Mesh`/Renderer/SMR/AnimationClip 均有 BH3 私有字段；
  详见 `04` §7。`MHYACLClip` 是 int32 字节数 + bytes + align + curveCount，由
  `AnimeStudio.ACL.MHY.dll` 的 `DecompressClip` 解码。
- 新版 Shader 的 `compressedBlob` 以 4 字节 `-1` 哨兵开头，随后才是 blob-data-block
  数组；必须声明 `shader.blobDataBlocksAfterSentinel`。v9.2 样本的 program blob 还是
  **未压缩**的（`compressedLength == decompressedLength`，LZ4 解码为 0），需声明
  `shader.uncompressedBlob`，由 `ShaderBlobStore` 直接按 decompressedLength 切片。
  `.resS`/`.resource` 节点不能被 SerializedFile 探测，否则任意 payload 字节可能被误报成
  version/endianess/metadata 错误。

### 2.2.3 Azure Promilia（`enc.azurepromilia`）

- 样本为多 `UnityFS` 串接，`header.size` 小于文件长度，按各 bundle `size` 依次解析；
  header 大端、version 8、`5.x.x`、`unityRevision='0.0.0'`、archive flags `0x643`
  （LZ4HC + 合并目录 + 0x200 padding + 0x400 UnityCN）。
- header 后 0x46 字节 UnityCN 记录；签名解密为 `#$manjuuunity*!@`；固定 key
  `7a346c32336268352333356826333231`（CBT2/Release 通用）；实测 `Index` 为恒等表。
- blocksInfo **不加密**（LZ4HC，从记录后 16 字节对齐处）；数据块从 blocksInfo 后
  16 字节对齐处开始，flags `0x103`（LZ4HC+0x100）或 `0x100`（未压缩）。仅 LZ4 块执行
  UnityCN 解密；每块解密起点为该块在块表中的序号，解密后再 LZ4 解压。
- SerializedFile 为 v22（48 字节头），`unityVersion` 被剥为 `0.0.0`，需声明
  `2022.3.62f3`；platform 19、TypeTree 有。
- AnimationClip 在 `m_MuscleClip` 与 `m_ClipBindingConstant` 之间多一组私有 ACL 头
  （4×UInt32 + float + 2 个字节数组，实测为空），由 hint
  `animationClip.hasMuscleAclHeader` 声明，只消费固定 20 字节 + 两个数组长度。
  `m_StreamedClip` 是 Unity 原生帧编码（time + keyCount + index + coeff，首帧 time 为
  哨兵 `FF FF 7F FF`），不是 ACL `compressed_tracks`；跳过哨兵后正常解码。

### 2.2.4 Petit Planet `.blk`（`hoyo.petitplanet`）

- `.blk` 是大量独立 unit 串接；每 unit 的头部全部大端：7 字节签名 `C3 9C C3 A3 C3 8A 00`、
  `u32 key1`、`u64 key2`、32 字节加密头；头部解密后按小端读 `int64 fileSize`
  （= 本 unit 长度）、`u32 compressedBlocksInfoSize`、`u32 uncompressedBlocksInfoSize`、
  `u32 flags`（flags 不解释）。插件实现 `IConcatenatedContainerHandler`，只读头部即可给出
  unit 长度，由 session 按 unit 并行展开。
- blocks-info 从 `align16(51)` = 64 开始，长度 `compressedBlocksInfoSize`；解密密钥是
  `(compressedBlocksInfoSize, uncompressedBlocksInfoSize)`。解压后前 16 字节不解释，随后是
  大端 `blockCount` + `blockCount × {u32 uncompressed, u32 compressed, u16 flags}`、`nodeCount`
  + `nodeCount × {int64 offset, int64 size, u32 flags, cstring path}`。
- 头部解密（`keysAreScrambled = true`）先对 key 做字节/字交换，再对 16 字节做 XOR→AES 形变→
  RC4→descramble；blocks-info/数据块解密不做 key 交换。AES 形变是自定义 S-box + XOR-substitute
  的 128 位变换，RC4 形变用固定初始状态并以明文前 8 字节播种，只改第 16 字节之后的内容；
  descramble 用固定 shift/key/multipliers/sBox 表。全部表在插件内嵌 JSON；Core 无游戏判断。
- 数据块从 `align16(64 + compressedBlocksInfoSize)` 开始，flags 直接当压缩类型：
  `0` 未压缩、`2/3` LZ4、`5` 先按 `(compressedSize, uncompressedSize)` 解密再 LZ4。
- SerializedFile：v22、`2022.3.43f1`、platform 原始值 `-2`（NoTarget）但对象**没有**
  editor extension，插件用 `NoTargetPlatformOverride = 19`；TypeTree、classID 未编码。
  私有类型名 1204 `MiHoYoLodLoader`、1206 `MiHoYoLodMeshGroup`、1208 `MiHoYoBinData`、
  1210 `IndexObject`；IndexObject 的键是 `UInt32`（打印为 8 位十六进制）。
- 各类型 Release 字段（Renderer/Mesh/SMR/AnimationClip/Texture3D/Shader）的字节顺序见
  §4、§4a、§6、§8、§9、§11.4；插件行为与 hint 名见 `04` §5.2。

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
- TypeTree=false 的 2019.4 私有布局由 hints 提供：Texture2D `m_IsPreProcessed`/
  `m_IsCompressed`/external mip index；Mesh metrics/compression/BVH 尾段；Material
  `m_EnabledPassMask`（hash 6BDB…）；Renderer Hi-Z/高着色率/光追 mask 与 SMR
  `m_CullingDistance`/`m_SortingFudge`；Avatar `m_UseNextLevelForRootMotionSkeleton`；
  AnimatorController transition 字段与 hash 986… 的 `m_TypeID`。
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
- Endfield Texture2D 额外有 `m_TextureGroup`。
- DXT1Crunched/DXT5Crunched：托管 `KevInc.CrnLib` 解码为 DXT1/DXT5 后走现有 BCn 解码。
- ETC1/ETC2/EAC、ASTC（含 HDR）、PVRTC、ATC、YUY2 由托管 `AssetRipper.TextureDecoder`
  解码；ETC_RGB4Crunched 由 CrnLib 得到 ETC1 块后走 ETC1 解码。`ETC_RGB4_3DS` /
  `ETC_RGBA8_3DS` 按 AnimeStudio 同一路径使用普通 ETC1 / ETC2A8 块解码（第三方 PICA200
  解码器也把 PICA_ETC1_* 视为透明容器内的普通 ETC 块）；若真实 3DS 样本显示额外 tiling
  再按样本修正。ETC2_RGBA8Crunched 仍未实现（CrnLib 只支持 ETC1 8bpp，缺少 ETC2 alpha
  16bpp），平台 swizzle 也未实现。无真实游戏样本的格式为理论实现，拿到样本后复测。
- BCn 默认仍用 `BCnEncoder.Net`；Options 可切换 BC1/3/4/5/7 到 AssetRipper 后端。
- `Preserve HDR` 默认开启：独立 Texture2D 的 RGBAHalf/ASTC HDR 导出 Radiance `.hdr`；
  关闭时导出 8-bit PNG。Model/Spine/Live2D 纹理引用固定为 PNG。
- GI Texture hash `1D52BB98AA5F54C67C22C39E8B2E400F`：streaming mipmap/priority、UInt64 offset。
- Petit Planet（按 TypeTree）：GLTextureSettings 末尾多 `m_UseGlobalTrilinearSetting`（int + align），
  `m_StreamingMipmaps` 前与 `m_ImageCount` 前各要求对齐；对应
  `texture.hasGlobalTrilinearSetting` / `texture.alignBeforeStreamingMipmaps` /
  `texture.alignBeforeImageCount`。

## 4a. Texture3D

- Class 117。`m_Format` 存的是 Unity 原生 `GraphicsFormat`（`Runtime/Graphics/Format.h`），
  **不是 `TextureFormat`**；例如 `R8_UNorm=5`、`R8G8B8A8_UNorm=8`、
  `R16G16B16A16_SFloat=48`、`A8_UNorm=54`。用 TextureFormat 值解释会得到错误的字节布局。
- 字段顺序：`m_Name`、[2017.3+] `m_ForcedFallbackFormat`/`m_DownscaleFallback`、
  [2020.2+] `m_IsAlphaChannelOptional`、align、[2019.1–2022.3] `m_ColorSpace`、`m_Format`、
  `m_Width`/`m_Height`/`m_Depth`、[5.2+] `m_MipCount`（旧版为 bool）、`m_DataSize`、
  GLTextureSettings（2017+ 为 filter/aniso/mipBias/wrapU/V/W；旧版单 wrap；Endfield 分支额外
  `m_TextureGroup`；Petit Planet 额外 `m_UseGlobalTrilinearSetting` + align，对应
  `texture.hasGlobalTrilinearSetting`）、[2020.2+] `m_UsageMode`、`m_IsReadable` + align、
  TypelessData（int size + bytes）、[5.6+] StreamingInfo（offset 32/64 位、size、path）。
  字段存在性优先 TypeTree，无 TypeTree 才按版本。
- 图像数据 = 全部 mip；每个 mip 按 z 切片、每切片按行、每行按像素；行序自下而上。
- `m_DataSize` 是全部 mip 的总字节数；与格式/mip 计算不一致时按损坏输入报错，不静默重解释。
  块压缩格式的 mip 大小按 `TextureFormatInfo.GetMip0Size(decoder,w,h) × depth` 计。
- 预览：一次只显示 mip 0 的一个 depth 切片。核心采样按可见矩形逐像素读取当前 slice，不物化整卷；
  块压缩卷先按切片整体解码为 top-down RGBA32（托管 `AssetRipper.TextureDecoder`），再按显示
  区域取样，解码缓冲跨滑动复用。切片选择由宿主 UI 负责（D-151），Core 只暴露
  `IPreviewVolumeSource.Slice` 光标。
- 导出：DDS（DX10 头、`resourceDimension=TEXTURE3D`；无 DXGI 的 24 位与 packed 16 位格式用
  legacy mask 头）或 KTX2（`vkFormat` + DFD，level 按 z 切片排列）。两者都把每切片翻为
  top-down 并保留全部 mip/切片。RGB48/48_SNorm/16F/32F 在 DDS 中补第 4 通道
  （RGBA16/RGBA16F/RGBA32F），KTX2 保持三通道；A16 在 DDS 映射为 R16_UNORM（DXGI 无 A16），
  KTX2 用 `vkFormat=0` + alpha DFD。DXGI 没有 24 位 RGB 与 R8_SRGB 变体，这类格式在 DDS 中按
  未标记 sRGB 的 legacy/R8 写出；需要保留 sRGB 标记时使用 KTX2。
- 块压缩 3D（BC1/3/4/5/7、PVRTC、ETC1/ETC2/EAC、ASTC 4x4–12x12；GraphicsFormat
  96–140 的非 SNorm/HDR 行）导出为解码后的 RGBA8 卷（sRGB 变体写 `R8G8B8A8_SRGB`），
  因为压缩块无法在不重新编码的前提下翻转行；预览同样走解码路径。实测 BC7 sRGB（108）
  256×256×16 的 9 级 mip 链与 m_DataSize 精确一致。BC6H、BC4/BC5 SNorm 与 ASTC HDR
  需要浮点/有符号块解码，体积路径仍明确报错；未知 GraphicsFormat 也明确报错并提示 Raw/Dump。
  未拿到真实样本的 GraphicsFormat/块格式行按声明布局理论实现。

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
- Petit Planet Mesh（按 TypeTree）：`m_KeepVertices`/`m_KeepIndices` 之后多
  `m_FullPrecisionVertexPosition`，pack-skin 字段之后多 `m_UseForSoftBody`（bool + align），
  `m_StreamData` 之后还有 `m_IsStreamingMesh`（bool + align）；对应
  `mesh.hasFullPrecisionVertexPosition` / `mesh.hasUseForSoftBody` /
  `mesh.hasStreamingMeshFlagAfterStreamData`。

## 7. AudioClip / Font / VideoClip

- AudioClip：5.x 与 2020+ 字段；外部 `.resS`/offset/size 或 inline；默认保留编码负载，
  后缀按负载内容判定（FSB4/FSB5→`.fsb`、第 4-7 字节 `ftyp`→`.mp4`、`RIFF/WAVE`→`.wav`、
  `OggS`→`.ogg`、`ID3`/MPEG 同步→`.mp3`、ADTS→`.aac`、未知→`.bin`），可选 WAV
  （Fmod5Sharp/NAudio）；预览/播放不初始化导出设备。WebGL 的 AAC 位于 ISOBMFF
  （实测 `ftyp mp42`），预览直接复用 VideoClip 的 WebView2 播放，不再要求 FSB；
  WAV 转换仍只支持 FSB4/FSB5。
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
- Petit Planet Renderer（按 TypeTree）：`m_CastShadows` 后多 `m_ShadowCasterLightTypes`
  （在 `m_ReceiveShadows` 之前）；rendering-layer mask 后多 `m_LightChannelMask`；sorting
  字段后多 `m_IsBRGRenderer` + `m_IsCharacter`；有 `m_UseOverrideAABBForCulling`，且只有
  `m_ViewDistanceRatio`。
  MeshRenderer 末尾是 `m_AdditionalVertexStreams` + `m_EnlightenVertexStream`；SMR 用四个
  update 标志（update-when-offscreen/update-bounds/skinned-motion-vectors/can-skip-skinning）
  且 root bone 前有 `m_EnableVertexSkinning`。对应 `renderer.*`、
  `meshRenderer.hasEnlightenVertexStream`、`skinnedMeshRenderer.hasUpdateBoundsAndSkinningFlags`、
  `skinnedMeshRenderer.hasEnableVertexSkinning`。对象末尾的 0–3 字节 4 字节对齐填充被接受。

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
- Petit Planet Shader（2022.3 压缩元数据布局）：`compressedBlob` 之后、`stageCounts` 之前依次是
  `compressDictionaries`（每平台一个长度前缀字节数组）、`compressMasks`（每平台一个
  UInt64 数组）、`compressCodecs`（每平台 1 字节 + align）、`compressedContentHashes`
  （每 blob 16 字节）。codec 值对应 `ShaderProgramBlobCompression`（实测 `1` = Zstd，
  段以 `28 B5 2F FD` 帧头开始）；dictionary 是该平台段的 Zstd 预设字典，空字典为 0 长度。
  对应 hint `shader.hasCompressedProgramMetadata`；非空 `compressMasks` 未实现时明确报错。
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
- GuiLongChao 的 `Clip`（`OffsetPtr<Clip>`）在 `m_ConstantClip` 之后还有
  `m_QuantizedClip` 与 `m_PredictClip`：前者 11 个 u32（frame/curve/rate/begin/static/dynamic/
  type/indices/static/frameSize/dynamicOffset）+ 对齐 byte 数组；后者 14 个 u32 + 对齐 byte
  数组。TypeTree 有这两个字段时必须消费，否则后续 binding/event 错位。普通
  streamed/dense/constant 为空且 quantized 有样本时，UAE 保留原始 payload 并明确报告
  未解码，不生成空动画。
- Petit Planet（Release，TypeTree）：`Clip` 内 `m_ConstantClip` 之后是 ACL clip
  `m_clipData`（byte 数组、对齐、`m_CurveCount`）与 `m_databaseData`（byte 数组），随后
  `m_IndexArray` 为 `SInt16`、`m_ValueArrayDelta`（ValueDelta 8 B）、
  `m_ValueArrayReferencePose`（float）、12 个 bool（含 `m_ReducedDeltaValue`）。`m_clipData`
  是 split transform/scalar 形态（`u32 transformSize` + `compressed_tracks`，align16 后可选
  scalar 段），`m_databaseData` 自带 `u32 totalSize` 与 database tag `01 DB 11 AC`；由
  `animationClip.hasSplitTransformScalarAcl` 声明并用 `AnimeStudio.ACL.ZZZV2.dll` 的
  `UAEACL04` worker 解码。其余对应 `animationClip.hasReducedDeltaValue` /
  `animationClip.hasStreamingInfo`。插件按 `m_IndexArray` 子节点实际类型声明
  `animationClip.hasShortIndexArray`；Core 只消费该 hint。零 dense 曲线
  （frameCount>0、curveCount=0）不产生采样也不校验时间。

### 11.5 ACL 五种结构

| 结构 | 出现位置 | 语义 |
|---|---|---|
| `GIACLClip` | GI | tracks offset + database offset + curve count；ACL database 解码 |
| `ACLDenseClip` | Endfield/ExAstris | base DenseClip 后 `m_ACLType`、ACL byte array、4 factor、4 count；nibble 展开 |
| `AnimClipAclCompressedBuffer` | Endfield | transform/root/float buffers、sub-track masks、constant indices/values；transform/float 为自包含 ACL `compressed_tracks`，raw worker 解码 |
| `MHYACLClip` | HSR/BH3/ZZZ | 尾部字节数组 + curveCount（ZZZ 追加 `m_databaseData`）；MHY/ZZZ V2 原生解码 |
| `SplitTransformScalarAcl`（PVS） | Petit Planet | `m_clipData` = `u32 transformSize` + `compressed_tracks` + align16 + 可选 scalar + curveCount，再 `m_databaseData`；ZZZ V2 worker 解码 |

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

### 11.6.1 HSR CBT2

- 容器与 live HSR 相同（ENCR/Mr0k、Oodle/LZ4），差异只在资源类型布局。
- AnimationClip：`MHYACLClip` 与 `m_AclClipData`/`m_AclBindings`/`m_AclRange` 同 live；
  `m_IndexArray` 为 Int32，事件表后没有 live 的 4 字节 opaque 尾。
- Animator：保留 `m_MotionSkeletonMode`(int32)，无 live 的 16 字节尾。
- AnimatorController：标准 2019 行为表
  `m_StateMachineBehaviourVectorDescription` + `m_StateMachineBehaviours` +
  `m_MultiThreadedStateMachine`，无 live 的 16 字节尾。
- MeshRenderer 为 stock；SkinnedMeshRenderer 为 stock + 4 字节 opaque 尾。
- Shader 为 stock Unity 2019 布局（7/7 真实 Shader 精确消费）；不启用 live HSR 的
  texture/buffer register-space、sampler-space、multi-draw、keyword-mask、platform-info、
  external-blob 与 trailing-int 扩展。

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

- `.resS`/`.resource` 解析顺序：当前容器（完整路径/文件名）→ 外层容器链 → 当前目录 →
  父目录 → session 已打开输入文件名索引。
- 只索引已打开输入，不做全盘递归扫描；缺失/越界显式诊断。

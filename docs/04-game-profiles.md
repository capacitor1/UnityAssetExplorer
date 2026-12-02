# 04 — 游戏插件与扩展机制

> 核心不认识游戏；游戏差异只通过 `Games/` 的逻辑插件模块 + 具名能力/hints 表达。
> 能力顺序显式；新差异先新增具名能力/插件，不在 Formats/Assets 里加 `if (game)`。
> “插件”是编译期模块，不是外挂 DLL；不引入动态加载。
> 分工：本文记录**插件行为与能力**；字节级格式在 `13`；样本验证在 `10`。

## 1. 当前插件

| ID | 显示名 | 行为 |
|---|---|---|
| `unity.standard` | Unity (Standard) | 标准 UnityFS/SerializedFile；内置 GZIP 与 UnityWebData1.0 容器（§4.1） |
| `unity.fsfakeheader` | Unity (FS Fake Header) | 扫描第一个 `UnityFS` 后按标准包加载（§4.2） |
| `unity.cn` | Unity (CN) | 标准 UnityFS + 通用 UnityCN 记录/块解密（§4.3） |
| `hoyo.gi.live` | Genshin Impact | Blb3/Ooz、旧 `blk`/Mhy、私有 metadata/classID、资源 hints（§5） |
| `hoyo.petitplanet` | Petit Planet | 私有加密 `.blk` unit、MHY ACL、Release 版资源字段（§5.2） |
| `hoyo.hsr` | Honkai: Star Rail | ENCR/Mr0k、Oodle/LZ4、私有类型名与布局（§6） |
| `hoyo.hsr.cbt2` | Honkai: Star Rail CBT2 | 复用 HSR 容器，类型布局独立（§6.1） |
| `hoyo.bh3` | Honkai Impact 3rd | 加密 UnityFS unit 串接、BH3 Mr0k、MHY ACL（§7） |
| `enc.arknights.endfield` | Arknights: Endfield | VFS/VFS AES/LZ4Inv + 类型插件/hints（§8） |
| `enc.arknights` | Arknights | 标准 UnityFS + 私有数据块 LZ4（§9） |
| `hoyo.zzz` | Zenless Zone Zero | `mhynewec`、Oodle/LZ4、类型 hints、split ACL（§10） |
| `enc.azurepromilia` | Azure Promilia | UnityCN 固定 key + stripped 版本（§11） |
| `enc.guilongchao` | GuiLongChao | `.dab` unit 串接、私有记录、链接 LZ4（§12） |

- `unity.standard` 在 Select Game 中恒置顶；其余按显示名/ID 排序。
- 其它游戏不铺空模块；需要时新增 `Games/<Family>/<Game>Plugin.cs` + 数据。

## 2. 能力目录

| 能力 | 接口/位置 | 用途 |
|---|---|---|
| 容器探测/展开 | `IContainerHandler` / `IAssetContainer` | 显式顺序尝试；头解析、输入变换、块解密/解压和布局由具体容器内部完成 |
| 外部流式资源 | `InputLoad.ResolveExternal` + `ContainerChain` | 当前容器 → 祖先容器 → 文件系统；嵌套容器可引用父容器同级节点 |
| 块解压 | `IBundleBlockDecoder` / `ManagedBundleBlockDecoder` | 宿主提供的 Ooz 等后端；LZ4/LZMA/Zstd 走托管路径 |
| 私有块压缩 | `IBundlePrivateBlockCodec` / `UnityFsBundle.Open(privateBlocks:)` | 插件声明并解码 UnityFS 私有 block flag（Arknights 4/5） |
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
- 插件接收原始对象字节，返回标准强类型资产；私有字段放入 `Extensions`。
- 容器按 `GamePlugin.Containers` 顺序尝试；每步失败可诊断，不静默换插件、不做不完整解密探测。
- 输入变换、私有头、块解密和压缩 flags 由具体容器 handler 负责；资源模块只接收 hints。

### 类型插件优先级规则（D-114）

`Priority` 只用于**排序能覆盖同一对象的多个插件**，不是给不同类型的插件排座次。

- 阶梯：`int.MinValue` = Standard 回退；`100` = 单游戏唯一插件（当前全部插件）；
  `200+` = 未来“同类型多版本/窄接管覆盖宽回退”的专用插件。
- `AssetTypePluginRegistry` 按 `Priority` 降序、再按注册顺序排序，`Resolve` 取第一个
  `CanRead == true` 的插件。
- **同优先级只有在可能命中同一对象时才算歧义。** 共享优先级的插件必须都声明
  `IAssetTypePlugin.ClassIds` 且集合不相交；任一方未声明则同优先级直接报错。
- 例：HSR / Endfield 的 `*.animation-clip` 与 `*.animator` 同为 100，但只声明 ClassId
  74/95，互斥而允许共存。
- 新增插件优先复用 `100`；确需提高优先级时在本文记录阶梯位置。

## 4. 通用 Unity 插件

### 4.1 `unity.standard`

- 标准探测/UnityFS/SerializedFile/无解密；作为默认回退。
- 内置 GZIP 容器（`Formats/Container/Gzip`，`gzip.standard`）：`GZipStream` 流式解压到
  `TempCache`，只暴露一个 `gzip` 节点，由 session 重新探测；解压数据不常驻托管堆。
- 内置 `UnityWebData1.0` 容器（`Formats/Container/Web`，`unitywebdata.standard`）：只解析
  头表，条目懒切片，`InputLength` 按首块结束以便多块串接。
- 格式细节见 `13` §2.1.3；验证见 `10`。

### 4.2 `unity.fsfakeheader`

- 用户显式选择；流式扫描整个输入，取**第一个** `UnityFS`（7 字节 ASCII）的 offset，
  从该处切片后交给标准 UnityFS；前缀不解释、不剥除内容，不做其它格式猜测。
- `header.size` 相对签名处，因此切片长度 `file.Length - offset`；容器上报
  `InputLength = offset + header.size`，前缀不会进入串接剩余逻辑。
- 不进入自动识别路径；`unity.standard` 仍要求签名在 offset 0。首个 `UnityFS` 若只是压缩
  数据里的巧合字节，会按声明当作起点并在解析时明确失败（既定语义）。
- 格式细节见 `13` §2.1；验证见 `10`。

### 4.3 `unity.cn`

- 标准 UnityFS + 通用 UnityCN 记录/加密块；无游戏私有资源布局。
- key 与接受的签名由宿主选择的 `storage/cnkeys.json` 项提供；Core 不内置游戏 key。
- AP 仍走 `enc.azurepromilia`（固定 key/Manjuu 签名/stripped 版本）；通用插件的非 AP
  版本变体为理论实现。
- 记录/块细节见 `13` §2.1.1；key 管理见 `02` D-130 与 README。

## 5. Genshin Impact（`hoyo.gi.live`）

- 容器：Blb3/Ooz、旧版 `blk → mhy0/mhy1`；格式见 `13` §2.2。
- 插件声明私有 classID/名称（1204/1206 仅名称/Raw；1208 MiHoYoBinData 无 XOR）、
  Shader/Renderer/Material/Mesh/Controller/Clip 的 hash hints、IndexObject 名称。
- 1208 由插件 exporter 提供 Export/Preview/Raw；不支持类型过滤按会话 exporter 计算。
- 显示名不含版本后缀，与其他插件统一；插件 ID 与能力不变。MiHoYoBinData 的导出/预览/
  catalog 补充在 `Games/Hoyoverse/` 与 Petit Planet 共用。
- 资源布局细节见 `13` §4/§6/§8/§9/§11；验证见 `10`。

### 5.2 Petit Planet（`hoyo.petitplanet`）

- 容器：大量独立加密 unit 串接（签名 + 大端 key + 形变头部 + 加密 blocks-info/数据块）；
  格式见 `13` §2.2.4。`IConcatenatedContainerHandler` 只读头部即可给出 unit 长度，session
  按 unit 并行展开；每 unit 的节点表给出 CAB/resS 节点。
- SerializedFile 平台为 NoTarget，但对象没有 editor extension；插件用
  `NoTargetPlatformOverride = 19`，私有类型名 1204/1206/1208/1210。
- IndexObject 键是 `UInt32` 的 8 位十六进制文本（与其他 HoYoverse 标题的 aligned string
  不同），由共享 `HoyoIndexObjectEnricher` 的命名格式参数表达；1208 导出/预览与 GI 共用。
- Release 版资源字段按 TypeTree 以具名 hint 声明：Renderer `m_ShadowCasterLightTypes`/
  `m_LightChannelMask`/`m_IsBRGRenderer`+`m_IsCharacter`/use-override-AABB/single
  view-distance、Mesh `m_FullPrecisionVertexPosition`/`m_UseForSoftBody`/后置
  `m_IsStreamingMesh`、SMR update 标志组/`m_EnableVertexSkinning`、
  AnimationClip `m_ReducedDeltaValue`/`m_StreamData`/split transform-scalar ACL clip、
  Texture3D `m_UseGlobalTrilinearSetting`。AnimeStudio 的 HYG 分支只有其中一部分，故其隐藏
  类型会偏移报错；UAE 按 TypeTree 声明。
- Shader：`compressedBlob` 后是 `compressDictionaries`/`compressMasks`/`compressCodecs`/
  `compressedContentHashes`；codec `1` = Zstd，字典按平台传给段解码。
- ACL clip 为 split transform/scalar 形态，由 `AnimeStudio.ACL.ZZZV2.dll` 解码；动画其余
  部分仍是 Unity 原生 streamed/dense 编码。
- Texture3D 的块压缩卷（实测 BC7 sRGB 108）按切片解码为 top-down RGBA32 预览，并导出为
  解码后的 RGBA8 DDS/KTX2；BC6H/SNorm/HDR ASTC 明确报错。
- 格式细节见 `13` §2.2.4/§4/§4a/§6/§8/§11；验证见 `10`。

## 6. Honkai: Star Rail（`hoyo.hsr`）

- 容器：串接 `ENCR` `.block` + Mr0k；格式见 `13` §2.4。
- 私有 type 名称；Renderer/Shader/AnimationClip/Animator 布局由插件声明；
  HSR ACL 经 `AnimeStudio.ACL.SR` 的 uniformly-sampled ABI 由独立 worker 解码。
- 布局细节见 `13` §9/§11.6；验证见 `10`。

### 6.1 Honkai: Star Rail CBT2（`hoyo.hsr.cbt2`）

- 复用 HSR 的 ENCR/Mr0k、Oodle/LZ4 与私有 type 名称；不复用 live 的资源布局。
- 差异：AnimationClip `m_IndexArray` 为 Int32 且无 4 字节尾；Animator 无 16 字节尾；
  AnimatorController 标准 2019 行为表；MeshRenderer stock；SMR stock + 4 字节 opaque；
  Shader 为 stock Unity 2019。
- 与 live HSR **不自动互切**，必须显式选择；细节见 `13` §11.6.1，验证见 `10`。

## 7. Honkai Impact 3rd（`hoyo.bh3`）

- 文件是多个独立 UnityFS unit 串接；每个 unit 的加密 header 由 XORShift128 解密；
  格式见 `13` §2.2.2。
- 数据块支持 0=None、3=LZ4HC、5=Lz4Mr0k；2017.4 的 Animator/Mesh/Renderer/SMR/
  AnimationClip 私有布局由 `Bh3AssetHintProvider` 声明。
- `MHYACLClip` 使用 `AnimeStudio.ACL.MHY.dll`，经 `UAEACL05` 单请求 worker 解码；
  每次 decode 新进程，避开该 DLL 的进程内状态问题。
- 布局细节见 `13` §8/§9/§11；验证见 `10`。

## 8. Arknights: Endfield（`enc.arknights.endfield`）

- Endfield VFS（加密头/块表、VFS AES、LZ4Inv 数据块）；`flags & 0x80` 受保护块按声明零填充
  并继续后续块。
- per-type hint provider 声明 Texture2D/Material/Mesh/Renderer/AssetBundle 差异；
  `AnimationClip`/`Animator` 由类型插件接管；Shader 由 TypeTree/hints 选择
  combined/LOD-streaming/新 tail 布局，外部程序 blob 为 Zstd，console 程序保留 opaque Base64。
- 不接收 CB1/CB2/CB3 推断。格式细节见 `13` §2.3/§8/§9/§11.5；验证见 `10`。

## 9. Arknights（`enc.arknights`）

- 标准 UnityFS v6–v8 头与 blocks-info；只有数据块 flags 4/5 是私有 LZ4。
- Core 具名能力 `IBundlePrivateBlockCodec`：插件声明并解码私有 flag，Core 不含游戏名。
- AssetBundle 实际不含 `m_PathFlags`，插件以 `assetBundle.noPathFlagsAfterName=true`
  关闭早期探测。无 ACL、无私有类型布局。
- 格式细节见 `13` §2.2.1；验证见 `10`。

## 10. Zenless Zone Zero（`hoyo.zzz`）

- 串接 `mhy0/mhy1` + `mhynewec` header/entry、Oodle/LZ4；格式见 `13` §2.5。
- per-type hints：Texture2D/Mesh/Material/Renderer/SMR/Avatar/AnimatorController。
- AnimationClip 为 split ACL：v8 transform + scalar（DB DLL 合并）或 v100 scalar
  （`AnimeStudio.ACL.ZZZV2.dll`）。
- Shader platform 25 console 程序与无 platform 映射的 RayTracing 程序均保留 opaque Base64。
- 验证见 `10`。

## 11. Azure Promilia（`enc.azurepromilia`）

- 标准 UnityFS + 通用 UnityCN（固定 key、Manjuu 签名）+ LZ4HC；仅 LZ4 块解密。
- SerializedFile 版本串被剥空，插件声明 `2022.3.62f3`，descriptor 向只读版本窗口暴露。
- 容器细节见 `13` §2.2.3；验证见 `10`。

## 12. GuiLongChao（`enc.guilongchao`）

- `.dab` 是大量独立 UnityFS unit 串接；header 后为私有 12-byte 记录（nibble 旋转表）；
  blocks-info 与数据块是一条以零为初始 64 KiB 历史的链接 LZ4 流。
- AssetBundle `m_PathFlags` 顺序 hint；AnimationClip 额外 `m_QuantizedClip`/`m_PredictClip`
  按 TypeTree 完整消费，quantized-only clip 保留原字节并明确报告未解码。
- 格式细节见 `13` §2.1.2/§11.4；验证见 `10`。

## 13. 新增能力流程

1. 用加载诊断/手动加载定位失败阶段；
2. 判断属于哪类能力（容器/策略/类型/hint/exporter/preview）；
3. 在 `Games/` 组合或数据化；
4. 用真实/最小样本手动验证；
5. 更新 `04`/`10`/`13` 与状态文档。

禁止复制 `BundleFile`、在核心加 `GameType` 分支、用文件名/内容嗅探发现资源。

## 14. 边界

- 其余 HoYo/Naraka 等未实现；Endfield CB1/CB2/CB3 未铺插件，不先猜私有差异。
- Avatar 已按标准布局实现；真实 optimized（Transform 被移除）蒙皮模型与 ACL 其它版本/
  inline database、私有 LOD 待真实样本复测。
- 完整安装/全角色/长时验证只由用户执行并反馈；局部样本成功不等于完整验收。

# 02 — 当前有效决策

> 编号是稳定 ID，本文记录“为什么”。字节级格式见 `13`，插件行为见 `04`，验证见 `10`。
> 新增决策编号递增；已被取代的条目只保留结论并注明取代者。

## 基础

- **D-047 无软件级限制**：不设 UAE 自定义数量/深度/尺寸/缓存/对象配额；大输入流式或落盘。
  仅真实硬件/OS/FS/CLR/格式边界直接报错。格式校验（负数、越界、溢出、计数×stride、
  坏 PPtr/环/重复 ID）必须保留。
- **D-049 内存目标**：短时 16 GiB 峰值（<60s）可接受，长期物理内存目标 ≤4 GiB；
  是验收目标，不是拒绝资源或提前估算拒绝的依据。解压资产一律落 VFS（D-127）。
- **D-066 手动重验证**：自动化/代理不运行完整安装、全角色、长时重型任务；由用户手动执行并反馈。
- **D-069 诊断**：不设自定义错误码；只记录时间、严重性、消息、文件/offset/对象和完整异常。

## 核心与格式

- **D-074 外部资源解析**：`.resS`/`.resource` 按容器完整路径/文件名、同目录、父目录、session
  已打开输入文件索引解析；不递归扫描全盘。容器链见 D-144。
- **D-075 Unity 6000.2+ Mesh/Skin**：读取 `MeshLodInfo`；刚性 skin 可只有单分量
  BlendIndices（权重按 1）；FBX 边界把 glTF column-major 逆绑定矩阵转置为 row-major。
- **D-077 理论实现**：没有真实样本的格式/版本仍须按公开格式、已知字段和资产引用链写完整
  代码，并标注“理论实现，未经样本测试”。**禁止用文件名/扩展名/内容嗅探/文件头猜测/逐个
  offset 尝试**发现或识别资源；这些只能用于引用链已确认后的格式解析。已确认的明文
  TextAsset 由普通 Export 处理，Advanced Export 只负责非明文或内嵌 MonoBehaviour 的数据。
- **D-095 Endfield Shader/ACL 压缩布局**：Shader 由 TypeTree/具名 hints 识别 combined
  player program record；D3D11 段按 DXBC、Vulkan 段按 SMOL-V 解析，PS5/console 保留为
  带原因的 Base64 opaque。AnimationClip 的 transform/root/float 段为自包含
  `compressed_tracks`，Native 以 raw-tracks 模式（database=NULL）解码，root track 保留但
  不绑定曲线。细节见 `13` §9/§11.5。
- **D-096 纹理解码来源**：ETC1/ETC2/EAC、ASTC、PVRTC、ATC、YUY2 由
  `AssetRipper.TextureDecoder`（MIT）解码；`ETC_RGB4Crunched` 由 CrnLib 解出 ETC1 再走
  ETC1 解码。BC1/3/4/5/7 默认 `BCnEncoder.Net`，Options 可切 AssetRipper 对照；BC6H 保持
  内置 tonemap。输出统一 top-down RGBA32。`Preserve HDR` 默认开启（HDR → `.hdr`，关闭 →
  8-bit PNG，模型类纹理固定 PNG）。

## 加载、缓存、并发

- **D-059/D-062 VFS/并行**：logical key/extent/lease；固定 write lanes；rollover/读窗口只是
  执行策略；多 root/文件级 catalog 并行但输出顺序确定。
- **D-060 GUI 真实数据**：虚拟列表、后台加载/预览、不阻塞 UI；不伪造占位资源。
- **D-064 ACL**：复用 ACL DLL，每次解码一次性 worker 进程；独立 Console 宿主；原生内部
  不可取消；输入/输出范围与计数先校验。
- **D-111 LZ4 统一 K4os**：CLR 可容纳的块（含预设字典）全部走
  `K4os.Compression.LZ4`；超 CLR 数组上限的块用 64 KiB history ring 的 raw-block 流式
  walker（不是 LZ4 frame）。Endfield 私有 token 变体保留自有解析。
- **D-127 解压资产始终落盘**：不存在“小于阈值就留内存”的路由；容器/Shader/ACL/模型/预览
  文本只保留索引、句柄与 extent 元数据。硬边界为单 cache 文件/连续 extent 16 TB，
  总 cache 用 checked 64-bit 累计。
- **D-128 会话级 TypeTree 去重**：结构相同的 TypeTree intern 为同一实例；AP 100 个 `.r`
  托管堆由约 2.56 GB 降到约 0.40 GB。
- **D-129 TempCache 命名缓存**：`CreateNamedKey`/`TryOpenSource`/`Pin`；AudioClip 的 WAV/
  peaks 用 pinned extent，仅头部回填期间用临时物理文件。

## GUI / 预览 / 设置

- **D-056 GUI**：AnimeStudio 式布局；App 只接 Core 已有能力；Map 由独立程序实现（D-137）。
- **D-072 设置/进度/诊断**：App 设置 `<程序>/storage/settings.json`，Map 设置
  `storage/map-settings.json`；Managed 目录仅 session；导出显示真实项目进度；
  Diagnostics 三列并支持完整异常详情/复制；Options 使用分页。
- **D-097 Options 页面密度**：固定显示名称精简，完整解释放 `ToolTip`；tooltip 用显式换行
  做语义切分（摘要一行、空行、逐行文本），只有下拉/多选列表用 `-` 列表。禁止把长段说明
  写进选项页；新增/修改选项必须同时给短名称与 tooltip。
- **已确认：内存回收**：`Auto reclaim` 默认关闭；开启后只在 Reset/加载/层级/大批导出完成点
  调度一次 managed GC。`Aggressive reclaim` 只控制自动回收是否额外
  `ProcessMemory.TrimWorkingSet`；菜单 `Reclaim memory` 始终彻底回收。回收不是配额。
- **D-107 Scene Hierarchy 缩进引导线自绘**：`ListView`（`VirtualMode` + `OwnerDraw`）按像素
  几何绘制缩进/三角/选中行，行高经 Native `RuntimeInterop.SetListViewRowSpacing` 对齐；
  `Row` 只存祖先竖干位掩码，不再拼接前缀字符串。
- **D-108 FSB 重建 WAV 长度补正**：Fmod5Sharp 对部分编码把 `RIFF`/`data` 长度留 0，NAudio
  直接报 “No fmt chunk found”。Core 在 `WriteWav` 里按实际 chunk 布局补写为 0 的长度
  （非 0 不动，RIFX 不改），并按 `BlockAlign` 取整读取。
- **D-109 音频预览元数据叠加**：波形占满上部，元数据以半透明白阴影黑字叠加在左上角；
  缓存命中时从 WAV 头补齐解码事实。
- **D-110 Select Game 对话框**：顶部只读当前游戏名（仅名称）；三列
  `Checked/Name/Id`，`+` 表示临时选中，点击只移动 `+`；`Name`/`Id` 可排序，
  Unity Standard 恒置顶。
- **D-123 自定义位图 Font**：`m_FontData` 为空但 `m_CharacterRects` 非空是正常 custom
  bitmap font；图集优先 `m_Texture`，否则默认 Material 的 `_MainTex`；导出图集 PNG + 字形
  JSON，无图集时只写 JSON 并诊断。
- **D-124 Font 预览交互**：标题/信息 + 可编辑文本框（固定系统 UI 字体）+ 字号/样式/背景
  按钮 + 大号渲染区；位图字体按 Core 解码的 atlas RGBA 逐字切片排版，禁用 `B/I/U`。
- **D-125 导出状态栏**：`[completed/total] {MB/s} MB/s ({EPS} EPS) Type -> path`；
  中间目录折叠为 `...`，文件名可超出宽度（性能优先）。

## 导出 / 版本 / 图标（v0.2.0）

- **D-122 Shader 导出路径使用解析名**：规划与 Export 都用 `ShaderView` 的解析名
  （顶层名可为空）。
- **D-131 导出分组新增源文件与平铺**：`ExportLayout` 增加 `BySourceFileName`（根输入文件名，
  含扩展名，如 `settingsui.bundle/`）与 `Flat`（无子目录）；仍走同一条 `SuggestPath` →
  `ExportCommitPlan` → `ExportFileWriter`。`AssetFile` 为此保存
  `SourcePath`/`SourceFileName`；Options 的 Grouping 下拉按枚举值映射，未知旧值回落
  ByTypeName。
- **D-132 会话级自定义 Unity 版本**：`AssetSession.Create(..., unityVersionOverride)` 应用到
  该会话每个 SerializedFile；不写 settings，只在当前 GUI 进程有效。优先级
  `GamePlugin.FixedUnityVersion` > 会话 override > 文件/`ISerializedFilePolicy`。
  `Options ▸ Custom Unity Version...` 显示当前会话已加载版本（按版本聚合文件数）；非固定
  插件可编辑/清空，修改仅在下一次加载生效；固定插件只读并禁用 `Use file version`；切换
  Game Plugin 后清除手动版本。输入要求前三段为数字，后缀原样保留（支持 `f1c1` 等），
  空值表示使用文件版本。
- **D-133 应用图标统一**：`App/Ui/AppIcon` 从嵌入资源 `Unity.ico` 加载共享 `Icon`；主窗口与
  所有自有弹窗（Select Game、Select UnityCN Key、key 编辑、Custom Unity Version、Export
  options、Diagnostics、About）显式赋同一实例，不回落 WinForms 默认图标。

## 插件

- **D-090 逻辑插件架构**：`GamePlugin` 是宿主组合记录，`GamePluginRegistry` 按显式 ID
  解析；`Plugins/` 提供 `IAssetTypePlugin`、`AssetTypePluginRegistry`、
  `AssetReadDispatcher`、`AssetExtensionBag`。每个标准 `XView.Read` 先分发到插件，未接管
  时调用 `ReadStandard`。插件接收原始对象字节，返回标准强类型资产；私有字段只放
  `Extensions`。插件是编译期模块，不做动态 DLL、不拆程序集。
- **D-114 类型插件同优先级规则**：`Priority` 只排序能覆盖同一对象的插件：
  `int.MinValue` = Standard 回退、`100` = 单游戏唯一插件、`200+` = 同类型多版本专用。
  同优先级必须都声明 `ClassIds` 且集合不相交，否则报歧义。
- **D-120 类型支持按会话插件 exporter 计算**：Asset List 支持类型集合 =
  内置 exporter ∪ 当前会话插件 exporter；过滤/导出范围/行标记使用同一判定。
- **D-106 Managed 程序集只能由用户显式选择**：MonoBehaviour/MonoScript 共用
  `ManagedAssemblyDirectory.ResolveSelected`，只接受 Options/首次提示窗口选择的目录；
  删除全部自动发现逻辑；目录 session-only；没有选择时按 TypeTree/raw 回落并说明原因。
- **D-112 UnityCN 上移 Core + AP 插件**：UnityCN 是多个国产 Unity 游戏共用的通用加密，
  算法在 `Formats/Container/Bundle/UnityCnCipher.cs`，Core 不内嵌游戏 key；key/签名由插件
  提供。AP 插件只声明固定 key、Manjuu 签名与 stripped 版本 `2022.3.62f3`。
- **D-113 AP AnimationClip 私有 ACL 头**：`m_MuscleClip` 与 `m_ClipBindingConstant` 之间多
  一组 ACL 头（hint `animationClip.hasMuscleAclHeader`，只消费 20 字节 + 两个数组长度）；
  修正脚部 xform 计数为 4；`m_StreamedClip` 是 Unity 原生编码，NaN 首帧哨兵跳过后继续并
  发 warning。
- **D-130 通用 UnityCN 插件与 key 列表**：`unity.cn` 复用 `UnityCnCipher` 与标准
  `UnityFsBundle`；按 `unityRevision` 选择 0x400/0x200（legacy 0x200 不是 padding）；
  stripped/`0.0.0` 且只有 0x200 时先试签名再回退 padding。key 存
  `storage/cnkeys.json`（`[{id,name,key}]`），settings 只存选中项 GUID；无 key 时拒绝加载
  并自动打开选择窗口；`GamePluginDescriptor.RequiresUnityCnKey` 表达前提。
- **D-134 理论格式边界**：`ETC_RGB4_3DS`/`ETC_RGBA8_3DS` 按普通 ETC1/ETC2A8 解码（真实
  3DS 样本待复测）；`ETC2_RGBA8Crunched` 无可靠托管解码器，不实现；平台 swizzle 无官方
  布局文档，不实现。音频新增 PCM24/PCMFLOAT WAV 与 FSB MPEG→MP3；VAG/HEVAG/XMA/AAC/
  AT9/XWMA/CELT/OPUS 只保证原始负载导出。VideoClip 永远不转码。
- **D-135 RayTracing 程序 opaque 保留**：RayTracing 是通用 `ShaderGpuProgramType`(31)，
  无 platform 映射；按 `(blobIndex, programType)` 在全部 platform 表寻找唯一记录，
  命中后只在 `Program "rtp"` 写注释 + Base64，不反编译、不伪造 platform。无真实样本，
  属理论实现。
- **D-136 HSR CBT2 独立插件**：与 `hoyo.hsr` 并列显式选择，复用 ENCR/Mr0k 容器与私有
  type 名，但按 CBT2 实测布局覆盖类型差异；不自动互切。
- **D-137 Map 独立程序**：Map 为独立 WinForms 程序，App 只通过命令行启动；Map 直接引用
  Core、Native 与 SQLite。`.uaemap` 单文件 SQLite 保存插件/时间/根路径/Incomplete/源/单元/
  对象/引用/容器/类型统计/错误/警告与源及对象 SHA-256；导出经 `AssetSession.LoadRanges`
  只打开目标单元。Unity (CN) key 不写入 Map。第三期 DIFF/增量见 D-146。
- **D-138 Arknights 私有块压缩能力**：普通 Arknights 是标准 UnityFS v8，只有数据块
  flags 4/5 用私有 LZ4；Core 新增具名能力 `IBundlePrivateBlockCodec`，插件决定 flag 含义，
  Core 不含游戏名。AssetBundle `m_PathFlags` 位于 `m_ExplicitDataLayout` 之后，插件以
  `assetBundle.noPathFlagsAfterName=true` 关闭早期探测。
- **D-139 BH3 加密 UnityFS 与 MHY ACL**：多 UnityFS unit 串接，`u32 key > 11` 时
  XORShift128 解密 header；数据块 0/3/5（Mr0k 有 SBox 预变换）；2017.4 布局由
  `Bh3AssetHintProvider` 声明。ACL 用 `AnimeStudio.ACL.MHY.dll` + `UAEACL05` 单请求 worker。
- **D-140 BH3 v9.2 Shader 哨兵与流式资源探测**：`compressedBlob` 以 4 字节 `-1` 哨兵开头
  （hint `shader.blobDataBlocksAfterSentinel`）；program blob 未压缩
  （`shader.uncompressedBlob`）。`.resS`/`.resource` 在 `FileProbe` 之前按节点路径排除。
- **D-141 GuiLongChao 私有记录与链接 LZ4**：12-byte 私有记录转置 nibble 得 16 项旋转表；
  blocks-info 与数据块是一条链接 LZ4 流（64 KiB 历史初始全零）；数据块 `0x100` 且 LZ4 时
  只旋转每块前 20 个 chunk；quantized-only clip 保留原字节并明确未解码。
- **D-142 UnityFS Fake Header 显式插件**：流式扫描第一个 `UnityFS` 后切片，前缀不解释；
  `InputLength = offset + header.size`；不进入自动识别路径，`unity.standard` 仍要求签名在
  offset 0（D-077 的自动探测禁令不受影响）。起因：Reverse:1999 实包签名前有 8 字节前缀。
- **D-143 标准 GZIP 与 UnityWebData 容器**：都属于 `unity.standard`，不新增游戏插件；
  GZIP 流式解压到 TempCache 后重新探测；UnityWebData 只解析头表、条目懒切片。
  `FileProbe` 的 `UnityWebData` 必须早于旧 `UnityWeb` 前缀判断。
- **D-144 流式资源可向父容器解析**：`OpenWork` 新增 `ContainerChain`（内层→外层），
  `ResolveExternal` 依次查当前容器、祖先容器、文件系统索引。
- **D-145 AudioClip 按真实容器导出**：`AudioClipExportFormat.OriginalPayload`（旧
  `OriginalFsb` 名字由设置回落处理）；`AudioClipPayload` 只读前 12 字节判定容器后缀；
  ISOBMFF 负载抽取临时文件复用 VideoClip 的 WebView2 播放；`VideoPreviewData` 改为
  `(name, extension, file)`。WAV 转换仍只支持 FSB4/FSB5。
- **D-146 Map 第三期 DIFF 与增量重建**：DIFF 在只读旧 Map 连接上 `ATTACH` 新 Map，差异表
  只写 TEMP；对象身份 `relative_path + node_path + pathId`，changed 由
  class/type/name/container/size/hash 任一不同判定；UI 绿/红/黄行。增量重建按相对路径 +
  size + UTC mtime 判定未变源，整棵子树复制并保留 ID；失败源重试、删除源丢弃；输出必须是
  不同文件。**artifact cache/离线预览已推翻，不实现。**
- **D-147 App/Map 私有 i18n 框架**：`src/UnityAssetExplorer.I18n` 只读语言目录/服务；
  App/Map 分别用 `AppI18n.T`/`MapI18n.T`，Core 不翻译。`.ulang` 是私有只读 TLV（布局见
  `03` §4.2）：整文件留一个字节缓冲区，value 用 `MemoryMarshal.Cast` 读取。缺失 key 返回
  `i.<key>`；`{0}` 参数缺参保留、多参忽略、不抛异常；语言按目录扫描，文件名不参与识别；
  settings 存 GUID（全 0 = English）；版本不匹配只警告。
- **D-148 Texture3D 独立读取/预览/导出**：Class 117 的 `m_Format` 是 `GraphicsFormat`
  （不是 `TextureFormat`）；数据为全 mip、z 切片、自下而上行。预览一次只显示 mip 0 的一个
  depth 切片，切片切换由预览窗口下方的进度条 + 数字框驱动（D-151）；
  导出默认 DDS（DX10 `TEXTURE3D`，无 DXGI 的 24 位/packed 16 位
  用 legacy mask），Options 可切 KTX2。块压缩卷支持由 D-150 扩展为解码后 RGBA8 导出。
- **D-149 i18n 源文本与发布生成**：仓库只提交 `storage/i18n/*.tsv`
  （UTF-8，`# id`/`# name`/`# version` 元数据 + `key<TAB>value`，值转义
  `\\`/`\n`/`\r`/`\t`），不提交 `.ulang`。`publish.ps1` 先跑 `check-i18n.ps1` 再在
  staging 生成；`build-i18n.ps1` 用于本地输出。LangEditor GUI 只编辑 `.ulang`，CLI 只有
  `compile`/`decompile`，不进入 dist/主解决方案常规构建。
- **D-150 Petit Planet 插件与 HoYoverse Release 布局**：`hoyo.petitplanet` 是大量加密
  unit 串接的私有 UnityFS 变体（自定义 AES/RC4 形变、大端块表），实现
  `IConcatenatedContainerHandler` 供按 unit 并行展开。SerializedFile 无 editor extension，
  用 `NoTargetPlatformOverride = 19`；私有类型名 1204/1206/1208/1210，IndexObject 键为
  `UInt32 x8` 十六进制（共享 `HoyoIndexObjectEnricher` 的命名格式参数）。Release 版资源
  差异全部作为具名 hint 加入 Core（`renderer.*`、`mesh.*`、
  `skinnedMeshRenderer.*`、`animationClip.*`、`texture.*`、`shader.*`），由插件按 TypeTree
  声明。ACL clip 为 split transform/scalar，由 `AnimeStudio.ACL.ZZZV2.dll` 的 `UAEACL04`
  解码。Shader 2022.3 压缩元数据 codec `1` = Zstd。Texture3D 块压缩卷按切片解码为
  top-down RGBA32（取代 D-148 中“块压缩 3D 一律不支持”的边界）。GI 显示名去掉 `(Live)`，
  MiHoYoBinData 的导出/预览/catalog 补充移到 `Games/Hoyoverse/` 共用。

## Live2D / Spine

- **D-070 Live2D**：独立 `Advanced Export ▸ Cubism L2D`；固定布局读取 Cubism MonoBehaviour，
  不依赖 Managed 程序集；遵循 Cubism 5 官方 JSON 结构（Groups 数组、Blend 字符串、motion3
  计数），名称写 UTF-8 原文；MOC3 原样保留版本；pose3 仅由 `CubismPosePart` 重建，否则明确
  报告。不做 Live2D 版本/兼容性自动检查。
- **D-079 Live2D 版本布局**：按结构事实选择固定布局，不做 offset 尝试：
  `CubismModel` 12/16 bytes、`CubismRenderController` 60/124(+renderer array)、
  `CubismRenderer` 52/92/其它（已发布 v6 样本用 offset 60）；MOC3 version `<4` 使用旧 fade
  布局。Unknown 尺寸直接诊断，不静默降级。输出固定为 `root/CubismL2D/<model>/`，同名加
  ` (1)`。
- **D-080 Live2D 原始文件优先**：存在匹配 `Moc` 引用的原始 `*.model3` 时，直接写原始
  model3/motion3/cdi3/physics3/pose3/exp3，并按 FileReferences 的相对路径导出 MOC 与纹理；
  只在缺失时生成回落文件。纹理必须来自原始 model3 的显式路径并在同一 SerializedFile 或
  同一 ContainerPath 唯一命中，否则 warning，不用文件名/尺寸猜测。
- **Spine 发现路径**：只沿 `SkeletonDataAsset.skeletonJSON` + `atlasAssets[].atlasFile`
  引用链；GI 的内嵌 atlas 由 `IInlineAssetTextProvider` 以 `spine.atlasText` 语义槽位提供。
  细节见 `13` §13。

- **D-151 Texture3D 单切片预览 + 切片进度条**：mip 0 胶片条（z 切片横向排成一张长图）在
  深卷上会变成极宽位图，既难读又浪费解码/内存，因此预览改为**一次只显示一个 depth 切片**：
  窗口下方放与 AudioClip 播放进度条同风格的 `TrackBar` 加一个数字定位框。拖动进度条逐
  slice 切换，右侧数字框实时显示当前 slice（1-based）且可直接输入精确跳转；快速拖动自然
  形成翻页式 AB 对比。弹窗只显示单张切片图像，导出仍为 DDS/KTX2，预览不参与导出逻辑。
  Core 新增 `IPreviewVolumeSource`（`Width/Height/Depth/Slice`）与
  `Texture3DSliceSource`/`ReadSlicePixels`；宿主用 `VolumeViewer` 承载，滑块固定
  0..1000 映射到 depth，避免 depth 超过 TrackBar 的 int 范围。块压缩卷的整片解码缓冲
  跨滑动复用，读窗口每次调用独立，并用 preview gate 串行化重叠读取。该条取代 D-148
  中的“mip 0 胶片条”预览形态。

## 发布、许可与安全

- **D-091 发布与许可布局**：`publish.ps1` 只发布，不运行测试。dist 根目录只放主程序、
  独立 Map 程序及其 SQLite 运行时、Console ACL 宿主四个文件及清单/共享依赖、README、
  `native/win-x64`、`storage/cnkeys.json`、`storage/i18n` 与需要的 `runtimes/win-x64`；
  许可/源码保留文件统一在 `licenses/`。Ooz 保留 `LICENSE.txt` +
  `OozCorrespondingSource.zip`；ACL 保留三份 MIT + `DatabaseSource.zip`/`ZzzV2Source.zip`。
- **已确认：发布形态与宿主**：发布形态固定为普通目录 + DLL（不做安装包/便携包/
  代码签名）；Ooz 进程内解码；ACL 每次请求一次性 Console worker，GUI 不兼任宿主；
  只有 Native 允许 `DllImport`；禁止 FMOD、游戏私有 DLL、借用游戏内 DLL 解密。
- **许可**：Ooz GPLv3+、ACL MIT、FBX Autodesk 条款、D3DCompiler Windows SDK Redist；
  自包含分发并附许可/来源/对应源码。

## 回归修复（v0.1.0 → v0.2.0）

- **D-115 Endfield `0x80` 受保护块**：block entry 多一个 uint32，数据区离线不可还原；
  必须消费该 uint32、跳过 `compressedSize`、按 `uncompressedSize` 写零占位，否则后续
  entry/node 错位。只发 warning。头部 `size` 为 `ROL64(joined, 14)`。
- **D-116 Endfield VFS 块批量 I/O**：连续可解码块合并进一个 1 MiB 池化读窗口（单块更大时
  按声明增长），受保护块先 flush 再按序零填充；批大小只是执行策略。
- **D-117 Shader 流式程序 blob**：新 tail 在 `subShaderBlobs` 后新增 per-platform 子程序表
  与外部 `.resS` blob；Core 只提供 `HasStreamingProgramBlob`/
  `StreamingProgramBlobCompression`，读取器先验新布局、失败回退旧布局。细节见 `13` §9。
- **D-118 单个串接文件的单元级并行**：新增 `IConcatenatedContainerHandler.TryGetUnitLength`
  与 `SequentialWindowSource`；session 先测边界再按连续批次 `Parallel.For`，
  `chainDegree = degree / roots`；结果与串行一致。
- **D-119 SMOL-V 编码版本 0/1**：版本 0/1 用 zigzag Decorate 增量与 MemberDecorate 合并
  记录，版本 1 操作码表 367 项；版本 0 还可能是无版本标记的 2016 布局，先按现代布局精确
  解码，失败再回退。`Put` 长度检查是结构校验，不是配额。
- **D-121 K4os LZ4 空字典**：字典为空时改走两参数重载（有历史的重载会返回 -1）。
- **D-126 HSR blocks-info 节点表位置**：`ENCR` blocks-info 在 block 表后**直接**读
  nodeCount，没有额外 4 字节；零节点时发 warning，避免静默空载。

## 版本增量

- **v0.2.0 增量**：D-130…D-145（通用 UnityCN、导出分组、自定义版本、图标、理论格式、
  HSR CBT2、Map 独立程序、Arknights/BH3/GLC 插件、Fake Header、GZIP/UnityWebData、
  AudioClip 容器后缀）。已发布。
- **v0.3.0 增量**：D-146…D-151（Map DIFF/增量重建、i18n 框架与 TSV 发布生成、Texture3D
  读取/导出与单切片预览、Petit Planet）。功能清单见 `docs/version/0.3.0.md`。

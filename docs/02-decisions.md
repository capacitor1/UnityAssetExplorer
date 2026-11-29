# 02 — 当前有效决策

> v0.2.0 已完成（2026-11-30，待用户审核后发布）。编号是稳定 ID；本文是决策日志，记录
> “为什么”；当前能力/格式以 `04`/`13`/`11` 为准。
> “已确认事项”记录无需独立编号、但不应再反复讨论的结论。

## 基础

- **D-047 无软件级限制**：不设 UAE 自定义数量/深度/尺寸/缓存/对象配额；大输入流式或落盘。
  仅真实硬件/OS/FS/CLR/格式边界直接报错。格式校验（负数、越界、溢出、计数×stride、
  坏 PPtr/环/重复 ID）必须保留。
- **D-049 内存目标**：短时 16 GiB 峰值（<60s）可接受，长期物理内存目标 ≤4 GiB；
  是验收目标，不是拒绝资源或提前估算拒绝的依据。小中间数据可留内存（元数据/短命缓冲），
  资产解压数据按 D-127 一律落 VFS；后端切换不得改变输出。
- **D-066 手动重验证**：自动化/代理不运行完整安装、全角色、长时重型任务；由用户手动执行并反馈。
  不设固定反馈模板；任何问题由用户手动测试后实时反馈。
- **D-069 诊断**：不设自定义错误码；诊断只记录时间、严重性、消息、文件/offset/对象和完整异常。

## 核心与格式

- **D-074 外部资源解析**：`.resS`/`.resource` 按容器完整路径/文件名、同目录、父目录、session
  已打开输入文件名索引解析；不递归扫描全盘。
- **D-075 Unity 6000.2+ Mesh/Skin**：读取 `MeshLodInfo`；刚性 skin 可只有单分量
  BlendIndices（权重按 1）；SMR 多余 blend-shape 权重不影响导出；FBX 边界把 glTF
  column-major 逆绑定矩阵转置为 native 的 row-major。
- **D-077 理论实现**：没有真实样本的格式/版本仍须按公开格式、已知字段和资产引用链写完整
  代码，并在文档标注“理论实现，未经样本测试”；之后遇到样本再复测修正。
  禁止用文件名/扩展名/内容嗅探/文件头猜测/逐个 offset 尝试来发现或识别资源；这些方法只能
  用于资产引用链已确认后的格式解析。已确认的明文 TextAsset 由普通 Export 处理，Advanced
  Export 只负责非明文或内嵌 MonoBehaviour 的数据。
- **D-095 Endfield Shader/ACL 压缩布局**：Endfield Shader 由 TypeTree/具名 hints 识别
  descriptor-set 参数、额外 pass 布尔、different-material keyword 数组、LOD-streaming
  `subShaderBlobs`、`m_CompressionType` 与 combined player program record。combined record
  的 176-byte 头给出 fragment/vertex 两段 bytecode；D3D11 段按 DXBC、Vulkan 段按 SMOL-V
  解析。PS5/其它 console 程序没有公开反编译格式，导出时必须保留为带原因的 Base64 opaque
  文本，不得因无法反编译而让整个 Shader 导出失败。
  Endfield `AnimClipAclCompressedBuffer` 的 transform/root/float 段都是自包含
  `compressed_tracks`（tag `0xAC11AC11`，带 padding）。Native worker 新增 raw-tracks 模式：
  先校验 size/tag/version/algorithm/type/FNV hash/输出容量，再调用同一个
  `AnimeStudio.ACL.DB.dll`（database=NULL）；transform track 依 position/rotation/scale
  binding 的 path 映射，float track 依 binding 顺序映射；transform 与 float 的采样数/采样率
  可以不同，各自独立成帧。root track 保留但不绑定到曲线。该路径不使用 GI 的 database ABI。
- **D-096 纹理解码补充**：ETC1/ETC2/EAC、ASTC、PVRTC、ATC、YUY2 统一由托管
  `AssetRipper.TextureDecoder` 2.7.0（MIT）解码，不再手写算法；ETC_RGB4Crunched 由
  CrnLib 解出 ETC1 块后交给同一 ETC1 解码。BC1/BC3/BC4/BC5/BC7 默认仍走已实测的
  `BCnEncoder.Net`；Options 可切换为 `AssetRipper` 后端做对照。BC6H 保持内置 tonemap
  路径。解码结果统一翻转成 top-down RGBA32，与非压缩/BCn 路径一致。没有真实游戏样本的
  格式标记为理论实现，拿到样本后复测。
  `Preserve HDR` 默认开启：独立 Texture2D 的 RGBAHalf/ASTC HDR 写 Radiance `.hdr`，
  关闭时写 8-bit PNG；Model/Spine/Live2D 纹理引用固定为 PNG，Raw 导出不受影响。

## 加载、缓存、并发

- **D-059/D-062 VFS/并行**：logical key/extent/lease；固定 write lanes；rollover/阈值只是策略；
  读窗口是 worker-owned I/O 策略；多 root/文件级 catalog 并行但输出顺序确定。
- **D-060 GUI 真实数据**：虚拟列表、后台加载/预览、不阻塞 UI；不伪造占位资源。
- **D-064 ACL**：复用 `AnimeStudio.ACL.DB.dll` / `AnimeStudio.ACL.SR.dll` /
  `AnimeStudio.ACL.ZZZV2.dll`，每次解码一次性 worker 进程，宿主固定为独立 Console 程序；
  原生内部不可取消；输入/输出范围与计数先校验。

## GUI / 预览 / 设置

- **D-056 GUI**：AnimeStudio 式布局；App 只接 Core 已有能力；Maps 由独立 Map 程序实现
  （D-137），App 不内置 Map 逻辑。
- **D-072 设置/进度/诊断**：设置固定 `<程序>/storage/settings.json`；Managed 目录仅 session；
  导出显示真实项目进度；Diagnostics 三列并提供完整异常详情/复制；Options 使用分页。
- **D-097 Options 页面密度**：固定显示的选项名称必须精简（必要时缩写），完整解释放在
  `ToolTip` 中，鼠标悬停显示；ToolTip 用显式换行做语义切分（摘要一行、空行、普通文本
  逐行），只有下拉菜单/多选列表才用 `-` 列表，不依赖自动分词换行。禁止把长段说明直接
  写进选项页导致“文字多、选项少”。新增或修改 Options 时必须同时提供短名称与 tooltip
  说明；该规则同样适用于既有选项。
- **已确认：内存回收**：`Auto reclaim` 默认关闭；开启后只在 Reset/加载/层级/大批导出
  完成点调度一次 managed GC。`Aggressive reclaim` 只控制自动回收是否额外调用
  `ProcessMemory.TrimWorkingSet`；菜单 `Reclaim memory` 始终执行彻底回收（GC + Trim）。
  回收只释放临时对象/未用页，不是缓存/数据限制。

## 插件

- **D-090 逻辑插件架构**：`GamePlugin` 是宿主组合记录，`GamePluginRegistry` 按显式 ID
  解析已实现插件；游戏模块统一为 `*Plugin`。
  Core 新增 `Plugins/`：`IAssetTypePlugin`、`AssetTypePluginRegistry`、
  `AssetReadDispatcher`、`AssetExtensionBag`。每个标准 `XView.Read` 先分发到插件，
  未接管时调用 `ReadStandard`；容器仍由 `IContainerHandler` 按顺序接管。
  插件接收原始对象字节，返回标准强类型资产；私有字段只放 `Extensions`，Core 不读取。
  Endfield 的 `AnimationClip`/`Animator` 已迁移为 `EndfieldAnimationClipPlugin`/
  `EndfieldAnimatorPlugin`，其余类型由 `ArknightsEndfieldHintProvider` 按 ClassId 提供
  facts。插件是编译期逻辑模块，不做动态 DLL、不拆程序集。
  “新增几十个游戏完全不动 Core”只对“容器 + 类型插件 + 标准资产”类差异成立；
  新流水线阶段或新 Unity 标准仍需要 Core 接口演进。

## Live2D / Spine

- **D-070 Live2D**：独立 `Advanced Export ▸ Cubism L2D`；固定布局读取 Cubism MonoBehaviour，
  不依赖 Managed 程序集；遵循 Cubism 5 官方 JSON 结构（Groups 数组、Blend 字符串、motion3
  计数），名称写 UTF-8 原文；MOC3 原样保留版本；pose3 仅由 `CubismPosePart` 重建，否则
  明确报告。不做 Live2D 版本/兼容性自动检查；Live2D 与 UAE 核心无关，保持固定布局读取。
- **D-079 Live2D 版本布局**：按结构事实选择固定布局，不做 offset 尝试：
  `CubismModel` 12/16 bytes、`CubismRenderController` 60/124(+renderer array)、
  `CubismRenderer` 52/92/其它（已发布的 v0.1.0 v6 样本使用 offset 60）；MOC3 version `<4` 使用旧 fade
  布局，`>=4` 使用含 ModelFadeIn/Out 的新布局。Unknown 尺寸直接诊断，不静默降级。
  输出固定为 `root/CubismL2D/<model>/`，同名模型目录自动加 `(1)` 序号。
- **D-080 Live2D 原始文件优先**：模型存在匹配 `Moc` 引用的原始 `*.model3` 时，直接写原始
  model3/motion3/cdi3/physics3/pose3/exp3 TextAsset，并按其中 FileReferences 的相对路径导出
  MOC 与纹理；只在缺失时生成回落文件。纹理必须来自原始 model3 的显式路径并在同一 SerializedFile
  或同一 ContainerPath 唯一命中；否则 warning，不用文件名/尺寸猜测，不判整体失败。

## 发布、许可与安全

- **D-091 发布与许可布局**：`publish.ps1` 只发布，不运行任何测试。dist 根目录只放主程序、
  独立 Map 程序及其 SQLite 运行时、Console ACL 宿主的四个文件及其清单/共享依赖、README
  与依赖目录（`native/win-x64`；需要时保留 `runtimes/win-x64`）；项目 LICENSE、
  `THIRD-PARTY-NOTICES.md`、第三方许可和源码保留文件
  统一在 `licenses/`。Ooz 只保留 `LICENSE.txt` + 单一 `OozCorrespondingSource.zip`
  （含对应源码、SIMDe 声明、构建脚本）；ACL 保留三份 MIT，以及 `DatabaseSource.zip` 与
  `ZzzV2Source.zip` 两个源码归档。不得把许可文本散落在 DLL 旁边。
- **已确认：发布形态**：固定为普通目录 + DLL；不做安装包、便携包或代码签名。
- **原生边界**：原生代码仅在 `UnityAssetExplorer.Native`；Core 通过接口/注册表调用。
  只有 Native 程序集允许 `DllImport`/`LibraryImport`。
- **禁止项**：FMOD、游戏私有 DLL、未知来源/私有接口 DLL；禁止借用游戏内 DLL 解密。
- **已确认：Ooz/ACL 隔离**：Ooz 保持进程内解码（逐块 worker 的启动/IPC 成本高于解码本身）；
  ACL 保持每次请求一次性独立 Console worker（原生分配器无法释放）；GUI 不兼任 ACL 宿主。
- **许可**：Ooz GPLv3+、ACL MIT、FBX Autodesk 条款、D3DCompiler Windows SDK Redist；
  自包含分发并附许可/来源/对应源码。

- **D-107 Scene Hierarchy 缩进引导线自绘**：虚拟化树保持 `ListView`（`VirtualMode`），
  启用 `OwnerDraw` 后在 `DrawItem` 里用像素几何绘制缩进，取代原先把 `└┄ ├┄ ┆` 拼进行文本的
  制表符方案（比例字体下宽窄不一、行间断开，视觉效果差）。每个深度级固定宽度（96 DPI 下
  14 px，按 `DeviceDpi` 缩放）：祖先有后续兄弟时画贯穿整行的竖干，本行画到标记的横肘，
  可展开节点画 Vista+ 主题三角形（`►`/`▼`），选中行走 `SystemBrushes.Highlight`，文字用控件
  字体与 `TextRenderer`，整体贴近原生 `TreeView`。行高通过 Native 的
  `RuntimeInterop.SetListViewRowSpacing`（`LVM_SETITEMSPACING`）与自绘高度对齐——App 不直接
  声明 P/Invoke。`Row` 不再保存前缀字符串，只用 `uint` 位掩码标记各祖先列是否有竖干，
  `AppendVisible` 不再做字符串拼接。展开/折叠命中测试复用同一套 `GetExpandBoxBounds` 几何。
  引导线颜色随焦点/选中调浅，不引入用户可配置项，保持“开箱即用”。

- **D-108 FSB 重建 WAV 长度补正**：Fmod5Sharp 对部分编码（实测 IMA ADPCM / XBOX 4-bit IMA）
  重建出的 RIFF/WAVE 把 `RIFF` 与 `data` 长度留为 0，NAudio 以 `RIFF` 长度界定 chunk 扫描范围，
  为 0 时直接报 “No fmt chunk found”（此时 WAV/peaks 都尚未落盘，表现为预览失败且无缓存文件）。
  Core 在 `WriteWav` 里重建后按实际 chunk 布局补写为 0 的长度字段（非 0 不动，RIFX 不改），
  并按 `BlockAlign` 取整读取块以满足 NAudio 整块读取约束。不改用自研 WAV 解析、不替换 NAudio。

- **D-109 音频预览元数据叠加**：AudioViewer 去掉独立白色标题行，波形占满上部；元数据改用图片预览
  的透明叠加思路绘制在波形左上角，因背景白/蓝而固定黑色文字 + 半透明白阴影（`PreviewInfoOverlay`
  新增可配色重载，图片路径仍为白字黑影）。内容含名称、编码、采样率、声道、位深、子音轨、
  `FSB 原始字节 → WAV 解码字节`、采样点数与时长；受 `Display asset info` 开关控制。
  缓存命中时用 `AudioClipDecoder.ReadDecodedInfo` 从 WAV 头补齐解码事实，不再显示残缺元数据。

- **D-110 Select Game 对话框**：顶部只读文本框显示**当前生效**的游戏名（仅名称，不含 ID），
  只在按 OK 后更新；列表为三列 `ListView`（`Checked`/`Name`/`Id`，Details、非虚拟化），
  `Checked` 列空=未选中、`+`=临时选中。点击行（含 Checked 单元格，按命中测试定位）只移动 `+`，
  不改只读文本框，语义上“尚未提交”。排序：默认按 Name 首字母；点击 `Name`/`Id` 表头切换
  正序/倒序，点击 `Checked` 表头不参与排序；无论排序方向，Unity Standard 恒在列表最顶端。
  排序状态变化时 `+` 与选中行跟随移动，不重建只读框。对话框可缩放，避免旧版过于紧凑。

## 回归修复（容器 / 资源 / 插件）

- **D-111 LZ4 统一使用 K4os（CLR 可容纳块）**：标准 raw LZ4 block 与预设字典的常规路径仍
  全部委托 `K4os.Compression.LZ4`。单块或输出超过 CLR 数组上限时，K4os span API 无法工作，
  `Lz4StreamDecoder` 改用带 64 KiB history ring 的 raw-block 流式 walker（不是 LZ4 frame），
  保持标准 token/offset/重叠复制语义；该路径只为超大块存在。Endfield 私有 token 变体
  `Lz4InvBlockDecoder` 仍保留自有解析（K4os 无法解析）。
- **D-113 AP AnimationClip：私有 ACL 头 + 脚部 xform 计数修正**：Azure Promilia 的
  AnimationClip 在 `m_MuscleClip` 与 `m_ClipBindingConstant` 之间多一组 ACL 头
  （4×UInt32 + float + 2 个字节数组），由 hint `animationClip.hasMuscleAclHeader` 声明，
  Core 只消费固定 20 字节与两个数组长度。另修正 `AnimationMuscleReader` 的脚部 xform 计数：
  `UnityVersion.Major` 是发布年份（2022/6000），原 `version.Major < 5 ? 5 : 3` 恒取 3，
  实为 4 个（`m_StartX`/`m_StopX`/`m_LeftFootStartX`/`m_RightFootStartX`）。
  `m_StreamedClip` 是 **Unity 原生**的帧/关键帧编码，不是 ACL `compressed_tracks`；
  `AnimationCurveDecoder.ReadStreamed` 将 NaN 首帧哨兵视为正常标记、跳过后继续解码并发出
  一条 Warning，不把 NaN 当作损坏/配额；布局修正后 204/204 clip 直接解码出曲线。
- **D-114 类型插件同优先级规则**：`Priority` 只排序**能覆盖同一对象**的插件，不是给不同
  类型排座次。约定阶梯：`int.MinValue` = Standard 回退、`100` = 单游戏唯一插件、
  `200+` = 同类型多版本/窄接管的专用插件。`IAssetTypePlugin` 新增可选 `ClassIds`
  （可接管的 ClassId 集合）；`AssetTypePluginRegistry` 对同一优先级组内**任意两项**检查
  **集合相交（或任一方未声明）**，相交即报歧义，集合不相交则允许共存。起因：Endfield 的 `animation-clip`(74) 与
  `animator`(95) 同为 100 被旧校验一律拒绝，导致整个游戏无法加载；HSR 同构问题一并修复。
- **D-112 UnityCN 上移 Core + Azure Promilia 插件**：UnityCN 是多个国产 Unity 游戏共用的
  通用 bundle 加密（AES-ECB 保护 info/签名记录 → Index/Sub 表 → 逐块长度记录解密），
  因此算法放在 `Formats/Container/Bundle/UnityCnCipher.cs`，Core 不内嵌任何游戏 key；
  key 与接受的签名由游戏插件提供。`enc.azurepromilia` 仅提供固定 key
  `7a346c32336268352333356826333231`、Manjuu 签名、UnityFS 容器与
  stripped 版本声明 `2022.3.62f3`。仅 LZ4 块执行 UnityCN 解密，未压缩块原样拷贝。
- **D-115 Endfield 0x80 受保护块**：`flags & 0x80` 的 block entry 比普通块多一个
  uint32；其数据区是加密块，离线不可还原（AnimeStudio/EndfieldStudio 同样只做占位）。
  读取器必须消费该 uint32、跳过 `compressedSize`、按 `uncompressedSize` 写零占位，
  否则后续 block/node 会整体错位（表现为 node count 读成 1207080769）。块内对象为空是
  预期边界，只发 warning，不让整个容器失败。顺带把头部 `size` 修正为
  `ROL64(joined, 14)`；旧 ROR18 只影响 `BlocksInfoAtTheEnd`，不会改变正常块表解析。
- **D-117 Shader 流式程序 blob（新布局 + 旧版 fallback）**：2026-11-25 大版本后，Shader 在
  `subShaderBlobs` 之后新增 `uint32 count + count×(uint32 length + byte[length])` 的
  per-platform 子程序表（表内 `uint32 count + 12-byte {offset,length,segment}`），随后是
  `{uint64 offset; uint32 size; string path}`，指向外部 `.resS` 中的程序 blob；之后才是
  platforms/offsets/compressedLengths/decompressedLengths/compressedBlob/stageCounts/
  `m_CompressionType`/dependencies/nonModifiableTextures/baked（LOD 模式下顶层段表为空）。
  外部 blob 段为 Zstd。Core 只新增通用具名能力 `HasStreamingProgramBlob` 与
  `StreamingProgramBlobCompression`；`ArknightsEndfieldHintProvider` 启用并声明 Zstd。
  读取器先按新布局的结构与 platform 数验证，失败则回退旧布局（`subShaderBlobs` 后直接
  platforms），旧版/新版对象都可读。外部 blob 经 `AssetFile.ResolveExternal` 解析；缺失时
  只影响程序导出，ShaderLab 预览不受影响。
- **D-118 单个串接文件的单元级并行**：一个 `.chk` 可能是几十万个小 VFS 串接；只按 root
  切分线程时，单文件只能占一个 worker。Core 新增可选能力
  `IConcatenatedContainerHandler.TryGetUnitLength`（只读单元头/表并返回消费长度）和
  `SequentialWindowSource`（1 MiB 预读窗口，仅用于顺序元数据扫描）。`AssetSession` 先测出
  单元边界，再按连续批次用 `Parallel.For` 展开；每批独立 `InputLoad`，完成后按单元顺序
  `Adopt` 合并 files/diagnostics，结果与串行一致。`chainDegree = degree / roots`：单文件
  用满并发，多文件仍由 root 并行占满。Endfield VFS 的单元长度优先用头部声明的 `size`
  并校验范围；`BlocksInfoAtTheEnd`/非法声明回退完整表解析。VFS 解码总长度已知，
  `RoutedCacheStream` 接受 `expectedLength`，同一 lane 上的并发 writer 预留连续区间，
  不会因“未知长度 writer 各开新块”产生每单元一个物理块。批大小与窗口大小只是调度/I/O
  策略，不是资源配额。
- **D-116 Endfield VFS 块批量 I/O**：VFS 数据块可小到数百字节（受保护块可能只覆盖一个
  220 B 对象）。源以 `FileSource`（`FileOptions.RandomAccess`，无 OS 预读）打开，旧循环又对
  每块单独 `ReadExactly` 并分配两个 `byte[]`，把 1 GB 的 `.chk` 变成数十万次串行小 I/O。
  多 root 并行时延迟被并发掩盖；批量末尾只剩 1–2 个 root 时单流吞吐跌到 <10 MB/s，表现为
  “假死”。`EndfieldVfsContainerHandler` 改为把连续可解码块合并进一个 1 MiB 池化读窗口
  （单块更大时按声明增长，不是上限），解码输出同样按批写入；受保护块仍先 flush 再按序零
  填充。批大小/缓冲大小只是执行策略，块数、节点数、字节数没有软件限制。

## Managed

- **D-106 Managed 程序集只能由用户显式选择**：MonoBehaviour/MonoScript 使用同一
  `ManagedAssemblyDirectory.ResolveSelected`，只接受 Options 或首次提示窗口里由用户选择的
  目录。删除按输入路径向上查找同名 `Managed`、同级 `*_Data/Managed`、猜测候选等全部自动
  发现逻辑；宿主也不再因“存在惯例目录”而跳过提示。没有用户选择时直接按无程序集回落
  TypeTree/raw，并给出明确原因。目录仍为 session-only，不写入 `settings.json`；选中后可在
  Options 查看/修改，同一会话内第二次起不重复弹窗（用户取消后同样不重复提示）。

## 回归修复（2026-11）

- **D-119 SMOL-V 编码版本 0/1**：旧解码器只实现 2016-08-31 布局（Decorate 原始增量、
  无 MemberDecorate 合并），遇到 Unity 现代 Vulkan 程序（编码版本 1，芯片 `0x01010000`）
  在第一个 MemberDecorate 合并处错位，并错误报告“operands exceed instruction length”。
  字节码本身合法：官方 `aras-p/smol-v` 编码器对修复后的 SPIR-V 重新编码得到逐字节相同的
  886 B 流。修复按官方解码器实现：编码版本 0/1 使用 zigzag Decorate 增量；MemberDecorate
  合并记录（count + member-index/decoration/Offset 增量 + 可选长度）扩展为多条 SPIR-V
  指令；版本 1 使用 367 项操作码表（版本 0 为 331 项）。版本 0 还可能是无版本标记的 2016
  布局，先按现代布局精确解码，失败时才按 2016 布局重试。`Put` 的长度检查保留为结构校验，
  不是数据配额；每条指令仍必须精确落在声明的 SPIR-V 输出长度内。
- **D-120 类型支持按会话插件 exporter 计算**：Asset List 的“支持类型”过滤与 Export scope
  原先只看 App 内置 exporter，GI `MiHoYoBinData`(1208) 虽已有 Core exporter/preview/view
  仍被隐藏，`ExportScope.All` 也把它当不支持。改为 `AssetTypeSupport` 持有当前会话的
  `GamePlugin`，支持集合 = 内置 exporter ∪ 插件 exporter；`AssetRow` 接受同一实例，过滤、
  导出范围与行标记使用同一判定。不把游戏名/ClassId 判断写进 App 或 Core。
- **D-121 K4os LZ4 空字典**：`LZ4Codec.Decode(source, history, destination)` 在字典为空时
  返回 -1（K4os 只允许有历史的块走该重载）。`Lz4BlockDecoder` 在 `dictionary.IsEmpty` 时
  改走两参数重载；两者输出一致。AP 样本 shader
  `Hidden/Lens Render Pipeline/PostProcessing/UV Distort` 修复前解码失败，修复后
  `compressed 791 / decompressed 1664`，`WriteText` 591 字符、0 diagnostics。
- **D-122 Shader 导出路径使用解析名**：Endfield 等 Shader 的顶层 `m_Name` 可以是空串，
  真正的名字在 `m_ParsedForm.m_Name`。通用 `SerializedFileIndex.ReadObjectName` 只读顶层
  名字，规划阶段得到空名，而 `ShaderExporter.Export` 使用 `ShaderView.Name`（解析名），
  于是 `ExportCommitPlan.ValidatePath` 报“undeclared output path”。`GetExportPaths` 改用
  `ShaderView.ReadName`（只读顶层名与 parsed-form 名，不构建完整模型/字节码），与 Export
  使用同一名称来源。导出文件名因此为 `Sprites_Default.shader` 而不是 pathId。
- **D-123 自定义位图 Font**：Font 可以没有 `m_FontData` 和 `m_FontNames`，只有
  `m_CharacterRects` 指向的图集（AP 样本 10 个字形，`_MainTex` 为 400×200 DXT5）——这是
  Unity 的 custom bitmap font，不是损坏对象。`FontView` 解析 `CharacterInfo`
  （index/uv/vert/advance/flipped，41 字节对齐到 44）并保留 `m_Texture` 与
  `m_DefaultMaterial`；没有字体程序但有字形时不再抛 `EmptyAssetException`。图集按引用链
  解析：优先 `m_Texture`，否则默认 Material 的 `_MainTex`（`FontAtlas`，不做文件名/内容
  猜测）。预览和导出都使用该图集；导出写 `<name>.json`（字形度量，含 atlas 文件名）
  与 `<name>.png`（图集）。图集无法解析时只写 JSON，并给出明确诊断；系统字体引用仍按
  `EmptyAssetException` 跳过。
- **D-124 Font 预览交互**：内嵌 TTF/OTF 预览改为“标题/信息 + 可编辑文本框 + 大小/样式
  按钮 + 大号渲染区”。标题使用系统 UI 字体（`MessageBoxFont`）加粗；可编辑 TextBox 不跟随
  解析字体，固定使用系统 UI 字体，避免高 DPI 下私用字体渲染发糊。按钮为
  `A-`/`A+`、`B`/`I`/`U`、`Background...`、`Reset`；`Reset` 同时恢复字号、样式和示例
  文本。`Background...` 打开 `ColorDialog`，可把预览区背景改为深色以看清白色字形。
  自定义位图字体用 Core 在 worker 解码的 atlas RGBA + `FontGlyph` 逐字切片，按
  `vert`/`advance` 排版并用 GDI+ 绘制；布局与 TTF 预览一致，`B/I/U` 禁用（没有可合成
  的真实字形）。预览控件在 UI 线程只做 `Bitmap` 包装，不在 UI 线程解码图集。
- **D-125 导出状态栏**：主 Export 的底部提示改为
  `[completed/total] {MB/s:F3} MB/s ({EPS:F3} EPS) Type -> path`；`Completed` 统计所有
  已处理项目（成功/重复/跳过/失败），`MB/s` 用累计写入字节 / 导出阶段耗时，`EPS` 用
  已处理数 / 导出阶段耗时。`AssetExportProgress` 新增 `Path`/`BytesWritten`/`Elapsed`
  事实字段；路径保留盘符与完整文件名，中间目录统一折叠为 `...`，不做中段省略/测量，
  文件名可超出状态栏宽度（用确定性格式换取高频刷新性能）。
- **D-126 HSR blocks-info 节点表位置**：`ENCR` blocks-info 在 block 表后**直接**读
  `nodeCount`，没有额外的 4-byte block-count 字（与 AnimeStudio
  `BundleFile.ReadBlocksInfoAndDirectory` 一致）。此前多 `Skip(4)` 会把 nodeCount 读成 0，
  容器“成功”打开但产生 0 文件/0 条目、0 诊断，表现为 App 显示没有文件被加载。修复后
  `samples/HSR` 两个 `.block` 分别为 29 文件/87 条目与 2 文件/4 条目。另在零节点时加
  warning，避免再次静默空载。
- **D-127 解压资产始终落盘**：删除所有“小于阈值就留在托管堆”的内存路由
  （`InMemoryBundleThreshold`/`InMemoryShaderThreshold`/`InMemoryPreviewThreshold`/
  `InMemoryModelThreshold`/`ModelMemoryRoutingThreshold`/`ResidentMemoryRoutingThreshold`、
  `TempCache` resident entry、`RoutedCacheStream` 的 MemoryStream 分支、`UnityFsBundle`
  的整包 `byte[]` 快路径、Shader/ACL/Model 的小数据常驻分支）。`RoutedCacheStream` 首次
  写入即创建 VFS extent；容器/Shader/ACL/模型/预览文本一律只保留索引、句柄和 extent
  元数据。大游戏加载时托管堆不再随解压总量线性增长，OS 页缓存可独立回收/换出。
  代价是磁盘 I/O 增加；这是有意取舍。Options 中对应 RAM 路由项已移除。
  硬边界：单个 cache 文件/连续 extent 上限 16 TB（`TempCache.MaxSingleCacheFileBytes`，
  超出直接报系统容量错误）；总 cache 使用 checked 64-bit 累计，`long.MaxValue` 本身
  就是隐式上限，不再另设 16 EB 检查。
- **D-128 会话级 TypeTree 去重**：同一游戏的 SerializedFile 会重复序列化相同的
  TypeTree。`AssetSession` 持有 `TypeTreeCache`，`SerializedFileReadOptions.TypeTreeCache`
  把结构相同的 TypeTree（节点字段 + string buffer + blob version/hash）intern 为同一实例；
  `TypeTree` 读取后不再被修改，因此共享安全。AP 100 个 `.r` 样本的托管堆从约 2.56 GB
  降到约 0.40 GB（不含 App 行），加载时间从 5.5 s 降到 3.6–3.8 s。
- **D-129 TempCache 命名缓存与 AudioClip**：`TempCache` 新增
  `CreateNamedKey`/`TryOpenSource`/`Pin`，供可复用会话缓存使用；pinned entry 在最后一个
  reader lease 释放后仍保留到 session 结束。`DiskBlockRolloverSize` 默认 1 GiB，
  `ReadStreamCount` 默认 8。AudioClip 预览的 WAV 与 peaks 改为 pinned VFS extent：
  `AudioClipDecoder.WriteWav` 仍需可 seek 的头部回填，所以只在解码期间使用 session
  media 目录中的临时物理文件，完成后复制进 TempCache 并删除临时文件；播放用
  `WaveFileReader(SourceReadStream)`，不再保留 WAV/peaks 物理文件。VideoClip 因
  MediaFoundation/WebView2 只接受真实路径，继续使用 `TempCache.CreateFile`。

## v0.2.0 增量

- **D-130 通用 UnityCN 插件与 key 列表**：`unity.cn`（显示名 `Unity (CN)`）是独立
  `GamePlugin`，复用 `Formats/Container/Bundle/UnityCnCipher` 与标准 `UnityFsBundle`；
  `UnityFsBundle.Open` 新增可选 `UnityCnKey`，按 `unityRevision` 选择 0x400/0x200 加密
  flag（legacy 0x200 不再当作 blocks-info padding），记录后按版本对齐，LZ4/LZ4HC 加密块
  解密后再解压。stripped/`0.0.0` 且只有 0x200 时先尝试签名，识别失败才回退为 padding，
  避免把现代 padding 误读成 0x46 记录。AP 的 `enc.azurepromilia` 容器路径保持不变。
  key 单独存放于 `<程序目录>/storage/cnkeys.json`，格式为 `[{id,name,key}]`（只保留 AnimeStudio
  的显示名与 16-byte hex key，丢弃未使用的 ID；`id` 是内部随机小写 GUID）。Settings 只保存
  选中项的 `UnityCnKeyId` GUID 字符串（全 0 GUID 表示未选择，非 GUID 视为无效设置并修复）；
  选择 Unity (CN) 后没有 key 时不允许加载，拖入/打开文件会提示并自动打开
  `Select UnityCN Key`，用户取消则本次不加载。该窗口可增/改/删 key，OK 时原子写回该 JSON。
  发布脚本与 App 内容项都会携带仓库 `storage/cnkeys.json` 种子。
  App 通过 `GamePluginDescriptor.RequiresUnityCnKey` 识别该加载前提，不硬编码插件 ID。
  非 AP 的版本变体属理论实现（D-077），未用真实样本复测；AP 已证明底层解密器可用。

- **D-131 导出分组新增源文件与平铺**：`ExportLayout` 增加 `BySourceFileName`（2）与
  `Flat`（3）。前者用 `AssetFile.SourcePath` 的根输入文件名（含扩展名，例如
  `settingsui.bundle/`）作为唯一子目录，不是内部 CAB/SerializedFile 节点名；后者返回空
  目录，文件直接写在导出根。`AssetFile` 为此保存 `SourcePath`/`SourceFileName`。
  两个新布局仍走同一条 `SuggestPath` → `ExportCommitPlan` → `ExportFileWriter`：
  并行同路径先按请求序提交，再用 SHA-256 判重，内容不同则 ` (0)`/` (1)` 编号；
  未增加任何配额或跨批次缓存。Animator 等必须多文件的导出仍保留自己的模型子目录。
  Options 的 Grouping 下拉按枚举值映射，未知旧值回落 ByTypeName。

- **D-132 会话级自定义 Unity 版本**：`AssetSession.Create(..., unityVersionOverride)` 把宿主
  选择的版本应用到该会话每个 SerializedFile 的 `SerializedFileReadOptions.UnityVersionOverride`；
  不写入 `settings.json`，只在当前 GUI 进程生命周期内有效。优先级固定为：
  `GamePlugin.FixedUnityVersion` > 会话 override > 文件自身/`ISerializedFilePolicy` 提供的
  版本。AP 声明固定 `2022.3.62f3`；`GamePluginDescriptor.FixedUnityVersion` 让宿主无需构造
  插件即可显示。`Options ▸ Custom Unity Version...` 显示当前会话已加载版本（按版本聚合文件
  数）；非固定插件可编辑/清空，修改仅在下一次加载生效，当前会话不追溯；固定插件显示固定值
  并只读、禁用 `Use file version`。切换 Game Plugin 后清除手动版本（无论切换到哪个插件）。
  输入要求前三段为数字 `major.minor.patch`，后缀原样保留（支持 Unity 中国版 `f1c1`
  以及额外点/元数据）；空值表示使用文件自身版本，含空白或前两段非数字则拒绝。
  多个文件仍共享同一会话版本，不可能出现“只覆盖一部分”的静默行为。

- **D-133 应用图标统一**：`App/Ui/AppIcon` 一次性从嵌入资源 `Unity.ico` 加载共享 `Icon`；
  主窗口以及所有自有弹窗（`ProfileDialog`、`UnityCnKeyDialog`、`UnityCnKeyEditDialog`、
  `UnityVersionDialog`、`ExportOptionsDialog`、`DiagnosticsDialog`、`AboutDialog`）都显式
  赋同一个实例，不再回落 WinForms 默认图标。共享实例活到进程结束，不随窗口销毁。

- **D-134 理论格式边界**：`ETC_RGB4_3DS` 按普通 ETC1、`ETC_RGBA8_3DS` 按 ETC2A8 解码
  （AnimeStudio 与第三方 PICA200 解码器均按透明容器内的普通 ETC1/ETC2 alpha 处理；若真实
  3DS 样本显示额外 tiling 再修正）；这是本批新增的 3DS 支持。`ETC2_RGBA8Crunched` 不实现：
  `KevInc.CrnLib` 0.2.4 只暴露 DXT/ETC1(8bpp)，没有 ETC2 alpha(16bpp)，
  `AssetRipper.TextureDecoder` 不含 Crunch，且无样本可验证 native 移植。平台 swizzle 不
  实现：Unity 无官方布局文档，AnimeStudio 只有 XBOX360 字节交换，Switch/PS4 等来源互相
  矛盾；不按文件名/内容猜测。
  音频新增 PCM24/PCMFLOAT 的 WAV 重建，以及 FSB MPEG 帧直出为 MP3 后交给 NAudio 解码
  （FMOD 的 MPEG sample 数据本身就是 MP3 帧，python-fsb5 同语义）。VAG/HEVAG/XMA/AAC/
  AT9/XWMA/CELT/OPUS 没有可靠托管解码器：WAV 转换明确提示改用原始负载导出；原始负载始终
  按真实容器后缀导出（D-145）。VideoClip 保持原始数据直出，官方 H.264/VP8/H.265 编码不做
  转码或重封装。

- **D-135 RayTracing 程序 opaque 保留**：RayTracing 是 Unity 通用 `ShaderGpuProgramType`
  (31) 和 `SerializedProgram.progRayTracing`，不是 ZZZ 私有格式；但它没有
  `ShaderCompilerPlatform` 映射，AnimeStudio 也只解析不导出。没有任何可靠资料说明其平台
  归属，禁止猜测 D3D11/PS5。UAE 在全部 platform 表（含 per-platform blob）中按
  `(blobIndex, programType)` 寻找自身类型为 RayTracing 的记录；多个候选的代码长度/hash
  必须一致，否则拒绝保留。命中后只在 `Program "rtp"` 内写注释 + Base64 原始字节
  （不反汇编、不伪造 SubProgram platform）；未命中保留原 warning。该路径无真实样本，属
  理论实现。

- **D-136 HSR CBT2 独立插件**：`hoyo.hsr.cbt2`（Honkai: Star Rail CBT2）作为与
  `hoyo.hsr` 并列的显式插件，复用 ENCR/Mr0k 容器与 private type names，但按 CBT2 实测
  布局覆盖类型差异：AnimationClip 仍是 HSR `MHYACLClip` + `m_AclClipData` 尾部，但
  `m_IndexArray` 为 Int32 且事件表后没有 live HSR 的 4 个 opaque 字节；Animator 保留
  `m_MotionSkeletonMode` 但没有 live HSR 的 16 字节尾；AnimatorController 使用标准 2019
  behaviour-vector/behaviour/multi-threaded 数组，没有 live HSR 的 16 字节尾；MeshRenderer
  为 stock 布局；SkinnedMeshRenderer 为 stock + 4 字节 opaque 尾；Shader 为 stock Unity
  2019 布局，不启用 live HSR 的 Shader 私有扩展。两插件不自动互切，
  必须由用户显式选择，避免混用导致 AnimationClip 错位。

- **D-137 Map 独立程序**：Map 拆为独立 WinForms `UnityAssetExplorer.Map.exe`，App 菜单只
  通过命令行启动，不内置 Map 逻辑。Map 直接引用 Core、Native 与 SQLite（SQLite 不经过
  Native）；Map 文件是单文件 SQLite `.uaemap`，保存插件 ID/显示名、创建时间、根路径、
  Incomplete、源/单元/SerializedFile/对象/引用/容器/类型统计/错误/警告，以及源文件与
  对象的 SHA-256 BLOB。对象行保存 `source + unitOffset/unitLength + nodePath + pathId`，
  导出时通过 Core `AssetSession.LoadRanges` 只打开目标内部单元。第一/二期包含离线浏览、
  搜索、源定位、选择性导出、文件级/对象级引用、反向引用、依赖闭包、orphan/duplicate 查询；
  Unity (CN) 的 key 只在建图/导出时由宿主选择，不写入 Map；DIFF/增量留待第三期。

- **D-138 Arknights 普通插件与私有块压缩能力**：新增 `enc.arknights`（与
  `enc.arknights.endfield` 独立）。普通 Arknights 包是标准 UnityFS v8，只有数据块
  flags 4/5 使用私有 LZ4：token 低 nibble 为 literal 长度、高 nibble 为 match 长度，
  两字节 match offset 大端；blocks-info 与 flags 0 的块保持标准路径。Core 只新增具名能力
  `IBundlePrivateBlockCodec`（`UnityFsBundle.Open(privateBlocks:)`），由插件决定哪些
  flag 属于自己并完成解码，Core 不出现游戏名；标准 LZ4/LZMA/Zstd 行为不变。Arknights
  AssetBundle 的 `m_PathFlags` 在 `m_ExplicitDataLayout` 之后而非 `m_Name` 之后，插件以
  `assetBundle.noPathFlagsAfterName=true` 关闭早期探测，避免 preload/container 错位。
  私有解码器与流式 history ring 位于 `Games/Arknights/Compression/`；`samples/Arknights`
  3 个 `.ab`、1,591 条目、0 diagnostics，82/82 Texture2D、189/189 Shader、3/3 AssetBundle
  读取通过。

- **D-139 Honkai Impact 3rd 插件、加密 UnityFS 与 MHY ACL**：新增 `hoyo.bh3`。文件是
  多个独立 UnityFS unit 串接；每个 unit 的 `u32 key`（大端）> 11 时用 XORShift128 解密
  header，字段顺序为 flags/size/uncompressedInfo/compressedInfo，unit 语义固定 version 6。
  数据块支持 0=None、3=LZ4HC、5=Lz4Mr0k；BH3 Mr0k 使用专属 key 集并在 key1 上执行 SBox
  预变换。2017.4 类型布局由 `Bh3AssetHintProvider` 显式声明：Animator 追加 FBIKAvatar、
  Mesh high-precision/metrics/optimized、Renderer BH3 控制块 + highest mip + 4B opaque、
  SMR root/AABB + 4B opaque、AnimationClip `MHYACLClip`。AnimatorController clip 表后的
  未知尾段按 opaque 保留。ACL 新增 `AnimeStudio.ACL.MHY.dll`（SHA-256
  `8CEAA1B2...476AF`）与 `UAEACL05` 单请求 worker；每次 decode 新进程，避免 MHY DLL 的
  进程内状态问题和 AS 的 `ACLLibs.ACL` 类型初始化失败。`samples/BH3` 833 unit、39,857
  条目、0 diagnostics；253/253 clip 解析、236/236 非空 clip 解码（736,453 条曲线）。

- **D-140 BH3 v9.2 Shader 哨兵、未压缩 blob 与流式资源探测**：v9.2 的 Shader
  `compressedBlob` 以 4 字节 `-1` 哨兵开头，真正的 blob-data-block 数组紧随其后；插件声明
  `shader.blobDataBlocksAfterSentinel` 后 48/48 样本精确消费。v9.2 的 program blob 同时是
  未压缩的（所有 segment 的 compressedLength==decompressedLength，LZ4 解码返回 0），插件
  声明 `shader.uncompressedBlob`，`ShaderBlobStore` 直接按 decompressedLength 切片；
  48/48 Shader 预览/文本导出通过。`.resS`/`.resource` 是流式资源，任意字节可能偶然满足
  SerializedFile 形状；session 在 `FileProbe` 之前按节点路径排除，避免误报 version 28/
  endianess 80/metadata 0。4 个 v9.2 实包 3,133 unit、267,601 条目、0 diagnostics；
  804/804 标准非 ACL clip、325/325 Animator、120/120 AnimatorController、287/287 Mesh、
  324/324 SMR 读取通过。
- **D-141 GuiLongChao 私有记录、链接 LZ4 与块前缀旋转**：新增 `enc.guilongchao`。`.dab`
  按 header.size 串接 UnityFS unit；12-byte 私有记录（`u32` + 8 bytes）转置 nibble 得到
  16 项旋转表，无标准 UnityCN 签名/Index。blocks-info 与数据块是一条链接 LZ4 流：64 KiB
  历史初始全零，后续块以前序解压尾部为字典；`Lz4BlockDecoder` 的字典重载必须使用 K4os
  的 `(source, target, dictionary)` 参数顺序，并使用调用方 64 KiB 历史缓冲区而不复制。
  数据块 `0x100` 且 LZ4 时仅旋转每块前 20 个 LZ4 chunk 的控制字节；chunk 序号从块表
  序号起算。AssetBundle `m_PathFlags` 位于 `m_ExplicitDataLayout` 后，插件设置
  `assetBundle.noPathFlagsAfterName`。AnimationClip 的 `m_QuantizedClip`/`m_PredictClip`
  由 TypeTree 字段检测并完整消费；仅 quantized 有样本的 clip 保留原字节、预览/ANIM 明确
  未解码，不生成空动画（与 ACL opaque 策略一致）。

- **D-142 UnityFS Fake Header 显式插件**：新增 `unity.fsfakeheader`（显示名
  `Unity (FS Fake Header)`）。插件对流式扫描整个输入，取**第一个** `UnityFS`（7 字节 ASCII）
  所在 offset，从该处切片后交给标准 `UnityFsBundle`；签名之前的前缀不解释、不剥除内容，
  也不做其它兼容或多种猜测。`header.size` 是相对签名处的包长度（与 AnimeStudio
  `BundleFile` 的 `bundle byte length from signature` 一致），因此切片长度为
  `file.Length - offset`。容器包装只为把 `InputLength` 上报为 `offset + header.size`，
  避免 session 把私有前缀当成串接单元再展开一次；其余节点/块行为与标准 UnityFS 完全相同。
  采用背景：最新版 Reverse:1999 实包在 `UnityFS` 前另有 8 字节私有前缀，AnimeStudio 的
  `GameType.Reverse1999`（整文件单字节 XOR、key 由文件名计算）不匹配，而 AS 的 Fake Header
  路径可正常加载；`unity.standard` 要求签名在 offset 0，故无法打开该类文件。该扫描是**用户
  显式选择插件**的输入变换，不进入自动识别路径，`unity.standard` 行为不变（D-077 的自动
  探测禁令不受影响）。

- **D-143 标准 GZIP 与 UnityWebData 容器（无游戏插件）**：`unity.standard` 新增
  `Formats/Container/Gzip/GzipContainerHandler` 与
  `Formats/Container/Web/{UnityWebDataLayout,UnityWebDataContainerHandler}`。
  GZIP 走 `GZipStream` 流式解压到 `TempCache`（未知长度写入，不整包进内存），只暴露一个
  `gzip` 节点，由 session 重新探测（UnityFS / UnityWebData / SerializedFile / 嵌套 gzip）；
  `InputLength` 为压缩源长度。`FileProbe` 新增 `FileKind.UnityWebData`，且必须在旧
  `UnityWeb` 前缀之前判断，否则 `UnityWebData1.0` 会被当成 UnityWeb bundle。
  UnityWebData 布局：`UnityWebData1.0\0` + `u32 headerSize`（**块内绝对**偏移，等同首文件
  起点）+ 条目 `u32 offset / u32 size / u32 pathLength / path(UTF-8)`；节点数据保持懒切片，
  `InputLength = max(headerSize, max(offset+size))`，多块串接复用 session 的余量展开。
  .NET 10 的 `GZipStream` 支持连接多个 member，member 之后的尾随字节被忽略（实测）。
  `samples/game.data` 42,868,055 B → 53,018,361 B、6 条目、431 ms、0 error。

- **D-144 流式资源可向父容器解析**：`OpenWork` 新增 `ContainerChain`（内层→外层），
  `InputLoad.ResolveExternal` 依次查当前容器、祖先容器、文件系统/外部索引。原因是 WebGL
  `.data` 内 `data.unity3d`（UnityFS）的 AudioClip 以 `sharedassets0.resource` 为资源名，
  该节点与 `data.unity3d` **同级**、位于外层 UnityWebData 容器；旧实现只查当前 bundle，
  60/60 AudioClip 报 `Audio resource ... was not found`。补充祖先链后 60/60 全部读取
  （22,461,930 B）。单层容器与根文件没有祖先，查找顺序与之前一致。

- **D-145 AudioClip 按真实容器导出与 ISOBMFF 音频预览**：`AudioClipExportFormat.OriginalFsb`
  更名为 `OriginalPayload`（值仍为 0；旧 settings 的字符串由 `FallbackEnumConverter` 回落
  默认值）。新增 `AudioClipPayload`/`AudioClipView.Payload`：只读负载前 12 字节判定容器——
  `FSB4/FSB5`→`.fsb`、第 4-7 字节 `ftyp`→`.mp4`、`RIFF/WAVE`→`.wav`、`OggS`→`.ogg`、
  `ID3`/MPEG 同步→`.mp3`、ADTS→`.aac`、未知→`.bin`。导出路径与 WAV 提示都来自该值，不再
  硬编码 `.fsb`。预览：ISOBMFF 负载（WebGL AAC）抽到 TempCache 物理文件，直接复用 VideoClip
  的 WebView2 播放路径；`VideoPreviewData` 改为 `(name, extension, file)`，不再要求
  `VideoClipView`。WAV 转换仍只支持 FSB4/FSB5。实测 `samples/game.data` 的 60/60 AudioClip
  都是 `ftyp mp42`：导出/预览均为 `.mp4`，不再显示“不是 FSB”的提示。

# 03 — 总架构

> 设计基线：Core 是“能力主板 + 逻辑胶水”；Unity Standard 是默认插件；游戏差异只在
> `Games/` 的插件模块中；所有读取随机访问、对象懒加载；App 只是 WinForms 壳。
> D-047 禁止软件级限制；资源始终写 VFS extent，不拒绝/截断/拆分。

## 1. 分层

```text
App (WinForms) ──► Core 公共 API + I18n + Native 编解码适配
Map (WinForms) ──► Core 公共 API + I18n + SQLite (.uaemap) + Native 编解码适配
Core
  Session/       AssetSession、AssetCatalog、AssetFile、进度/生命周期
  Plugins/       IAssetTypePlugin、注册表、extension bag、通用分发
  Games/         逻辑插件模块（唯一认识游戏的地方）：容器、类型插件、hint provider
  Formats/       Standard Unity 容器/SerializedFile/TypeTree 默认实现
  Assets/        Standard Unity 按类型垂直切片；可被插件整类型替换
  Export/        导出编排、路径、SHA-256、确定性提交
  Preview/       UI 无关预览文档/图片/文本/音频/视频/静态模型
  IO/            Source/Slice/TempCache(VFS)/RoutedCacheStream/ReadWindows/独立文件
  Diagnostics/   Diagnostic/Trace/容量错误（无错误码）
I18n (只读) ──► .ulang 目录/语言服务；不引用 Core/App/Map
Native (可选) ──► Core 定义的接口；D3DCompiler/Ooz/ACL/FBX
AclWorker (Console) ──► Native；独立单请求进程，不引用 App/WinForms/WPF
```

禁止：Core→App/Native/WinForms；Formats→Games；Assets→Games；资源模块互相引用内部实现。
`Assets/Common` 只放真正跨 2+ 类型的原语；游戏差异只能进 `Games/` 的插件模块/具名能力。
MonoBehaviour 只引用 MonoScript 的公开类型身份；程序集读取/ILSpy 在 `Common/Managed`，
MonoBehaviour 布局构建仍在自己的切片。“插件”是编译期逻辑模块，不是运行时 DLL。

## 2. 关键对象

| 对象 | 职责 | 生命周期 |
|---|---|---|
| `AssetSession` | 插件、root source、catalog、cache、诊断、取消 | 调用方 Dispose/DisposeAsync |
| `IRandomAccessSource` | 64-bit 随机读，无 Position；可 Slice | root/session 拥有 |
| `IAssetContainer` | 展开 UnityFS/GZIP/UnityWebData/Blb/旧 GI blk+Mhy/Endfield VFS/串接容器，产出 node source | session 拥有 |
| `IBundlePrivateBlockCodec` | 插件声明并解码 UnityFS 私有 block flag（如 Arknights 4/5） | 随 bundle open |
| `SerializedFileIndex` | 头/类型/对象/externals；懒对象 | 打开后只读 |
| `AssetCatalog` | `(file,pathId)` 身份、容器路径、类型桶 | 构建后冻结 |
| `TempCache` | VFS extent/lease、write lanes/read windows（无 RAM/disk 路由） | session/批次拥有 |
| `GamePlugin` | 宿主组合记录：容器、类型插件、hint provider、exporter/preview | 进程级不可变 |
| `IAssetTypePlugin` | 按 `CanRead` 接管一个/多个类型的完整解析 | 随插件组合不可变 |
| `AssetTypePluginRegistry` | 每个对象选择一个插件；Standard 为默认回退 | 随 session |
| `AssetExtensionBag` | 插件私有字符串字段，Core 消费者不读取 | 随资产对象 |
| `AssetHints` | 命名布局开关；资源模块不认识游戏 | 按文件/类型缓存 |
| `AssetLocator` | 源文件 + 内部容器范围 + node 路径/范围 | 随 AssetFile |
| `AssetSourceRange` | Map 选择性加载的源文件内部单元范围 | 调用方提供 |
| `Diagnostic` | timestamp/severity/message/file/offset/object/exception | 会话/对象级 |

## 3. 打开与 catalog 流程

```text
AssetSession.LoadFiles(paths, maxDegreeOfParallelism, progress, token)
  → 每 root 独立 InputLoad（source/containers/indexes/diagnostics/trace）
  → 有界 Parallel 展开；每 root 绑定固定 VFS write lane
  → 按请求顺序提交 ownership/files
  → BuildingCatalog：每 AssetFile 轻量 entries/pathId/class 索引
  → ResolvingDependencies：externals 名称映射
  → MappingContainers：AssetBundle.m_Container
  → EnrichingCatalog：具名插件能力（如 IndexObject 名称）
  → 冻结 catalog；GUI 再做 ReadingAssetNames / PreparingAssetList
```

- 容器按 `GamePlugin.Containers` 显式顺序尝试；插件可返回标准 `IAssetContainer` 或串接节点。
  `unity.standard` 内置 GZIP（解压到 TempCache 后重新探测）与 UnityWebData1.0（头表 + 懒
  切片）两个通用容器。
- `AssetSession` 为每个对象选择最高优先级的 `IAssetTypePlugin`；没有插件声明时用 Standard。
- SerializedFile 版本优先级：`GamePlugin.FixedUnityVersion` > 会话自定义 override >
  文件/policy；override 在读取类型表前写入 `SerializedFileReadOptions`。
- 插件拿到 `AssetEntry.Open()` 的原始对象字节，返回标准强类型资产；私有字段放 `Extensions`。
- `.resS`/`.resource` 节点是流式资源，不是 SerializedFile；展开时按节点路径在 `FileProbe`
  之前排除。外部资源解析使用 `ContainerChain`：当前容器 → 外层容器 → 文件系统。
  `FileProbe` 只做廉价签名/形状分类，不是完整校验器；节点身份优先来自容器节点。
- 展开单个 root 时容器串接/嵌套顺序遍历，不嵌套并行；每个文件错误隔离。
- 例外：handler 实现 `IConcatenatedContainerHandler` 时，`AssetSession` 先用 1 MiB 顺序窗口
  测出串接单元边界，再按连续批次用 `Parallel.For` 展开（`chainDegree = degree / roots`，
  单文件用满并发）。每批独立 `InputLoad`，按单元顺序 `Adopt` 合并，顺序与串行一致。
  Endfield VFS 与 Petit Planet `.blk` 提供该能力（D-118/D-150）。
- 旧 GI `blk` 解出 XOR source 后交给 Mhy handler；两个 handler 只由 `hoyo.gi.live` 注册。
  Petit Planet 的加密 unit handler 只由 `hoyo.petitplanet` 注册；Endfield VFS handler 只由
  `enc.arknights.endfield` 注册。
- `OpenFiles` 保留；旧 `Open` 仍可用。同一 session 的 loading/catalog 不同时运行。
- 取消丢弃本批未提交文件，保留已存在文件；失败/取消清理本批 ownership。
- 并行不改变输出顺序、路径、诊断集合；无 owner 的 `Find(pathId)` 全局 first-match 索引是
  线程安全 Lazy。

## 4. Map 快照

`UnityAssetExplorer.Map` 是独立 WinForms 程序，App 只通过菜单启动 `--open` / `--build`。
Map 引用 Core、I18n、Native 和 SQLite；SQLite 只属于 Map，不进 Core。

```text
MapBuilder（Map 程序，内部使用 Core 会话）
  → sources（相对路径/size/mtime/完整文件 SHA-256）
  → units（source offset/length，内部 ENCR/VFS/单文件单元）
  → files（unit + node 路径/范围 + Unity 版本/平台）
  → objects（pathId/class/name/container/object offset/size/SHA-256）
  → externals + refs（PPtr 关系、external ordinal、target pathId）
  → containers / types / errors / warnings / map_info
```

- 建图按批打开 `AssetSession`，逐批写入临时 `.uaemap`，完成后原子替换；中断/源失败保留
  `complete=0` 和错误行，不伪装完整。候选源只按 `FileProbe` 头/插件容器 `CanOpen` 识别。
- 增量重建（D-146）：相对路径、size、UTC mtime 全部一致且原状态为 indexed 的源整棵子树
  复制到新 Map 并保留 ID；失败源重试，新增/变化源重新探测、哈希、索引，已删除源丢弃。
  复制后统一重算 externals、refs、类型/容器统计与 FTS，`complete` 由最终错误表决定。
  输出必须是不同于基准 Map 的新文件。
- DIFF（D-146）：在一个只读旧 Map 连接上 `ATTACH` 新 Map，差异表只写连接 TEMP 数据库；
  对象身份为 `source relative_path + node path + pathId`，按
  class/type/name/container/size/hash 判定 changed；source 按 path/size/hash/status，
  type/container 按聚合计数与字节数比较。对象差异分页查询并虚拟化显示，差异行用绿色
  （新增）、红色（移除）、黄色（修改）底色。
- 导出通过 `AssetSession.LoadRanges` 只打开对象 locator 指向的源文件内部单元，再用现有
  `AssetExportSession`/exporter 导出；依赖闭包由 `refs` 计算。
- 离线打开不访问游戏文件；`Locate Sources` 只重定向根路径，`Validate Sources` 校验 size。
  哈希始终为 SHA-256 BLOB。
- Unity (CN) 建图在 Build 对话框选择 key；打开/导出 CN Map 在 Options 选择 key；key 从不
  写入 Map 文件。
- 对象级引用只由具名 Core reader 提供；未知类型不产生猜测边，失败记录 warning。

## 4.1 Source / 容器 / 缓存

- `FileSource` 用 `SafeFileHandle+RandomAccess`，支持并发读；`SourceSlice` 零拷贝 view，
  串接容器只维护累计 offset；变换型 source 必须线程安全。
- 解压、预览文本、模型/Shader/ACL 中间数据全部写 `TempCache` VFS extent；logical
  key/extent/lease、固定 write lanes、可选 64 KiB 读窗口、1 GiB rollover 与 16 TB 单 extent
  都是 I/O 策略。详细规则见 `05`。
- 块解压一次只保留最大压缩块 + 最大解压块；输出长度必须与块声明一致；插件可通过
  `IBundlePrivateBlockCodec` 接管私有 block flag；Oodle/ACL 等 Native 只在
  `UnityAssetExplorer.Native`。

## 4.2 i18n

```text
App  → AppI18n.T(key, args)  → LanguageService → storage/i18n/*.ulang
Map  → MapI18n.T(key, args)  → LanguageService → storage/i18n/*.ulang  (同一份文件)
Core → 不引用 i18n、不翻译
```

- `storage/i18n/*.tsv` 是唯一提交的语言源：UTF-8，`# id`/`# name`/`# version` 元数据 +
  `key<TAB>value`，值转义 `\\`/`\n`/`\r`/`\t`。仓库不提交 `.ulang`。
- `.ulang` 为私有 TLV：`ULNG` + `ushort` 格式版本 + GUID + 推荐版本 4×Int32 + 显示名
  `ushort` 字节长/UTF-16LE + `uint` 条目数 + 每条 ASCII key `ushort` 字节长/ASCII 与
  value `ushort` 字节长/UTF-16LE。key 非 ASCII、长度越界、重复 key、value 非偶数长度均按
  损坏文件拒绝该文件，不影响其它语言。`.ulang` 由 `tools/build-i18n.ps1` 调用 LangEditor
  `compile` 从 TSV 生成；`publish.ps1` 在发布 staging 自动生成。
- 运行时只读：App/Map 共用 `storage/i18n`，`LanguageCatalog` 扫描该目录（文件名不参与
  识别），每个文件保留一个字节缓冲区，value 用 `MemoryMarshal.Cast<byte,char>` 读取；
  缺失 key 返回 `i.<key>`。
- `LanguageService` 支持 `{0}` 风格参数；缺参保留占位、多参忽略、畸形占位不抛异常。
- Options 的 Language 子菜单每次打开重新扫描目录；选择写入 settings 的 GUID，重启后生效。
  全 0 GUID 为 English；版本高低只显示警告，不拒绝加载。新增/修改界面文本必须同时更新
  英文/中文 TSV 源，见 `AGENTS.md`。
- `tools/UnityAssetExplorer.LangEditor` 的 GUI 只编辑 `.ulang`；CLI 只保留
  `compile`/`decompile`。`tools/check-i18n.ps1` 直接校验 TSV。LangEditor 不随 dist 打包，
  也不加入主解决方案的常规构建。

## 5. SerializedFile / TypeTree / 资源

- 打开只建索引，不 hydrate 对象；对象体 `source.Slice(offset,size)` 按需读。
- 对象名快速路径只读 `m_Name`；无字段/失败不构造完整资源。
- 内置类型用手写反序列化；MonoBehaviour/未知类型用 TypeTree→JSON 或程序集只读布局。
- MonoScript（115）只读类型身份；源码预览/导出使用用户在 Options/提示窗口显式选择的
  同一 Managed 目录做只读 ILSpy 反编译，不自动搜索任何目录；IL2CPP/保护构建回落 raw。
- Layout 必须精确消耗对象字节；不足/多余都失败，不写“看起来合理”的数据。
- PPtr 默认相对声明文件解析；`FileId=0` 同文件，`>0` 查 externals；外部缺失由调用方诊断。
- 对象级失败只影响该对象；返回部分结果 + Diagnostic，不炸会话。

## 6. 导出

```text
ExportOptions
  OutputDirectory / Layout / Mode
  ModelTextureStorage / AnimatorExportFormat / AudioClipExportFormat / FbxExporter
  Texture3DExportFormat
  RestoreTextAssetExtension / MaxDegreeOfParallelism / AssemblyDirectory / Cache
  BindAnimatorAnimationClips / AnimatorAnimationClips / AclDecoder
AssetExportSession.Run(entries)
  → Registry.Find(classId, mode) + IAssetExportPathProvider 规划候选文件/附属目录
  → ExportCommitPlan：同路径/数字后缀别名/目录覆盖组成有序冲突组
  → 无缓冲顺序派发；独立解码/临时写/哈希 + 每 worker VFS write lane
      Export → 类型 exporter；未知 .dat；MB 无布局 .bytes
      Raw    → 完整对象 slice .dat，不 hydrate/读依赖
      Dump   → 有 TypeTree 流式 JSON；无 TypeTree 同 Raw .dat
  → AssetExportContext.SuggestPath/Write
  → ExportFileWriter：临时文件→SHA-256→去重/` (n)`→仅冲突组按请求序提交
  → ExportResult Written/Duplicate/Skipped/Failed
```

- 文件名/内容/报告顺序确定；独立路径的完成顺序不必相同，不再共享全批次提交屏障。
  同路径、大小写/数字后缀别名、相交附属目录仍按请求序提交；失败/Skipped 推进组内序号。
- 规划仅读取命名元数据，声明所有可能回落格式；例如 Texture2D 声明 PNG/HDR、Texture3D 声明
  DDS/KTX2，不为规划重复解析/解码纹理。未知扩展没有路径规划能力时保留保守有序提交。
- 分组：`ByTypeName`（类型目录）、`ByContainerPath`（容器目录，无法读时回落类型）、
  `BySourceFileName`（根输入文件名，含扩展名）与 `Flat`（无子目录）。
- writer 只在当次保存 SHA-256/文件指纹与后缀游标，匹配路径变化时失效；最终 move 不覆盖。
  没有跨批次缓存/配额。
- 空资源抛 `EmptyAssetException` → Skipped；真正损坏/不支持 → Failed + 完整异常/消息。
- 失败隔离到对象，不中断批次；取消删除未提交临时文件。

### Animator（模型、贴图、Clip 绑定）

- 计划构造不读全森林；选中的 Animator GO 子树 + 祖先 TRS 按需构建，同 GO/资源批次共享。
- 默认不读 controller/Clip；开启绑定读有效 controller/override 或显式 Clip。
- 贴图默认外置：每 Animator 子目录 + `textures/<真实名>.png`；GLB external URI。
  Embedded 为 BIN bufferView；GameObject 默认仍内嵌。
- FBX Binary 选项复用同一 `GltfScene`/皮肤/材质/显式 Clip；贴图外置；缺失 Native 只影响
  该 Animator；不提供 ASCII。
- 完整 ANIM/原 Clip/manifest 可写入 BIN；glTF 不可播放的脚本/UI/人形语义明确诊断。

### ACL 进程边界

- App 导出/预览仅构造 Native 的 `AnimeStudioAclDecoder(cacheOptions)`，不包含 worker 代码。
- Native 默认启动主程序旁的 Console `UnityAssetExplorer.AclWorker.exe <libraryPath>`；
  worker 仅调用 Native 的协议/ABI 实现，不加载 GUI。每请求独立进程退出，回收私有分配器。
- DLL 在 decoder 内只校验一次并持有 read lease；worker 自己的校验不省略。
- `Directory.Build.targets` → worker `BuildHost.targets` 负责 build/publish 接线；两个宿主在
  同一输出目录共享依赖，Console 宿主的四个文件必须完整随包分发。

## 7. Preview（D-056）

- Core `AssetPreviewSession/Context` 按资源类型派发；App 只请求显示尺寸/窗口。
- 文本：流式 UTF-16 + 64-bit 行索引，超阈值落 VFS；UI 只读可见行列。
- 图片：按显示矩形/合适 mip 解码，不同时保留整图多份；双缓冲控件。
- Texture3D：一次只显示 mip 0 的一个 depth 切片；下方切片进度条 + 数字定位框与 AudioClip 的
  播放进度条同风格，拖动即切换 slice，按可见区域逐像素读取。宿主控件是
  `App/Ui/VolumeViewer`，Core 侧源为 `IPreviewVolumeSource`/`Texture3DSliceSource`。
- 二进制：只格式化可见窗口；不整段读对象。
- 音频：Fmod5Sharp 解析 FSB；WAV/peaks 写入 pinned VFS extent（仅 `WriteWav` 头部回填时
  使用 session media 临时文件），GUI 显示波形并用 NAudio 播放。WAV 长度补正见 `13` §7。
- 音频预览布局：波形占满上部，元数据叠加绘制在左上角（名称、编码、采样率、声道、位深、
  子音轨、`FSB 原始字节 → WAV 解码字节`、采样点数与时长）；缓存命中时用
  `AudioClipDecoder.ReadDecodedInfo` 补齐解码事实（D-109）。
- 视频：原始 MP4 写入同一 session 的独立文件，WebView2/Chromium 播放。
- 音频 ISOBMFF（WebGL AAC）：同样抽取为 session 临时物理文件，复用视频 WebView2 路径。
- 模型：Core 准备静态世界坐标/蒙皮/材质像素，WPF Viewport3D 只构建冻结几何；长准备可取消。
- 同一会话共享 preview TempCache/AssetExportContext；切换选择取消旧任务，UI 线程不解析。

## 8. 并发与生命周期

- loading：独立 root 有界并行，结束后按请求序提交；每 root 固定 write lane。
- catalog：每文件并行索引/外部/容器/enrichment，屏障后稳定合并。
- Scene Hierarchy：GameObject/Transform/组件读取按 catalog 顺序分批并行，每 worker 可选
  64 KiB VFS 读窗口；节点、诊断、Transform 配对和环检测在屏障后顺序发布。GUI 用虚拟模式
  ListView 维护扁平可见行，只物化可见行；`OwnerDraw` 按像素几何自绘引导线（D-107）。
- 导出：规划后无缓冲 `Parallel.ForEach` 有界并发；每个任务独立 source/输出流，只有冲突组
  有提交等待；GameObject 懒层级准备也调用显式并行重载。
- 进度：Core 只发布状态 + 单调 Sequence/PhaseName；宿主用 latest-state mailbox，不同步等待
  UI。GUI 的 Asset List 与 Scene Hierarchy 各用独立可取消覆盖浮窗。
  普通/Live2D/Spine 导出同样采样 mailbox（50ms）。
- `AssetSession.Dispose` 取消 admitted operation，资源在 worker 排空后释放；外部
  Export/Preview 消费者必须由宿主先排空。
- 共享结构：catalog freeze、TempCache 线程安全、DiagnosticBag 线程安全；临界区不包 I/O。

## 9. 错误与诊断

| 场景 | 行为 |
|---|---|
| 根文件打不开 | IO 异常（批量 API 可转每文件诊断） |
| 未知文件/容器 | 0 子项 + 可读消息 |
| bundle 头/块坏 | 该文件/块失败 + 完整异常/消息，其它继续 |
| 单对象失败 | 该对象失败 + 异常/消息，列表仍可见 |
| 资源缺失 | 记录缺失引用/消息，其它资源继续 |
| 导出失败 | 完整异常/消息，继续后续 |
| 系统/格式硬边界 | 直接报错，不截断/降级；无 UAE 配额 |
| 用户取消 | OperationCanceledException，清理后退出 |

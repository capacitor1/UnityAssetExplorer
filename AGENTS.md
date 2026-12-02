# AGENTS.md — UnityAssetExplorer

本文件是后续 AI/开发者的入口。**先读文档，再动代码。**
v0.1.0/v0.2.0 已发布；v0.3.0 编写完成（2026-12-02），待用户审核后发布（增量见
`docs/version/0.3.0.md`）。当前状态以 `docs/00-context-recovery.md`、`docs/02-decisions.md` 为准。

## 最高优先级：禁止 UAE 软件级限制（D-047）

- **禁止为 UAE 添加任何人为的数据/任务上限、配额或深度限制**，即使可配置也不允许。
  不允许 `ExplorerLimits`、`MaxHierarchyNodes`、缓存体积配额、字符串/像素/对象数量上限等。
- 只能因实际硬件、OS、文件系统、CLR 的硬限制或文件格式无法表示而**直接报错**。
  例如 CLR 数组不能容纳请求的元素数、系统分配失败、磁盘空间耗尽、GLB 的 UInt32 长度溢出。
  不做估算资源后的提前拒绝，不预留人为安全余量，不静默截短、拆分、跳过或降级。
- **保留格式/损坏输入校验**：负数、越界、整数溢出、计数与剩余字节不符、错误引用、循环
  都不是软件配额。必须在分配/读取前按真实输入边界校验。
- 固定 I/O 缓冲区、缓存内存/磁盘切换阈值与可调并发度只是执行策略；不得因超过策略值而
  拒绝资源。大输入继续流式/落盘处理，正常深层结构用迭代遍历。
- 本要求高于本文件及旧文档的所有冲突条款。

## 当前阶段

- **v0.1.0 已发布**：标准 Unity、GI Live、GI 旧版 `blk`、HSR、Endfield、ZZZ 主路径，
  浏览/Preview/Export/Raw/Dump、原生编解码、GUI 体验均已收尾。
- **v0.2.0 已发布**：`unity.cn`（通用 UnityCN + key 列表/窗口）、`unity.fsfakeheader`
  （扫描首个 `UnityFS`）、标准 GZIP/UnityWebData 容器；HSR CBT2、Arknights、GuiLongChao、
  Honkai Impact 3rd 四个游戏插件；导出分组 `BySourceFileName`/`Flat`、会话级 Custom Unity
  Version、独立 Map 程序；AudioClip 按真实容器后缀导出（FSB/MP4/…，ISOBMFF AAC 用
  WebView2 预览）；ETC 3DS、PCM24/FLOAT/MPEG、RayTracing opaque 理论支持；全弹窗统一图标。
- **v0.3.0 编写完成（待发布）**：Map 第三期（两 Map DIFF + 旧 Map 增量重建）、App/Map
  私有 i18n（`storage/i18n/*.tsv` 源 + 运行时 `.ulang`，LangEditor/check-i18n/build-i18n
  工具）、Texture3D 读取/预览/DDS/KTX2 导出（预览为单切片 + 切片进度条/数字定位）、
  Petit Planet 插件与 HoYoverse Release 版资源布局；另含 Genshin 显示名去 `(Live)` 后缀。
- **逻辑插件架构（D-090）**：游戏行为在 `Games/` 的编译期插件模块，Core 只做接口主板、
  分发、标准回退。无动态 DLL、无程序集拆分。
- **独立 Console ACL 宿主**：`UnityAssetExplorer.AclWorker.exe` 是单请求进程工具，
  不是游戏插件。App 不保留 worker 入口/协议/路径参数/启动管理代码；客户端在 Native，
  build/publish 接线在 worker 自身的 `BuildHost.targets`，不得重新混入 GUI。
- 完整安装/全角色/长时验证只由用户手动执行并反馈（D-066）；不要自动化运行重型验证。
- 下一步从 `docs/08-roadmap.md` 的待办选择。

## 未覆盖格式：理论编写（D-077）

- 没有真实样本的格式/版本**不能留空**：按公开格式、已知字段、游戏自身资产引用链写完整代码，
  并在对应文档标注“理论实现，未经真实样本测试”。
- 理论实现必须走稳定、可复现的正常逻辑路径：优先 TypeTree → Managed 程序集精确布局 →
  已命名的格式版本布局。**禁止用文件名、扩展名、内容嗅探/文件头猜测、逐个 offset 尝试**
  来发现或识别资源；这些只能用于已由资产引用链确认后的格式解析。用户显式选择的插件可以把
  声明的输入变换（如 Fake Header 扫描签名）作为正常路径，但不能因此改动 `unity.standard`
  的自动识别规则。
- 由游戏引用链确认的明文 TextAsset 不需要 Advanced Export 探测；Advanced Export 只负责
  非明文/内嵌在 MonoBehaviour 等需要重建入口的数据。
- 遇到真实样本后优先复测理论实现；失败时按文档记录修正，不删除理论分支。

## 每次开始前必读

1. `docs/00-context-recovery.md` — 当前状态/边界
2. `docs/02-decisions.md` — 当前有效决策
3. `docs/03-architecture.md` — 分层、插件、打开流程
4. `docs/04-game-profiles.md` — 游戏插件与扩展机制
5. `docs/05-memory-io.md` — 内存/I/O 规则
6. `docs/06-code-organization.md` — 目录边界
7. `docs/07-native-codecs.md` — 原生库边界
8. `docs/08-roadmap.md` — 待办
9. `docs/09-style-guide.md` — C#/.NET 风格与 Options 文案
10. `docs/10-testing-benchmarks.md` — 当前测试/发布状态
11. `docs/11-parity-matrix.md` — 当前能力与未实现项
12. `docs/13-unity-format-notes.md` — 格式事实

## 不可违背的规则

### 扩展性：补丁必须死在核心之外

- 核心解析（`Formats/`、`Assets/`、`IO/`）不得出现游戏名、`GameType`、游戏 ID 字面量。
- 游戏差异只能通过 `Games/` 的逻辑插件模块 + Core 的具名能力：
  探测、输入变换、容器、头解析、块解密/解压、SerializedFile 策略、资源 hints、
  `IAssetTypePlugin` 整类型接管、`AssetExtensionBag` 私有字段、后处理。
- “插件”是编译期模块，不是外挂 DLL；不引入动态加载/程序集拆分。
- 插件接收原始对象字节，返回标准强类型资产；Core 不读取插件私有字段。
- 能力按显式顺序/优先级组合；不写隐式“顺手兼容”。现有能力不足时先新增具名能力并写文档。
- 资源小差异优先用 hint；整类型/私有布局差异用类型插件；每次变换/解密可追踪（`TraceEvent`）。

### 内存 / I/O

- 所有读取走 `IRandomAccessSource`，64 位 offset/length；热路径用 `Span`，异步用 `Memory`。
- 不整包读成 `byte[]`；解压内容进 VFS/临时缓存；对象懒加载。
- 缓存是运行期临时数据：不跨启动、不跨会话复用；无 TTL/体积配额。
- 大对象导出优先临时文件 + 流式复制；预览只解码显示所需数据。
- D-049：短时 16 GiB 峰值可接受，长期物理内存目标 ≤4 GiB；是验收目标，不是拒绝条件。
- GUI 的自动回收由 `Options → Auto reclaim` 控制，默认关闭；开启后只在 Reset/加载/层级/
  大批导出完成点调度一次。`Aggressive reclaim` 勾选后才额外调用系统 DLL 修剪 working set；
  手动 `Reclaim memory` 总是执行彻底模式。回收不是缓存/数据限制。

### 解耦：按资源类型垂直切片

- 一个资源类型的所有代码在 `Assets/<Type>/`；不出现 `Classes/` 大杂烩。
- 跨资源只复用真正通用的原语（`Object`、`PPtr`、向量、`ByteCursor`、`Diagnostic`）。
- 资源模块不能引用 WinForms 或具体插件类型。

### i18n / 国际化

- App 和 Map 的所有用户可见自然语言必须通过 `AppI18n.T("key", ...)` /
  `MapI18n.T("key", ...)` 获取；代码中只允许 ASCII 索引 key，禁止硬编码任何语言的界面文本。
- Core 不翻译、不引用 i18n 类型；`src/UnityAssetExplorer.I18n` 只提供只读语言目录/语言服务。
- 新增/修改界面文本时，必须在同一次改动中同步更新英文与中文 `.tsv` 源文件；不得只改代码而
  留下 `i.xxx` 占位。App/Map 共用 `storage/i18n` 目录，文件名不参与识别。
- 仓库只提交 `storage/i18n/*.tsv` 源文本（UTF-8；`# id`/`# name`/`# version` 元数据 +
  `key<TAB>value`，值转义 `\\`、`\n`、`\r`、`\t`）；不提交 `.ulang`。TSV 是唯一可手改的
  语言源，便于 Git DIFF 和审查。
- `.ulang` 是运行时私有 TLV 二进制（布局见 `docs/03` §4.2）：key 为 ASCII，value 为
  UTF-16LE，均带 ushort 字节长度，另含 GUID、显示名和推荐版本元数据。运行时只读；由
  `tools/build-i18n.ps1`（`publish.ps1` 自动调用）通过 LangEditor `compile` 从 TSV 生成，
  不手工改二进制。
- `LangEditor` 的 GUI 只编辑 `.ulang`；命令行只保留 `compile <tsv> <ulang>` 与
  `decompile <ulang> <tsv>` 两个转换命令，不承担 TSV 文本编辑。
- 语言 key 用点分索引（如 `app.status.ready`），不得使用自然语言句子作为 key。缺失 key 的
  占位为 `i.<key>`，这是旧语言文件的兼容表现，不是新增功能的默认实现方式。
- 默认语言为 GUID 全 0 的 English 文件；软件不内置任何语言回退文本。翻译时保留
  `TypeTree`、`UnityCN`、`glTF/GLB`、`ID` 等专有名词的原始名称。
- 语言源目录与 key 覆盖必须能被 `tools/check-i18n.ps1` 校验；发布前运行该脚本，要求每个
  `.tsv` 与代码 key 完全一致。
- LangEditor 不进入 `dist`，也不加入主解决方案的常规构建；只在需要维护/转换语言文件时单独构建。

### 原生 / 安全

- 只有 `UnityAssetExplorer.Native` 允许 `[DllImport]`/`[LibraryImport]`；
  Core 通过接口 + 注册表获取实现。
- 禁止 FMOD、游戏私有 DLL、未知来源/私有接口 DLL；禁止借用游戏内 DLL 解密。
- 原生库自包含分发并附许可；失败可诊断、降级而不崩溃。
- 所有第三方许可/源码保留文件统一放在 `licenses/`；发布时整套复制到 dist 的 `licenses/`。
  不得把许可文本散落在 DLL 旁边。GPL 要求保留的源码/声明打包成单一 ZIP。

### 状态 / 并发 / 错误

- 无全局可变静态状态；会话由 `AssetSession` 持有并 Dispose。
- 后台操作接受 `CancellationToken`；UI 不阻塞；不用 `Application.DoEvents()`。
- 输出顺序确定；并行只用于独立任务，并有并发上限。
- 单对象失败只影响该对象，返回部分结果 + `Diagnostic`。
- 不设自定义错误码；诊断记录时间、严重性、消息、文件/offset/对象、完整 `Exception`。
- 所有 offset/size 在分配/拷贝前校验；不做软件配额。

## 代码放哪里

```text
src/UnityAssetExplorer.Core/
  IO/            source、slice、VFS、流工具
  Diagnostics/   诊断、trace、系统容量错误
  Formats/       Container（UnityFS/GZIP/UnityWebData 默认）、SerializedFile、TypeTree（Standard 默认实现）
  Plugins/       IAssetTypePlugin、注册表、分发、AssetExtensionBag
  Games/         GamePlugin 组合 + Standard/FakeHeader/UnityCn/Genshin/PetitPlanet/HSR/BH3/Endfield/Arknights/ZZZ/AP/GLC 逻辑插件
  Assets/        按类型垂直切片（Common/Texture2D/Texture3D/Sprite/Mesh/Animation/Live2D/Spine/...）
  Export/        导出编排、命名、路径策略
  Preview/       UI 无关预览
  Session/       AssetSession、catalog、生命周期
src/UnityAssetExplorer.I18n/      只读 .ulang 目录/语言服务；不引用 Core/App/Map
src/UnityAssetExplorer.App/        WinForms 壳 + WPF 3D/NAudio/WebView2
src/UnityAssetExplorer.Map/        独立 Map WinForms + SQLite `.uaemap` 快照/搜索/引用图/DIFF/增量重建
src/UnityAssetExplorer.Native/     D3DCompiler/Ooz/ACL/FBX（唯一原生边界）
src/UnityAssetExplorer.AclWorker/  独立 Console 入口 + build/publish 接线；仅依赖 Native
tools/UnityAssetExplorer.LangEditor/  `.ulang` 编辑器（GUI）+ `compile`/`decompile` CLI；不进 dist
tools/build-i18n.ps1 / check-i18n.ps1  TSV 校验与 `.ulang` 生成（本地/发布）
licenses/                          项目/第三方许可与单一 ZIP 源码保留
native/                            原生 DLL 与构建说明
docs/                              设计/格式/维护文档
```

- 新资源类型 = 新建 `Assets/<Type>/`，不改别人的目录。
- 新游戏 = 新建 `Games/<Family>/<Game>Plugin.cs` + `Plugins/` 类型插件；不改核心。
- 新压缩/加密 = `Formats/Container/Bundle/` 或游戏插件目录；通用才上移。
- 新导出格式 = 资源目录内 exporter；通用文件写入工具才放 `Export/`。

## 完成定义

- `dotnet build UnityAssetExplorer.slnx -c Release -warnaserror` 0 warning / 0 error
  （Debug 同）。
- 新功能按用户提供的真实/最小样本手动验证，并在 `docs/10` 记录。
- 至少一个真实/最小样本跑通，并记录样本来源。
- 行为变化写进相关文档，保留简洁最新。
- 不把游戏判断塞进核心；不新增不必要 P/Invoke；不整文件读入内存；不新增软件级限制。
- 失败路径记录完整异常/消息，可定位文件/offset/对象；不设错误码。

## 发布

```powershell
.\publish.ps1            # Release build + publish + zip，不做任何测试
.\publish.ps1 -NoZip
```

- `publish.ps1` 只负责发布，不运行测试。
- 输出 `dist/UnityAssetExplorer-<version>/` 与 `-win-x64.zip`。
- dist 根目录只放主程序、独立 Map 程序、Console ACL 宿主及其清单/共享依赖、README、
  `native/win-x64` DLL、`storage/cnkeys.json` 种子键列表、`storage/i18n` 语言文件（由 TSV
  生成）和需要保留的 `runtimes/win-x64`；许可/源码保留文件只在 `licenses/`。Console 宿主
  四个文件必须完整随包分发。

## 版本文档与发布纪律

- **版本增量文档**：允许在 `docs/version/` 添加以版本号命名的独立文档（如
  `docs/version/0.2.0.md`），但用途仅限于“记录当前版本的增量功能更新”，目的仅限于后续
  发布 GitHub release 时填充对应版本的 release readme 说明。每次新版本新增功能后，必须把
  新增内容更新到对应版本文档。版本增量文档不得散落在 `docs/` 根目录。
- **GitHub 上传**：如用户没有明确要求上传到 GitHub，则**不得**把任何内容更新/推送到
  GitHub。本地构建、提交或发布包不等于授权推送。
- **GitHub Release Note**：如用户要求发布新版本到 GitHub，Release Note 必须使用英文，
  风格规范，可参考已有版本的写法。

## 参考 AnimeStudio

- `reference/AnimeStudio-master` **只读**，不修改（同时保留了 `reference/CNKeys.json`）。
- 可复制小型、自包含算法（哈希、版本表、crypto、容器字段顺序）；必须重写 I/O、
  生命周期、bundle 缓存、TypeTree 执行、导出编排、UI 状态。
- 复制代码在 `licenses/THIRD-PARTY-NOTICES.md` 注明来源与许可。

## 文档维护

- 新决策 → `docs/02-decisions.md`（编号递增）
- 架构/插件/内存/原生/阶段/格式 → 对应 `03`–`11`、`13`
- 文档分工：`04` 写插件行为，`13` 写字节级格式，`10` 写验证证据；不要把同一份细节复制到
  多处，跨文档只引用章节。
- 版本增量 → `docs/version/<version>.md`；发布纪律见上文。


# 00 — 当前状态与上下文恢复

> 版本：**v0.1.0（2026-11-22；2026-11-27 审查修复，未改版本号）**。这是一个已收尾并发布的
> milestone；后续工作从 `08-roadmap.md` 的待办开始。当前文档只保留最新状态，历史内容已清理。

## 1. 最高优先级约束

- **D-047：禁止 UAE 软件级限制/配额**（包括可配置限制）。只允许真实硬件、OS、文件系统、
  CLR 或文件格式无法表示的硬错误。大输入继续流式/落盘，不截短、拆分、跳过或降级。
  负数、越界、溢出、计数×stride、坏 PPtr、环、重复 ID 等格式校验必须保留。
- **D-066**：自动化和代理**不运行完整安装/全量游戏/长时重型任务**；此类验证只由用户手动执行。
  缺少未加载的外部依赖是正常样本边界。
- **D-069**：不设自定义错误码；诊断记录时间、严重性、消息、文件/offset/对象和完整 `Exception`。
- Core 不引用 App/Native/WinForms；游戏差异只存在 `Games/` 的逻辑插件模块；禁止 FMOD、
  游戏私有 DLL 和无必要 P/Invoke。插件是编译期模块，不做动态 DLL/程序集拆分。

## 2. 文档地图

| 文档 | 内容 |
|---|---|
| `02-decisions.md` | 当前有效决策 |
| `03-architecture.md` | 分层、打开流程、缓存、导出、预览、并发 |
| `04-game-profiles.md` | 游戏插件/能力/hints 与各游戏入口 |
| `05-memory-io.md` | source/VFS/流式/内存与磁盘边界 |
| `06-code-organization.md` | 目录边界与垂直切片 |
| `07-native-codecs.md` | D3DCompiler/Ooz/ACL/FBX 边界与许可 |
| `08-roadmap.md` | 后续路线与待确认项 |
| `09-style-guide.md` | C#/.NET 10 风格 |
| `10-testing-benchmarks.md` | 当前验证状态、构建/手动验证策略 |
| `11-parity-matrix.md` | 当前能力与未实现项 |
| `13-unity-format-notes.md` | Unity/GI/Live2D 格式事实 |

## 3. 代码结构

```text
src/UnityAssetExplorer.Core/
  IO/            Source/Slice/TempCache(VFS)/RoutedCacheStream/ReadWindows
  Diagnostics/   DiagnosticBag/Trace/系统容量错误（无错误码）
  Formats/       Detection/Container(UnityFS)/SerializedFile/TypeTree（Standard 默认）
  Plugins/       IAssetTypePlugin/注册表/分发/AssetExtensionBag
  Games/         GamePlugin + Standard/Genshin/HSR/Endfield/ZZZ/AzurePromilia 逻辑插件
  Assets/        按类型垂直切片（Texture2D/Sprite/Mesh/Animation/MonoScript/Live2D/...）；
                 Common/Managed 为 MonoBehaviour+MonoScript 共享的只读程序集/ILSpy
  Export/        ExportOptions/Session/Writer/PathPolicy/Registry
  Preview/       UI 无关预览编排
  Session/       AssetSession/AssetCatalog/AssetFile/Progress
src/UnityAssetExplorer.App/        WinForms 壳 + WPF 3D/NAudio/WebView2 预览
src/UnityAssetExplorer.Native/     D3DCompiler/Ooz/ACL/FBX（唯一原生边界）
src/UnityAssetExplorer.AclWorker/  独立 Console ACL 宿主 + build/publish 接线
licenses/                          项目/第三方许可与单一 ZIP 源码保留
native/                            DLL 与构建说明
```

## 4. 已实现能力

- **容器**：UnityFS v6–v8、GI Blb3/Ooz、GI 旧版 `blk → mhy0/mhy1`、Endfield VFS
  （VFS AES + LZ4Inv，`.chk` 按串接 VFS 逐个消费）、串接容器、通用 UnityCN
  （`UnityCnCipher`：AES-ECB 记录 → Index/Sub → 逐块解密）、LZ4/LZ4HC/LZMA/Zstd
  （Zstd 为理论实现，待真实样本）；LZHAM 未实现。CLR 可容纳的 LZ4 块统一由 K4os 解码，
  超过 CLR 数组上限的块走 raw-block 流式 history ring。
- **SerializedFile**：v22、6000.5 v23（`mhtt` TypeTree）；类型表、对象表、外部
  `.resS`/`.resource`；通用 TypeTree。
- **插件主板**：`IAssetTypePlugin` + 优先级注册表；标准 `XView.Read` 先分发，插件可整类型
  接管并返回标准强类型资产；私有字段放 `AssetExtensionBag`。容器仍由 `IContainerHandler`
  插件按顺序接管。Endfield 的 AnimationClip/Animator 已改为类型插件。
- **Zenless Zone Zero**：`hoyo.zzz`；串接 `mhy0/mhy1` + `mhynewec` header/entry、
  Oodle/LZ4、ZZZ per-type hints、split transform/scalar ACL（v8 经典路径 + v100
  database 路径）、Shader platform 25 console opaque。当前 7 个 `.blk` 样本：
  98/98 AnimationClip（含解码）、3 Animator、3 Avatar、4 Texture2D、5 Mesh、10 Material、
  119 Renderer（108 MeshRenderer + 11 SkinnedMeshRenderer）、3 AnimatorController、
  1 Shader 读取/导出通过。
- **Honkai: Star Rail**：`hoyo.hsr`；串接 `ENCR` `.block`、Mr0k、Oodle/LZ4 私有 flags、
  私有 type 名称；当前样本 86 Texture2D、39 Sprite、1382 Mesh、121 MeshRenderer、
  3 SMR、7 Material、55 AnimationClip、2 Animator、2 AnimatorController 读取/导出通过；
  HSR ACL.SR uniformly-sampled 解码接入 AclWorker；HSR Shader 803/803 实测读取/导出，
  其中 1 个 external subshader blob 只导出元数据并明确提示代码未解码。
- **Azure Promilia**：`enc.azurepromilia`；多 UnityFS 串接 + 通用 UnityCN（固定 key、
  Manjuu 签名）+ LZ4HC，仅 LZ4 块解密；SerializedFile v22 版本串被剥空，插件声明
  `2022.3.62f3`。`samples/AP` 16/16 bundle、1339 条目、0 错误；155/155 Texture2D、
  166/166 Mesh 读取通过。
- **资源**：TextAsset、Texture2D（含 DXT/ETC/ASTC/PVRTC/ATC/YUY2）、Sprite/SpriteAtlas、
  AudioClip、Font、VideoClip、Mesh、Material、Shader、MonoBehaviour、MonoScript（标准
  Managed 程序集源码重建）、GameObject/Animator/Avatar、AnimationClip、
  AssetBundle、Live2D/Cubism（bundle 级固定布局）。Endfield 的 Texture2D/Material/Mesh/
  Renderer/AssetBundle 布局由 per-type hint provider 提供；AnimationClip/Animator 由插件接管。
- **导出**：`Export`/`Raw`/`Dump`；`ByTypeName`/`ByContainerPath`；SHA-256 去重、
  确定性命名、有界并行；未知类型 raw。
- **预览**：纹理/文本/字体/音频波形（音量、拖动、播放线，左上角黑色元数据叠加：编码/声道/
  FSB↔WAV 字节数/采样数）/视频 WebView2/
  Mesh 与 Animator WPF 3D；图片按显示尺寸/mip，文本流式，二进制只读可见窗口；
  MonoScript 预览重建 C#（缺失 Managed/IL2CPP 时显示类型身份与原因）。
- **Animator**：默认不读 controller/Clip；可选绑定；贴图默认外置真实名；
  可选 FBX Binary；完整 ANIM/raw 保留；标准 Unity bind pose 统一 row-major→column-major。
  `m_HasTransformHierarchy=false` 时用标准 `AvatarView` + `AvatarSkeletonRestorer` 恢复骨架；
  真实 optimized 蒙皮样本待复测。
- **Mesh 版本**：2.6–6000.3；6000.2+ `MeshLodInfo`、刚性 skin 省略权重通道。
- **ACL**：复用 ACL 原生库（DB/SR/ZZZV2），每请求启动独立 Console
  `UnityAssetExplorer.AclWorker.exe`；App 无 worker 入口/协议/启动代码；
  支持 transform v8 QVV、scalar/database v100、external bulk、HSR SR uniformly-sampled
  与 ZZZ split transform/scalar。
- **Live2D**：`Advanced Export ▸ Cubism L2D`，输出 `CubismL2D/<model>/` 下的 moc3/model3/
  physics3/cdi3/motion3/exp3/pose3(数据存在时)/PNG；JSON 使用 UTF-8 原文名称；同名模型目录
  自动加 `(1)`；Cubism 3/4/5 的 Model/RenderController/Renderer/FadeMotion 布局按结构分支。
- **Advanced Export 作用域**：L2D/Spine 均为二级菜单；支持 `Export All` 与
  `Export From Selected MonoBehaviour`，L2D 另有默认勾选的 `Prefer existing TextAssets`。
- **Spine**：`Advanced Export ▸ Spine`，从 `SkeletonDataAsset → atlasAssets → AtlasAsset`
  引用链导出 `Spine/<model>/` 的 skel/JSON、atlas、PNG；GI Live 的
  `Spine.Unity.SpineAtlasAsset(atlasText, materials)` 与 binary `.skel` 已用真实 block 验证；
  GI 布局只存在于 `Games/Genshin` 的 `IInlineAssetTextProvider`，Core 不含游戏分支。
  其它内嵌 MonoBehaviour 变体通过精确 TypeTree/Managed 布局读取，仍属理论实现。
- **加载/VFS**：多 root 并行、catalog 分阶段、固定 write lanes、可选 64 KiB
  读窗口、`TempCache.CreateFile`；阈值只是执行策略。
- **GUI**：AnimeStudio 式布局、七阶段非阻塞进度、虚拟列表、支持类型过滤、
  Preview/Dump、诊断详情与复制、分页 Options；Sprite/Texture2D 信息覆盖层与
  `Ctrl+B/G/R/A` 通道切换按 AnimeStudio 对齐；搜索语法错误复用进度浮窗持久显示；
  Asset List 支持 C/*/R 搜索模式、
  `size/type/path` Everything 式语法，长筛选/排序有可取消覆盖进度条；
  Scene Hierarchy 按 catalog 顺序并行读取 GameObject/Transform，虚拟化树只物化可见行并以
  自绘像素引导线呈现层级（D-107），独立可取消浮窗显示真实阶段进度且不占用底部状态栏；自动内存回收需在 Options 显式开启
  （`Auto reclaim` 默认关闭），`Aggressive reclaim` 只控制自动回收；菜单 `Reclaim memory`
  始终执行彻底的 GC + working-set 回收。

## 5. 已知边界

- Maps/CAB 依赖图、人形重定向、其它 ACL 版本/inline database、
  ETC2_RGBA8Crunched/ETC 3DS、平台 swizzle、更多旧 Unity/容器/游戏插件未实现。
- MonoScript 源码只支持标准 Managed 程序集反编译；IL2CPP/保护构建没有可用 IL，不猜测，
  回落 raw `.bytes`。MonoScript 本身不保存原源码路径或正文，导出结果是重建 C#。
- Endfield `AnimClipAclCompressedBuffer` 的
  transform/float ACL tracks 由 Native raw-tracks worker 解码并映射到 bindings，
  root track 保留但不绑定。
- Endfield Shader 的 PS5/console bytecode 无公开反编译格式，按
  Base64 opaque 保留并继续导出。
- Endfield VFS 的 `flags & 0x80` 受保护块数据区离线不可还原；按声明零填充并继续
  后续块/节点，块内对象为空，容器只发 warning 不失败（D-115）。
- ZZZ：当前 7 个 `.blk` 无 Sprite；Shader 的 RayTracing 程序组无可匹配 platform，
  导出时 warning 省略；一个 Animator 的模型层级/依赖不在样本。Sprite/真实播放/
  完整安装待用户样本复测。
- 完整安装/全角色/长时验证只由用户手动反馈；合成或局部样本成功不等于完整验收。
- Ooz 非 fuzz-safe；ACL 原生内部不可中途取消；FBX 只做 Binary。

## 6. 构建与发布

```powershell
dotnet build UnityAssetExplorer.slnx -c Release -warnaserror
dotnet build UnityAssetExplorer.slnx -c Debug   -warnaserror

dotnet run --project src/UnityAssetExplorer.App

# 一键发布：Release build + publish + 目录 + zip（不做测试）
.\publish.ps1
# 或在资源管理器中双击 publish.cmd
```

`publish.ps1` 从 `Directory.Build.props` 读取版本，输出到
`dist/UnityAssetExplorer-<version>` 和 `dist/UnityAssetExplorer-<version>-win-x64.zip`；
支持 `-NoZip`、`-Version <version>`。许可/源码保留文件只在 dist 的 `licenses/` 下。

设置固定保存在 `<程序目录>/storage/settings.json`；Managed 程序集目录只在当次会话有效。

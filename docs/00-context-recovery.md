# 00 — 当前状态与上下文恢复

> 版本：**v0.2.0 编写完成（2026-11-30），待用户审核后发布**。v0.1.0 已发布并收尾；
> v0.2.0 增量见 `docs/version/0.2.0.md`。本文只保留最新状态，历史内容已清理。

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
| `02-decisions.md` | 当前有效决策（编号稳定） |
| `03-architecture.md` | 分层、打开流程、缓存、导出、预览、并发 |
| `04-game-profiles.md` | 插件注册、能力目录、各插件行为 |
| `05-memory-io.md` | source/VFS/流式/内存与磁盘边界 |
| `06-code-organization.md` | 目录边界与垂直切片 |
| `07-native-codecs.md` | D3DCompiler/Ooz/ACL/FBX 边界与许可 |
| `08-roadmap.md` | 后续路线与待确认项 |
| `09-style-guide.md` | C#/.NET 10 风格与 Options 文案 |
| `10-testing-benchmarks.md` | 构建/发布流程与 v0.2.0 验证证据 |
| `11-parity-matrix.md` | 能力/限制总表 |
| `13-unity-format-notes.md` | Unity/游戏容器/资源字节布局 |
| `version/0.2.0.md` | v0.2.0 功能增量（GitHub release notes 草稿） |

## 3. 代码结构

```text
src/UnityAssetExplorer.Core/
  IO/            Source/Slice/TempCache(VFS)/RoutedCacheStream/ReadWindows
  Diagnostics/   DiagnosticBag/Trace/系统容量错误（无错误码）
  Formats/       Detection/Container(UnityFS/GZIP/UnityWebData)/SerializedFile/TypeTree
  Plugins/       IAssetTypePlugin/注册表/分发/AssetExtensionBag
  Games/         GamePlugin + Standard/FakeHeader/UnityCn/Genshin/HSR/BH3/Endfield/Arknights/ZZZ/AP/GLC
  Assets/        按类型垂直切片（Texture2D/Sprite/Mesh/Animation/Live2D/Spine/...）
  Export/        ExportOptions/Session/Writer/PathPolicy/Registry
  Preview/       UI 无关预览编排
  Session/       AssetSession/AssetCatalog/AssetFile/Progress
src/UnityAssetExplorer.App/        WinForms 壳 + WPF 3D/NAudio/WebView2 预览
src/UnityAssetExplorer.Map/        独立 Map WinForms + SQLite `.uaemap`
src/UnityAssetExplorer.Native/     D3DCompiler/Ooz/ACL/FBX（唯一原生边界）
src/UnityAssetExplorer.AclWorker/  独立 Console ACL 宿主 + build/publish 接线
licenses/                          项目/第三方许可与单一 ZIP 源码保留
native/                            DLL 与构建说明
```

## 4. 能力摘要

详细行为见 `04`，格式见 `13`，能力边界见 `11`，验证见 `10`。

- **容器**：标准 UnityFS v6–v8（LZ4/LZ4HC/LZMA/Zstd）、GZIP + UnityWebData、串接容器、
  通用 UnityCN、UnityFS 私有前缀（`unity.fsfakeheader`）；游戏私有容器：GI Blb3/旧 `blk`、
  HSR `ENCR`、Endfield VFS、Arknights 私有块 LZ4、ZZZ `mhynewec`、AP UnityCN、GLC `.dab`、
  BH3 加密 UnityFS unit。
- **加载**：多 root 并行、串接单元级并行、session TypeTree 去重、外部资源（`.resource`）
  当前容器 → 祖先容器 → 文件系统解析；解压数据全部落 VFS extent。
- **资源**：TextAsset、Texture2D（BC/ETC/ASTC/PVRTC/ATC/YUY2/HDR）、Sprite/Atlas、AudioClip
  （按真实容器导出，FSB→WAV，ISOBMFF AAC 直接用 WebView2 预览）、Font（TTF/OTF/位图）、
  VideoClip、Mesh（2.6–6000.3）、Material、Shader（DXBC/GLSL/Metal/SMOL-V/opaque）、
  MonoBehaviour/MonoScript、GameObject/Animator/Avatar/AnimationClip、AssetBundle、
  Live2D/Cubism、Spine。
- **导出/预览**：`Export`/`Raw`/`Dump`；类型/容器/源文件名/平铺四种分组；SHA-256 去重与
  确定性命名；纹理/文本/字体/音频波形/视频/Mesh/Animator/MonoScript 预览；Advanced Export
  负责 Cubism L2D 与 Spine。
- **GUI**：AnimeStudio 式布局、分阶段进度、虚拟列表、搜索语法、Scene Hierarchy 自绘引导线、
  Select Game / Select UnityCN Key / Custom Unity Version / 导出选项 / 诊断窗口统一图标；
  自动内存回收默认关闭。
- **Map**：独立 `UnityAssetExplorer.Map.exe`；SQLite `.uaemap` 离线快照、源/对象 SHA-256、
  locator、对象引用与反向引用、选择性导出与依赖闭包；DIFF/增量留待第三期。

## 5. 已知边界

- 其它 HoYo/Naraka 等未实现；Endfield CB1/CB2/CB3 不铺插件；旧 UnityWeb/UnityRaw bundle、
  LZHAM、ETC2_RGBA8Crunched、平台 swizzle 未实现。
- Avatar 已按标准布局实现；真实 optimized 蒙皮、其它 ACL 版本/inline database、私有 LOD
  待真实样本复测。
- Endfield 的 `flags & 0x80` 受保护块离线不可还原，按声明零填充并继续；Endfield Shader、
  ZZZ platform 25/RayTracing 等 console 程序保留为 opaque Base64。
- GLC 的 quantized-only AnimationClip 保留原始字节并明确报告未解码，不生成空动画。
- MonoScript 只支持标准 Managed 程序集反编译；IL2CPP/保护构建回落 raw。
- 完整安装/全角色/长时验证只由用户手动反馈；局部样本成功不等于完整验收。
- Ooz 非 fuzz-safe；ACL 原生内部不可中途取消；FBX 只做 Binary。

## 6. 构建与发布

```powershell
dotnet build UnityAssetExplorer.slnx -c Release -warnaserror
dotnet build UnityAssetExplorer.slnx -c Debug   -warnaserror
dotnet run --project src/UnityAssetExplorer.App

.\publish.ps1            # 一键发布；不做测试
.\publish.ps1 -NoZip
```

发布细节、dist 目录与版本规则见 `10` §1。设置固定保存在 `<程序目录>/storage/settings.json`；
UnityCN key 列表在 `storage/cnkeys.json`；Managed 程序集目录只在当次会话有效。

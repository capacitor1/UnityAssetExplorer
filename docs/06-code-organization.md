# 06 — 代码组织与依赖规则

> 一个资源类型 = 一个垂直切片目录；目录边界即模块边界。
> 核心不认识游戏；游戏差异只在 `Games/` 的逻辑插件模块中。

## 1. 目录

```text
src/UnityAssetExplorer.Core/
  IO/            Source/Slice/Cache(VFS/ReadWindows)/Buffers/TempCache.CreateFile
  Diagnostics/   Diagnostic/Trace/容量错误（无错误码）
  Formats/       Detection/Container(UnityFS/GZIP/UnityWebData)/SerializedFile/TypeTree（Standard 默认实现）
  Plugins/       IAssetTypePlugin/注册表/分发/AssetExtensionBag（插件主板）
  Games/         GamePlugin 组合记录；Standard/UnityFsFakeHeader/UnityCn/Genshin/PetitPlanet/HSR/BH3/Endfield/Arknights/ZZZ/AP/GLC 逻辑插件模块；Hoyoverse/ 为 GI 与 Petit Planet 共用的 IndexObject/MiHoYoBinData 补充
  Assets/
    Common/      真正跨 2+ 类型的原语
      Managed/   只读 Managed 程序集目录/元数据/ILSpy 反编译（MonoBehaviour+MonoScript 共享）
    Texture2D/ Texture3D/ Sprite/ SpriteAtlas/ AudioClip/ Font/ VideoClip/
    Mesh/ MeshFilter/ MeshRenderer/ SkinnedMeshRenderer/
    GameObject/ Material/ Shader/ MonoBehaviour/ MonoScript/ AssetBundle/
    Animation/Common / AnimationClip / Animator / AnimatorController / Avatar
    Live2D/       固定布局 Cubism bundle 导出
    Spine/        SkeletonDataAsset/AtlasAsset 引用链导出；格式结构解析
  Export/        ExportOptions/Session/Writer/PathPolicy/Registry
  Preview/       UI 无关预览编排
  Session/       AssetSession/Catalog/File/Progress
src/UnityAssetExplorer.I18n/      只读 .ulang 目录/语言服务；不引用 Core/App/Map
src/UnityAssetExplorer.App/        WinForms 壳 + WPF 3D/NAudio/WebView2 预览；AssetSearch 查询
src/UnityAssetExplorer.Map/        独立 Map WinForms；SQLite `.uaemap`、搜索、依赖图、选择性导出、DIFF、增量重建
src/UnityAssetExplorer.Native/     D3DCompiler/Ooz/ACL/FBX
src/UnityAssetExplorer.AclWorker/  Console 入口 + BuildHost.targets；不引用 App/WinForms/WPF
tools/UnityAssetExplorer.LangEditor/  独立 .ulang 编辑器（GUI）+ `compile`/`decompile` CLI；不进入 dist/主解决方案
tools/build-i18n.ps1 / check-i18n.ps1  TSV 校验与 `.ulang` 生成（本地/发布）
licenses/                          项目/第三方许可与单一 ZIP 源码保留
native/                            原生 DLL 与构建说明
```

根目录 `Directory.Build.targets` 导入 Console 宿主的 build/publish 接线；GUI 项目内不放
worker 路径、入口、协议或进程管理代码。`publish.ps1` 是发布入口（build + publish + zip，**不运行测试**），
不属于产品运行时。验证只按用户提供的真实/最小样本手动执行。

## 2. 垂直切片与插件

- 资源模型/反序列化/导出/预览/hints 在同一 `Assets/<Type>/`。
- Standard 读取器保持 `XView.Read`；内部先走 `AssetReadDispatcher`，插件未接管时调用 `ReadStandard`。
- 游戏插件实现 `IAssetTypePlugin`，拿到原始对象字节后返回标准强类型资产；私有字段放
  `AssetExtensionBag`。插件不得让 Core 认识私有字段。
- 跨资源复用必须 2+ 类型真正共享，才上移 `Assets/Common` 或领域 Common。
- MonoScript 独立在 `Assets/MonoScript/`；只读 Managed 程序集读取/ILSpy 反编译在
  `Assets/Common/Managed/`，由 MonoScript 与 MonoBehaviour 共享；MonoBehaviour 的
  `UnityLayoutBuilder`/`ManagedLayoutResolver` 仍属于 MonoBehaviour，不下沉到 Common。
- Mesh 组合在 GameObject；OBJ 在 `Assets/Mesh/MeshView.Obj.cs`；动画组合在 `Animator`，
  Clip 解码/ANIM 在 `AnimationClip`；Avatar 骨架/pose 在 `Avatar`。
- `AssetExportContext` 只组合公开资源模型；资源字段读取不进入 Export/App。
- Map 是独立程序，不引用 App；Map 的 SQLite/Schema/UI 只在 `UnityAssetExplorer.Map`，
  Core 只暴露 `AssetLocator`、`AssetSourceRange`、`AssetSession.LoadRanges` 等通用能力。
- i18n 读取只在 `UnityAssetExplorer.I18n`；App/Map 通过 `AppI18n`/`MapI18n` 取文本，Core
  不引用 i18n。界面文本禁止硬编码；新 key 必须同步写入 `storage/i18n/*.tsv` 的英文/中文源。
  `.ulang` 由 `tools/build-i18n.ps1` 生成，写入/转换工具在 `tools/`，不进入产品程序集边界。

### 许可与发布目录

- 项目 `LICENSE`、`licenses/THIRD-PARTY-NOTICES.md`、第三方许可/源码保留文件统一在
  `licenses/`；`native/` 只放 DLL 与构建说明。
- 发布时整个 `licenses/` 复制到 `dist/<app>/licenses/`；不得把许可文本放到 DLL 旁边。
- GPL 要求保留的源码/声明打包成单一 ZIP；MIT 许可保留文本即可。
- `publish.ps1` 只做 build + publish + zip，不运行测试。

## 3. 导出器契约

- `IAssetExporter`：`ClassId`、`TypeName`、`Export(context, entry)`。
- 可选 `IAssetExportPathProvider.GetExportPaths`：只读取命名元数据，提前声明正常/回落文件
  及附属目录；候选路径由 Export 校验并建立冲突组。所有内置 exporter 均提供此能力；
  未提供的扩展保留保守有序提交，不猜测其输出路径。
- 写文件只能走 `AssetExportContext.Write/WriteRelative` → `ExportFileWriter`。
- 路径/清洗/重名/SHA-256/最终提交由 Export 统一；exporter 只提供扩展名/内容回调。
- 多文件 exporter 在内容准备后、发布共享附属文件/URI 前调用 `WaitForPublication`；
  避免晚请求在等待提交时先持有早请求需要的共享 Lazy。独立目录不互等。
- 无内容抛 `EmptyAssetException`（Skipped）；损坏/不支持抛
  `InvalidDataException`/`NotSupportedException`。
- 跨资源引用用 `context.Resolve(pptr, ownerFile)`，不扫目录。
- Animator 外置贴图由 `AnimatorModelWriter`/`AnimatorExporter` 发布；其它类型默认内嵌。
- Animator FBX 由 `AnimatorFbxBuilder` 产出 host-neutral 模型，Native 只做 C ABI 调用。
- AudioClip：默认保留编码负载，后缀按真实容器（FSB/MP4/WAV/Ogg/MP3/`bin`）；Core 产出
  WAV（FSB 路径）；ISOBMFF 音频只抽成真实临时文件交给 WebView2；GUI 用 NAudio 播放 FSB
  解码结果，Core 不开设备。
- 预览媒体临时文件：Video/FBX 走 `TempCache.CreateFile`；AudioClip 的 WAV/peaks 走 pinned VFS，
  只在 `WriteWav` 头部回填时使用 session media 临时文件。

## 4. 依赖规则

允许：IO→Diagnostics；Formats→IO/Diagnostics；Assets→Formats/Assets.Common/Diagnostics；
Games→Formats/Assets/Plugins/Diagnostics；Session→全部；Export→Assets/Session；
Preview→Assets；App/Map→Core/I18n/Native。
独立 Console 宿主→Native；Native 客户端通过管道调用该进程，不回调 App。
I18n 不引用 Core/App/Map；Core 不引用 I18n。
用户可见文本只能经 App/Map 的 `AppI18n`/`MapI18n` 取，Core 不翻译。

禁止：Core→App/Native/WinForms；Formats→Assets/Games；Assets→Games；
资源切片互引内部实现。

## 5. 命名/风格

- 文件=主要类型；PascalCase；私有 `_camelCase`；异步 `Async` + CancellationToken。
- 热路径无 LINQ/字符串插值日志/每对象闭包；预分配；>1 MiB 缓冲不还 `ArrayPool.Shared`。
- 注释解释约束/来源；文档中文、代码注释英文、UI 文本走 i18n key。
- 新代码 0 warning；新增功能必须用真实/最小样本手动验证并写入 `10`。

## 6. 架构红线

- 不加 GameType/游戏名到 Formats/Assets/IO/Session。
- 不整包 `byte[]`/MemoryStream 收集；不共享可变 Position；不全局 static 密钥。
- 不在 UI 线程解析/导出；不新增 FMOD/私有 DLL。
- 不用软件配额拒绝/截短/拆分资源；系统硬限制直接报。


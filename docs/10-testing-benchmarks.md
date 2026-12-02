# 10 — 验证与发布状态

> 验证只按用户提供的真实/最小样本手动执行；发布与验证是两条独立操作。
> 本文记录**验证证据**；插件行为见 `04`，字节级格式见 `13`，能力总表见 `11`。

## 1. 构建与发布

```powershell
dotnet build UnityAssetExplorer.slnx -c Debug   -warnaserror
dotnet build UnityAssetExplorer.slnx -c Release -warnaserror
dotnet build tools/UnityAssetExplorer.LangEditor -c Debug   # 仅维护/转换 .ulang；不随主解决方案构建
.\tools\build-i18n.ps1                                      # 本地：TSV -> App/Map 输出目录的 .ulang
dotnet run --no-build --project src/UnityAssetExplorer.App
.\tools\check-i18n.ps1                                      # 校验代码 key 与所有 .tsv 完全一致

.\publish.ps1            # i18n 校验/生成 + Release build + publish + 目录/zip；不做测试
.\publish.ps1 -NoZip
.\publish.ps1 -Version 0.3.0
```

- 验收：0 warning / 0 error（Debug 与 Release）。
- `build-i18n.ps1` 只写 App/Map 的 bin 输出，供本地 `dotnet run --no-build`；后续 build/clean
  清掉后重跑即可。发布包内的 `.ulang` 始终由 `publish.ps1` 从 TSV 生成。
- 版本来自 `Directory.Build.props`；`IncludeSourceRevisionInInformationalVersion=false` 保证
  `Application.ProductVersion` 是干净的 `<Version>`。
- 输出 `dist/UnityAssetExplorer-<version>/` 与 `dist/UnityAssetExplorer-<version>-win-x64.zip`。
- dist 根目录只含主程序、独立 Map 程序及其 SQLite 运行时、Console ACL 宿主四个文件及
  清单/共享依赖、README、`native/win-x64/`、`storage/cnkeys.json` 种子键列表、
  `storage/i18n` 语言文件（由 TSV 源生成）与需要的 `runtimes/win-x64/`；所有许可/源码保留
  文件只在 `licenses/`。

## 2. v0.2.0 增量验证

| 功能 | 样本 | 结果 |
|---|---|---|
| 通用 UnityCN（D-130） | 24 条种子 key；AP；合成 flag 组合 | 记录分派 `0x200/0x400/0x1000`、key GUID 迁移/修复通过；通用非 AP 变体仍属理论实现 |
| 导出分组（D-131） | `samples/settingsui.bundle` | 8 并发首轮 897 Written / 17 SHA-256 Duplicate / 228 Skipped；第二轮 written=0/dup=914；` (0)`/` (1)` 幂等 |
| 自定义 Unity 版本（D-132） | 同一 bundle；合成固定版本插件 | 读取 `2023.2.20f1`；override `2019.4.40f1` 后 1,144 条目；固定版本优先于会话 override；输入校验通过 |
| 弹窗图标（D-133） | 7 个自有弹窗反射构造 | `Icon` 均与 `AppIcon.Value` 同句柄 |
| 理论格式（D-134/135） | 合成 ETC1/ETC2、PCM24、MPEG 帧 | 3DS ETC 8×8 32/64 B 解码为 RGBA32；PCM24 WAV 50 B；MPEG 识别为 MP3；ETC2 Crunch/swizzle 未实现；RayTracing 为理论 opaque |
| HSR CBT2（D-136） | `samples/HSR_CBT2` 238 个 ENCR 串接 | 238/238 文件、8,891 条目、0 diagnostics；clip 47/47、Animator 23/23、Controller 10/10、MR 308/308、SMR 21/21；用户实包 694 bundle 中 7/7 Shader 为 stock 2019 |
| HSR live（D-126 等） | 18 个 `.block` 样本 | 86 Texture2D、39 Sprite、1,382 Mesh、121 MeshRenderer、3 SMR、7 Material、55 clip、2 Animator、2 Controller；Texture2D/Sprite/Mesh/Material 读取/导出通过；HSR Shader 803/803（1 个 external blob 仅元数据） |
| Endfield（D-115/116/117/118） | 用户 `.chk` 样本（最大 1.1 GB）；合成 VFS | 271 MB 样本 = 11 VFS/5,821 GameObject/1,945 Texture2D；897 MB/94,560 unit 8 并发 613,631 对象 0 diagnostics；大 `.chk` 50,859 clip 读取、1,026 compressed 解码；0x80 受保护块 3,854 文件/755,138 对象/1 warning |
| Zenless Zone Zero | 7 个 `.blk` | 98 AnimationClip、3 Animator、3 Avatar、4 Texture2D、5 Mesh、10 Material、119 Renderer、3 Controller、1 Shader 读取/导出通过 |
| Azure Promilia（D-112/113） | `samples/AP` 16 个 `.r` | 1,339 条目（496 AssetBundle、204 Clip、196 Material、166 Mesh、155 Texture2D、35 Sprite、9 Cubemap）；155/155 与 166/166 读取通过；204/204 clip 解码 131,979 条曲线 |
| Arknights（D-138） | `samples/Arknights` 3 个 `.ab`（52.7 MB） | 1,591 条目、0 diagnostics；82/82 Texture2D、189/189 Shader、3/3 AssetBundle；429 块（377 私有 LZ4 + 52 未压缩）全部解出 |
| GuiLongChao（D-141） | `samples/GLC-GAMEPC` 15 个 `.dab` | 490 SerializedFile、198,764 条目、0 diagnostics；454/454 Texture2D、268 Sprite、297 Mesh、595 Material、252 clip（90 quantized 保留）、339 Animator、27 Controller、416 SMR、481 AssetBundle |
| Honkai Impact 3rd（D-139） | `samples/BH3` 6 个 `.wmv`（833 unit，约 256 MB） | 39,857 条目、0 diagnostics；253/253 clip 解析、236/236 非空 ACL 解码（736,453 曲线）；11 Animator、7 Controller、55 Mesh、110 SMR、5,202 MR、528 Texture2D、321 Sprite、163 Material、4 Avatar |
| BH3 v9.2（D-140） | 4 个实包 `.wmv` | 3,133 unit、267,601 条目、0 diagnostics；48/48 Shader、804/804 clip、325 Animator、120 Controller、287 Mesh、324 SMR、502 MR |
| UnityFS Fake Header（D-142） | 合成最小 UnityFS 10 用例 + 用户最新版 Reverse:1999 实包 | 合成用例（offset 0/8/200k、跨 64 KiB 边界、无签名、尾部字节）全部通过；用户确认真实包加载正常 |
| GZIP + UnityWebData（D-143/144） | `samples/game.data`（42,868,055 B gzip → 53,018,361 B） | 6 条目、7 个 SerializedFile、6,061 条目、0 error、431 ms；166/166 Texture2D、60/60 AudioClip、31/31 Mesh、58/58 clip、43/43 Animator、26/26 Material、800/800 MB、1,130/1,130 MonoScript、7/7 Font、79/80 Sprite；gzip→UnityFS 嵌套 6 文件/5,983 条目/337 ms |
| AudioClip 容器后缀/预览（D-145） | 同一 `game.data` | 60/60 为 `ftyp mp42`，导出 `Jump_Variation_1.mp4`（7,203 B）；预览 `Kind=Video`，`.mp4` 临时文件 Dispose 后删除 |
| Map 第一/二期（D-137） | `samples/settingsui_...bundle`（34,339,674 B） | 1,144 对象、2,209 引用；选择性导出 Texture2D 2,825 B、Material+依赖 3 对象；`.uaemap` 565 KB、`complete=1`；源/对象 SHA-256、FTS、类型统计可用 |
| 内存/VFS（D-127/128） | AP 394 个 `.r`（2.07 GiB） | 83,573 文件、2,993,313 条目；resident=0、disk 6.97 GB、handles=64；catalog+行约 1.78 GB；加载 9.9 s、行 6.4 s |
| AudioClip 预览（D-108/109/129） | Monmusu 23 个 clip（19 IMA ADPCM）；合成 PCM16 | 23/23 WAV/peaks 成功；缓存元数据与解码结果一致；pinned VFS 回读正常、resident=0 |
| Shader/字体回归（D-119/121/122/123/124/125） | Endfield/AP 实包 + 合成字体 | SMOL-V v0/v1 逐字节复编码一致；Zstd 外部 blob、K4os 空字典、Shader 路径、位图 Font、状态栏均通过 |
| 类型插件/节点表（D-114/120） | `samples/HSR` blocks、合成冲突、真实控件 | 2 个 block 29/87 与 2/4 条目；同优先级不相交共存；GI 1208 导出 5 条目 |

## 3. v0.3.0 增量验证

| 功能 | 样本 | 结果 |
|---|---|---|
| Petit Planet（D-150） | `samples/PP` 10 个 `.blk`（284 unit / 367 节点） | 284 SerializedFile、22,924 条目、0 diagnostics；29 类型含 AssetBundle 284、IndexObject 3、MiHoYoBinData 11,610、GameObject 4,911、Transform 4,911、Mesh 102、MeshRenderer 216、SMR 7、Texture2D 53、AnimationClip 76、Animator 4、Material 14、Sprite 39、SpriteAtlas 4、MonoBehaviour 114、MonoScript 59；216/216 MR、7/7 SMR、102/102 Mesh（72,375 顶点）、53/53 Texture2D 解码（含 `.resS` 外部流）、76/76 clip 解析、284/284 AssetBundle、11,610/11,610 MiHoYoBinData |
| Petit Planet 实包抽查（D-150） | 用户安装目录 `blocks` 80 个 `.blk`（2,768 unit / 85,690 条目） | 0 diagnostics、加载 0.78 s；139/139 Shader 解析 + ShaderLab/程序文本导出（含 22 个带 Zstd 预设字典的段）；902/902 Texture2D 解码；11/11 Texture3D 预览 + DDS/KTX2 导出（含 BC7 sRGB 256×256×16 9 mip）；另 34 文件抽样中 129/129 Shader、670 Texture2D、276 Mesh、1,388 MeshRenderer、177 SMR、277 clip（226 ACL split + 51 原生）全部通过 |
| Texture3D（D-148/D-151） | Endfield 2 个 `.chk` 的 4 个 Texture3D：256×236×64 RGBAHalf、64³ A8、32³ R8（6 mip）、64³ RGBA8 | GraphicsFormat 正确解析为 48/54/5/8；`m_DataSize` 与 mip 链一致；inline 与 `.resS` 两条路径均通过。DDS 输出 30,933,140 / 262,292 / 37,597 / 1,048,724 B，KTX2 输出 30,933,192 / 262,292 / 37,717 / 1,048,772 B；单切片预览按 depth 光标取值，通道/行方向正确（旧胶片条版本的逐切片验证已由 D-151 取代）。合成 2³ R8 验证逐切片行翻转；RGB24/BGR24 legacy mask、RGB565 16 位 mask、RGB48→RGBA16、A16→R16、RGBA16F `typeSize=2` 与 KTX2 DFD 通过 |
| Map DIFF/增量（D-146） | `samples` 3 个标准 bundle（500,545,095 B）；临时副本删 1 个、替换 1 个 | 基准 Map：3 源、37,932 对象、187,980 引用、`complete=1`、6 warning。增量重建 2 源结果与同目录完整 Build 逐对象 DIFF 全 0；无变化增量保留源 ID 3/4（完整 Build 为 1/2），证明未变源走复制。基准→增量 DIFF：593 added、37,339 removed、0 changed，源 1 removed/1 changed；单对象 hash/name 修改后 DIFF 报 1 changed |
| i18n 框架（D-147/149） | `storage/i18n` 的 en/zh-cn `.tsv`（各 617 key）；编译为 `.ulang` | 目录扫描 2 语言；zh-cn 显示名/版本/GUID 正确；`app.status.ready` = 就绪/Ready；缺失 key 返回 `i.<key>`；参数不足保留占位、过多忽略；App/Map 中文主窗体构造通过；`decompile` → `compile` 与旧 `.ulang` 逐字节一致；`check-i18n.ps1` 校验 TSV 元数据/重复 key/代码 key 覆盖通过 |
| 单文件串接单元并行（D-118） | `.chk`（897,785,245 B，94,560 unit） | 8 并发 Opening 6.0 s、LoadFiles 7.4 s、613,631 对象、0 diagnostics；15 blocks/60 handles、disk 1.98 GB |

## 4. 未复测 / 待用户

- 完整安装、全角色、长时任务仍只由用户手动执行并反馈（D-066）；局部样本成功不等于完整验收。
- 通用 UnityCN 的非 AP 版本 flag/记录变体、UnityFS 标准块 Zstd、ETC2_RGBA8Crunched、
  平台 swizzle、无真实样本的 RayTracing 程序仍属理论实现。
- Map 第三期 DIFF/增量已实现并有样本验证，但尚未由用户做完整安装级手动复测。
- Petit Planet 只验证 Release `.blk`；其它 HoYoverse 标题未铺插件。

## 5. 已知边界

见 `00` §5、`04` §14 与 `11`；未复测项不得写成已验收。

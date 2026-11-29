# 10 — 验证与发布状态

> 验证只按用户提供的真实/最小样本手动执行；发布与验证是两条独立操作。
> 本文记录**验证证据**；插件行为见 `04`，字节级格式见 `13`，能力总表见 `11`。

## 1. 构建与发布

```powershell
dotnet build UnityAssetExplorer.slnx -c Debug   -warnaserror
dotnet build UnityAssetExplorer.slnx -c Release -warnaserror
dotnet run --project src/UnityAssetExplorer.App

.\publish.ps1            # Release build + publish + 目录/zip；不做测试
.\publish.ps1 -NoZip
.\publish.ps1 -Version 0.2.0
```

- 验收：0 warning / 0 error（Debug 与 Release）。
- 版本来自 `Directory.Build.props`；`IncludeSourceRevisionInInformationalVersion=false` 保证
  `Application.ProductVersion` 是干净的 `<Version>`，不追加本地 commit。
- 输出 `dist/UnityAssetExplorer-<version>/` 与 `dist/UnityAssetExplorer-<version>-win-x64.zip`。
- dist 根目录只含主程序、独立 Map 程序及其 SQLite 运行时、Console ACL 宿主四个文件及
  清单/共享依赖、README、`native/win-x64/`、`storage/cnkeys.json` 种子键列表与需要的
  `runtimes/win-x64/`；所有许可/源码保留文件只在 `licenses/`。

## 2. v0.2.0 验证摘要

v0.1.0 已验证并发布；下表为 v0.2.0 增量。未复测项见 §3。

| 功能 | 样本 | 结果 |
|---|---|---|
| 通用 UnityCN（D-130） | 24 条种子 key；AP；合成 flag 组合 | 记录分派 `0x200/0x400/0x1000`、key GUID 迁移/修复通过；通用非 AP 变体仍属理论实现 |
| 导出分组（D-131） | `samples/settingsui.bundle` | 8 并发首轮 897 Written / 17 SHA-256 Duplicate / 228 Skipped；第二轮 written=0/dup=914；` (0)`/` (1)` 幂等 |
| 自定义 Unity 版本（D-132） | 同一 bundle；合成固定版本插件 | 读取 `2023.2.20f1`；override `2019.4.40f1` 后 1,144 条目；固定版本优先于会话 override；输入校验通过 |
| 弹窗图标（D-133） | 7 个自有弹窗反射构造 | `Icon` 均与 `AppIcon.Value` 同句柄 |
| 理论格式（D-134） | 合成 ETC1/ETC2、PCM24、MPEG 帧 | 3DS ETC 8×8 32/64 B 解码为 RGBA32；PCM24 WAV 50 B；MPEG 识别为 MP3；ETC2 Crunch/swizzle 未实现 |
| HSR CBT2（D-136） | `samples/HSR_CBT2` 238 个 ENCR 串接 | 238/238 文件、8,891 条目、0 diagnostics；clip 47/47、Animator 23/23、Controller 10/10、MR 308/308、SMR 21/21；用户实包 694 bundle 中 7/7 Shader 为 stock 2019 |
| HSR live（D-126 等） | 18 个 `.block` 样本 | 86 Texture2D、39 Sprite、1,382 Mesh、121 MeshRenderer、3 SMR、7 Material、55 clip、2 Animator、2 Controller；Texture2D/Sprite/Mesh/Material 读取/导出通过；HSR Shader 803/803（1 个 external blob 仅元数据） |
| Endfield（D-115/116/117/118） | 用户 `.chk` 样本（最大 1.1 GB）；合成 VFS | 271 MB 样本 = 11 VFS/5,821 GameObject/1,945 Texture2D；897 MB/94,560 unit 8 并发 613,631 对象 0 diagnostics；大 `.chk` 50,859 clip 读取、1,026 compressed 解码；0x80 受保护块 3,854 文件/755,138 对象/1 warning |
| Zenless Zone Zero | 7 个 `.blk` | 98 AnimationClip、3 Animator、3 Avatar、4 Texture2D、5 Mesh、10 Material、119 Renderer、3 Controller、1 Shader 读取/导出通过；RayTracing 为理论 opaque |
| Azure Promilia（D-112/113） | `samples/AP` 16 个 `.r` | 1,339 条目（496 AssetBundle、204 Clip、196 Material、166 Mesh、155 Texture2D、35 Sprite、9 Cubemap）；155/155 与 166/166 读取通过；204/204 clip 解码 131,979 条曲线 |
| Arknights（D-138） | `samples/Arknights` 3 个 `.ab`（52.7 MB） | 1,591 条目、0 diagnostics；82/82 Texture2D、189/189 Shader、3/3 AssetBundle；429 块（377 私有 LZ4 + 52 未压缩）全部解出 |
| GuiLongChao（D-141） | `samples/GLC-GAMEPC` 15 个 `.dab` | 490 SerializedFile、198,764 条目、0 diagnostics；454/454 Texture2D、268 Sprite、297 Mesh、595 Material、252 clip（90 quantized 保留）、339 Animator、27 Controller、416 SMR、481 AssetBundle |
| Honkai Impact 3rd（D-139） | `samples/BH3` 6 个 `.wmv`（833 unit，约 256 MB） | 39,857 条目、0 diagnostics；253/253 clip 解析、236/236 非空 ACL 解码（736,453 曲线）；11 Animator、7 Controller、55 Mesh、110 SMR、5,202 MR、528 Texture2D、321 Sprite、163 Material、4 Avatar |
| BH3 v9.2（D-140） | 4 个实包 `.wmv` | 3,133 unit、267,601 条目、0 diagnostics；48/48 Shader、804/804 clip、325 Animator、120 Controller、287 Mesh、324 SMR、502 MR |
| UnityFS Fake Header（D-142） | 合成最小 UnityFS 10 用例 + 用户最新版 Reverse:1999 实包 | 合成用例（offset 0/8/200k、跨 64 KiB 边界、无签名、尾部字节）全部通过；用户确认真实包加载正常 |
| GZIP + UnityWebData（D-143） | `samples/game.data`（42,868,055 B gzip → 53,018,361 B） | 6 条目、7 个 SerializedFile、6,061 条目、0 error、431 ms；166/166 Texture2D（158 解码 + 8 个 0×0 Font Texture）、60/60 AudioClip、31/31 Mesh、58/58 clip、43/43 Animator、26/26 Material、800/800 MB、1,130/1,130 MonoScript、7/7 Font、79/80 Sprite；gzip→UnityFS 嵌套 6 文件/5,983 条目/337 ms |
| AudioClip 容器后缀/预览（D-145） | 同一 `game.data` | 60/60 为 `ftyp mp42`，导出 `Jump_Variation_1.mp4`（7,203 B）；预览 `Kind=Video`，`.mp4` 临时文件 Dispose 后删除 |
| Map（D-137） | `samples/settingsui_...bundle`（34,339,674 B） | 1,144 对象、2,209 引用；选择性导出 Texture2D 2,825 B、Material+依赖 3 对象；`.uaemap` 565 KB、`complete=1`；源/对象 SHA-256、FTS、类型统计可用 |
| 单文件串接单元并行（D-118） | `.chk`（897,785,245 B，94,560 unit） | 8 并发 Opening 6.0 s、LoadFiles 7.4 s、613,631 对象、0 diagnostics；15 blocks/60 handles、disk 1.98 GB |
| Endfield 0x80 受保护块（D-115） | `AFAE...chk`（1,125,758,491 B） | 修复前 node count 错读；修复后走到文件尾，3,854 文件、755,138 对象、0 error、1 warning（受保护块零填充） |
| 内存/VFS（D-127/128） | AP 394 个 `.r`（2.07 GiB） | 83,573 文件、2,993,313 条目；resident=0、disk 6.97 GB、handles=64；catalog+行约 1.78 GB；加载 9.9 s、行 6.4 s |
| AudioClip 预览（D-108/109/129） | Monmusu 23 个 clip（19 IMA ADPCM）；合成 PCM16 | 23/23 WAV/peaks 成功；缓存元数据与解码结果一致；pinned VFS 回读正常、resident=0 |
| Shader/字体回归（D-117/119/121/122/123/124/125） | Endfield/AP 实包 + 合成字体 | SMOL-V v0/v1 逐字节复编码一致；Zstd 外部 blob、K4os 空字典、Shader 路径、位图 Font、状态栏均通过 |
| HSR 节点表/类型插件（D-126/D-114/D-110/D-120） | `samples/HSR` blocks、合成冲突、真实控件 | 2 个 block 29/87 与 2/4 条目；同优先级不相交共存；Select Game 交互；GI 1208 导出 5 条目 |

## 3. 未复测 / 待用户

- 完整安装、全角色、长时任务仍只由用户手动执行并反馈（D-066）；局部样本成功不等于完整验收。
- 通用 UnityCN 的非 AP 版本 flag/记录变体、Zstd 块、ETC2_RGBA8Crunched、平台 swizzle、
  无真实样本的 RayTracing 程序仍属理论实现。
- Map 第三期 DIFF/增量/artifact cache 未实现。

## 4. 已知边界

见 `00` §5、`04` §14 与 `11`；未复测项不得写成已验收。

# 10 — 验证与发布状态

> 本文记录可复现的手动验证范围、发布流程和已知边界。

## 1. 验证方式

- **验证只按用户提供的真实/最小样本手动执行**。
- `publish.ps1` 只做发布；验证与发布是两条独立操作。
- 新功能使用用户提供的真实/最小样本手动验证，并在本文档记录样本与结果。

## 2. 构建

```powershell
dotnet build UnityAssetExplorer.slnx -c Debug   -warnaserror
dotnet build UnityAssetExplorer.slnx -c Release -warnaserror
dotnet run --project src/UnityAssetExplorer.App
```

验收：0 warning / 0 error。

## 3. 发布

```powershell
.\publish.ps1
# 或
.\publish.ps1 -NoZip
.\publish.ps1 -Version 0.1.0
```

- 只做 Release build + `dotnet publish` + 目录/zip；**不做测试**。
- 输出：
  - `dist/UnityAssetExplorer-<version>/`
  - `dist/UnityAssetExplorer-<version>-win-x64.zip`
- 版本来自 `Directory.Build.props`。
- dist 根目录只含主程序、Console ACL 宿主的四个文件及其清单/共享依赖、README、
  `native/win-x64/` 以及仍需保留的 `runtimes/win-x64/`；所有许可与源码保留文件在
  `dist/UnityAssetExplorer-<version>/licenses/`。

## 4. 手动验证

- v0.1.0 的手动验证已由用户执行并确认；具体样本与结果按功能记录在 `04`、`11`、`13`。
- 完整安装/全角色/长时任务仍只由用户手动执行并反馈（D-066）；合成或局部样本成功
  不等于完整游戏验收。
- Scene Hierarchy 自绘引导线（D-107）：构建已通过 Release/Debug `-warnaserror` 0 warning；
  等待用户用真实大层级样本检查深/浅层级对齐、选中行配色、双击展开、`◄/►` 键盘与搜索定位，
  并在 100%/150%/200% DPI 下确认行高与三角标记不重叠。修复前制表符方案由用户实测判定
  视觉不可接受。
- AudioClip ADPCM 预览（D-108）：样本 `samples/game_Data`（Monmusu，23 个 AudioClip，
  其中 19 个 IMA ADPCM）修复前 19/23 预览失败且不产出 WAV/peaks；修复后 23/23 全部成功，
  WAV 的 RIFF/fmt/data 长度自洽且含非静音采样，peaks 文件可读。PCM16 与 Vorbis 路径未回归。
- 音频预览叠加（D-109）：`ReadDecodedInfo` 对 23/23 缓存 WAV 读出的采样率/声道/位深/
  数据字节/采样数与 `WriteWav` 新解码结果完全一致；4 行元数据在默认字体下约 188×68 px，
  可在波形左上角完整显示。GUI 视觉效果待用户肉眼确认（黑色文字/白阴影在蓝色波形上的可读性）。
- Azure Promilia（D-112）：`samples/AP` 16 个 `.r` 全部解析成功、0 错误，共 1339 条目
  （496 AssetBundle、204 AnimationClip、196 Material、166 Mesh、155 Texture2D、35 Sprite、
  9 Cubemap）；155/155 Texture2D 与 166/166 Mesh 读取通过。Cross-check：AnimeStudio CLI
  （`--game AzurPromiliaCBT2`）对同一文件导出 86 assets，首个 CAB 名与块表一致。
- LZ4 迁移 K4os（D-111）：迁移后 AP 块解压结果与迁移前逐字节一致，全部样本回归通过。
- AP AnimationClip（D-113）：修复前 0/86 clip 可读（`layout consumed 1202756 of 1227900`）；
  修复后全 16 个 bundle 的 204/204 clip 精确消费，且经 `AnimationCurveDecoder.Decode`
  全部解码成功，合计 131,979 条曲线（单 clip 例：2775 条、151 帧），0 错误。
  用 TypeTree JSON 交叉验证：`m_MuscleClip` 结束于 0x125A34，其后即为实测全零的 ACL 头；
  `m_StreamedClip` 帧结构独立复算精确消费 1170644/1170644。
- 类型插件同优先级（D-114）：修复前 Endfield 因 `animation-clip`/`animator` 同为 100
  直接抛 `ArgumentException`、整个游戏无法加载。修复后 6 个游戏插件全部可构造
  （Endfield/HSR 各 2 个类型插件）；合成用例验证——同优先级+同 ClassId 仍拒绝、
  未声明 `ClassIds` 仍保持严格、ClassId 不相交则允许共存。
- Select Game（D-110）：在 STA 线程以真实控件句柄验证——点击行只移动 `+` 且只读框不变、
  Name/Id 正逆序切换、`Checked` 表头点击不改顺序、Unity Standard 始终置顶、重排后 `+` 与选中行
  跟随、OK 才提交 `SelectedProfileId`。
- Endfield 0x80 受保护块（D-115）：用户样本
  `Endfield_Data/StreamingAssets/VFS/7064D8E2/AFAE927922FB5CD04B7053F387C7656E.chk`
  （1,125,758,491 字节）修复前在 `[container @0x1BE9ACD5]` 把 node count 读成
  1207080769 并报错，只加载 1933 个文件；按 AnimeStudio/EndfieldStudio 的 0x80 规则
  （entry 多 uint32、跳过 payload、零填充）修复后整条串接链走到文件尾
  （末个 VFS `0x43131942+0x69CD9` = 0x4319B61B = 文件长度），3854 个文件、755,138 个对象、
  0 error、1 条 warning。该 VFS 的 3 个受保护块位于解码偏移 `0x6300+0xDC`、
  `0x7ED0+0x3A8`、`0x3DFBC+0x3C10`，正好覆盖 1 个 Texture2D（220 B，读出 0×0）
  和 1 个 Sprite（936 B）；`.resS` 内 `184512..199888` 的流数据同样为零。
  这是加密数据的真实边界，不是解析错误。
- Endfield VFS 块批量 I/O（D-116）：本机没有真实 Endfield 样本，使用按 `EndfieldVfsLayout`
  反向编码生成的合成 `.chk` 校验——包含普通未压缩块、`0x80` 受保护块、3 MiB 单块（触发
  读缓冲按声明增长）以及两个串接 VFS。结果：签名识别、节点路径/范围、`A/B` 合并读、
  受保护块零填充与后续块顺序、超大块与后续块内容、串接消费长度全部一致，warning 正常。
  真实大 `.chk` 的吞吐复测仍待用户手动执行（D-066）。
- 新版 Shader 流式程序 blob（D-117）：用户样本
  `7064D8E2/33B36E607710C75638AD5021E20AE6E5.chk -> [container @0x24C3001A] -> CAB-1142094b...`
  的 Shader `Sprites/Default`（对象 4352 B，DataOffset 0x42F90）。修复前 `compressedLengths`
  计数读成 784 并失败；按新 tail 解析后恰好消费 4352 B，得到 2 个平台（D3D11/Vulkan）、
  段表 `0/2204/22896` 与 `2204/2944/20856`、外部 `.resS` 偏移 0x2B4080 大小 5148、
  2 张 per-platform 子程序表（各 196 B）。外部 blob 为 Zstd（Python zstandard 解出
  22896 + 20856 B），经 `AssetSession.LoadFiles` + `ShaderView.Read(entry)` 端到端读取，
  Blob 长度 5148，`WriteText` 产出 24820 字符、0 diagnostics。旧版布局 fallback 逻辑保留；
  游戏已升级，暂无旧版 `.chk` 样本可复测。修复 D-119 后同一 Shader 的 `WriteText` 为
  1,730,050 字符、0 diagnostics，Vulkan 段已正常反汇编。
- 单个串接文件单元级并行（D-118）：用户样本 `EFC022A17644998F93606243228FF88E.chk`
  （897,785,245 B，94,560 个串接 VFS/文件、613,631 对象）。修复前单 root 顺序展开
  （用户报告长时间不结束）；8 并发下 Opening 6.0s、LoadFiles 7.4s、613,631 个名称 0.2s、
  0 diagnostics，文件/对象数与串行一致。cache：94,560 entries、15 blocks、60 read handles
  （仅并行 + 未知长度写入的中间版本为 50,688 blocks / 202,752 handles），resident 1.0 GiB
  （D-127 之前的历史值；现在解压数据全部落盘，resident=0）、
  disk 1.98 GiB。AP 样本已不在 `samples/`；GI `samples/01/36619619.blk` 冒烟加载
  1 file / 514 entries / 0 error，验证恢复的 Mhy 路径。
- GI MiHoYoBinData 支持（D-120）：`samples/01/*.blk` 含 2,964 个 1208 条目；修复前 App 的
  支持类型过滤隐藏该类型，`ExportScope.All` 也跳过。修复后用会话插件 exporter 计算支持
  集合，导出 5 个条目全部写出 `.bin`，0 failed；类型可出现在 Resource List、Preview 与导出
  范围中。
- SMOL-V 编码版本 1（D-119）：Endfield `33B36E60...` 的 `Sprites/Default` Vulkan 子程序
  （`block0.smol` 886 B，解码 3960 B/990 words/198 指令）原先在第一条 MemberDecorate
  合并处报 `operands exceed instruction length`。修复后精确解码；用官方 `aras-p/smol-v`
  编码器把解码出的 SPIR-V 重新编码，得到与原文件 **逐字节相同** 的 886 B 流，证明输入合法
  且解码无误。同一 Shader 的完整 `WriteText` 1,730,050 字符、0 diagnostics，Vulkan SPIR-V
  文本包含 `OpDecorate`/`OpMemberDecorate` 等真实指令。版本 0 现代布局用同一流把 header
  编码版本改为 0 复测，解码结果与版本 1 逐字节一致。
- K4os LZ4 空字典（D-121）：AP 样本
  `AzurPromiliaJP_Data/globalgamemanagers.assets` 偏移 `0x347248` 的 Shader
  `Hidden/Lens Render Pipeline/PostProcessing/UV Distort`，修复前 `LZ4 block could not be
  decoded`；空字典改走两参数重载后 `compressed 791 / decompressed 1664`，`WriteText`
  591 字符、0 diagnostics。非空字典（HSR `m_CompressDictionary`）路径未改动。
- Shader 导出路径（D-122）：用户样本
  `7064D8E2/BB93CD6A59AF748C67BCE6B1FF6C8105.chk -> CAB-d7c3...` 的
  `Shader "Sprites/Default"`（pathId 3262840161956400972）。顶层 `m_Name` 为空，
  `SerializedFileIndex.ReadObjectName` 返回空，`ShaderView.ReadName` 返回
  `Sprites/Default`；修复前导出在 `ExportCommitPlan.ValidatePath` 报 undeclared path。
  修复后经 `AssetSession.LoadFiles` + `AssetExportSession` 端到端导出：
  1 written / 0 failed / 0 export diagnostics，写出
  `Shader/Sprites_Default.shader`（1,730,050 B），与直接 `WriteText` 内容量一致。
- 自定义位图 Font（D-123）：AP 样本
  `.res/default_package/BundleFiles/63hxvmyoyujeyszveoqma.r` 的
  `font_pagehomeexchangesell_word_01-09_stroke__ig`。`m_FontData` 与 `m_FontNames` 均为空，
  `m_CharacterRects` 有 10 个字形（index 48..57），`m_Texture` 为空，默认 Material 的
  `_MainTex` 指向 400×200 DXT5 图集。修复前 `FontView` 抛
  `EmptyAssetException: ... has no embedded font data ...`，预览失败；修复后 `FontView`
  精确消费 586/586 B，预览按位图字体逐字绘制（0 diagnostics），导出
  `<name>.json`（3,331 B，10 个字形）与 `<name>.png`（11,890 B），1 written / 0 failed /
  0 diagnostics。
- Font 预览 UI（D-124）：离屏 `Form` + `FontSampleView.DrawToBitmap` 冒烟。内嵌
  `C:\Windows\Fonts\arial.ttf`（通过测试 seam 构造 FontView）：标题为系统 UI 字体加粗，
  A-/A+、B/I/U、Background...、Reset、可编辑 TextBox、36 pt 大号渲染均可见；TextBox 使用
  系统 UI 字体（不随解析字体变化）。AP 位图字体：预览区按 58 px 逐字绘制 0-9，图集切片/
  UV 翻转/advance 与 atlas 一致；B/I/U 禁用。Reset 可恢复字号/样式/示例文本；
  Background... 可选深色背景。两张离屏图均 1084×761。
- 导出状态栏（D-125）：路径格式化实测
  `[1/99990] 100.001 MB/s (2.001 EPS) Texture2D -> D:\...\T_XXX_Lod1_Diffuse.png`；
  `D:\T_XXX_Lod1_Diffuse.png` 保留盘符不省略，相对路径 `Shader\x.shader` 输出
  `...\x.shader`。AP 字体导出进度实测 `Exporting 1/1`、`path=...json`、
  `bytes=3331`、`elapsed=0.019s`，字段随完成项更新。
- HSR blocks-info 节点表（D-126）：`samples/HSR/0000bf1c48dacad9b181f3398b790ae9.block`
  （4,590,615 B）修复前 `files=0 entries=0 diagnostics=0`（容器 0 节点，App 显示没有文件）；
  删除 block 表后的多余 4-byte skip 后为 29 文件 / 87 条目，类型
  29 AssetBundle + 29 Sprite + 29 Texture2D，0 diagnostics；首张 Texture2D
  `FateMianPageState1Bg4` 1024×1024 BC7 读取成功。
  `0016dcfea415557fa7884ec04808f914.block`（7,559,043 B）为 2 文件 / 4 条目
  （2 AssetBundle + 2 Texture2D），首张 2048×2048 BC7 读取成功。两者都是多 ENCR 串接。
- 内存/VFS（D-127/D-128）：AP `default_package/BundleFiles` 全部 394 个 `.r`
  （2.07 GiB 压缩）：`files=83 573`、`entries=2 993 313`、`cache entries=83 573`、
  `blocks=8`、`resident=0`、`disk=6,965,590,633`、handles=64；GC 后 catalog 约 1.475 GB，
  App 行约 0.304 GB，合计约 1.78 GB；加载 9.9 s，建行 6.4 s；加载有 83,573 条既有
  AssetBundle 布局 warning（每文件 1 条，与内存改造无关），行构建 0 diagnostics。
  100 个 `.r` 子集：catalog 约 0.40 GB + 行 0.08 GB，disk 2.0 GB，3.6–4.1 s。
  原始“整包/阈值内常驻”机制在用户全量 AP 上达到约 50 GB；现在解压数据全部在
  VFS extent，托管堆只随索引/名称/唯一 TypeTree 增长。单文件 63hxv... 字体包：
  434 文件/18,117 条目，`resident=0`、`disk=29,120,835`、托管约 15 MB。
  磁盘上限：单 extent 16 TB；总 cache checked 64-bit（`long.MaxValue` 隐式上限，无 16 EB 检查）。
- AudioClip 缓存（D-129）：用合成 PCM16 800 帧 WAV + 4-float peaks 写入
  `TempCache.CreateNamedKey`/`CreateWriteStream` 并 `Pin`；`AudioClipDecoder.ReadDecodedInfo`
  读出 8000 Hz/1ch/800 帧/1600 B，`TryReadPeaks` 读出 4 个峰值；
  `WaveFileReader(AudioPreviewData.OpenWavStream())` 正确播放；Dispose 预览后
  `TryOpenSource` 仍能重新打开，cache entries=2、resident=0、disk=1,668 B。
  AP 不包含 AudioClip，未用 AP 做音频样本；FSB 解码路径沿用原有 `WriteWav`。

## 5. 已知边界

- 当前已知边界见 `00` 第 5 节、`04` 第 9 节与 `11`；未复测项不得写成已验收。


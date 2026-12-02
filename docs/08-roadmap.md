# 08 — 路线图与待办

> **v0.1.0（2026-11-22）、v0.2.0 已发布；v0.3.0 编写完成（2026-12-02），待用户审核后发布。**
> 增量见 `docs/version/0.2.0.md`、`docs/version/0.3.0.md`。
> 重型全安装/全角色验证仍只由用户手动执行（D-066）。

## 1. 已完成里程碑

- **v0.1.0**：标准 Unity、GI Live、GI 旧版 `blk`、HSR、Endfield、ZZZ 主路径；浏览/Preview/
  Export/Raw/Dump、原生编解码、GUI 体验。
- **v0.2.0**：`unity.cn`（通用 UnityCN + key 列表/窗口）、`unity.fsfakeheader`、标准
  GZIP/UnityWebData；HSR CBT2、Arknights、GuiLongChao、Honkai Impact 3rd 四个插件；导出
  分组 `BySourceFileName`/`Flat`、会话级 Custom Unity Version、独立 Map 程序第一/二期；
  AudioClip 按真实容器后缀导出（ISOBMFF AAC 用 WebView2 预览）；ETC 3DS、PCM24/FLOAT/
  MPEG、RayTracing opaque 理论支持；全弹窗统一图标。
- **v0.3.0**：Map 第三期（两 Map DIFF + 旧 Map 增量重建）；App/Map 私有 i18n（TSV 源 +
  运行时 `.ulang`）；Texture3D 读取/预览/DDS/KTX2 导出（单切片预览 + 切片进度条）；
  Petit Planet 插件与 HoYoverse Release 版资源布局。

## 2. 后续候选

### A. 更多游戏插件（需用户样本）

- 新建 `Games/<Family>/<Game>Plugin.cs` + `Plugins/` 类型插件 + hints/数据；
  **必须先有真实样本**，不铺空插件、不猜私有格式。
- 未实现：其它 HoYo/Naraka 等；Endfield CB1/CB2/CB3 不铺插件。Petit Planet 已由
  `hoyo.petitplanet` 覆盖 Release `.blk`；其它 HoYoverse 标题按样本新增。

### B. 格式/资源覆盖

- ETC2_RGBA8Crunched（等待可靠托管 Crunch/ETC2 alpha 解码器）；平台 swizzle；
- 旧 UnityWeb/UnityRaw bundle、LZHAM；
- 其它 ACL 版本/inline database、optimized 蒙皮（Transform 被移除）、私有 LOD（需样本）；
- UnityFS 标准块 Zstd 的真实样本复测（当前为理论实现）。

### C. 已推翻方向（不再讨论）

- Map artifact cache 与离线预览：已推翻，不实现。

## 3. 待用户/样本决定

1. **ACL 版本**：其它版本/inline database 是否进入范围；必须有真实样本后再实现。
2. **ZZZ RayTracing**：无 platform 映射时保持 opaque Base64；如需真正反汇编，仍需真实
   ZZZ Shader 样本。

## 4. 验收原则

- 新增功能：Release/Debug `-warnaserror` 0/0；按需重建测试。
- 格式/资源新增必须区分合成/真实样本；完整安装成功只由用户确认。
- 不得用软件配额拒绝/截短/拆分资源；不得把局部样本结果写成完整游戏验收。
- Map DIFF/增量验证见 `10` §3；增量只按路径/size/mtime 判定未变源，需要强制重读时使用
  完整 Build。

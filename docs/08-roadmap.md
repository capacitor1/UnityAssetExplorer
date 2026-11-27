# 08 — 路线图与待办

> **v0.1.0 已完成并发布**（2026-11-22），并通过用户验收。
> 重型全安装/全角色验证仍只由用户手动执行（D-066）；当前没有进行中的本轮任务。

## 1. 优先候选

### A. Maps / CAB 依赖地图（建议优先）

- 建立跨 SerializedFile/bundle/`.resS` 的引用图；
- Asset → Texture/Material/Mesh/Animator/Clip 依赖树与反向引用；
- 导出时自动带依赖集、孤立资源统计；
- GUI 依赖面板。
- 需要先确认地图格式/落盘方案（SQLite 或自有索引）和目标（浏览/导出/分析）。

### B. 完成其他游戏的代码重写（需等待用户样本）

- 为每个目标游戏建立 `Games/<Family>/<Game>Plugin.cs`、插件能力、hints 与数据；
- **必须先由用户提供真实样本再开始**，不铺空插件、不猜私有格式。

### C. 格式覆盖扩展

- 平台 swizzle、ETC2_RGBA8Crunched、ETC 3DS 布局；
- 更多 Unity 4/5 容器/资源布局、Zstd/LZHAM 真实块；
- 更多音频编码、字体/视频变体；

### D. GUI 生产力（剩余项）

- 资产详情/依赖并排面板。

## 2. 待用户/样本决定

1. **Maps**：采用 SQLite 还是自有索引？目标是浏览、导出依赖集还是反向引用分析？
2. **其他游戏**：下一个目标游戏与真实样本；必须等用户提供样本后再建插件。
3. **格式优先级**：其它 HoYo、UnityCN、Naraka、Endfield 其它 CB、平台 swizzle、
   旧 Unity/容器的先后顺序。
4. **人形重定向**：glTF 人形重定向、私有 LOD/UI/脚本/事件播放语义是否进入范围。
5. **ACL 版本**：ACL 其它版本/inline database 是否进入范围；必须有真实样本后再实现。
6. **ZZZ 样本边界**：当前 7 个 `.blk` 没有 Sprite 对象；Shader 的 RayTracing 程序组没有
   可匹配 platform，目前按 warning 省略；一个 Animator 的模型层级/依赖不在样本中。
   是否需要补充 Sprite、RayTracing、完整模型层级和真实播放验证样本？

## 3. 验收原则

- 新增功能：Release/Debug `-warnaserror` 0/0；按需重建测试。
- 格式/资源新增必须区分合成/真实样本；完整安装成功只由用户确认。
- 不得用软件配额拒绝/截短/拆分资源；不得把局部样本结果写成完整游戏验收。

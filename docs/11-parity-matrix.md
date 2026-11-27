# 11 — 能力与边界

> v0.1.0 当前实现。未列出的格式/游戏默认未实现；合成/局部样本不等于完整游戏验收。

## 容器 / 文件

| 能力 | 状态 | 边界 |
|---|---|---|
| UnityFS v6–v8 | 支持 | LZ4/LZ4HC/LZMA/Zstd（Zstd 理论实现）；blocksInfo 头/尾、串接 |
| SerializedFile v22/v23 | 支持 | v23 `mhtt` TypeTree；无 TypeTree 用版本化布局 |
| GI Blb3 | 支持 | Oodle/LZ4HC、私有 prefix、外部资源 |
| LZHAM | 未实现 | 不猜 |
| UnityCN（通用） | 支持 | `Formats/Container/Bundle/UnityCnCipher`；key/签名由游戏插件提供（AP 已接入） |
| 其它私有容器 | 未实现 | 不猜 |
| GI/ZZZ `mhy0/mhy1`、Endfield VFS | 支持 | 由对应游戏插件显式注册；无游戏判断进入 Core |
| gzip/zip/web 等 | 未列为产品入口 | 需要时再评估，不先铺空能力 |

## 资源

| ClassID | 能力 | 边界 |
|---|---|---|
| 49 TextAsset | Export/Raw/Dump、后缀还原 | 原字节 |
| 28 Texture2D | PNG/原始；BC1–7/BC6H、RGBA/RGB/R8/R16/RG/RGB565/4444/Half/Float、DXT1/5 Crunched、ETC1/ETC2/EAC、ASTC(含 HDR)、PVRTC、ATC、YUY2；`Preserve HDR` 导出 `.hdr` | ETC2_RGBA8Crunched/ETC 3DS/swizzle 未实现；无真实样本的格式为理论实现 |
| 213 Sprite | PNG；裁剪/packed/Tight/Atlas | 依赖纹理缺失时该图失败 |
| 83 AudioClip | 原始 FSB；可选 WAV（仅 WAV，不导出 peaks）；预览/播放 | 平台私有编码按需 |
| 43 Mesh | OBJ；Unity 2.6–6000.3 布局（含 MeshLodInfo、刚性单权重 skin） | 变量骨骼/未支持压缩明确失败 |
| 21 Material | JSON | 未知 Shader 不猜语义 |
| 48 Shader | ShaderLab + DXBC 官方反汇编/GLSL/Metal/SMOL-V；combined player record；LOD-streaming；HSR platform-info/LZ4 dictionary | PS5/console 保留为 opaque Base64，不反汇编；HSR external subshader blob 仅元数据 |
| 128 Font | 内嵌 TTF/OTF；自定义位图字体（图集 PNG + 字形 JSON，引用 Material `_MainTex`） | 系统字体引用无字节可导出；图集缺失只写 JSON |
| 329 VideoClip | 原始视频提取 + WebView2 预览 | 不转码 |
| 74 AnimationClip | ANIM YAML；GI ACL/非 ACL；Endfield alternate dense；Endfield ACL compressed transform/float tracks；HSR ACL.SR uniformly-sampled；Unity streamed NaN 首帧哨兵跳过并警告 | 其它 ACL 版本明确失败 |
| 95 Animator | GLB；可选 FBX Binary；可选 Clip 绑定；所有标准 Unity bind pose；Avatar 骨架恢复 | 人形重定向未实现 |
| 1 GameObject | GLB 静态层级/材质 | 非播放语义保留/诊断 |
| 114 MonoBehaviour | JSON（TypeTree/Managed）或 raw `.bytes` | 布局必须精确匹配；可由插件整类型接管 |
| 115 MonoScript | 标准 Managed 程序集重建 C#（`.cs`）或 raw `.bytes`；文本预览 | MonoScript 仅存类型身份；IL2CPP/保护构建不反编译；结果非原始源码 |
| 114 Live2D | moc3/model3/physics3/cdi3/motion3/exp3/pose3(如有)/PNG；Cubism 3/4/5 布局 | MOC3 版本随游戏；样本 v6 需 Cubism 5.3+；未知布局诊断 |
| 114 Spine | `Spine/<model>/`：JSON/二进制 skel、atlas、PNG | SkeletonDataAsset/AtlasAsset 引用链；GI `SpineAtlasAsset(atlasText)` 已测试；其它内嵌 MB 变体理论实现 |
| 1208 MiHoYoBinData | GI；Export/Preview/Raw；JSON/raw | 无 XOR；支持类型按当前游戏插件 exporter 计算 |

## 导出 / GUI

| 能力 | 状态 |
|---|---|
| Export / Raw / Dump | 三条独立路径；Raw 不解析依赖 |
| 布局 | ByTypeName / ByContainerPath |
| 去重/命名 | 候选路径规划、仅冲突组按序提交、SHA-256/后缀索引、无缓冲有界并行 |
| 导出进度 / ACL 宿主 | 50ms mailbox 采样；独立 Console ACL worker，App 无 worker 代码 |
| Animator 贴图 | 默认外置真实名；可切 Embedded |
| Advanced Export | Cubism L2D（`CubismL2D/<model>/`）与 Spine（`Spine/<model>/`）；同名目录 ` (n)` |
| 资源列表 | 默认只显示支持类型（内置 exporter ∪ 当前游戏插件 exporter）；Options 可显示全部；Export All 排除不支持 |
| Asset List 搜索 | C 字面量 / * 通配符 / R 正则；size/type/path 语法；AND/OR/括号/引号 |
| Asset List 排序/筛选 | 一次性解析查询、缓存字段、键排序；长任务有可取消覆盖进度条 |
| Scene Hierarchy | 分批并行读取 GameObject/Transform/组件；虚拟化树只物化可见行；自绘像素缩进引导线贴近原生 TreeView；独立可取消阶段进度浮窗 |
| Preview/Dump | 纹理/文本/字体/音频/视频/Mesh/Animator/MonoScript 重建 C#；字体支持内嵌 TTF/OTF 可编辑样例 + 自定义位图字体逐字绘制；3D 基色 RGBA 落 VFS；后台进度/取消 |
| Diagnostics | 时间/严重性/完整异常；详情可复制 |

## 游戏与依赖

| 能力 | 状态 | 边界 |
|---|---|---|
| GI 旧版 blk | `blk` → MT19937-64 XOR → `mhy0/mhy1` → LZ4/Oodle → SerializedFile/resS | 仅 `hoyo.gi.live` |
| Arknights: Endfield | `enc.arknights.endfield`：VFS/VFS AES/LZ4Inv + per-type hints + Shader/Animator/AnimationClip 类型插件；ACL compressed transform/float tracks 解码 | 其它 ACL 版本/root track 绑定待样本 |
| Honkai: Star Rail | `hoyo.hsr`：串接 ENCR/Mr0k + Oodle/LZ4 + private type names；Texture2D/Sprite/Mesh/Material/Renderer/AnimationClip/Animator/AnimatorController 实测；HSR ACL.SR uniformly-sampled 解码；Shader 803/803 读取/导出（1 个仅元数据） | 1 个 external subshader blob 代码未解码；无完整安装验收 |
| Zenless Zone Zero | `hoyo.zzz`：串接 `mhynewec` + Oodle/LZ4；Texture2D/Mesh/Material/Renderer/AnimationClip/Animator/Avatar/AnimatorController/Shader 样本实测；split transform/scalar ACL（v8 DB 合并 + v100 ZZZV2）；Shader platform 25 console opaque | Sprite/更多 Shader 平台/完整安装待样本 |
| Azure Promilia | `enc.azurepromilia`：多 UnityFS 串接 + 通用 UnityCN（固定 key/Manjuu 签名）+ LZ4HC；stripped 版本声明 `2022.3.62f3` | 见 `04` §7.1；16/16 样本、1339 条目实测 |
| 插件架构 | `IAssetTypePlugin` + 优先级注册表；容器 `IContainerHandler`；Standard 回退 | 动态 DLL/预解析 Asset List 未实现 |
| Select Game | 顶部只读当前游戏名；`Checked/Name/Id` 三列列表，`+` 为临时选中；按 Name/Id 表头排序，Unity Standard 恒置顶 | 见 `02` D-110 |
| Maps / 依赖图 | **未实现** | 见 `08` 路线图 A |

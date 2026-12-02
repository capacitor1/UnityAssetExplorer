# 11 — 能力与边界

> v0.3.0 编写完成，待用户审核后发布。未列出的格式/游戏默认未实现；合成/局部样本不等于
> 完整游戏验收。插件行为见 `04`，字节级格式见 `13`，验证证据见 `10`。

## 容器 / 文件

| 能力 | 状态 | 边界 |
|---|---|---|
| UnityFS v6–v8 | 支持 | LZ4/LZ4HC/LZMA/Zstd（Zstd 理论实现）；blocksInfo 头/尾、串接 |
| UnityFS + 私有前缀 | 支持 | `unity.fsfakeheader`：扫描第一个 `UnityFS` 后按标准 UnityFS 解析；Reverse:1999 实包已验证 |
| GZIP + UnityWebData | 支持 | `unity.standard` 内置：gzip 流式解压到 TempCache；`UnityWebData1.0` 条目懒切片、多块串接；`.resource` 可向父容器解析 |
| UnityCN（通用） | 支持 | `unity.cn` + `storage/cnkeys.json`；key/签名由插件提供（AP 已实测，通用版本变体理论实现） |
| SerializedFile v22/v23 | 支持 | v23 `mhtt` TypeTree；无 TypeTree 用版本化布局 |
| GI Blb3 / 旧版 `blk` | 支持 | Oodle/LZ4HC、私有 prefix、外部资源 |
| Petit Planet `.blk` | 支持 | 加密 unit 串接、自定义 AES/RC4 形变、大端块表（`04` §5.2） |
| GI/ZZZ `mhy0/mhy1`、Endfield VFS | 支持 | 由对应游戏插件显式注册；无游戏判断进入 Core |
| HSR `ENCR` / BH3 加密 UnityFS / GLC `.dab` | 支持 | 见 `04` §6/§7/§12 与 `13` §2.2.2/§2.4/§2.1.2 |
| LZHAM | 未实现 | 不猜 |
| 旧 UnityWeb/UnityRaw bundle | 未实现 | 仅签名识别；无展开能力 |
| ZIP / 其它私有容器 | 未实现 | 不猜、不铺空能力 |

## 资源

| ClassID | 能力 | 边界 |
|---|---|---|
| 49 TextAsset | Export/Raw/Dump、后缀还原 | 原字节 |
| 28 Texture2D | PNG/原始；BC1–7/BC6H、RGBA/RGB/R8/R16/RG/RGB565/4444/Half/Float、DXT1/5 Crunched、ETC1/ETC2/EAC（含 3DS 别名）、ASTC(含 HDR)、PVRTC、ATC、YUY2；`Preserve HDR` 导出 `.hdr` | ETC2_RGBA8Crunched/平台 swizzle 未实现；无真实样本的格式为理论实现 |
| 117 Texture3D | DDS（DX10 `TEXTURE3D` / legacy mask）与 KTX2（`vkFormat` + DFD）全 mip/切片；单切片预览 + 切片进度条/数字定位（快速拖动可翻页对比）；块压缩卷（BC1/3/4/5/7、PVRTC、ETC/EAC、ASTC）解码为 RGBA8 预览/导出 | BC6H、BC4/BC5 SNorm、ASTC HDR 与未知 GraphicsFormat 明确报错；无真实样本的 GraphicsFormat/块格式为理论实现 |
| 213 Sprite | PNG；裁剪/packed/Tight/Atlas | 依赖纹理缺失时该图失败 |
| 83 AudioClip | 原始编码负载按真实容器后缀导出（FSB4/FSB5→`.fsb`、ISOBMFF→`.mp4`、WAV/Ogg/MP3/ADTS/`.bin`）；ISOBMFF（WebGL AAC）预览复用 VideoClip WebView2；WAV 转换支持 PCM8/16/24/32/FLOAT、Vorbis、IMA/GC/F ADPCM、FSB MPEG→MP3；预览/播放 | VAG/HEVAG/XMA/AAC/AT9/XWMA/CELT/OPUS 只保证原始负载导出；AAC 未实现 WAV 转换 |
| 43 Mesh | OBJ；Unity 2.6–6000.3 布局（含 MeshLodInfo、刚性单权重 skin） | 变量骨骼/未支持压缩明确失败 |
| 21 Material | JSON | 未知 Shader 不猜语义 |
| 48 Shader | ShaderLab + DXBC 官方反汇编/GLSL/Metal/SMOL-V；combined player record；LOD-streaming；HSR platform-info/LZ4 dictionary；Petit Planet 2022.3 Zstd 元数据；无 platform 映射的 RayTracing 程序 opaque Base64 | PS5/console 保留为 opaque Base64，不反汇编；HSR external subshader blob 仅元数据 |
| 128 Font | 内嵌 TTF/OTF；自定义位图字体（图集 PNG + 字形 JSON，引用 Material `_MainTex`） | 系统字体引用无字节可导出；图集缺失只写 JSON |
| 329 VideoClip | 原始视频直出 + WebView2 预览 | 不转码；split-alpha 仅保留原始数据 |
| 74 AnimationClip | ANIM YAML；GI ACL/非 ACL；Endfield alternate dense；Endfield ACL compressed transform/float tracks；HSR ACL.SR uniformly-sampled；Petit Planet split transform/scalar ACL；Unity streamed NaN 首帧哨兵跳过并警告 | 其它 ACL 版本明确失败 |
| 95 Animator | GLB；可选 FBX Binary；可选 Clip 绑定；标准 Unity bind pose；Avatar 骨架恢复 | 人形重定向未实现 |
| 1 GameObject | GLB 静态层级/材质 | 非播放语义保留/诊断 |
| 114 MonoBehaviour | JSON（TypeTree/Managed）或 raw `.bytes` | 布局必须精确匹配；可由插件整类型接管 |
| 115 MonoScript | 标准 Managed 程序集重建 C#（`.cs`）或 raw `.bytes`；文本预览 | 仅存类型身份；IL2CPP/保护构建不反编译；结果非原始源码 |
| 114 Live2D | moc3/model3/physics3/cdi3/motion3/exp3/pose3(如有)/PNG；Cubism 3/4/5 布局 | MOC3 版本随游戏；样本 v6 需 Cubism 5.3+；未知布局诊断 |
| 114 Spine | `Spine/<model>/`：JSON/二进制 skel、atlas、PNG | SkeletonDataAsset/AtlasAsset 引用链；GI 内嵌 atlas 已测试；其它内嵌 MB 变体理论实现 |
| 1208 MiHoYoBinData | GI/Petit Planet；Export/Preview/Raw；JSON/raw | 无 XOR；支持类型按当前游戏插件 exporter 计算 |

## 导出 / GUI

| 能力 | 状态 |
|---|---|
| Export / Raw / Dump | 三条独立路径；Raw 不解析依赖 |
| 布局 | ByTypeName / ByContainerPath / BySourceFileName（根输入文件名）/ Flat（无分组） |
| 去重/命名 | 候选路径规划、仅冲突组按序提交、SHA-256/后缀索引、无缓冲有界并行 |
| 导出进度 / ACL 宿主 | 50ms mailbox 采样；独立 Console ACL worker，App 无 worker 代码 |
| Animator 贴图 | 默认外置真实名；可切 Embedded |
| Advanced Export | Cubism L2D（`CubismL2D/<model>/`）与 Spine（`Spine/<model>/`）；同名目录 ` (n)` |
| 资源列表 | 默认只显示支持类型（内置 exporter ∪ 当前游戏插件 exporter）；Options 可显示全部；Export All 排除不支持 |
| Asset List 搜索 | C 字面量 / * 通配符 / R 正则；size/type/path 语法；AND/OR/括号/引号 |
| Asset List 排序/筛选 | 一次性解析查询、缓存字段、键排序；长任务有可取消覆盖进度条 |
| Scene Hierarchy | 分批并行读取 GameObject/Transform/组件；虚拟化树只物化可见行；自绘像素缩进引导线；独立可取消阶段进度浮窗 |
| Preview/Dump | 纹理/文本/字体/音频/视频/Texture3D/Mesh/Animator/MonoScript；3D 基色 RGBA 落 VFS；后台进度/取消 |
| Diagnostics | 时间/严重性/完整异常；详情可复制 |
| 内存回收 | `Auto reclaim` 默认关闭；`Aggressive reclaim` 仅控制自动 Trim；手动 Reclaim 总是彻底模式 |

## 游戏与依赖

| 能力 | 状态 | 边界 |
|---|---|---|
| Unity (CN) | `unity.cn`：标准 UnityFS + 通用 UnityCN；key 由 `storage/cnkeys.json` 选择，Options 可增/改/删 | 无游戏私有资源布局；通用版本变体未用真实样本复测 |
| Unity (FS Fake Header) | `unity.fsfakeheader`：扫描首个 `UnityFS` 后按标准 UnityFS 加载；不解释前缀 | 见 `04` §4.2；最新版 Reverse:1999 实包已验证 |
| Genshin Impact | `hoyo.gi.live`：Blb3/Ooz、旧 `blk`/Mhy、私有 classID/hints、MiHoYoBinData | 见 `04` §5；细节 `13` §2.2/§4/§6/§8/§9/§11 |
| Petit Planet | `hoyo.petitplanet`：私有加密 `.blk` unit、NoTarget 无 editor extension、MHY ACL、Release 版资源字段 | 见 `04` §5.2；10 样本、22,924 条目、0 diagnostics；细节 `13` §2.2.4/§4/§6/§8/§11 |
| Honkai: Star Rail | `hoyo.hsr`：串接 ENCR/Mr0k + Oodle/LZ4 + private type names；Renderer/Shader/Clip/Animator 实测；HSR ACL.SR 解码 | 1 个 external subshader blob 未解码；无完整安装验收 |
| Honkai: Star Rail CBT2 | `hoyo.hsr.cbt2`：复用 ENCR/Mr0k；CBT2 类型布局独立；238 bundle、8,891 条目、0 diagnostics | 无完整安装验收；Shader 为 stock 2019 |
| Honkai Impact 3rd | `hoyo.bh3`：多 UnityFS unit 串接 + XORShift128 加密头 + BH3 Mr0k；2017.4 私有布局；MHY ACL 单请求 worker；v9.2 Shader 哨兵 | 见 `04` §7；833 unit、39,857 条目；253 clip 解析/236 非空解码 |
| Arknights: Endfield | `enc.arknights.endfield`：VFS/VFS AES/LZ4Inv + per-type hints + Shader/Animator/AnimationClip 类型插件；ACL compressed transform/float tracks | 其它 ACL 版本/root track 绑定待样本 |
| Arknights | `enc.arknights`：标准 UnityFS v8 + blocks-info LZ4HC；数据块 4/5 为私有 LZ4；AssetBundle 无 `m_PathFlags` | 见 `04` §9；3 样本、1,591 条目、0 diagnostics |
| Zenless Zone Zero | `hoyo.zzz`：串接 `mhynewec` + Oodle/LZ4；split transform/scalar ACL；Shader platform 25/RayTracing opaque | Sprite/更多 Shader 平台/完整安装待样本 |
| Azure Promilia | `enc.azurepromilia`：多 UnityFS 串接 + UnityCN（固定 key/Manjuu 签名）+ LZ4HC；stripped 版本 `2022.3.62f3` | 见 `04` §11、`13` §2.2.3；16/16 样本、1,339 条目 |
| GuiLongChao | `enc.guilongchao`：`.dab` 串接 UnityFS unit + 私有 12-byte 记录 + 零初始化链接 LZ4 + 块前 20 chunk 旋转；AnimationClip quantized 保留 | 见 `04` §12；15 个 `.dab`、198,764 条目、0 diagnostics |
| Map 独立程序 | `UnityAssetExplorer.Map`：SQLite `.uaemap`；插件/时间/根路径/Incomplete/统计；源/对象 SHA-256；locator；引用/反向引用；离线浏览、源定位、选择性导出、依赖闭包、orphan/duplicate；两 Map DIFF（对象/源/类型/容器，绿/红/黄行）；旧 Map 增量重建 | artifact cache/离线预览已推翻；引用图只覆盖已知类型 |
| i18n | 仓库存 `storage/i18n/*.tsv`；发布/本地测试生成只读 `.ulang`；ASCII key/UTF-16LE value；GUID/显示名/推荐版本；Options 动态 Language 子菜单；缺失 key `i.key`；安全格式化；English（GUID 0）/中文（简体）；LangEditor GUI 编辑 `.ulang`，CLI `compile`/`decompile` | Core 不翻译；切换语言重启生效；`.ulang` 不在产品运行时写入 |
| 插件架构 | `IAssetTypePlugin` + 优先级注册表；容器 `IContainerHandler`；Standard 回退 | 动态 DLL/预解析 Asset List 未实现 |
| Select Game | 顶部只读当前游戏名；`Checked/Name/Id` 三列；`+` 为临时选中；按 Name/Id 排序，Unity Standard 恒置顶 | 见 `02` D-110 |
| Select UnityCN Key | 顶部只读当前 key；`Checked/Name/Key` 三列；点击/双击选择编辑；Add/Edit/Remove 后 OK 原子写回 | 无 key 时 Unity (CN) 拒绝加载并自动打开；settings 存内部 GUID |
| Custom Unity Version | 独立窗口显示当前会话已加载版本；非固定插件可设置/清空，下一次加载生效；不写 settings；切换 Game Plugin 清除 | 固定版本插件只读；会话级，不追溯已加载文件 |

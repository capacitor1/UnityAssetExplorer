# 05 — 内存与 I/O

> 目标：内存与输入大小解耦；磁盘可多用作临时中转；禁止整包 `byte[]`。
> D-047：无 UAE 软件级配额；路由/缓冲/并发只是策略。D-049：短时 16GiB/<60s，长期 ≤4GiB 目标。

## 1. 规则

1. 所有读取走 `IRandomAccessSource`（64-bit、无共享 Position）。
2. 解压/大对象始终落 VFS；只读必要窗口，不整文件数组。托管堆只保留索引/字符串/句柄。
3. 对象懒加载；列表/地图只存轻量索引。
4. 导出流式写；预览按显示尺寸/mip。
5. 按真实输入边界校验；不设人为数量/深度/缓存体积上限。
6. 失败保留诊断；系统容量/格式错误直接报。

## 2. Source 链

```text
FileSource (SafeFileHandle+RandomAccess)
  └─ SourceSlice / transform-on-read
       └─ Container node slice
            └─ object slice / external .resS slice
```

- `SourceSlice` 零拷贝；串接容器只保留累计 offset，不递归拼名称/读链。
- 并发读由 `RandomAccess` 支持；变换 source 必须线程安全；异步用 `Memory<byte>`。

## 3. VFS（D-059/D-062）

```text
<cache>/sessions/<id>/block-000001-lane-000.cache ...
```

- `CreateKey` 返回 logical key；条目始终是 block offset/length + lease 计数，不保留托管
  `byte[]`。只读表、句柄、extent 元数据驻留。没有 RAM/disk 路由阈值。
- 磁盘 rollover 1GiB；单个 block 文件/连续 extent 上限 16 TB。rollover 是 I/O 策略，
  不是 entry 大小上限；总 cache 用 checked 64-bit 累计，`long.MaxValue` 本身就是隐式上限。
- 单个 entry 连续、不拆、不按 rollover 截断；最后 entry/lease 消失才删整块。
- 固定 write lane 池：`CreateWriteLane(index)` + `EnterWriteLane(index)` /
  `EnterWriteLane(lane)`；每 lane 独立 append。
  无 scope 旧 API 仍 lane0；未知长度 writer 只独占所在块，交错另开块。
- 每块单一 writer 主句柄；`ReadStreamCount` 默认 8 lazy 只读句柄（0=主句柄）。
- **读并发评估**：随机读使用 `SafeFileHandle` + `RandomAccess.Read/ReadAsync`（位置化 pread），
  本身线程安全且不需要 seek；因此没有采用 `ReaderWriterLockSlim` 去串行化同块读。多个只读句柄只是
  可调执行策略（减少单一文件对象热点），不是正确性要求。
- 可选 `EnterReadWindow(64KiB, token)`：每 worker range 独占；committed entry identity + logical offset；
  大请求绕过；精确 requested IO 与 tail IO 分开。预读不是资源规模限制。
- 物理 IO/打开/关闭/删除不在全局元数据锁内；失败/取消/键复用/晚 lease 有身份校验。
- 不强制 fsync；无 TTL/跨启动复用；真实磁盘/CLR/OS 错误直接报。
- 命名缓存：`CreateNamedKey` 返回稳定 logical key；`TryOpenSource` 复用已提交 entry；
  `Pin` 让 entry 在最后一个 reader lease 释放后仍保留到 session 结束（AudioClip WAV/peaks
  等可复用预览）。
- 串接单元扫描用 `SequentialWindowSource`（1 MiB 预读窗口，单 owner，只服务元数据扫描）；
  单元解码总长度已知时用 `RoutedCacheStream(expectedLength)` 预留 extent，同一 lane 上的
  并发 writer 不会各开新物理块（D-118）。

## 4. 块解压

- 常规块每次只保留“最大压缩块+最大解压块”缓冲；LZ4 小/中块需整块输出，超过 CLR 数组上限
  的 raw LZ4 块走 history-ring 流式；LZMA/Zstd 可流式。
- 输出长度必须与声明一致；范围/溢出/短读失败；错误带 block/file/offset。
- 块读取按执行策略合并：Endfield VFS 把连续可解码块读入一个 1 MiB 池化窗口（单块超过窗口
  时按声明增长），解码输出按批写入；受保护块先 flush 再按序零填充。合并只减少串行小 I/O，
  不改变块顺序/语义，也不是块数、节点数或字节数上限（D-116）。
- Oodle/ACL 在 Native；Core 只通过接口调用，缺后端明确诊断。
- Zstd：UnityFS 标准块（压缩值 5）走 `ZstdBlockDecoder`，仍属理论实现（无本机样本）；
  Shader 程序段（Petit Planet 2022.3 元数据、Endfield 外部 blob）已有真实样本，支持预设
  字典，空字典走无字典重载。

## 5. SerializedFile/对象

- 打开只建索引；对象 `Slice(offset,size)` 按需读。
- 小对象可读入池化缓冲；大对象用 `SourceCursor` 分块/窗口。
- TypeTree 在同一 session 内按内容去重（`TypeTreeCache`），不按文件保留重复节点/字符串。
- 名字快速路径只读 `m_Name`；失败不 hydrate 全对象。
- TypeTree/MonoBehaviour JSON 流式；布局必须精确消耗对象字节，否则 raw `.bytes`。
- `.resS`/`.resource` 只存 source+offset+size；导出/解码按需读，不整段缓存。
- Mesh/Sprite 顶点/索引 source slice + 固定窗口；OBJ 流式写，不带 skin/morph 大数据。
- 模型中间数据（GLB buffer、材质/贴图/Clip 中间结果）一律写 VFS extent，不按大小留在托管堆；
  3D 预览的基色 RGBA 也写 VFS extent，场景释放时释放 lease。
- 外置 Animator 贴图：每模型 `<Name>/textures/<真实名>.png`，不按内容哈希命名；
  同名不同内容走 `ExportFileWriter` ` (n)`；失败/取消不提交引用缺失的 GLB。
- `TempCache.CreateFile`：仅给必须接收真实路径的播放器（MP4/FBX 预览输入、Video/FBX 导出）
  创建同 session 独立物理文件；AudioClip 的 WAV/peaks 走 pinned VFS（见 §6）；不改变
  logical key/extent/lease，不移动到另一个缓存目录；Dispose 即删除。

## 6. 导出/预览 I/O

- 临时文件 + 64 KiB 流式 SHA-256 + 冲突组内确定性提交；大文件不先拼 `byte[]`。
- 候选文件名/附属目录先规划，独立路径不等全批次序号；任务顺序连续派发，每 worker 绑定
  一个 VFS write lane。writer 当次保存文件指纹、哈希索引和后缀游标，不反复重读前序重名
  输出；匹配路径变化时失效，原子 move 仍不覆盖。缓存不跨 writer/批次，不是资源配额。
- PNG 固定 IDAT 缓冲/分块；不整图+整 PNG 双份。
- Preview 文本 UTF-16 + 64-bit 行索引；图片按窗口/mip；二进制只格式化可见区。
- 音频 WAV、视频 MP4、音频 ISOBMFF 和 FBX 输出/预览使用真实文件；媒体临时文件走
  `TempCache.CreateFile`，不复制到独立缓存树。AudioClip 的 FSB 预览例外：WAV/peaks 写入
  pinned VFS extent，仅在 `WriteWav` 需要可 seek 头部回填时使用 session media 目录临时文件，
  完成后删除；播放用 `WaveFileReader(SourceReadStream)`。VideoClip 与 ISOBMFF 音频保留真实
  文件（WebView2 只接受真实路径），Dispose 即删除。
- 预览/导出共享 session cache/Atlas/程序集准备；切换选择取消旧任务。
- ACL client 使用独立 Console 单请求进程；每 decoder 的只读 DLL lease 避免重复 parent
  identity 检查及运行中替换，Dispose 释放。解码结果 cache/worker 内存仍由单请求 owner 回收。

## 7. 验收目标

- 打开大 bundle：托管堆只随索引/名称/TypeTree 唯一内容增长，不随解压总量增长；
  解压数据全部在 VFS 磁盘 extent。长期物理内存目标 ≤4 GiB。
- 大批量导出：峰值与并发数相关，不随总资源量线性增长；模型/Shader/ACL 中间结果落盘。
- 磁盘硬边界：单文件/连续 extent ≤16 TB；总 cache 使用 checked 64-bit 累计
  （`long.MaxValue` 隐式上限，不另设 16 EB 检查）。

## 8. 内存回收（不是配额）

- 自动回收由 `Options → Auto reclaim` 控制，默认关闭。关闭时 Reset/加载/Scene Hierarchy/
  大批导出均不自动回收；开启后各完成点调度一次。
- 普通模式：只执行 managed GC（两遍 + finalizer 等待），不调用系统 DLL。
- 激进模式：`Options → Aggressive reclaim` 勾选后，自动回收额外通过 Native
  `ProcessMemory.TrimWorkingSet` 请求 Windows 修剪 working set；手动 `Reclaim memory`
  始终执行彻底模式（GC + TrimWorkingSet），不取决于该勾选。
- 回收只释放临时对象/未用页；不改变 cache 生命周期、不拒绝资源、不设阈值/上限。

# 09 — 代码风格

> .NET 10 / C# 最新稳定语法。风格服务于正确性、可读性和可预测分配。

## 1. 语言

- `Nullable`、`ImplicitUsings` 开启；file-scoped namespace；优先 `sealed`。
- Core 不依赖 WinForms/WPF/System.Drawing；不用 `dynamic`；热路径禁止反射。
- 一个文件一个主要 public 类型；文件名=类型名；namespace 与目录一致。
- public API 写 XML 文档（契约/所有权/边界）。

## 2. 命名与结构

- 类型/方法/属性 PascalCase；参数/局部 camelCase；私有字段 `_camelCase`。
- 异步方法 `Async` 后缀；布尔 `Is/Has/Can/Should`；单位写进名字。
- 领域通用缩写可用：`PPtr`、`CAB`、`LOD`。
- 数据载体用 `record`/`readonly struct`；热路径避免 class 分配。
- 不用 `#region`；文件过大按职责拆分。

## 3. Span / 内存

- 同步解析用 `Span<byte>`/`ReadOnlySpan<byte>`；异步用 `Memory<byte>`。
- 不跨 `await` 持有 Span；`stackalloc` 仅限小且非累积场景。
- 大缓冲不还给 `ArrayPool.Shared`（>1 MiB 专用分配/池）。
- 字节序用 `BinaryPrimitives`；批量小读取，避免每字段系统调用。

## 4. 异步/取消

- I/O 与长任务接受 `CancellationToken`（末尾参数）。
- Core 使用 `ConfigureAwait(false)`；UI 层按需。
- 禁止 `.Result`/`.Wait()`/`GetAwaiter().GetResult()`；`async void` 仅事件处理器且必须捕获异常。
- 长循环定期检查取消；取消抛 `OperationCanceledException`，由 session 清理。

## 5. 异常与诊断

- 参数/编程错误、根文件打开失败、取消用异常。
- 格式不支持、字段异常、对象失败、资源缺失、系统/格式边界用诊断。
- 不用异常做正常分支；不吞异常；消息包含文件/offset/对象（适用时）。
- 不设自定义错误码；诊断保留时间/严重性/消息/完整 `Exception`。

## 6. 状态与生命周期

- 无全局可变静态状态；会话状态由 `AssetSession` 持有。
- 所有 `IDisposable` 明确所有权：slice/view 不拥有父；session 拥有 root source；
  cache 拥有临时文件。
- 不在 finalizer 做复杂清理；优先 `SafeHandle`/`Dispose`。
- 不在 UI 线程持有 session 锁或执行解析/导出。

## 7. 性能习惯

- 热路径禁止 LINQ/`Split`/`Regex`/闭包/装箱；预分配集合容量。
- 解析器按字段读取，不先构造完整树。
- 优化前写基准；优化后保留对照数据；不为微优化牺牲正确性。
- 注释解释为什么/约束/坑，引用格式来源；TODO 带条件。

## 8. Options / UI 文案

- 选项页固定显示的名称必须精简（必要时缩写）；完整解释放 `ToolTip`，鼠标悬停显示。
- ToolTip 文本必须用显式换行做语义切分（摘要一行、空行、普通文本逐行），只有下拉菜单/
  多选列表才用 `-` 列表；不要依赖自动分词换行。
- 不要把长段说明直接写进页面，避免“文字多、选项少、页面冗长”。
- 勾选框、短按钮、短下拉菜单等紧凑控件一行并排两个；输入框与右侧按钮必须等高。
- 新增/修改选项必须同时提供短名称和 tooltip；旧选项也按此规则整理。

## 8.1 i18n

- App/Map 的用户可见文本一律 `AppI18n.T("key", ...)` / `MapI18n.T("key", ...)`；代码中只出现
  ASCII 索引 key，不写自然语言句子。Core 不翻译。
- key 用点分小写索引（`app.status.ready`、`map.diff.added`）；公共词放 `common.*`。
- 文本变化必须在同一次改动同步共用 `storage/i18n` 的英文/中文 `.tsv` 源（发布/本地测试再
  由 `tools/build-i18n.ps1` 生成 `.ulang`）；不准用 `i.xxx` 作为新功能的默认显示。
- 专有名词（`TypeTree`、`UnityCN`、`glTF/GLB`、`ID`、`PathID` 等）保留原名称；只翻译说明、
  菜单和用户阅读文本。
- 参数占位用 `{0}`；不要在翻译文本里写 C# 插值或拼接代码。
- 新增 key 后运行 `tools/check-i18n.ps1`，要求每个 `.tsv` 与代码 key 完全一致。

## 9. 分析器与评审红线

- `EnableNETAnalyzers=true`，新代码 0 warning；不用 `#pragma`/`SuppressMessage` 掩盖问题。
- 红线：新增 `DllImport` 不在 Native；核心出现游戏判断；整包 `byte[]`/大数组复制；
  共享可变 Position/静态密钥；UI 线程解析/导出；没有取消/诊断的循环；
  用软件配额拒绝/截短/拆分资源。

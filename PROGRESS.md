# 进度存档 / 下次从这里接着 debug

> 存档时间：2026-12-27 · 仓库：`tongriyaotxt/bash-explorer`（private，main）
> 代码全在 `D:\项目\闲扯\explorer-bash`。最近一轮动 `xs/xg.cs` + 文档
> （`xs/XG.md`、`README.md`、本文件）；`main` 与 `origin/main` 同步。

---

## 2026-12-27 这轮：hist 关键词匹配 + 撤销/重做 + help 帮助窗

**需求**：① `hist` 界面里也能用主列表那套关键词匹配找东西；② `Ctrl+Z` 等快捷键用不了
（含 `Ctrl+Shift+Z`）；③ 怎么从图标视图变回列表；④ `help` 显示看不全、写得不好；
⑤ 有的弹窗触控板两指上下划没反应；⑥ `hist` 的 `-t`（按最近）；⑦ hist 列表上下滑动仍不好使；
⑧ 没按 `Ctrl+L` 时列表直接打中文，输入法候选窗不在输入行附近；⑨ 主界面输入法仍不对（hist 已好）。

**做法**（`xs/xg.cs`）：

1. **关键词匹配共用**：`Xg.KeywordMatch(text, query)` —— 不区分大小写、子串命中；空格 / 制表符分隔多个
   关键词时要求全部命中（顺序随意）。主列表 `ApplyTypeAhead`（search）和 `History.Snapshot` 都改走它；
   `hist 关键词…` 把多个参数用空格拼成一个查询再匹配。
2. **hist 查询窗**：`HistList : ListBox` 截 `WM_CHAR`，焦点在列表里直接打字也往查询框追加关键词
   （不再走 ListBox 原生整条路径前缀查找）；`Backspace` 删一个字符；`Esc` 有查询先清空、空了才关；
   `↑` 在第一行回查询框、`Ctrl+F` 聚焦查询框；底部提示写明玩法。
3. **撤销 / 重做（统一动作历史）**：`UndoOp` 栈（上限 100）+ `ProcessCmdKey` 接 `Ctrl+Z` / `Ctrl+Shift+Z` / `Ctrl+Y`
   （命令行有字时 `Ctrl+Z` 留给 TextBox 撤销文字）；空白处右键菜单顶部加「撤销 / 重做」。
   第一版只撤文件操作，用户澄清要「撤销上一步动作（比如从这个目录进到另一个）」后改成统一动作历史：
   `UiState` 快照（目录 + 后退/前进列表 + 视图/排序/图标大小/ta 模式 + 选中项）→ `PushUiUndo` / `ApplyUiState`；
   导航（`LoadFolder` / `GoBack` / `GoForward` / `Roots`）、视图（`ToggleView` / `ic` / `ls` / `SetIconSize` / `ta`）、
   排序（`ColumnClick` / `SortCmd`）、选择（`sel` / `cat` / 全选）都进同一个栈；撤销/重做导航时 `suppressTouch`
   不刷历史次数。文件操作仍用闭包：重命名（`RenameTo`）、新建（`NewItem` / `mkdir` / `touch` 新建时）、
   粘贴（`PastePaths` 记 pairs；`PasteInto` / 无覆盖的 `cp` / `mv`）、移到回收站（`DeleteItems` 记原路径）。
   撤销回收站删除用 Shell 回收站（Namespace 10）项的 `System.Recycle.DeletedFrom` + 名字匹配，
   按本地化动词名找「还原 / Restore…」后 `DoIt()`；撤销复制把副本送回收站；撤销移动挪回原处。
   永久删除（`rm` / `Shift+Delete`）不登记，覆盖式 `cp` 也不登记（无法恢复原内容）。
   初始定位和 `Populate` 刷新不算动作；纯鼠标/方向键挪选中、输入搜索不单独入栈。
4. **从图标回列表**：本来就能——`F4` / 工具条视图按钮 / 命令行 `ls`；自检补了一条 F4 真走
   `LvKeyDown` 从图标视图回到明细（`view ok`），帮助和文档里也写清楚。
5. **help**：状态栏的那一长行换成 `HelpForm`（深色、可滚动 RichTextBox、按用途分组 + 快捷键 + 说明），
   `help` / `?` 弹窗显示，`Esc` 关闭；`HelpForm.Lines` 一处维护全部文案。
6. **弹窗的触控板 / 滚轮**：`WM_MOUSEWHEEL` 只发给焦点窗口，`hist` 查询窗焦点在查询框时悬停列表收不到滚轮。
   新增 `WheelForwarder : IMessageFilter` + `Xg.HookWheelForward(form, target)`：弹窗 `Shown` 时挂上，
   按鼠标屏幕坐标把 `WM_MOUSEWHEEL` / `WM_MOUSEHWHEEL` 转发给列表 / 帮助正文，`FormClosed` / `Disposed` 时移除；
   `HistForm` → `list`、`HelpForm` → `box` 都已接上（目标自己收到时放行，避免重复滚）。
   用户复测「hist 上下滑动还是不好使」后查明：主窗口 `Frm.PreFilterMessage` 是全局的，模态弹窗开着时
   仍会把滚轮转给背后的主列表（指针恰好在重叠区域）；加了 `if (!Enabled || Form.ActiveForm != this) return false;`，
   `WheelForwarder` 再按 `Cursor.Position` 兜底（lParam 不带真实坐标的合成滚轮消息）。
7. **中文输入法候选窗定位**：没按 `Ctrl+L`、焦点在列表上直接打中文时，输入法不知道"输入线"在哪、候选窗乱弹。
   `IconList.WndProc` / `HistList.WndProc` 截 `WM_IME_STARTCOMPOSITION` / `WM_IME_COMPOSITION` 调
   `ImePosition` 回调 → `Xg.SetImeWindowPos`（IMM32 `ImmSetCompositionWindow` CFS_POINT +
   `ImmSetCandidateWindow` CFS_CANDIDATEPOS）。主窗口锚到顶部命令行 `⌕` / 左下角药丸（`PositionImeAtQuery`），
   `hist` 列表锚到顶部查询框（`PositionImeAtFilter`）；`ApplyTypeAhead` 每次更新查询也重新定位。
   用户反馈 hist 好了（hist 默认焦点在真实 TextBox）但主界面不行：ListView 的 base 会重置 IME 位置，
   改为 `base.WndProc` 前后各定一次；微软拼音这类 IME 还按系统 caret（`GetCaretPos`）定位候选窗，
   列表没有 caret → 组合期间临时 `CreateCaret`/`SetCaretPos` 到查询行（`ShowImeCaretAtQuery`），
   `WM_IME_ENDCOMPOSITION`/`WM_KILLFOCUS`/关窗销毁（`Xg.DestroyImeCaret`）；锚点 x 跟到已输入前缀末尾。
   用户截图复测主界面仍未好：加 `XG_IME_LOG` 排查确认 WM_IME_* 都到了、`CreateCaret`/`SetCaretPos`/`ShowCaret`
   全 True、`GetCaretPos` 也读到 `(53,-27)`，但候选窗仍掉在屏幕左上角；把 caret 的 y 夹到 0
   （列表顶边、紧贴查询行下方）后，用真实微软拼音输入 ni 复测，候选窗出现在列表顶边、对齐查询行起点。
   另补 `WM_IME_REQUEST` 处理（`IMR_QUERYCHARPOSITION` / `IMR_COMPOSITIONWINDOW` / `IMR_CANDIDATEWINDOW`
   → `Xg.FillImeRequest`）。
   用户再发截图要"原生输入框那种效果"：锚点 x 从查询文字开头改到命令行左内边距（`pnlCmd` 左 padding），
   caret 高度 1px、候选偏移 0 → 候选窗紧贴查询行下方、盖住列表表头；同时新增组合串预览
   `Xg.GetImeComposition`（`ImmGetCompositionStringW(GCS_COMPSTR)`）+ `ShowImeComposition`：
   正在拼的拼音实时显示在查询行（`taBuf + comp`，只预览不参与过滤），组合结束/失焦恢复已提交查询显示。
8. **hist 排序**：`hist -t`（按最近）/ `-c`（按次数）/ 默认 frecency 本来就有，本轮补上查询窗里直接
   `Ctrl+T` 切换 按常用 → 按最近 → 按次数（`HistForm.CycleSort`），底部提示把当前排序放到最左边、别被截断；
   用户问"到底按最近还是次数"后，底栏直接写清公式（`SortDesc`：`按常用 = 次数÷(1+天数/14)`）并进帮助。

**验证**：

- `build.ps1 -Test` 全绿：无 `FAIL` / `EXCEPTION`，Defender 干净，wt 起点断言照旧。
- 新增自检：`hist kw ok`（多关键词 AND）、`hist form ok`（真 `WM_CHAR` 进 HistList → 追加 / Backspace / Esc 清空）、
  `help ok`（可滚动帮助窗文本完整、含 Ctrl+Z / F4）、`wheel ok`（焦点不在列表上，转发后 `TopIndex` 0→3）、
  `ime ok`（`WM_IME_STARTCOMPOSITION` 走到 `IconList.WndProc` 回调）、`hist form ok` 增加 `imePos` /
  `sort`（默认按常用、`Ctrl+T` → 按最近、`HistForm("time")` 初始按最近、→ 按次数）、
  `view ok`（F4 icon→details）、
  `undo ok` ×7（重命名 / **导航** / **视图+排序** / 新建 + Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z / 粘贴复制 / 粘贴移动 / 回收站还原）。
- 构建期间用户有 xg 窗口在跑：先把旧 exe 改名（`xg.exe.old-…` / `xg.exe.prev`）腾出路径再换新，
  没关用户的窗口；`xg.exe.prev` 里是 12/25 的产物，`xg.exe.old-20261227-0303` 是当轮撤销版的产物。

**提交**：`b3429e8`（hist 关键词 / 撤销 / help）、`f81a2c4`（统一动作历史）、`2e08c7c`（弹窗滚轮转发）、
`74d9306`（IME 候选窗 / 模态滚轮 / hist 排序）、`ca5302d`（主界面 IME caret）、
`03ba84a`（caret 夹进列表，候选窗跟随）、`4a303ce`（原生样式候选窗 + 拼音预览）、
`docs(hist): spell out sort formula in dialog hint and help`（本轮）

---

## 一句话现状

四个工具都能跑；`xg` 前面几轮把「待打磨」里最挡手的几件事补完了：**排序 / 右键菜单 / 工具条 /
面包屑 / 图标视图真缩略图 / 预览内存释放 / Shift+Delete**，并且有了不依赖鼠标的 `--selftest`。
命令行里现在还能"从这里开出去"：`wt` 开 Windows Terminal、`ex` 开资源管理器（含 `-s` 直接定位）。

| 工具 | 形态 | 状态 | 入口 |
|---|---|---|---|
| **xf** | 终端 | ✅ 可用 | `xf` / `xf sh "…@*"` |
| **xc** | 驱动真 Explorer | ✅ 可用 | `xc`（锁定一个窗口） |
| **xs** | 终端 TUI | ✅ 可用 | `xs` / `xsw`（WT 里） |
| **xg** | WinForms 图形界面 | ✅ 可用 | `xg` / `xg --run "ic;sort size"` |

---

## 2026-12-25 这轮：右键菜单补全（复制/剪切/粘贴、新建、打开方式、空白处菜单）

**需求**：继续 xg 的 debug —— 使用中发现右键功能不全。

**做法**（`xs/xg.cs`）：

1. 拆成两个菜单：`menu`（选中项）+ `bgMenu`（空白处 / 当前文件夹）。右键点空白先清空选区；
   点未选中的项先切换成它，点已在选区里的项保留整个多选。菜单选择放在 `LvMouseDown`
   （WM_CONTEXTMENU 之前），键盘 Apps 键走 `ShowContextForSelection()`。
2. 选中项菜单补齐：`打开方式…`（Shell `openas`）、`在资源管理器中打开`（文件夹项）、
   `复制` `Ctrl+C` / `剪切` `Ctrl+X` / `粘贴到此处`（单选文件夹）、`复制名称`、
   `创建快捷方式`（`WScript.Shell` 写 `.lnk`）；`用系统程序打开` 改成只在有文件时启用；
   `在资源管理器中显示` 支持多选（同一父目录，`/select,"a","b"`，`LaunchExplorer` 改成 `string[]`）。
3. 空白处菜单：`刷新` `F5`、`粘贴` `Ctrl+V`、`新建文件夹`、`新建文本文档`、`全选` `Ctrl+A`、
   `在此处打开终端`、`在资源管理器中打开`、`属性`（当前文件夹，虚拟命名空间走 `Self.InvokeVerb`）。
4. 剪贴板走 **shell 剪贴板**：`CF_HDROP` + `Preferred DropEffect`（1 复制 / 2 剪切），
   和资源管理器互通。`PastePaths`（静态核心）负责：同名冲突出 `name - 副本` / `name - 副本 (2)`、
   剪切遇同名报错保留源、禁止粘到自己里面、原地复制出副本、跨盘 `MovePath` 退回"复制 + 删源"、
   `NormDir` 保留盘根 `D:\`（否则 `Path.Combine("D:", name)` 会变成相对路径）。
   `NewItem` 用 `UniqueNewName` 去重（`新建文件夹 (2)`），`SelectPaths` 建完选中新项。
5. 自检新增 `ctx ok` 8 条：两个菜单的启用状态、复制、复制冲突出副本、同目录复制出副本、
   剪切冲突保源、剪切目录、新建名字去重（`build.ps1 -Test` 的 `FAIL` 门槛继续生效）。

**验证**：

- `build.ps1 -Test` 全绿（`ctx ok` ×8、Defender 干净、无 `EXCEPTION`/`FAIL`）。
- 反射加载编译后的 `xg.cs`（窗口 `Opacity=0`，不在用户桌面上弹窗）跑真实代码路径：
  `CopySelected(false/true)` 写进剪贴板的 `CF_HDROP` 与 `Preferred DropEffect` 分别为 1 / 2；
  `PasteInto` 产出 `alpha - 副本.txt`；剪切粘贴到 `sub` 后源消失、剪贴板清空；
  `NewItem` 建出文件夹与 `新建文本文档.txt`；`LvKeyDown` 的 `Ctrl+C`/`Ctrl+V` 走通；
  `CreateShortcut` 产出 `sub - 快捷方式.lnk`；`LvMouseDown` 右击项 / 空白分别挂上 `menu` / `bgMenu`、
  空白清选区、点未选中项切换选区。
- 未做：当时桌面上有用户通话，没有在可见桌面上弹菜单 / 资源管理器窗口做肉眼验收；
  多选 `/select,"a","b"` 依赖 Explorer 支持多路径 `/select,`，未单独打窗口验证（待核实）。

**提交**：`fix(xg): complete the right-click menu (copy/cut/paste, new, open with, background menu)`（本轮）

---

## 2026-12-21 这轮：在 wt 里裸敲 `xg` 打开终端当前目录

**需求**：在 Windows Terminal（wt）里 `cd` 到某个目录，敲 `xg` 要进那个目录；`wt`（xg 里开终端那条命令 /
Windows Terminal 本身）照常能用，别受影响。

**做法**（`xs/xg.cs`、`build.ps1`、两个 `xg.cmd` 的注释）：

1. `Xg.PickStart(given, inWt, cwd)`：显式位置参数（`xg PATH` / `xg .` / `--here`）永远优先；
   没给 + 在 wt 里 → cwd；没给 + 别处 → 此电脑（`::{20D04FE0-…}`）。
2. `Main` 判 `inWt = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WT_SESSION"))`——
   wt 给每个标签页里的进程注入 `WT_SESSION`，`xg.cmd` 的 `start "" xg.exe` 继承工作目录和环境变量，
   **启动器一行逻辑没改**；`wt` 命令（`OpenWt` / `LaunchTerminal`）、WT settings.json、PATH 都没动。
3. 自检新增：`start ok/FAIL` 5 条（显式参数优先 ×2 / wt 无参 → 终端目录 / 别处无参 → 此电脑 /
   wt 但 cwd 不存在 → 此电脑）；`wt` 干跑段（`XG_WT_DRY`）：`wt` / `wt .` / `wt ..` / `wt dir` /
   `wt file` / `wt dir bash` / 不存在的目标，盯住 `wt` 命令拼出来的命令行不变。
4. `build.ps1 -Test` 加一道门：设 `WT_SESSION`、**不带位置参数**跑 `xg --selftest`，断言结果第一行
   `path=$root`（起点真的落在 wt 的当前目录），再查 FAIL / EXCEPTION / 崩溃日志。

**验证**：

- `build.ps1 -Test` 全绿：无 `FAIL` / `EXCEPTION`、崩溃日志没生成、Defender 干净；自检里 5 条 `start ok`、
  7 行 `wt ...` 干跑输出（`-d "<目录>"` 拼法与之前一致），以及 `xg wt start: path=D:\项目\闲扯\explorer-bash`。
- 走**已装的** `%LOCALAPPDATA%\Microsoft\WindowsApps\xg.cmd` 真启动、看窗口标题（`XG_HISTORY` 指到临时文件）：
  wt 环境（带 `WT_SESSION`）+ 无参 → `explorer-bash — xg`；无 `WT_SESSION` + 无参 → `此电脑 — xg`；
  wt 环境 + 显式路径 → `闲扯 — xg`；wt 环境 + cwd 在临时目录 → 那个目录；wt 环境 + `xg .` → 当前目录。
  入口 43–128 ms 就返回（`start` 脱离），调用方 `WT_SESSION` 不变、shell 继续可用。
- 回滚：`xg.exe.prev` 是上一轮产物；本轮只动源码 / 启动器注释 / build.ps1 / 文档。

**提交**：`feat(xg): start in the terminal's directory when launched from Windows Terminal`（本轮）

---

## 2026-11-19 这轮：初始界面落在「此电脑」

**需求**：打开 xg 先看到盘符，能直接选盘；不要每次都从 C 盘退一层。

**做法**（`xs/xg.cs`、`xs/xg.cmd`、已装的 `%LOCALAPPDATA%\Microsoft\WindowsApps\xg.cmd`）：

1. `Xg.ThisPC = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"`（Shell 的 Drives 文件夹）；`Main` 没有位置参数就用它 —— 打开即「此电脑」。
2. 「就在这儿开」留了两条路：`xg .`（`LoadFolder` 把 `.` 换成 `Environment.CurrentDirectory`）和 `xg --here`；`LoadFolder("")` 也从「用户目录」改成「此电脑」，和启动默认一致。
3. 启动器不再硬塞 `%CD%`：`xg` 裸敲 = 此电脑，`xg .` = 当前目录，`xg PATH` = 指定位置。**两个 xg.cmd 都只写 ASCII**（cmd 按调用方代码页解析 .cmd，中文注释会被拆成命令，实测 `ser`/`在` 报错）。
4. 面包屑对虚拟命名空间只画名字（「此电脑」），GUID 收进 tooltip —— 初始界面第一眼不该是一串 `::{20D04FE0-…}`。
5. `GoUp` 到此电脑就停（`已经是最上层：此电脑`），不再原地重载一遍。
6. `Open` 补一条：`IsFolder=false` 但 `Path` 是目录的项（云盘客户端）直接进，不交给 `Process.Start` 去弹资源管理器。

**自检**：新增一行 `thispc ok: name=此电脑 rows=6 drives=6 crumb='此电脑'`（`cd ::{20D04FE0-…}` 之后数盘符），`build.ps1 -Test` 全绿，Defender 干净。

**验证**：`cd /d C:\` 之后裸敲 `xg`，标题就是 `此电脑 — xg`，列表 F:/C:/D:/E: + 两个云盘（`_shot\xg-thispc.png`）。回滚：`xg.exe.prev` 是这一轮之前的产物。

---

## 2026-11-16 这轮：直接输入（Nautilus type-ahead / search）

**需求**：学 Nautilus 的「直接输入选中文件」，并看看它还有什么值得搬。

**做法**（`xs/xg.cs`）：

1. `IconList.WndProc` 截 `WM_CHAR`：原生 ListView 自己会做前缀查找，`KeyPress` 不触发；截住后 type-ahead 独占输入。
2. 两条路，`ta search|select` 切换，默认 `search`（对齐 Nautilus 上游）：
   - `search`：`allItems` 全量 + `items` 过滤（名字包含查询），列表只剩命中，第一个选中，`Esc` 恢复；
   - `select`：前缀匹配、只选中不过滤、1 秒清空（社区 type-ahead 补丁）。
3. 查询显示在顶部命令行（`⌕`），命令行有内容时退回左下角药丸；`Ctrl+L` 全窗口可用、进入命令行会退出搜索并恢复列表；`Esc` / `Ctrl+F` 回列表继续输入；空命令行用 `EM_SETCUEBANNER` 显示灰字提示。
4. 打开窗口默认焦点改到列表（原来在命令行，打字会得到 `未知命令`）。
5. 空格不参与查询（Nautilus `query_editor_handle_event` 的 keynav 规则）；`Backspace` 有前缀删字符，没前缀才后退。
6. `SendMessage` 加 `CharSet.Unicode`：A 版会把中文 `WM_CHAR` 按 ANSI 丢掉（自检抓到）。

**自检**（`build.ps1 -Test`，`FAIL` 也会让构建失败）：

- `a → al → alp → alpi`、Backspace、中文、1 秒超时、`ta select/search` 条数差异、`Ctrl+L`/`Esc`、换目录清前缀；
- `WM_CHAR` 直投 ListView，验消息真的走到 `IconList.WndProc`；
- 截图：`_shot/xg-typeahead-search.png`（search 过滤）、`_shot/xg-typeahead.png`（select + 镜像/药丸）。

**坑**：

- ListView 吞 `WM_CHAR`，`KeyPress` 根本不触发；
- `SendMessage` 默认 A 版，中文 `WM_CHAR` 丢失；
- `Shown` 里 `txtCmd.Focus()` 是「不像 Nautilus」的根因，改成 `FocusList()`。

**下一步**：Nautilus 借鉴清单见 `xs/NAUTILUS.md`（P0 批量重命名 / Select Matching / Copy to / 隐藏文件；P1 操作队列 / 标签页 / 压缩 / 空格预览）。

---
## 2026-10-26 这轮：`ex` 命令（`wt` 的镜像，开资源管理器）

**需求**：给 xg 加一个类似 `wt` 的命令，但开出来的是资源管理器；测试通过后 push。

**做法**（`xs/xg.cs`，+116 行）：

1. `OpenExplorerAt(a1, select)`：目标解析照抄 `OpenWt`——无参=当前目录、目录=进去、
   文件=所在目录、显示名=先查 `FindItem`，找不到报「没有这个目录: …」。
2. `LaunchExplorer(dir, select)`：无 `-s` 拼 `explorer.exe "<目录>"`；有 `-s` 拼
   `/select,"<路径>"`；`WorkingDirectory` 一起设好；虚拟命名空间报「当前不是文件系统位置」。
3. 右键「在资源管理器中显示」里那段裸 `Process.Start("/select,"…)` 合并进 `LaunchExplorer`
   ——和 `wt` / `LaunchTerminal` 一个套路，改一处两边都变。
4. `XG_EX_DRY=1` 干跑：只把拼好的命令行追加到 `%TEMP%\xg-ex.txt`，自检不弹窗口。
5. 分发 `case "ex"/"explorer"/"exp"`；`-s` 复用既有 `flags` 集合（`flags.Contains('s')`）、
   不占参数位（`ex -s 文件` 里 `-s` 被吃掉后 `args[0]` 才是文件）；`CmdNames` 加 `ex`/`explorer`；
   `help` 文本同步。

**验证**：

- `build.ps1 -Test` 全绿：无 `EXCEPTION`、无崩溃日志；自检新增 6 行——`ex` / `ex dir` / `ex file` /
  `ex -s file` / `ex bogus`（顺带断言"报错时不写 dry 日志"）/ `compl 'ex'`。
- 真启动（不只干跑）：`xg --run "ex <临时目录>"` → `Shell.Application` 查到窗口落在该目录；
  `xg --run "ex -s target.txt"` → 该窗口 `SelectedItems=[target.txt]`；与原生
  `explorer.exe /select,` 对照一致。测完 `Quit()` 关窗 + 删临时目录，无残留窗口/进程。

**提交**：`06d05cc feat(xg): ex command - open Explorer at the current directory`（已 push）

---

## xg 功能清单（2026-10-21 那轮为主，后续增补在条目里标日期）

- **列头排序**：点列头排序，再点反向；表头 `▲ / ▼`；目录恒在前，同组内反向。
  命令行 `sort name|date|type|size [asc|desc]`。排序不再重新枚举目录（只重排内存里的 items）。
- **右键菜单**（深色，2026-12-25 补全）：选中项：打开 / 打开方式…（`openas`）/ 用系统程序打开 /
  在资源管理器中打开（文件夹）/ 在资源管理器中显示（`/select`，多选同父目录一起，与 `ex -s` 共用
  `LaunchExplorer`）/ 在此处打开终端（`wt -d`，回退 `cmd`）/ 复制 / 剪切 / 粘贴到此处 /
  复制路径 / 复制名称 / 创建快捷方式 / 重命名 / 移到回收站 / 永久删除 / 属性
  （`ShellExecuteEx` + `SEE_MASK_INVOKEIDLIST`）。空白处：刷新 / 粘贴 / 新建文件夹 / 新建文本文档 /
  全选 / 在此处打开终端 / 在资源管理器中打开 / 属性。复制/剪切走 shell 剪贴板
  （`CF_HDROP` + `Preferred DropEffect`），重名出"副本"，剪切冲突保源。
- **工具条**：`← → ↑ ⟳` + 视图按钮（文字跟随当前视图）。
- **面包屑**：路径按 `\` 拆成可点段；`::` / `shell:` 虚拟位置整体显示。
- **图标视图真缩略图**：默认 96 逻辑像素（150% → 144px），档位见下；`IShellItemImageFactory` →
  失败回退 `SHGetFileInfo(SHGFI_ICON)`；`LVM_SETICONSPACING` 调格距。
- **内存**：预览 `Image` 换选中项时 Dispose；图标位图由 `List<Image>` 统一持有、重建时释放。
- **Shift+Delete** 永久删除（二次确认）；`Alt+Enter` 属性。
- **自检**：`xg --selftest <目录>` 跑一遍视图/排序/面包屑/菜单/预览/roots，写
  `%TEMP%\xg-selftest.txt` 后自己关窗；`build.ps1 -Test` 已接入。
- **崩溃日志**：`Application.ThreadException` + `AppDomain.UnhandledException` → `%TEMP%\xg-crash.log`。
- **Tab 补全重做**（向 cmd / PowerShell 对齐）：命令名 / 路径 / 子目录 / `..\` / 绝对路径；
  唯一匹配补尾随（命令空格、目录 `\`），多候选 Tab 循环、`Shift+Tab` 反向，状态栏显示
  `补全 2/5 [b.txt]`；带空格的名字自动加引号。`CmdBox.IsInputKey` 让 Tab 不再被当成
  对话框导航键（原来 Tab 会先把焦点切到列表）。
- **图标尺寸四档**：48 / 96 / 144 / 256 逻辑像素；`Ctrl+滚轮`（`IconList.OnMouseWheel`）、
  工具条尺寸按钮、`icon 144` / `big` 命令都能切；256px 时缩略图数量降到 120 张防爆内存。
- **相片预览放大**：右栏图片吃满整栏高度（`PreviewBoxHeight`），拖分隔条后按新尺寸重新取图，
  上限 1024px。
- **历史文件夹**：`%LOCALAPPDATA%\xg\history.tsv`（`次数\t时间\t路径`，≤500 条，`XG_HISTORY` 可覆盖）；
  `hist` 弹查询窗（过滤 + ↑↓ + Enter 跳转），`hist 关键字` 直接跳，`-t/-c` 换排序，`-x` 清空；
  默认 frecency 排序。只在真正换目录时记一笔，F5 不刷次数。
- **内置看图**：图片按 Enter 进全屏 `Viewer`，`←/→`（或滚轮）在同目录所有图片间切换、到头绕回，
  `Home/End` 首尾，`Esc` 关；GIF 走内存流保动画，大图按屏幕尺寸取缩略图（≤2048）并在切图时释放。
  右键「用系统程序打开」仍可交给系统"照片"（它单开一张时切不了左右，所以才自己实现）。
- **滚轮/翻页直达列表**：焦点默认在命令行，而 `WM_MOUSEWHEEL` 只发给焦点窗口 →
  用 `IMessageFilter`（`PreFilterMessage`）按鼠标位置把滚轮转发给 ListView；`PgUp/PgDn`
  走 `WM_VSCROLL`。之前"列表看着不全、后半截 jpg 出不来"就是滚不到底。
- **图标间距**：`LVM_SETICONSPACING` 从 `px + 46*scale` 收到 `px + 34*scale`，
  256px 档在 1000px 宽的列表里从 2 列变 3 列。
- **删除**：命令行空着时 `Delete` / `Shift+Delete` / `F2` / `F4` / `F5` 直接作用在列表选中项上
  （`mkdir a` 之后不用先点列表）；失败弹窗写原因，不再静默 `catch`。
- **导航**：`Alt+↑ / Alt+← / Alt+→` 在命令行里也生效；`up` 改走 `GoUp()`——文件系统按路径算
  父目录（`ParentFolder` 在盘根/虚拟位置不可靠），盘根再往上落到「此电脑」，并正确写入历史。
- **命令语法对齐 Linux**：`ls [-l|-t|-S|-r]`、`cd [目录|-|~]`、`mkdir [-p]`、`rm [-r] [-f]`（永久）、
  `rmdir`、`mv`、`cp [-r]`、`cat`、`touch`、`trash`（回收站）、`clear`；路径支持 `/`、`..`、`~`；
  保留 Windows 别名（`dir md del rd ren move copy type cls`）和 GUI 命令（`ic icon big sel sort open info roots up back`）。
- **`sel` 命令**：`sel *.md` / `sel pic.jpg` 按名字（`*` `?`）选中，配合预览与批量操作。
- **图标索引缓存**：同一扩展名不再逐个调 shell（>2000 项目录开销明显下降）。
- **`wt` 命令**（2026-10-24 补）：`wt [目录|文件] [命令…]` 在当前/指定目录开 Windows Terminal，
  别名 `term` / `terminal`；`LaunchTerminal(dir, run)` 与右键「在此处打开终端」共用一套（无 `wt` 回退
  `cmd /k cd /d`），`QArg` 统一加引号；`XG_WT_DRY=1` 干跑只把拼好的命令行写进 `%TEMP%\xg-wt.txt`。
- **`ex` 命令**（2026-10-26 补）：`wt` 的镜像，开的是资源管理器。`ex [目录|文件]` 与 `ex -s 文件`
  （`/select,` 直接选中）；别名 `explorer` / `exp`；目标解析与 `wt` 同源（无参=当前目录、目录=进去、
  文件=所在目录、显示名=先查当前列表），`LaunchExplorer(dir, select)` 与右键「在资源管理器中显示」
  共用一套（原来那段裸 `Process.Start("/select,")` 已合并）；`QArg` 加引号，`XG_EX_DRY=1` 干跑只写
  `%TEMP%\xg-ex.txt`——自检里就是靠它验证五种拼法，不弹窗口。`help` 与 Tab 补全同步（`ex` / `explorer`）。
- **wt 起点**（2026-12-21 补）：Windows Terminal 里裸敲 `xg` → 开在终端当前目录（靠 `WT_SESSION` 判定，
  `Xg.PickStart`）；别处裸敲仍是「此电脑」；`xg .` / 显式路径永远优先。启动器 / `wt` 命令 / WT 配置都没改。

---

## 下次接着做的事（按优先级）

1. **后台加载**：>2000 项目录仍然是同步枚举 + 同步取图标，窗口会僵一下。
   思路：STA 线程 + 独立 `Shell.Application` 读成 POCO，`BeginInvoke` 回填；或用 `System.IO`
   枚举文件系统目录（快）+ 类型/图标用缓存。注意跨 apartment 传 `ShellItem` 不可靠。
2. **缩略图缓存**：现在图标视图每次渲染（排序、F5）都重取缩略图，400 张会明显卡。
   按 `path|px` 缓存，缓存持有 Image，`ImageList` 只引用。
3. **高 DPI**：只验过 150%；175% / 200% 与实际 100% 都没验（`scale` 全部乘过，理论上没问题）。
4. **列头主题**：明细视图列头还是系统亮色，和深色主题不搭；要自绘 `NM_CUSTOMDRAW`。
5. **xs**：TUI 里的选中项还没有"批量操作"（只有 cd/open）。
6. 可选：图标视图的标签换行/双行省略；拖放（`IDropTarget`）。
7. **`ex` 的边角**：现在只吃第一个参数（多选/多目录不会一次开一堆）。（右键「在此处打开资源管理器」
   和「在资源管理器中显示」的多选定位已在 2026-12-25 补上。）
8. **补全前缀歧义**：`ex` 与 `explorer` 互为前缀，Tab 停在 `ex` 不动（和 `term`/`terminal` 同一个毛病）；
   要么把 `explorer` 从候选里撤掉只留分发别名，要么改叫 `expl`。
9. **右键还差的长尾**：多选「属性」（系统合并属性页，`SHMultiFileProperties` / IDataObject 未打通）、
   压缩为 zip / 解压、发送到、复制/剪切大目录时的进度与取消（现在同步跑在 UI 线程）。

---

## 复现 / 构建 / 自检

```powershell
# 装入口（xf/xc/xs/xsw/xg 五个 .cmd 到 WindowsApps，纯用户目录，可逆）
powershell -ExecutionPolicy Bypass -File setup.ps1

# 重建 exe（先检查并补 UTF-8 BOM，然后 xs 冒烟 + xg 自检）
powershell -ExecutionPolicy Bypass -File build.ps1 -Test

# 直接跑
xs\xg.exe "D:\某目录"
xs\xg.exe --run "ic;sort size desc" "D:\某目录"
xs\xg.exe --run "ex -s a.txt" "D:\某目录"      # 开资源管理器并选中 a.txt
xs\xg.exe --selftest "D:\某目录"     # 结果在 %TEMP%\xg-selftest.txt
xs\xs.exe -c "ls"
```

> **改完 `.ps1` 一定要确认还有 UTF-8 BOM**。编辑工具默认写成无 BOM，
> Windows PowerShell 5.1 会按 GBK 解析，中文全变乱码并报 `Unexpected token`。

---

## 环境事实（这台机器特有，换机器要重新确认）

| 事实 | 影响 |
|---|---|
| 屏幕 **150% DPI**，exe 无 manifest | 必须 `SetProcessDpiAwareness(2)`，否则被系统拉伸、坐标全错 |
| `github.com:443` **直连不通** | 远程用 `ssh://git@ssh.github.com:443/...`，https 会超时 |
| `api.github.com` 通 | `gh` 正常 |
| harness 的 `bash` 工具实际落到 **pwsh** | `ls -la` / `which` / `head` 全报错；真 bash 在 `C:\Program Files\Git\bin\bash.exe` |
| 项目路径含中文 `D:\项目\闲扯` | `.cmd` 里不能写中文路径（会 ASCII 化），靠 `%LOCALAPPDATA%\xf\app` 这个 ASCII 联结绕开 |
| Windows PowerShell 5.1 | `.ps1` 必须 UTF-8 **BOM**，否则按 GBK 解析报错 |
| `git` 不在 PATH | 用 `C:\Program Files\Git\cmd\git.exe` |
| `build.ps1` 会删旧 exe 再编 | 有 `xg.exe` 窗口在跑就报「输出被占用，先关掉正在运行的」；`Get-Process xg \| Stop-Process` 后再编 |
| 远程是 `ssh.github.com:443` | push 前设 `GIT_SSH_COMMAND='ssh -o BatchMode=yes'`，否则可能卡在交互提示 |
| UIA 报的坐标是**物理**像素，`GetWindowRect`（非 DPI 感知进程）是**虚拟**像素 | 写自动化/截图时别混用，差 1.5 倍 |
| 抓图工具 | `D:\项目\闲扯\_shot\shot.exe <hwnd> <out.png>`：DPI 感知 + `PrintWindow`，**不抢焦点**（抢焦点会关掉右键菜单） |

---

## 代码坑位索引（改之前先看这里）

| 位置 | 坑 |
|---|---|
| `xg.cs` 构造 | `AutoScaleMode.None` + 手动 `DpiX/96` 缩放；用 Dpi 会自动二次缩放 |
| `xg.cs` `FitColumns` | 必须在 `Shown` / `SizeChanged` / `BeginInvoke` 里各算一次 |
| `xg.cs` 路径栏/命令行 | 用自绘 `Panel` 托管，裸 `TextBox` 的 `BackColor` 会被主题刷白 |
| `xg.cs` `RenderPreview` | 文本类必须先于缩略图判断，否则文本文件显示成通用图标 |
| `xg.cs` `BuildBigImages` | **`ImageList` 不复制位图**：`Images.Add(img)` 只存引用，句柄要到赋给控件时才建；提前 `Dispose` 会在 `CreateHandle` 抛 `ArgumentException: 参数无效`（表现是视图切了、后面几行没执行） |
| `xg.cs` 排序 | `RenderRows` 只重建行不重排；排序必须 `ApplySort(items)` 后再渲染（`ResortRows`） |
| `xg.cs` `Complete` | Tab 在 TextBox 里是对话框导航键（`IsInputKey` 默认 false），必须 `CmdBox` 覆写 + `PreviewKeyDown` 双保险，否则按键先去切焦点 |
| `xg.cs` 命令行 | 中文输入法组合状态会吃掉 Tab/Enter（WT 一样）；`ImmAssociateContext` 对 TSF 输入法无效，别想着关掉 |
| `xg.cs` `AttachImageLists` | 明细视图用 `LVM_SETIMAGELIST` 塞系统图标列表；图标视图用托管 `LargeImageList`，两者别抢同一个槽 |
| `xf.ps1` bash 会话 | 裸字节写 `BaseStream`；`Console.InputEncoding` 带 BOM 会污染 stdin |
| `xc.ps1` | 只认锁定的 HWND，窗口关闭立刻报错，绝不换窗口 |
| `xs.cs` TUI | `C_OFF` 必须 `ESC[0m`；控制键要走 `KeyChar` 回退分支 |
| `xg.cs` `LaunchExplorer` | `explorer.exe /select,"路径"` 逗号后**不能有空格**；`QArg` 只负责加引号；`XG_EX_DRY` 只记一行不启动，自检靠它避免真弹窗 |
| `xg.cs` 右键菜单 | `menu`（选中项）/ `bgMenu`（空白处）两个实例；`ContextMenuStrip` 必须在 `WM_CONTEXTMENU` 之前定好 → 放 `MouseDown`（放 MouseUp 太晚/事件顺序不可靠）；`Opening` 里才更新 Enabled/Visible |
| `xg.cs` 文件剪贴板 | `CF_HDROP` + `Preferred DropEffect`（`MemoryStream`，1 复制 / 2 剪切）；`Clipboard.SetDataObject(data, true)` 才持久；`NormDir` 要把盘根 `D:\` 保住，否则 `Path.Combine("D:", name)` 是相对路径 |
| `xg.cs` `OpenWt` / `OpenExplorerAt` | 「从这里开出去」共用同一套目标判定顺序（文件系统路径 → 显示名 → 报错）；以后再加同类命令照抄这段，别再写第二份 |
| 测试 `--run` | `--run` 的脚本必须是**一个** argv。`Start-Process -ArgumentList '--run','ex -s a.txt',dir` 会被拆成多个参数（`-s` 变成 xg 自己的参数，命令看着"没生效"）；要用 `ProcessStartInfo.Arguments = '--run "ex -s a.txt" "dir"'` |

---

## 已验证的回滚

```powershell
powershell -ExecutionPolicy Bypass -File setup.ps1 -Remove
```

实测：删快捷方式/入口/联结 → 校验三项全 False → 重装 → 又能用。
**注册表零写入**（`HKCU\Software\Classes` 下无本程序键）。

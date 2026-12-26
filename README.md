# Explorer × Command Line

把 Windows 的 **Shell 命名空间**用命令行操作：不是"打开文件夹再点鼠标"，也不是"纯终端看不见东西"。

四个工具，同一套底座（`Shell.Application` 的 ShellItem），四种界面形态：

| 工具 | 界面 | 方向 | 一句话 |
|---|---|---|---|
| **[xf](README.md#xf)** | 终端 | 选区 → bash | 资源管理器里选中，`@*` 一把交给 bash 处理 |
| **[xc](XC.md)** | 资源管理器 | 命令 → 窗口 | 敲 `cd` / `ls` / `sel`，真资源管理器窗口跟着动 |
| **[xs](XS.md)** | 终端 TUI | 命令 → ShellItem | 全屏字符界面，两行命令行 + 实时列表 |
| **[xg](XG.md)** | 图形界面 | 直接输入 + 命令 + 鼠标 | 图标列表 + 直接输入搜索 + 右侧预览，像 Explorer 但能敲命令 |

> 共同点：操作对象是 **ShellItem**，所以「此电脑」「回收站」「控制面板」和盘符、普通文件夹是同一类东西。

---

## 环境要求

- Windows 10/11
- .NET Framework 4.x（系统自带）
- Git for Windows（提供 `bash.exe`，`xf` 用）
- Windows Terminal（可选，`xs` 在里面跑最好看）

**不写注册表、不起服务、不改 PATH**。所有入口都是用户目录下的 `.cmd`，卸载就是删文件。

---

## 快速开始

```powershell
# 一次性安装入口（xf/xc/xs/xg 都能直接敲）
powershell -ExecutionPolicy Bypass -File setup.ps1

# 重新编译（改过 .cs 之后）
powershell -ExecutionPolicy Bypass -File build.ps1 -Test
```

```powershell
xg                 # 图形界面，起点是「此电脑」（直接选盘）；在 wt 里 = 终端当前目录
xg .               # 图形界面，当前目录
xs                 # 终端 TUI
xc                 # 驱动当前资源管理器窗口
xf sel             # 把选中项写进清单
xf sh "wc -l @*"   # 在 bash 里用掉这批选中项
```

---

## xf

资源管理器里选中 → 终端里用 `@*` 处理。核心是一条"选区清单"：选一次，命令跑 N 次。

```powershell
xf                 # 交互 REPL，bash 常驻（cd / 变量都保留）
xf sel             # 取当前选中项 → state\_sel.tsv
xf sh "ls -la @*"  # 在资源管理器当前目录里执行
xf reveal @2       # 在资源管理器里高亮第 2 项
xf find "*.md"     # 搜索结果写进清单
xf paste           # 从剪贴板取文件
```

占位符：`@*` 全部 · `@1` 第 N 项 · `@+md` 按扩展名 · `@d` 所在目录 · `@cwd` 当前目录。
路径自动转 `/d/项目/...` 并加单引号，中文/空格/`&` 都不用转义。

---

## xc

驱动**真实的**资源管理器窗口（锁定一个 HWND，只动它）。

```
xc · 已锁定 HWND=328464
[D:\项目] cd 闲扯
[D:\项目\闲扯] mkdir 新目录
[D:\项目\闲扯] sel *.md
```

`cd` `ls` `ll` `mkdir` `sel` `desel` `open` `up` `back` `pwd` `win` `use` `!<bash>`

详见 [XC.md](XC.md)。

---

## xs

全屏 TUI，两行命令行 + 实时渲染列表。跑在 Windows Terminal 里，字体/配色/分屏白拿。

```
D:\项目\闲扯                    5 items [detail] · XS.md
❯ ll
2026-10-19 22:58:33   116 B   Windows 命令脚本   xs.cmd
2026-10-19 23:06:48  33.2 KB  C# 源文件          xs.cs
```

`Tab` 补全 · `↑↓` 移动/历史 · `Enter` 打开/执行 · `Ctrl+Q` 退出。
详见 [XS.md](XS.md)。

---

## xg

WinForms 图形界面：顶部面包屑 + 工具条 + 命令行，中间是资源管理器风格的图标/明细列表，右侧是预览窗格。
**打开后焦点在列表：直接打字就是搜索/选择**（Nautilus 式），要敲命令按 `Ctrl+L`。

- **起点**：在 Windows Terminal（wt）里 `cd` 到某目录后裸敲 `xg`，就开在那个目录
  （`WT_SESSION` 由终端注入、子进程继承，`xg.cmd` 的 `start` 天然带工作目录，启动器不用改）；
  开始菜单 / 运行 / 资源管理器里裸敲仍是「此电脑」，直接选盘。显式位置永远优先：`xg D:\某目录`、`xg .`；
  `wt` 命令和 Windows Terminal 自己的配置都没动
- **直接输入（学 Nautilus）**：打开就能打字。默认 `ta search` 把列表过滤成命中项（名字**包含**查询），
  第一个自动选中；`ta select` 切到只选中前缀命中、不过滤；`Esc` 恢复完整列表，`Ctrl+F` 从任何地方回列表，
  `Backspace` 有查询时删字符；查询显示在顶部命令行（`⌕`）
- `Ctrl+L` 在任何焦点下回命令行（进入时自动退出搜索、恢复列表），空命令行有灰字提示；
  命令行里 `Tab` 补全、`↑↓` 翻历史、`Esc`（空着）回列表
- 图标用**系统图标列表**（`SHGetFileInfo` + `LVM_SETIMAGELIST`），和 Explorer 画的是同一套
- 图标视图用 **`IShellItemImageFactory`** 出真缩略图（文本文件也有），尺寸四档
  48 / 96 / 144 / 256，`Ctrl+滚轮` 或 `icon 144` 切；明细视图点列头排序
- 预览用同一套缩略图接口：图片/视频/PDF/Office 出真缩略图，图片吃满右栏（拖分隔条更大）；
  文本直接显示正文
- 图片按 `Enter` 进**内置全屏看图**：`←/→` 在同目录图片间切换（系统"照片"单开一张时切不了），
  `Esc` 关闭；右键「用系统程序打开」可交回系统
- **历史文件夹**：每进一个目录记一笔（`%LOCALAPPDATA%\xg\history.tsv`），`hist` 弹查询窗
  （直接打字就是关键词过滤 + `↑↓` + `Enter` 跳转，空格分隔多关键词全部命中），`hist 关键词…` 直接跳，
  `hist -c` 按次数、`hist -t` 按最近；默认「按常用」= `次数 ÷ (1 + 距今天数/14)`（frecency）；
  查询窗里 `Ctrl+T` 依次切换 按常用 / 按最近 / 按次数，底栏左侧显示当前排序和公式
- **撤销 / 重做**：`Ctrl+Z` / `Ctrl+Shift+Z`（`Ctrl+Y`），统一动作历史——导航、视图/排序/图标大小、
  选择、重命名、新建、粘贴、移到回收站都能回退；空白处右键菜单顶部也有「撤销 / 重做」
- **Help**：`help` / `?` 弹可滚动的深色帮助窗（命令分组 + 快捷键），不再挤在状态栏一行里
- **弹窗滚动**：`hist` 查询窗和 `help` 帮助窗支持触控板两指上下划 / 鼠标滚轮——
  焦点在查询框时也按鼠标位置把滚轮转给列表 / 正文（`WheelForwarder`）；主窗口的滚轮转发只在主窗口
  是活动窗口时生效，模态弹窗开着时不再抢走滚轮
- **中文输入法候选窗**：没按 `Ctrl+L`、在列表里直接打中文时，候选窗贴在顶部查询行 `⌕`（或左下角药丸）旁边；
  `hist` 列表里打中文时贴在顶部查询框（IMM32 `ImmSetCompositionWindow` / `ImmSetCandidateWindow`，
  并临时建系统 caret——微软拼音这类 IME 按 `GetCaretPos` 定位候选窗）
- 右键菜单（选中项）：打开 / 打开方式… / 用系统程序打开 / 在资源管理器中打开（文件夹）/
  在资源管理器中显示 / 在终端中打开 / 复制 `Ctrl+C` / 剪切 `Ctrl+X` / 粘贴到此处 /
  复制路径 `Ctrl+Shift+C` / 复制名称 / 创建快捷方式 / 重命名 `F2` / 移到回收站 `Delete` /
  永久删除 `Shift+Delete` / 属性 `Alt+Enter`
- 右键菜单（空白处）：刷新 `F5` / 粘贴 `Ctrl+V` / 新建文件夹 / 新建文本文档 / 全选 `Ctrl+A` /
  在此处打开终端 / 在资源管理器中打开 / 属性（当前文件夹）。
  复制 / 剪切走 shell 剪贴板（`CF_HDROP` + `Preferred DropEffect`），和资源管理器互通；
  重名自动出 `name - 副本`，跨盘移动自动退回"复制 + 删源"
- `wt`（= `term` / `terminal`）在当前目录开 Windows Terminal：`wt` 就地开、`wt ..` 上一级、
  `wt D:\某目录 bash` 指定目录并直接跑命令、`wt 文件名` 落到文件所在目录；
  没有 `wt.exe` 回退 `cmd /k cd /d`，和右键菜单「在终端中打开」共用 `LaunchTerminal`
- `ex`（= `explorer` / `exp`）是它的镜像，开的是资源管理器：`ex` 就地开、`ex ..` 上一级、
  `ex D:\某目录` 指定目录、`ex 文件名` 落到文件所在目录、`ex -s 文件名` 进去并直接选中它；
  和右键菜单「在资源管理器中显示」共用 `LaunchExplorer`，`XG_EX_DRY=1` 只记命令行不弹窗（自检用）
- 键位照资源管理器：`Backspace` 后退（有搜索前缀时先删字符）、`Alt+←/→` 前进后退、`Alt+↑` 上一级、
  `Delete` 移到回收站、`Shift+Delete` 永久删除、`F2` 改名、`Alt+Enter` 属性
  （焦点在命令行、且命令行空着时，`Delete` / `F2` / `F4` / `F5` 同样作用于列表选中项）
- `sel *.md` / `sel pic.jpg` 按名字选中；`ta [search|select]` 切直接输入模式；命令行语法尽量按 Linux 来：
  `ls -t` `cd -` `cd ~` `mkdir -p` `rm -rf` `cp -r` `mv` `cat` `touch` `trash`（回收站），
  也认 `dir md del rd ren move copy type cls`
- `xg --run "ic;sort size desc" D:\某目录` 打开后直接执行命令；
  `xg --selftest` 不依赖鼠标跑一遍自检（`build.ps1 -Test` 已接入）

详见 [XG.md](XG.md)。

---

## 构建

```powershell
csc /target:winexe /out:xs\xs.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.VisualBasic.dll /r:Microsoft.CSharp.dll xs\xs.cs
csc /target:winexe /out:xs\xg.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:Microsoft.VisualBasic.dll /r:Microsoft.CSharp.dll xs\xg.cs
```

或直接 `powershell -File build.ps1 -Test`。

> 源码必须存成 **UTF-8 with BOM**：`csc` 没有 BOM 时会按系统代码页解析，中文字面量会变乱码。
> `.cmd` 文件必须**纯 ASCII**：cmd.exe 按 OEM 代码页读批处理，中文注释会被当命令执行。

---

## 卸载

```powershell
powershell -ExecutionPolicy Bypass -File setup.ps1 -Remove
```

或直接删 `%LOCALAPPDATA%\Microsoft\WindowsApps\{xf,xc,xs,xsw,xg}.cmd` 与 `%LOCALAPPDATA%\xf`。
程序本体删掉 `explorer-bash` 目录即可。

---

## 目录

```
explorer-bash/
├── xf.ps1 / xf.cmd         # 选区 → bash
├── xc.ps1 / xc.cmd         # 命令 → 资源管理器窗口
├── setup.ps1               # 安装/卸载入口（ASCII 联结 + WindowsApps 垫片）
├── build.ps1               # 一键重建 xs.exe / xg.exe
├── xs/
│   ├── xs.cs / xs.exe      # 终端 TUI
│   ├── xg.cs / xg.exe      # 图形界面
│   └── *.md
├── XC.md / XS.md / XG.md   # 各工具说明
├── xs/NAUTILUS.md           # Nautilus type-ahead 源码分析 + 借鉴清单
├── PROGRESS.md              # 进度存档 / 下次接着 debug
└── DESIGN.md                # 交互设计与成本分析
```

---

## 几个踩过的坑（写下来免得重复）

1. **这台机器的 `bash` 工具其实落到 pwsh**：`ls -la` / `which` / `head` 全报错，真 bash 在 `C:\Program Files\Git\bin\bash.exe`。
2. **.NET Framework 没有 `ProcessStartInfo.StandardInputEncoding`**，而 `Console.InputEncoding` 自带 BOM，
   子进程 stdin 开头会多出 `EF BB BF`，bash 报 `$'\357\273\277exec': command not found`。
3. **WT 窗口不能 `SetParent`**：D3D swap chain 绑顶层 HWND，重挂后窗口在、内容不画。
   conhost 跨进程重挂则可能死锁。所以"嵌终端"这条路在 Windows 上走不通，只能"活在终端里"。
4. **DPI**：exe 没有 manifest 会被系统按 150% 拉伸，`GetWindowRect` 返回虚拟坐标，列宽全错。
   解法是启动时 `SetProcessDpiAwareness(2)` 并自己按 `DpiX/96` 算尺寸。
5. **虚拟命名空间里 `ParseName("OS (C:)")` 认不出盘符显示名**，要回退到按显示名遍历匹配。
6. **`ImageList` 不复制位图**：`Images.Add(img)` 只存引用，句柄要等赋给控件才创建；
   提前 `Dispose` 会让 `CreateHandle` 抛 `ArgumentException: 参数无效`。而且 `lv.View`
   已经切过去了，看起来像"视图切了、按钮文字没跟上"——其实是异常把后面的行截断了。
7. **`WM_MOUSEWHEEL` 只发给焦点窗口**：弹窗焦点常停在输入框，悬停在列表上两指上下划没反应。
   修法：弹窗 `Shown` 时挂 `WheelForwarder`（`IMessageFilter`），按鼠标屏幕坐标把
   `WM_MOUSEWHEEL` / `WM_MOUSEHWHEEL` 转发给列表或帮助正文，`FormClosed` / `Disposed` 时移除。
   另一个坑：主窗口自己的 `PreFilterMessage` 是全局的，模态弹窗开着时它仍会把滚轮转给背后的主列表
   （光标恰好在重叠区域），所以它必须检查 `Enabled && Form.ActiveForm == this`。
8. **IME 候选窗位置**：焦点在 ListView / ListBox 上打中文时，输入法不知道"输入线"在哪，候选窗乱弹。
   修法：截 `WM_IME_STARTCOMPOSITION` / `WM_IME_COMPOSITION`，用 IMM32 的
   `ImmSetCompositionWindow`（`CFS_POINT`）+ `ImmSetCandidateWindow`（`CFS_CANDIDATEPOS`）
   把候选窗定位到查询行 / 查询框的客户区坐标（`Xg.SetImeWindowPos`）；`ListView` 的 base 会重置 IME 位置，
   所以处理完要再定一次。微软拼音这类中文 IME 还看系统 caret（`GetCaretPos`），列表没有 caret，
   于是组合期间临时 `CreateCaret` + `SetCaretPos` 到查询行，`WM_IME_ENDCOMPOSITION` / `WM_KILLFOCUS` 时销毁。
   **踩坑**：caret 坐标给负数（查询行在列表客户区上方，y≈-27）时 `SetCaretPos`/`GetCaretPos` 都返回成功，
   但微软拼音仍把候选窗掉到屏幕左上角；把 y 夹到 0（列表顶边、紧挨查询行下方）后才真正跟着走。
   同时处理 `WM_IME_REQUEST`（`IMR_QUERYCHARPOSITION` / `IMR_COMPOSITIONWINDOW` / `IMR_CANDIDATEWINDOW`），
   输入法问位置就直接按锚点回答。
   最后对齐原生输入框效果：锚点 x 用命令行左内边距、caret 高度 1px、候选偏移 0（候选窗紧贴查询行下方、
   盖住列表表头）；并用 `ImmGetCompositionStringW(GCS_COMPSTR)` 把正在拼的拼音实时预览到查询行
   （只预览、不参与过滤，组合结束恢复已提交查询的显示）。

---

## License

MIT

// xg - a graphical shell browser for the Windows Shell namespace.
//
//   line 1 : breadcrumb path bar (click a segment to go there)
//   line 2 : toolbar (back / forward / up / refresh / view)
//   line 3 : command line (cd / ls / ll / mkdir / sort / ... with Tab + history)
//   below  : a real GUI listing that uses the *system* image list, so the
//            icons are exactly the ones Explorer draws (drives, special
//            folders, file types, shortcuts). Icon view uses real shell
//            thumbnails.
//
// start  : no positional argument -> "此电脑" (::{20D04FE0-...}, the Drives
//          folder: pick a drive right away instead of landing on C:); but
//          inside Windows Terminal (WT_SESSION is set by the terminal and
//          inherited by children) it starts in that terminal's directory.
//          "xg ." or "--here" -> the current directory; a path -> that path.
//
// build: csc /target:winexe /r:System.Windows.Forms.dll /r:System.Drawing.dll
//            /r:Microsoft.CSharp.dll xg.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

static class Xg
{
    public static dynamic shell;

    [DllImport("shcore.dll")] static extern int SetProcessDpiAwareness(int v);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        try { SetProcessDpiAwareness(2); } catch { try { SetProcessDPIAware(); } catch { } }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e) { LogCrash("ThreadException", e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { LogCrash("AppDomain", e.ExceptionObject as Exception); };
        try { shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")); }
        catch { MessageBox.Show("无法创建 Shell.Application"); return; }

        // 起点：
        //   xg                  → 此电脑；但在 Windows Terminal 里裸敲 → 那个终端的当前目录
        //   xg .                → 当前目录（"就开这儿"）
        //   xg D:\项目           → 指定目录
        string start = null;
        bool selfTest = false;
        string runScript = null;
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--selftest") { selfTest = true; if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) { start = args[i + 1]; i++; } }
            else if (a == "--here") { start = Environment.CurrentDirectory; }
            else if (a == "--run") { if (i + 1 < args.Length) { runScript = args[i + 1]; i++; } }
            else if (!a.StartsWith("--")) start = a;
        }
        // Windows Terminal 给每个标签页里的进程注入 WT_SESSION（子进程继承）。
        // 在 wt 里 cd 到某目录再敲 xg → 就开在那个目录；别处（开始菜单 / 运行 /
        // 资源管理器）没有这个变量 → 仍然落在"此电脑"，能直接选盘。
        bool inWt = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WT_SESSION"));
        start = Xg.PickStart(start, inWt, Environment.CurrentDirectory);
        var frm = new Frm(start);
        Application.AddMessageFilter(frm);       // 滚轮转发到列表

        if (selfTest)
        {
            frm.Shown += delegate
            {
                var sb = new StringBuilder();
                try { frm.SelfTest(sb); }
                catch (Exception ex) { sb.AppendLine("EXCEPTION " + ex); LogCrash("selftest", ex); }
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "xg-selftest.txt"), sb.ToString(), Encoding.UTF8); }
                catch { }
                frm.Close();
            };
        }
        else if (runScript != null)
        {
            frm.Shown += delegate
            {
                foreach (string cmd in runScript.Split(';'))
                {
                    string c = cmd.Trim();
                    if (c.Length == 0) continue;
                    try { frm.Run(c); } catch (Exception ex) { LogCrash("run:" + c, ex); }
                }
            };
        }

        Application.Run(frm);
    }

    public static void LogCrash(string where, Exception ex)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "xg-crash.log"),
                "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + where + "\r\n" + ex + "\r\n", Encoding.UTF8);
        }
        catch { }
    }

    // ---------------------------------------------------------------- win32
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    // 显式走 SendMessageW：WM_CHAR 的 wParam 是 UTF-16 字符，A 版会按 ANSI 代码页
    // 解释（中文 0x4E2D 直接丢），自检里用 WM_CHAR 模拟中文输入会失败。
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    // 字符串版：EM_SETCUEBANNER（命令行空着时的灰字提示）
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    public static extern IntPtr SendMessageStr(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    // ---- IMM32：输入法候选窗定位
    // 列表/自绘控件里有焦点时，输入法不知道"输入线"在哪（候选窗会弹到奇怪的位置）；
    // 用 ImmSetCompositionWindow / ImmSetCandidateWindow 把它挪到查询显示的地方。
    [StructLayout(LayoutKind.Sequential)]
    public struct ImePoint { public int X, Y; public ImePoint(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)]
    public struct ImeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct COMPOSITIONFORM
    {
        public int dwStyle;
        public ImePoint ptCurrentPos;
        public ImeRect rcArea;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct CANDIDATEFORM
    {
        public int dwIndex;
        public int dwStyle;
        public ImePoint ptCurrentPos;
        public ImeRect rcArea;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct IMECHARPOSITION
    {
        public uint dwSize;
        public uint dwCharPos;
        public ImePoint pt;
        public uint cLineHeight;
        public ImeRect rcDocument;
    }
    [DllImport("imm32.dll")] static extern IntPtr ImmGetContext(IntPtr hWnd);
    [DllImport("imm32.dll")] static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);
    [DllImport("imm32.dll")] static extern bool ImmSetCompositionWindow(IntPtr hIMC, ref COMPOSITIONFORM lpCompForm);
    [DllImport("imm32.dll")] static extern bool ImmSetCandidateWindow(IntPtr hIMC, ref CANDIDATEFORM lpCandidate);
    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    static extern int ImmGetCompositionStringW(IntPtr hIMC, int dwIndex, IntPtr lpBuf, int dwBufLen);
    [DllImport("user32.dll")] static extern bool CreateCaret(IntPtr hWnd, IntPtr hBitmap, int nWidth, int nHeight);
    [DllImport("user32.dll")] static extern bool SetCaretPos(int X, int Y);
    [DllImport("user32.dll")] static extern bool ShowCaret(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool HideCaret(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool DestroyCaret();
    static IntPtr imeCaretOwner;

    // 微软拼音这类中文输入法定位候选窗看的是系统 caret（GetCaretPos），
    // 光调 ImmSetCandidateWindow 有时不认；列表控件没有 caret，临时给它建一个，
    // 摆到查询行的位置（Chromium 的 Windows IME 处理也是这个办法）。
    public static void ShowImeCaret(IntPtr hwnd, int x, int y, int height)
    {
        try
        {
            if (imeCaretOwner != hwnd)
            {
                if (imeCaretOwner != IntPtr.Zero) return;      // 别的控件正用着
                if (height < 1) height = 16;
                if (!CreateCaret(hwnd, IntPtr.Zero, 1, height)) return;
                imeCaretOwner = hwnd;
            }
            SetCaretPos(x, y);
            ShowCaret(hwnd);
        }
        catch { }
    }

    public static void DestroyImeCaret(IntPtr hwnd)
    {
        if (imeCaretOwner == IntPtr.Zero) return;
        if (hwnd != IntPtr.Zero && imeCaretOwner != hwnd) return;
        try { HideCaret(imeCaretOwner); DestroyCaret(); } catch { }
        imeCaretOwner = IntPtr.Zero;
    }

    // 把 hwnd 的输入法组合窗/候选窗挪到 (x, y)（相对 hwnd 客户区）；below 是候选窗再往下让多少像素
    public static void SetImeWindowPos(IntPtr hwnd, int x, int y, int below)
    {
        try
        {
            IntPtr himc = ImmGetContext(hwnd);
            if (himc == IntPtr.Zero) return;
            try
            {
                var comp = new COMPOSITIONFORM();
                comp.dwStyle = 0x0002;                  // CFS_POINT
                comp.ptCurrentPos = new ImePoint(x, y);
                ImmSetCompositionWindow(himc, ref comp);

                var cand = new CANDIDATEFORM();
                cand.dwIndex = 0;
                cand.dwStyle = 0x0040;                  // CFS_CANDIDATEPOS
                cand.ptCurrentPos = new ImePoint(x, y + below);
                ImmSetCandidateWindow(himc, ref cand);
            }
            finally { ImmReleaseContext(hwnd, himc); }
        }
        catch { }
    }

    // 回答 IME 的 WM_IME_REQUEST：微软拼音（TSF）会在组合时问
    //   IMR_QUERYCHARPOSITION (0x0D) — 组合字符在屏幕上的位置
    //   IMR_COMPOSITIONWINDOW (0x01) / IMR_CANDIDATEWINDOW (0x02) — 组合窗/候选窗位置
    // 不回答的话它从 caret 猜，没有 caret 就掉到屏幕左上角 (0,0)。
    // clientAnchor 是相对 target 客户区的锚点（查询行）；返回 true 表示已经填好结构体。
    public static bool FillImeRequest(int wparam, IntPtr lparam, Control target, Point clientAnchor, int candidateBelow, int lineHeight)
    {
        if (lparam == IntPtr.Zero || target == null || !target.IsHandleCreated) return false;
        try
        {
            if (wparam == 0x000D)                       // IMR_QUERYCHARPOSITION
            {
                Point sp = target.PointToScreen(clientAnchor);
                var pos = (IMECHARPOSITION)Marshal.PtrToStructure(lparam, typeof(IMECHARPOSITION));
                pos.pt = new ImePoint(sp.X, sp.Y);
                pos.cLineHeight = (uint)lineHeight;
                pos.rcDocument = new ImeRect { Left = sp.X - 4000, Top = sp.Y - 4000, Right = sp.X + 4000, Bottom = sp.Y + 4000 };
                Marshal.StructureToPtr(pos, lparam, false);
                return true;
            }
            if (wparam == 0x0001)                       // IMR_COMPOSITIONWINDOW
            {
                var cf = new COMPOSITIONFORM();
                cf.dwStyle = 0x0002;                    // CFS_POINT
                cf.ptCurrentPos = new ImePoint(clientAnchor.X, clientAnchor.Y);
                Marshal.StructureToPtr(cf, lparam, false);
                return true;
            }
            if (wparam == 0x0002)                       // IMR_CANDIDATEWINDOW
            {
                var cand = (CANDIDATEFORM)Marshal.PtrToStructure(lparam, typeof(CANDIDATEFORM));
                cand.dwStyle = 0x0040;                  // CFS_CANDIDATEPOS
                cand.ptCurrentPos = new ImePoint(clientAnchor.X, clientAnchor.Y + candidateBelow);
                Marshal.StructureToPtr(cand, lparam, false);
                return true;
            }
        }
        catch { }
        return false;
    }

    // 取输入法当前正在组合的字符串（拼音），给命令行做预览显示用
    public static string GetImeComposition(IntPtr hwnd)
    {
        try
        {
            IntPtr himc = ImmGetContext(hwnd);
            if (himc == IntPtr.Zero) return null;
            try
            {
                int bytes = ImmGetCompositionStringW(himc, 0x0008 /*GCS_COMPSTR*/, IntPtr.Zero, 0);
                if (bytes <= 0) return "";
                IntPtr buf = Marshal.AllocHGlobal(bytes);
                try
                {
                    int got = ImmGetCompositionStringW(himc, 0x0008, buf, bytes);
                    return got > 0 ? Marshal.PtrToStringUni(buf, got / 2) : "";
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { ImmReleaseContext(hwnd, himc); }
        }
        catch { return null; }
    }

    public const uint SHGFI_ICON = 0x100, SHGFI_SMALLICON = 0x1, SHGFI_LARGEICON = 0x0,
                      SHGFI_SYSICONINDEX = 0x4000, SHGFI_USEFILEATTRIBUTES = 0x10,
                      FILE_ATTRIBUTE_NORMAL = 0x80, FILE_ATTRIBUTE_DIRECTORY = 0x10;
    public const uint LVM_SETIMAGELIST = 0x1003;
    public const uint LVM_SETICONSPACING = 0x1035;
    public const int LVSIL_NORMAL = 0, LVSIL_SMALL = 1;

    // "此电脑" = Shell 的 Drives 文件夹（CLSID_MyComputer）：内容是各盘符 + 云盘。
    // 也是 xg 的默认起点——打开就能选盘，不用先从 C 盘退到上层。
    public const string ThisPC = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    // 启动起点判定（抽成纯函数，自检能直接断言三种情况，不用真开窗口）：
    //   显式给了位置（xg PATH / xg . / --here）→ 永远优先
    //   没给 + 在 Windows Terminal 里（WT_SESSION 非空）→ 终端所在目录
    //   没给 + 别处 → 此电脑（能直接选盘）
    public static string PickStart(string given, bool inWt, string cwd)
    {
        if (!string.IsNullOrEmpty(given)) return given;
        if (inWt && !string.IsNullOrEmpty(cwd) && Directory.Exists(cwd)) return cwd;
        return ThisPC;
    }

    // 关键词匹配（主列表直接输入 search 和 hist 查询窗共用同一套）：
    //   不区分大小写、子串命中；空格/制表符分隔多个关键词，全部命中才算命中（顺序随意）。
    public static bool KeywordMatch(string text, string query)
    {
        if (string.IsNullOrEmpty(query)) return true;
        if (text == null) return false;
        foreach (string kw in query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            if (text.IndexOf(kw, StringComparison.CurrentCultureIgnoreCase) < 0) return false;
        return true;
    }

    // 弹窗里的触控板两指滚动 / 鼠标滚轮：对话框焦点常在输入框上，而 WM_MOUSEWHEEL 只发给
    // 焦点窗口（再被父容器截住），悬停的列表 / 帮助正文就滚不动。按鼠标位置转发给可滚动控件。
    public static void HookWheelForward(Form form, Control target)
    {
        WheelForwarder fwd = null;
        form.Shown += delegate
        {
            if (fwd != null) return;
            fwd = new WheelForwarder(target);
            Application.AddMessageFilter(fwd);
        };
        Action release = delegate
        {
            if (fwd == null) return;
            try { Application.RemoveMessageFilter(fwd); } catch { }
            fwd = null;
        };
        form.FormClosed += delegate { release(); };
        form.Disposed += delegate { release(); };
    }

    public static IntPtr SystemImageList(uint which)
    {
        SHFILEINFO info = new SHFILEINFO();
        return SHGetFileInfo("", 0, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)),
                             SHGFI_SYSICONINDEX | (uint)which);
    }

    // 图标索引缓存：同一扩展名的文件共享一个图标，2000 项目录不必做 2000 次 shell 调用
    static readonly Dictionary<string, int> iconCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    public static int IconIndex(string path, bool isFolder, uint which)
    {
        string key;
        if (isFolder) key = "D|" + (path == null ? "" : path);
        else
        {
            string ext = "";
            try { if (path != null) ext = Path.GetExtension(path); } catch { }
            key = "F|" + ext.ToLowerInvariant();
        }
        int cached;
        if (iconCache.TryGetValue(key, out cached)) return cached;

        SHFILEINFO info = new SHFILEINFO();
        uint flags = SHGFI_SYSICONINDEX | which;
        bool real = !string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path));
        if (real)
            SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), flags);
        else if (isFolder)
            SHGetFileInfo("folder", FILE_ATTRIBUTE_DIRECTORY, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), flags | SHGFI_USEFILEATTRIBUTES);
        else
            SHGetFileInfo("file.txt", FILE_ATTRIBUTE_NORMAL, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), flags | SHGFI_USEFILEATTRIBUTES);
        iconCache[key] = info.iIcon;
        return info.iIcon;
    }

    // 大图标（无缩略图时的兜底）：把系统 HICON 画进 px*px 位图
    public static Image IconBitmap(string path, bool isFolder, int px)
    {
        SHFILEINFO info = new SHFILEINFO();
        uint flags = SHGFI_ICON | SHGFI_LARGEICON;
        uint size = (uint)Marshal.SizeOf(typeof(SHFILEINFO));
        bool real = !string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path));
        if (real) SHGetFileInfo(path, 0, ref info, size, flags);
        else if (isFolder) SHGetFileInfo("folder", FILE_ATTRIBUTE_DIRECTORY, ref info, size, flags | SHGFI_USEFILEATTRIBUTES);
        else SHGetFileInfo("file.txt", FILE_ATTRIBUTE_NORMAL, ref info, size, flags | SHGFI_USEFILEATTRIBUTES);
        if (info.hIcon == IntPtr.Zero) return null;
        try
        {
            var bmp = new Bitmap(px, px);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                int side = (int)(px * 0.72);
                using (var ic = Icon.FromHandle(info.hIcon))
                    g.DrawIcon(ic, new Rectangle((px - side) / 2, (px - side) / 2, side, side));
            }
            return bmp;
        }
        catch { return null; }
        finally { DestroyIcon(info.hIcon); }
    }

    // ---------------------------------------------------------------- shell
    // ---------------- shell thumbnail (IShellItemImageFactory) ----------------
    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int cx, cy; public SIZE(int w, int h) { cx = w; cy = h; } }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory
    {
        void GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    public static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);

    public static Image Thumbnail(string path, int px)
    {
        IntPtr hbmp = IntPtr.Zero;
        try
        {
            Guid iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b");
            object o;
            SHCreateItemFromParsingName(path, IntPtr.Zero, iid, out o);
            var f = (IShellItemImageFactory)o;
            f.GetImage(new SIZE(px, px), 0x0, out hbmp);   // SIIGBF_RESIZETOFIT
            if (hbmp == IntPtr.Zero) return null;
            return Image.FromHbitmap(hbmp);
        }
        catch { return null; }
        finally { if (hbmp != IntPtr.Zero) DeleteObject(hbmp); }
    }

    // 把任意比例的图塞进正方形（透明底），ImageList 只收同尺寸位图
    public static Image FitSquare(Image src, int px)
    {
        var bmp = new Bitmap(px, px);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float s = Math.Min((float)px / src.Width, (float)px / src.Height);
            int w = Math.Max(1, (int)(src.Width * s));
            int h = Math.Max(1, (int)(src.Height * s));
            g.DrawImage(src, new Rectangle((px - w) / 2, (px - h) / 2, w, h));
        }
        return bmp;
    }

    // ---------------- properties dialog ----------------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string lpVerb;
        public string lpFile;
        public string lpParameters;
        public string lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

    public const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;

    public class Item
    {
        public string Name, Path, Type;
        public bool IsFolder;
        public long Size;
        public DateTime Modified;
        public dynamic Com;
        public int IconSmall;
    }

    public static List<Item> ReadFolder(dynamic f)
    {
        var list = new List<Item>();
        dynamic items = f.Items();
        int n = (int)items.Count;
        for (int i = 0; i < n; i++)
        {
            dynamic it = items.Item(i);
            var o = new Item();
            o.Com = it;
            try { o.Name = (string)it.Name; } catch { o.Name = "?"; }
            try { o.Path = (string)it.Path; } catch { o.Path = null; }
            try { o.IsFolder = (bool)it.IsFolder; } catch { }
            try { o.Type = (string)it.Type; } catch { o.Type = ""; }
            if (!o.IsFolder) { try { o.Size = Convert.ToInt64(it.Size); } catch { } }
            try { o.Modified = (DateTime)it.ModifyDate; } catch { o.Modified = DateTime.MinValue; }
            o.IconSmall = IconIndex(o.Path, o.IsFolder, SHGFI_SMALLICON);
            list.Add(o);
        }
        return list;
    }

    public static bool IsFs(string p)
    {
        return p != null && p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/');
    }

    public static string Human(long n)
    {
        if (n < 1024) return n + " B";
        if (n < 1048576) return (n / 1024.0).ToString("0.0") + " KB";
        if (n < 1073741824L) return (n / 1048576.0).ToString("0.0") + " MB";
        return (n / 1073741824L).ToString("0.0") + " GB";
    }

    // ---------------------------------------------------------------- sorting
    public class ItemComparer : IComparer<Item>
    {
        readonly int col;
        readonly bool asc;

        public ItemComparer(int column, bool ascending) { col = column; asc = ascending; }

        public int Compare(Item a, Item b)
        {
            // 目录永远在前（和资源管理器一致），再按列比较
            if (a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;

            int c = 0;
            switch (col)
            {
                case 1:
                    c = a.Modified.CompareTo(b.Modified);
                    break;
                case 2:
                    c = string.Compare(a.Type, b.Type, StringComparison.CurrentCultureIgnoreCase);
                    break;
                case 3:
                    c = a.Size.CompareTo(b.Size);
                    break;
                default:
                    c = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                    break;
            }
            if (c == 0 && col != 0)
                c = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            return asc ? c : -c;
        }
    }
}

// 文件夹历史：%LOCALAPPDATA%\xg\history.tsv（count \t ticks \t path）
// 环境变量 XG_HISTORY 可覆盖路径（自检用，别污染真实历史）
static class History
{
    public class Entry
    {
        public string Path;
        public int Count;
        public DateTime Last;
    }

    static readonly Dictionary<string, Entry> map = new Dictionary<string, Entry>(StringComparer.CurrentCultureIgnoreCase);
    static bool loaded;

    public static string FilePath
    {
        get
        {
            string over = Environment.GetEnvironmentVariable("XG_HISTORY");
            if (!string.IsNullOrEmpty(over)) return over;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "xg", "history.tsv");
        }
    }

    static void Ensure()
    {
        if (loaded) return;
        loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                var parts = line.Split(new[] { '\t' }, 3);
                if (parts.Length < 3) continue;
                int c;
                long ticks;
                if (!int.TryParse(parts[0], out c)) continue;
                if (!long.TryParse(parts[1], out ticks)) continue;
                if (ticks <= 0 || ticks > DateTime.MaxValue.Ticks) continue;
                var e = new Entry();
                e.Path = parts[2];
                e.Count = c;
                e.Last = new DateTime(ticks);
                if (e.Path.Length > 0) map[e.Path] = e;
            }
        }
        catch { }
    }

    static void Save()
    {
        try
        {
            string fp = FilePath;
            string dir = Path.GetDirectoryName(fp);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var lines = new List<string>();
            foreach (var e in map.Values.OrderByDescending(x => x.Last).Take(500))
                lines.Add(e.Count + "\t" + e.Last.Ticks + "\t" + e.Path);
            File.WriteAllLines(fp, lines.ToArray(), Encoding.UTF8);
        }
        catch { }
    }

    public static void Touch(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        Ensure();
        Entry e;
        if (!map.TryGetValue(path, out e))
        {
            e = new Entry();
            e.Path = path;
            map[path] = e;
        }
        e.Count++;
        e.Last = DateTime.Now;
        Save();
    }

    // 频率 + 新鲜度：最近去得多排前面（frecency），不是简单按次数
    static double Score(Entry e)
    {
        double days = Math.Max(0, (DateTime.Now - e.Last).TotalDays);
        return e.Count / (1 + days / 14.0);
    }

    public static List<Entry> Snapshot(string filter, string sort)
    {
        Ensure();
        IEnumerable<Entry> src = map.Values;
        if (!string.IsNullOrEmpty(filter))
            src = src.Where(e => Xg.KeywordMatch(e.Path, filter));
        if (sort == "count") src = src.OrderByDescending(e => e.Count).ThenByDescending(e => e.Last);
        else if (sort == "time") src = src.OrderByDescending(e => e.Last);
        else src = src.OrderByDescending(e => Score(e));

        var res = new List<Entry>();
        foreach (var e in src.Take(400)) res.Add(e);
        return res;
    }

    public static int Count { get { Ensure(); return map.Count; } }

    public static void Clear()
    {
        map.Clear();
        Save();
    }
}

class Frm : Form, IMessageFilter
{
    static readonly string[] ColNames = { "名称", "修改日期", "类型", "大小" };

    // ---- strips
    readonly Panel pnlPath = new Panel();
    readonly FlowLayoutPanel crumb = new FlowLayoutPanel();
    readonly Panel pnlTool = new Panel();
    readonly FlowLayoutPanel tools = new FlowLayoutPanel();
    readonly Panel pnlCmd = new Panel();
    readonly CmdBox txtCmd = new CmdBox();
    readonly Label lblPrompt = new Label();
    readonly Label lblStatus = new Label();

    // ---- listing + preview
    readonly IconList lv = new IconList();
    readonly SplitContainer split = new SplitContainer();
    readonly PictureBox pic = new PictureBox();
    readonly Label lblPreview = new Label();
    ImageList ilBig = new ImageList();
    readonly List<Image> bigImages = new List<Image>();

    // ---- chrome
    readonly ToolTip tip = new ToolTip();
    ContextMenuStrip menu, bgMenu;                 // 选中项菜单 / 空白处（当前文件夹）菜单
    Button btnBack, btnFwd, btnUp, btnRefresh, btnView, btnSize;
    ToolStripMenuItem miOpen, miOpenAs, miOpenWith, miExploreHere, miExplorer, miTerm,
                      miCopyFile, miCutFile, miPasteHere, miCopyPath, miCopyName, miShortcut,
                      miRename, miDelete, miPerma, miProps;
    ToolStripMenuItem bgUndo, bgRedo, bgRefresh, bgPaste, bgNewFolder, bgNewFile, bgSelectAll, bgTerm, bgExplorer, bgProps;

    dynamic cur;
    string curPath = "";
    string curName = "";
    readonly List<string> back = new List<string>();
    readonly List<string> forward = new List<string>();
    bool suppressHistory;
    readonly List<string> hist = new List<string>();
    int hIdx;
    bool details = true;
    float scale = 1f;
    Font crumbFont;

    List<Xg.Item> items = new List<Xg.Item>();
    int sortCol = 0;
    bool sortAsc = true;
    bool rootsView;

    // 图标视图尺寸档位（逻辑像素）；Ctrl+滚轮 / icon 命令 / 工具条按钮切换
    static readonly int[] IconSteps = { 48, 96, 144, 256 };
    int iconPx = 96;

    // ---- 直接输入选择（type-ahead，仿 Nautilus 的 type-ahead 补丁）
    // 缓冲区只用来找前缀，不进命令行、不重排列表；1 秒没新输入就清空。
    readonly StringBuilder taBuf = new StringBuilder();
    readonly Timer taTimer = new Timer();       // 1000ms 后清空缓冲区并收起浮层
    readonly Timer taPreview = new Timer();     // 连续输入时推迟预览，避免每敲一个字都去取缩略图
    Label lblTypeAhead;
    bool taMirror;                              // 前缀是否正显示在顶部命令行里（Nautilus 式）
    bool imeComposing;                          // 正在显示输入法组合串预览
    // Nautilus 有两条路：
    //   search = 打字过滤列表（上游默认，nautilus-window-slot.c 里 set_search_visible(TRUE)）
    //   select = 只选中第一个命中项，不过滤（社区 type-ahead 补丁）
    bool taSearch = true;
    bool filtering;                             // 当前列表是否是过滤后的结果
    List<Xg.Item> allItems = new List<Xg.Item>();

    // ---- 撤销 / 重做（Ctrl+Z / Ctrl+Shift+Z、Ctrl+Y）
    //   统一动作历史：导航、视图/排序/图标大小/选中、文件操作都进同一个栈；
    //   Undo/Redo 返回 null 表示成功，否则是错误说明
    class UndoOp
    {
        public string Label;
        public Func<string> Undo;
        public Func<string> Redo;
        public bool Ui;                    // true = 闭包自己恢复界面，UndoLast/RedoLast 不再 Populate
    }
    // 界面状态快照（导航 + 导航历史 + 视图/排序/图标大小/ta 模式 + 选中项）
    class UiState
    {
        public bool Roots;
        public string Path;
        public List<string> Back, Forward;
        public bool Details;
        public int IconPx, SortCol;
        public bool SortAsc, TaSearch;
        public List<string> Selected;
    }
    readonly List<UndoOp> undoStack = new List<UndoOp>();
    readonly List<UndoOp> redoStack = new List<UndoOp>();
    bool suppressUndo;                     // 正在做组合动作 / 恢复快照：不往里记
    bool suppressTouch;                    // 撤销/重做导航时别刷历史次数

    public Frm(string start)
    {
        Text = "xg · Shell namespace";
        float sc = 1f;
        try { sc = CreateGraphics().DpiX / 96f; } catch { }
        if (sc < 1f) sc = 1f;
        scale = sc;
        Width = (int)(1060 * sc); Height = (int)(680 * sc);
        MinimumSize = new Size(720, 440);
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9f * sc);
        BackColor = Color.FromArgb(30, 30, 30);
        crumbFont = new Font("Consolas", 10f * sc, FontStyle.Bold);

        BuildPathBar();
        BuildToolbar();
        BuildCommandLine();
        BuildListing();
        BuildPreview();
        BuildMenu();

        lblStatus.Dock = DockStyle.Bottom;
        lblStatus.Height = (int)(22 * sc);
        lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        lblStatus.BackColor = Color.FromArgb(40, 40, 40);
        lblStatus.ForeColor = Color.FromArgb(190, 190, 190);
        lblStatus.Padding = new Padding(8, 0, 0, 0);

        split.Dock = DockStyle.Fill;
        split.Orientation = Orientation.Vertical;
        split.FixedPanel = FixedPanel.Panel2;
        split.BackColor = Color.FromArgb(60, 60, 60);
        split.SplitterWidth = 1;
        split.Panel1.Controls.Add(lv);
        split.Panel1.Controls.Add(lblTypeAhead = BuildTypeAhead());
        split.Panel2.Controls.Add(lblPreview);
        split.Panel2.Controls.Add(pic);
        split.Panel2.BackColor = Color.FromArgb(26, 26, 26);
        lv.Zoom = ZoomIcons;
        split.Panel2.Resize += delegate { FitPreviewBox(); };
        split.Panel1.Resize += delegate { PositionTypeAhead(); };

        taTimer.Interval = 1000;                                  // Nautilus 补丁同款：1 秒清前缀
        taTimer.Tick += delegate { TypeAheadReset(true); };
        taPreview.Interval = 220;                                 // 打字停下 220ms 再取缩略图
        taPreview.Tick += delegate { taPreview.Stop(); RenderPreview(); };
        split.MouseUp += delegate { if (pic.Visible) RenderPreview(); };   // 拖完分隔条重新取大图

        // docking：后加的 Top 更靠上 → 顺序为 列表/状态/命令行/工具条/路径
        Controls.Add(split);
        Controls.Add(lblStatus);
        Controls.Add(pnlCmd);
        Controls.Add(pnlTool);
        Controls.Add(pnlPath);

        txtCmd.KeyDown += CmdKeyDown;
        // 点进命令行时，顶部那段 type-ahead 前缀要清掉，别把它当命令
        txtCmd.Enter += delegate { if (taMirror) EndTypeAheadMirror(); };
        // Tab 的官方姿势：PreviewKeyDown 里认成输入键，否则会被当成对话框导航
        txtCmd.PreviewKeyDown += delegate(object s, PreviewKeyDownEventArgs e)
        {
            if (e.KeyCode == Keys.Tab) e.IsInputKey = true;
        };
        // 用户自己改了文本 → 候选循环失效
        txtCmd.TextChanged += delegate
        {
            if (compBusy) return;
            compCands.Clear(); compIdx = -1; compHead = null;
        };
        lv.DoubleClick += delegate { OpenSelected(); };
        lv.KeyDown += LvKeyDown;
        // ListView 自己会吞 WM_CHAR 做原生前缀查找，KeyPress 根本轮不到（实测：状态栏没提示、
        // 浮层不出现，但选中项确实跳了）。所以在 IconList.WndProc 里截住字符，顺带把原生那套关掉。
        lv.TypeChar = delegate(char c)
        {
            if ((Control.ModifierKeys & (Keys.Control | Keys.Alt)) != 0) return false;
            return TypeAheadChar(c);
        };
        lv.ImePosition = delegate { PositionImeAtQuery(); ShowImeCaretAtQuery(); };
        lv.ImeEnd = delegate { Xg.DestroyImeCaret(lv.Handle); ShowImeComposition(""); };
        lv.ImeComposition = ShowImeComposition;
        lv.ImeRequest = HandleImeRequest;
        lv.SelectedIndexChanged += delegate
        {
            UpdateStatus();
            // 输入选择期间先不取缩略图：每敲一个字都同步取图会让打字变卡，
            // 停手 220ms 再渲染一次（预览仍然会跟上，只是晚一点）。
            if (taBuf.Length > 0) { taPreview.Stop(); taPreview.Start(); }
            else RenderPreview();
        };
        lv.Resize += delegate { FitColumns(); };
        lv.SizeChanged += delegate { FitColumns(); };
        lv.ColumnClick += ColumnClick;
        lv.MouseDown += LvMouseDown;
        lv.ContextMenuStrip = menu;

        Shown += delegate
        {
            try { split.SplitterDistance = Math.Max(320, split.Width - (int)(380 * sc)); } catch { }
            FitColumns();
            // Nautilus 式：打开窗口，焦点就在文件列表 → 直接打字就是"输入选择"。
            // 命令行不再抢默认焦点，Ctrl+L（或点命令行）随时回去。
            FocusList();
            Msg("直接输入选择文件 · Ctrl+L 输入命令 · 点列头排序 · F4 切视图");
            // 命令行空着时用 Edit 原生的 cue banner 提示怎么进来（聚焦后自动消失）
            try
            {
                Xg.SendMessageStr(txtCmd.Handle, 0x1501 /*EM_SETCUEBANNER*/,
                                  IntPtr.Zero, "Ctrl+L 输入命令 · Esc 回列表搜索");
            }
            catch { }
            try
            {
                string d = "form=" + ClientSize.Width + "x" + ClientSize.Height +
                           "  lv=" + lv.ClientSize.Width + "x" + lv.ClientSize.Height +
                           "  dpi=" + CreateGraphics().DpiX +
                           "  bounds=" + Bounds.Width + "x" + Bounds.Height +
                           "  cols=" + lv.Columns[0].Width + "," + lv.Columns[1].Width + "," + lv.Columns[2].Width + "," + lv.Columns[3].Width;
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "xg-diag.txt"), d);
            }
            catch { }
        };
        Activated += delegate { if (!txtCmd.Focused && lv.Focused != true) FocusList(); };
        FormClosed += delegate
        {
            Xg.DestroyImeCaret(IntPtr.Zero);
            taTimer.Stop(); taPreview.Stop(); DisposePreviewImage(); ClearBigImages();
        };

        LoadFolder(start);
        undoStack.Clear();                      // 初始定位不算"动作"
        redoStack.Clear();
        lv.HandleCreated += delegate { AttachImageLists(); };
        if (lv.IsHandleCreated) AttachImageLists();
    }

    // ---------------------------------------------------------------- chrome
    void BuildPathBar()
    {
        pnlPath.Dock = DockStyle.Top;
        pnlPath.Height = (int)(32 * scale);
        pnlPath.BackColor = Color.FromArgb(24, 24, 24);
        pnlPath.Padding = new Padding(10, 0, 10, 0);

        crumb.Dock = DockStyle.Fill;
        crumb.FlowDirection = FlowDirection.LeftToRight;
        crumb.WrapContents = false;
        crumb.AutoScroll = false;
        crumb.BackColor = Color.FromArgb(24, 24, 24);
        crumb.Margin = new Padding(0);
        crumb.Padding = new Padding(0);
        pnlPath.Controls.Add(crumb);
    }

    void BuildToolbar()
    {
        pnlTool.Dock = DockStyle.Top;
        pnlTool.Height = (int)(36 * scale);
        pnlTool.BackColor = Color.FromArgb(20, 20, 20);
        pnlTool.Padding = new Padding(8, 0, 0, 0);

        tools.Dock = DockStyle.Fill;
        tools.FlowDirection = FlowDirection.LeftToRight;
        tools.WrapContents = false;
        tools.BackColor = Color.FromArgb(20, 20, 20);
        tools.Padding = new Padding(0);
        pnlTool.Controls.Add(tools);

        btnBack = NavButton("←", "后退  (Backspace / Alt+←)", delegate { GoBack(); FocusList(); });
        btnFwd = NavButton("→", "前进  (Alt+→)", delegate { GoForward(); FocusList(); });
        btnUp = NavButton("↑", "上一级  (Alt+↑)", delegate { GoUp(); FocusList(); });
        btnRefresh = NavButton("⟳", "刷新  (F5)", delegate { Populate(); FocusList(); });
        btnView = NavButton("明细", "切换视图  (F4)", delegate { ToggleView(); FocusList(); });
        btnView.Width = (int)(74 * scale);
        btnView.Font = new Font("Microsoft YaHei UI", 9f * scale);

        btnSize = NavButton(IconLabel(), "图标大小 48 / 96 / 144 / 256  (Ctrl+滚轮 / icon 命令)",
                            delegate { CycleIconSize(); FocusList(); });
        btnSize.Width = (int)(78 * scale);
        btnSize.Font = new Font("Microsoft YaHei UI", 9f * scale);

        tools.Controls.Add(btnBack);
        tools.Controls.Add(btnFwd);
        tools.Controls.Add(btnUp);
        tools.Controls.Add(Sep());
        tools.Controls.Add(btnRefresh);
        tools.Controls.Add(btnView);
        tools.Controls.Add(btnSize);
    }

    string IconLabel() { return iconPx + "px"; }

    Button NavButton(string text, string tipText, EventHandler onClick)
    {
        var b = new Button();
        b.Text = text;
        b.AutoSize = false;
        b.Width = (int)(40 * scale);
        b.Height = (int)(28 * scale);
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(46, 46, 46);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(62, 62, 62);
        b.BackColor = Color.FromArgb(20, 20, 20);
        b.ForeColor = Color.FromArgb(225, 225, 225);
        b.Font = new Font("Segoe UI Symbol", 11f * scale);
        b.Margin = new Padding(0, (int)(4 * scale), (int)(2 * scale), 0);
        b.Cursor = Cursors.Hand;
        b.TabStop = false;
        b.Click += onClick;
        tip.SetToolTip(b, tipText);
        return b;
    }

    Panel Sep()
    {
        var p = new Panel();
        p.Width = 1;
        p.Height = (int)(18 * scale);
        p.BackColor = Color.FromArgb(62, 62, 62);
        p.Margin = new Padding((int)(8 * scale), (int)(9 * scale), (int)(8 * scale), 0);
        return p;
    }

    void BuildCommandLine()
    {
        pnlCmd.Dock = DockStyle.Top;
        pnlCmd.Height = (int)(34 * scale);
        pnlCmd.BackColor = Color.FromArgb(18, 18, 18);
        pnlCmd.Padding = new Padding(8, 5, 8, 5);

        txtCmd.Dock = DockStyle.Fill;
        txtCmd.BorderStyle = BorderStyle.None;
        txtCmd.BackColor = Color.FromArgb(18, 18, 18);
        txtCmd.ForeColor = Color.FromArgb(235, 235, 235);
        txtCmd.Font = new Font("Consolas", 11f * scale);

        lblPrompt.Text = "❯";
        lblPrompt.Dock = DockStyle.Left;
        lblPrompt.Width = (int)(26 * scale);
        lblPrompt.TextAlign = ContentAlignment.MiddleLeft;
        lblPrompt.ForeColor = Color.FromArgb(90, 200, 240);
        lblPrompt.Font = new Font("Consolas", 12f * scale, FontStyle.Bold);
        lblPrompt.BackColor = Color.FromArgb(18, 18, 18);

        pnlCmd.Controls.Add(txtCmd);
        pnlCmd.Controls.Add(lblPrompt);
        txtCmd.BringToFront();
    }

    void BuildListing()
    {
        lv.Dock = DockStyle.Fill;
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.HideSelection = false;
        lv.MultiSelect = true;
        lv.BackColor = Color.FromArgb(30, 30, 30);
        lv.ForeColor = Color.FromArgb(235, 235, 235);
        lv.BorderStyle = BorderStyle.None;
        lv.Columns.Add(ColNames[0], 420);
        lv.Columns.Add(ColNames[1], 150);
        lv.Columns.Add(ColNames[2], 160);
        lv.Columns.Add(ColNames[3], 100, HorizontalAlignment.Right);
        lv.ShowItemToolTips = true;
        lv.OwnerDraw = false;
        lv.View = View.Details;
        UpdateHeaders();
    }

    void BuildPreview()
    {
        pic.Dock = DockStyle.Top;
        pic.Height = PreviewBoxHeight();
        pic.SizeMode = PictureBoxSizeMode.Zoom;
        pic.BackColor = Color.FromArgb(22, 22, 22);
        pic.BorderStyle = BorderStyle.None;

        lblPreview.Dock = DockStyle.Fill;
        lblPreview.BackColor = Color.FromArgb(26, 26, 26);
        lblPreview.ForeColor = Color.FromArgb(210, 210, 210);
        lblPreview.Font = new Font("Microsoft YaHei UI", 9.5f * scale);
        lblPreview.Padding = new Padding(10, 10, 10, 10);
        lblPreview.TextAlign = ContentAlignment.TopLeft;
        lblPreview.AutoEllipsis = true;
    }

    // 输入选择浮层：列表左下角一个小药丸，显示当前前缀和命中数。
    // Nautilus 用工具栏的查询框显示这段文字，xg 不抢命令行，单独放一块。
    Label BuildTypeAhead()
    {
        var l = new Label();
        l.AutoSize = true;
        l.Visible = false;
        l.BackColor = Color.FromArgb(52, 52, 52);
        l.ForeColor = Color.FromArgb(130, 225, 255);
        l.Font = new Font("Consolas", 11f * scale, FontStyle.Bold);
        l.Padding = new Padding((int)(10 * scale), (int)(5 * scale), (int)(10 * scale), (int)(5 * scale));
        l.TextAlign = ContentAlignment.MiddleLeft;
        l.Paint += delegate(object s, PaintEventArgs e)
        {
            using (var pen = new Pen(Color.FromArgb(90, 200, 240)))
                e.Graphics.DrawRectangle(pen, 0, 0, l.Width - 1, l.Height - 1);
        };
        return l;
    }

    void PositionTypeAhead()
    {
        if (lblTypeAhead == null || lblTypeAhead.Parent == null) return;
        Control host = lblTypeAhead.Parent;
        int x = (int)(16 * scale);
        int y = host.ClientSize.Height - lblTypeAhead.Height - (int)(16 * scale);
        if (y < 0) y = 0;
        lblTypeAhead.Location = new Point(x, y);
        lblTypeAhead.BringToFront();
    }

    void ShowTypeAhead(string prefix, int hits)
    {
        if (lblTypeAhead == null) return;
        // 命令行空着 → 直接把前缀显示在顶部（Nautilus 就是在输入条里显示）；
        // 命令行已经有半条命令 → 不动它，用列表左下角的小药丸显示前缀。
        if (prefix.Length > 0 && (txtCmd.TextLength == 0 || taMirror))
        {
            taMirror = true;
            compBusy = true;
            txtCmd.Text = prefix;
            txtCmd.SelectionStart = txtCmd.TextLength;
            compBusy = false;
            txtCmd.ForeColor = Color.FromArgb(150, 220, 255);
            lblPrompt.Text = "⌕";
            lblTypeAhead.Visible = false;
            return;
        }
        string hint = prefix.Length == 0 ? "" : (hits > 0 ? "  " + hits + " 项" : "  无匹配");
        lblTypeAhead.Text = "❯ " + prefix + hint;
        lblTypeAhead.Visible = prefix.Length > 0;
        PositionTypeAhead();
    }

    // 退出"前缀显示在命令行"的状态：清掉那段文字，提示符换回 ❯
    void EndTypeAheadMirror()
    {
        if (!taMirror) return;
        taMirror = false;
        compBusy = true;
        txtCmd.Clear();
        compBusy = false;
        txtCmd.ForeColor = Color.FromArgb(235, 235, 235);
        lblPrompt.Text = "❯";
    }

    // 输入法组合串（拼音）预览：和原生输入框一样，在查询行里实时显示 taBuf + 正在拼的拼音；
    // 只改显示，不参与过滤（过滤仍以已提交的 taBuf 为准）。组合结束清掉预览、恢复已提交查询的显示。
    void ShowImeComposition(string comp)
    {
        try
        {
            if (string.IsNullOrEmpty(comp))
            {
                if (!imeComposing) return;
                imeComposing = false;
                if (taBuf.Length > 0) ApplyTypeAhead();
                else { TypeAheadReset(false); UpdateStatus(); }
                return;
            }
            imeComposing = true;
            string p = taBuf.ToString();
            if (txtCmd.TextLength == 0 || taMirror)
            {
                taMirror = true;
                compBusy = true;
                txtCmd.Text = p + comp;
                txtCmd.SelectionStart = txtCmd.TextLength;
                compBusy = false;
                txtCmd.ForeColor = Color.FromArgb(150, 220, 255);
                lblPrompt.Text = "⌕";
                lblTypeAhead.Visible = false;
            }
            else
            {
                lblTypeAhead.Text = "❯ " + p + comp;
                lblTypeAhead.Visible = true;
                PositionTypeAhead();
            }
        }
        catch { }
    }

    // 输入法组合 / 候选窗跟着查询显示的位置走：在列表里直接打中文（没按 Ctrl+L）时，
    // 候选窗不能按 ListView 的默认位置乱弹——查询显示在顶部命令行（或左下角药丸）就贴到那儿。
    // 查询行在 lv 客户区里的坐标（组合窗 / 候选窗 / 系统 caret 都锚到这里）
    Point QueryImeAnchor()
    {
        Point anchor;
        if (txtCmd.TextLength == 0 || taMirror)
        {
            // 和输入法在原生输入框里的表现对齐：候选窗贴命令行左缘（窗口内边距），紧挨查询行下方
            anchor = pnlCmd.PointToScreen(new Point((int)(8 * scale), pnlCmd.ClientSize.Height / 2));
        }
        else
        {
            PositionTypeAhead();
            anchor = lblTypeAhead.PointToScreen(new Point((int)(8 * scale), lblTypeAhead.Height / 2));
        }
        Point p = lv.PointToClient(anchor);
        if (p.Y < 0) p.Y = 0;              // 系统 caret 不要给负数坐标（IME 可能不认）
        return p;
    }

    void PositionImeAtQuery()
    {
        if (lv == null || !lv.IsHandleCreated) return;
        try
        {
            Point p = QueryImeAnchor();
            Xg.SetImeWindowPos(lv.Handle, p.X, p.Y, 0);
        }
        catch { }
    }

    // 中文输入法（微软拼音）按系统 caret 定位候选窗；列表没有 caret，组合期间临时建一个
    void ShowImeCaretAtQuery()
    {
        if (lv == null || !lv.IsHandleCreated) return;
        try
        {
            Point p = QueryImeAnchor();
            Xg.ShowImeCaret(lv.Handle, p.X, p.Y, 1);   // 窄 caret：候选窗紧贴列表顶边（和命令行自然输入一致）
        }
        catch { }
    }

    // IME 问位置（WM_IME_REQUEST）→ 按查询行的锚点回答
    bool HandleImeRequest(int wparam, IntPtr lparam)
    {
        try
        {
            Point p = QueryImeAnchor();
            return Xg.FillImeRequest(wparam, lparam, lv, p,
                0, 1);
        }
        catch { return false; }
    }

    // 预览图区：吃满右栏高度（下方留出信息文本的位置），窗口/分隔条变大它就变大
    int PreviewBoxHeight()
    {
        int panelH = split.Panel2.ClientSize.Height;
        if (panelH < 80) panelH = (int)(420 * scale);
        int infoH = (int)(120 * scale);
        int h = panelH - infoH;
        int min = (int)(160 * scale);
        return h < min ? min : h;
    }

    ContextMenuStrip NewMenu()
    {
        var m = new ContextMenuStrip();
        m.Renderer = new ToolStripProfessionalRenderer(new DarkMenuTable());
        m.ShowImageMargin = false;
        m.BackColor = Color.FromArgb(32, 32, 32);
        m.ForeColor = Color.FromArgb(235, 235, 235);
        return m;
    }

    void BuildMenu()
    {
        menu = NewMenu();
        bgMenu = NewMenu();

        // ---- 选中项的右键（对齐资源管理器"显示更多选项"里常用的那些）
        miOpen = MenuItem("打开", "Enter", delegate { OpenSelected(); });
        miOpenAs = MenuItem("打开方式…", null, delegate { OpenWithDialog(); });
        miOpenWith = MenuItem("用系统程序打开", null, delegate { OpenWithSystem(); });
        miExploreHere = MenuItem("在资源管理器中打开", null, delegate { ExploreSelectedFolder(); });
        miExplorer = MenuItem("在资源管理器中显示", null, delegate { RevealInExplorer(); });
        miTerm = MenuItem("在此处打开终端", null, delegate { OpenTerminal(); });
        miCopyFile = MenuItem("复制", "Ctrl+C", delegate { CopySelected(false); });
        miCutFile = MenuItem("剪切", "Ctrl+X", delegate { CopySelected(true); });
        miPasteHere = MenuItem("粘贴到此处", null, delegate { PasteIntoSelectedFolder(); });
        miCopyPath = MenuItem("复制路径", "Ctrl+Shift+C", delegate { CopyPaths(); });
        miCopyName = MenuItem("复制名称", null, delegate { CopyNames(); });
        miShortcut = MenuItem("创建快捷方式", null, delegate { CreateShortcut(); });
        miRename = MenuItem("重命名", "F2", delegate { RenameSelected(); });
        miDelete = MenuItem("移到回收站", "Delete", delegate { DeleteSelected(false); });
        miPerma = MenuItem("永久删除", "Shift+Delete", delegate { DeleteSelected(true); });
        miProps = MenuItem("属性", "Alt+Enter", delegate { ShowProperties(); });

        menu.Items.Add(miOpen);
        menu.Items.Add(miOpenAs);
        menu.Items.Add(miOpenWith);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miExploreHere);
        menu.Items.Add(miExplorer);
        menu.Items.Add(miTerm);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miCopyFile);
        menu.Items.Add(miCutFile);
        menu.Items.Add(miPasteHere);
        menu.Items.Add(miCopyPath);
        menu.Items.Add(miCopyName);
        menu.Items.Add(miShortcut);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miRename);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miDelete);
        menu.Items.Add(miPerma);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miProps);

        menu.Opening += delegate
        {
            var sel = Selected();
            int n = sel.Count;
            var it = n == 1 ? sel[0] : null;
            bool anyFile = false, allFs = n > 0, sameParent = n > 0;
            string parent = null;
            foreach (var x in sel)
            {
                if (!x.IsFolder && x.Path != null) anyFile = true;
                if (!Xg.IsFs(x.Path)) { allFs = false; continue; }
                string p = null;
                try { p = Path.GetDirectoryName(x.Path); } catch { }
                if (parent == null) parent = p;
                else if (!string.Equals(parent, p, StringComparison.CurrentCultureIgnoreCase)) sameParent = false;
            }
            if (sameParent && parent == null && n > 1) sameParent = false;   // 盘根没有父目录，多选时定位不了
            bool folder = it != null && it.IsFolder && Xg.IsFs(it.Path);

            miOpen.Enabled = n > 0;
            miOpen.Text = n > 1 ? "打开 (" + n + " 项)" : "打开";
            miOpenAs.Enabled = it != null && !it.IsFolder && Xg.IsFs(it.Path);
            miOpenWith.Enabled = anyFile;
            miExploreHere.Visible = folder;
            miExploreHere.Enabled = folder;
            miExplorer.Enabled = n > 0 && allFs && sameParent;
            miTerm.Enabled = n <= 1;
            miTerm.Text = it != null && it.IsFolder ? "在此处打开终端" : "在所在目录打开终端";
            miCopyFile.Enabled = n > 0 && allFs;
            miCutFile.Enabled = n > 0 && allFs;
            miPasteHere.Visible = folder;
            miPasteHere.Enabled = folder && ClipboardHasFiles();
            miCopyPath.Enabled = n > 0;
            miCopyName.Enabled = n > 0;
            miShortcut.Enabled = it != null && Xg.IsFs(it.Path) && Xg.IsFs(curPath);
            miRename.Enabled = it != null && Xg.IsFs(it.Path);
            miDelete.Enabled = n > 0;
            miPerma.Enabled = n > 0;
            miProps.Enabled = it != null;
        };

        // ---- 空白处右键：对"当前文件夹"本身的操作（资源管理器里空白处的菜单）
        bgUndo = MenuItem("撤销", "Ctrl+Z", delegate { UndoLast(); });
        bgRedo = MenuItem("重做", "Ctrl+Shift+Z", delegate { RedoLast(); });
        bgRefresh = MenuItem("刷新", "F5", delegate { Populate(); });
        bgPaste = MenuItem("粘贴", "Ctrl+V", delegate { PasteClipboard(); });
        bgNewFolder = MenuItem("新建文件夹", null, delegate { NewItem(true); });
        bgNewFile = MenuItem("新建文本文档", null, delegate { NewItem(false); });
        bgSelectAll = MenuItem("全选", "Ctrl+A", delegate { SelectAll(); });
        bgTerm = MenuItem("在此处打开终端", null, delegate { OpenTerminal(); });
        bgExplorer = MenuItem("在资源管理器中打开", null, delegate { OpenCurrentInExplorer(); });
        bgProps = MenuItem("属性", null, delegate { ShowFolderProperties(); });

        bgMenu.Items.Add(bgUndo);
        bgMenu.Items.Add(bgRedo);
        bgMenu.Items.Add(new ToolStripSeparator());
        bgMenu.Items.Add(bgRefresh);
        bgMenu.Items.Add(new ToolStripSeparator());
        bgMenu.Items.Add(bgPaste);
        bgMenu.Items.Add(bgNewFolder);
        bgMenu.Items.Add(bgNewFile);
        bgMenu.Items.Add(new ToolStripSeparator());
        bgMenu.Items.Add(bgSelectAll);
        bgMenu.Items.Add(new ToolStripSeparator());
        bgMenu.Items.Add(bgTerm);
        bgMenu.Items.Add(bgExplorer);
        bgMenu.Items.Add(new ToolStripSeparator());
        bgMenu.Items.Add(bgProps);

        bgMenu.Opening += delegate
        {
            bool fs = Xg.IsFs(curPath);
            bgUndo.Enabled = undoStack.Count > 0;
            bgRedo.Enabled = redoStack.Count > 0;
            bgRefresh.Enabled = true;
            bgPaste.Enabled = fs && ClipboardHasFiles();
            bgNewFolder.Enabled = fs;
            bgNewFile.Enabled = fs;
            bgSelectAll.Enabled = lv.Items.Count > 0;
            bgTerm.Enabled = fs;
            bgExplorer.Enabled = fs;
            bgProps.Enabled = curPath.Length > 0;
        };
    }

    ToolStripMenuItem MenuItem(string text, string keys, EventHandler h)
    {
        var m = new ToolStripMenuItem(text);
        m.ForeColor = Color.FromArgb(235, 235, 235);
        m.BackColor = Color.FromArgb(32, 32, 32);
        if (keys != null) m.ShortcutKeyDisplayString = keys;
        m.Click += h;
        return m;
    }

    void FocusList()
    {
        // 搜索 0 命中时 lv.Items 是空的，但焦点仍该回列表（好继续改查询）
        if (lv.Items.Count > 0 || filtering) lv.Focus();
        else txtCmd.Focus();
    }

    // Ctrl+L 回命令行；Ctrl+F 回列表继续输入搜索（Nautilus 的 Ctrl+F 也是搜索）
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.L)) { FocusCommand(); return true; }
        if (keyData == (Keys.Control | Keys.F)) { FocusList(); return true; }
        // Ctrl+Z 撤销 / Ctrl+Shift+Z、Ctrl+Y 重做：命令行正在写字时让 TextBox 自己撤销文本
        bool ctrl = (keyData & Keys.Control) == Keys.Control;
        bool shift = (keyData & Keys.Shift) == Keys.Shift;
        Keys key = keyData & Keys.KeyCode;
        if (ctrl && key == Keys.Z && !(txtCmd.Focused && txtCmd.TextLength > 0))
        {
            if (shift) RedoLast(); else UndoLast();
            return true;
        }
        if (ctrl && key == Keys.Y && !(txtCmd.Focused && txtCmd.TextLength > 0)) { RedoLast(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // 焦点通常在命令行，滚轮本该滚列表，所以要自己转发（WM_MOUSEWHEEL 只发给焦点窗口）
    const int WM_MOUSEWHEEL = 0x020A;

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != WM_MOUSEWHEEL) return false;
        if (!lv.IsHandleCreated || m.HWnd == lv.Handle) return false;
        // 有模态弹窗（hist / help / 看图 / MessageBox）时主窗口被禁用、不是活动窗口：
        // 滚轮别被抢去滚背后的列表（否则 hist 列表两指上下划会被这里吞掉）
        if (!Enabled || Form.ActiveForm != this) return false;
        Rectangle r;
        try { r = lv.RectangleToScreen(lv.ClientRectangle); } catch { return false; }
        if (!r.Contains(Cursor.Position)) return false;
        try { Xg.SendMessage(lv.Handle, WM_MOUSEWHEEL, m.WParam, m.LParam); }
        catch { return false; }
        return true;
    }

    // ---------------------------------------------------------------- path bar
    void UpdatePathBar()
    {
        crumb.SuspendLayout();
        while (crumb.Controls.Count > 0)
        {
            Control c = crumb.Controls[0];
            crumb.Controls.RemoveAt(0);
            c.Dispose();
        }

        if (rootsView)
        {
            crumb.Controls.Add(Crumb("命名空间根", null, true));
        }
        else if (curPath.Length == 0 || curPath.StartsWith("::") || curPath.StartsWith("shell:"))
        {
            // 虚拟命名空间（此电脑 / 回收站 …）没有可拆的上级路径：只画名字，
            // GUID 收进 tooltip——初始界面第一眼不该是一串 ::{20D04FE0-…}
            var l = new Label();
            l.Text = curPath.Length == 0 ? "(未定位)" : curName;
            l.AutoSize = false;
            l.Height = crumb.Height > 10 ? crumb.Height : (int)(26 * scale);
            l.Width = Math.Max(200, crumb.Width - 4);
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.ForeColor = Color.FromArgb(238, 238, 238);
            l.Font = crumbFont;
            l.BackColor = Color.Transparent;
            if (curPath.Length > 0) tip.SetToolTip(l, curName + "\n" + curPath);
            crumb.Controls.Add(l);
        }
        else
        {
            var segs = SplitPath(curPath);
            for (int i = 0; i < segs.Count; i++)
            {
                if (i > 0) crumb.Controls.Add(CrumbSeparator());
                crumb.Controls.Add(Crumb(segs[i].Key, segs[i].Value, i == segs.Count - 1));
            }
        }
        crumb.ResumeLayout();
    }

    static List<KeyValuePair<string, string>> SplitPath(string p)
    {
        var res = new List<KeyValuePair<string, string>>();
        if (p.StartsWith("\\\\"))
        {
            var parts = p.Substring(2).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) { res.Add(new KeyValuePair<string, string>(p, p)); return res; }
            string acc = "\\\\" + parts[0];
            res.Add(new KeyValuePair<string, string>("\\\\" + parts[0], acc));
            if (parts.Length > 1)
            {
                acc += "\\" + parts[1];
                res.Add(new KeyValuePair<string, string>(parts[1], acc));
                for (int i = 2; i < parts.Length; i++)
                {
                    acc += "\\" + parts[i];
                    res.Add(new KeyValuePair<string, string>(parts[i], acc));
                }
            }
            return res;
        }
        var ps = p.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (ps.Length == 0) { res.Add(new KeyValuePair<string, string>(p, p)); return res; }
        string curTarget = ps[0] + "\\";
        res.Add(new KeyValuePair<string, string>(ps[0] + "\\", curTarget));
        for (int i = 1; i < ps.Length; i++)
        {
            curTarget = curTarget.TrimEnd('\\') + "\\" + ps[i];
            res.Add(new KeyValuePair<string, string>(ps[i], curTarget));
        }
        return res;
    }

    LinkLabel Crumb(string text, string target, bool last)
    {
        var l = new LinkLabel();
        l.Text = text;
        l.AutoSize = false;
        int w = TextRenderer.MeasureText(text, crumbFont).Width + (int)(10 * scale);
        int h = (int)(24 * scale);
        l.Size = new Size(w, h);
        l.Margin = new Padding(0, Math.Max(0, ((int)(32 * scale) - h) / 2 - 1), 0, 0);
        l.TextAlign = ContentAlignment.MiddleLeft;
        l.LinkBehavior = LinkBehavior.HoverUnderline;
        l.Font = crumbFont;
        l.BackColor = Color.Transparent;
        l.LinkColor = Color.FromArgb(120, 220, 255);
        l.ActiveLinkColor = Color.White;
        l.VisitedLinkColor = Color.FromArgb(120, 220, 255);
        if (last || target == null)
        {
            l.Enabled = false;
            l.DisabledLinkColor = Color.FromArgb(238, 238, 238);
        }
        else
        {
            l.LinkClicked += delegate { LoadFolder(target); };
        }
        return l;
    }

    Label CrumbSeparator()
    {
        var l = new Label();
        l.Text = "›";
        l.AutoSize = false;
        l.Size = new Size((int)(14 * scale), (int)(24 * scale));
        l.Margin = new Padding(0, Math.Max(0, ((int)(32 * scale) - l.Height) / 2 - 1), 0, 0);
        l.TextAlign = ContentAlignment.MiddleCenter;
        l.ForeColor = Color.FromArgb(120, 120, 120);
        l.BackColor = Color.Transparent;
        l.Font = crumbFont;
        return l;
    }

    // ---------------------------------------------------------------- listing
    void AttachImageLists()
    {
        if (!lv.IsHandleCreated) return;
        if (!details) return;
        IntPtr large = Xg.SystemImageList(Xg.SHGFI_LARGEICON);
        IntPtr small = Xg.SystemImageList(Xg.SHGFI_SMALLICON);
        Xg.SendMessage(lv.Handle, Xg.LVM_SETIMAGELIST, (IntPtr)Xg.LVSIL_NORMAL, large);
        Xg.SendMessage(lv.Handle, Xg.LVM_SETIMAGELIST, (IntPtr)Xg.LVSIL_SMALL, small);
    }

    void FitColumns()
    {
        if (!details) return;
        int w = lv.ClientSize.Width;
        if (w < 260) return;
        int dateW = (int)(185 * scale), typeW = (int)(190 * scale), sizeW = (int)(90 * scale);
        int nameW = w - dateW - typeW - sizeW - 24;
        if (nameW < 180) nameW = 180;
        lv.Columns[0].Width = nameW;
        lv.Columns[1].Width = dateW;
        lv.Columns[2].Width = typeW;
        lv.Columns[3].Width = sizeW;
    }

    void UpdateHeaders()
    {
        for (int i = 0; i < lv.Columns.Count && i < ColNames.Length; i++)
            lv.Columns[i].Text = ColNames[i] + (i == sortCol ? (sortAsc ? "  ▲" : "  ▼") : "");
    }

    void ApplySort(List<Xg.Item> list)
    {
        list.Sort(new Xg.ItemComparer(sortCol, sortAsc));
    }

    void ColumnClick(object sender, ColumnClickEventArgs e)
    {
        if (!details) return;
        UiState before = CaptureUiState();
        if (e.Column == sortCol) sortAsc = !sortAsc;
        else { sortCol = e.Column; sortAsc = true; }
        UpdateHeaders();
        ResortRows();
        Msg("排序：" + ColNames[sortCol] + (sortAsc ? " 升序" : " 降序"));
        PushUiUndo(before, "排序：" + ColNames[sortCol] + (sortAsc ? " 升序" : " 降序"));
    }

    void ResortRows()
    {
        ApplySort(items);
        if (filtering) ApplySort(allItems);   // 恢复列表时也按当前列头排序
        RenderRows();
    }

    // 右键：点在哪一项就选它（多选时保留已在选区里的那一批）；点空白清空选区，改出"当前文件夹"菜单。
    // 必须在 WM_CONTEXTMENU 之前定好 ContextMenuStrip，所以放 MouseDown：WinForms 先发
    // MouseDown/Up 事件，原生 ListView 之后才把 WM_CONTEXTMENU 交回来。
    void LvMouseDown(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right) return;
        var hit = lv.GetItemAt(e.X, e.Y);
        if (hit != null)
        {
            if (!hit.Selected)
            {
                lv.SelectedItems.Clear();
                hit.Selected = true;
                hit.Focused = true;
            }
            lv.ContextMenuStrip = menu;
        }
        else
        {
            lv.SelectedItems.Clear();
            lv.ContextMenuStrip = bgMenu;
        }
    }

    // 键盘的菜单键（Apps）：有选区走选中项菜单，没有选区走空白处菜单
    void ShowContextForSelection()
    {
        if (Selected().Count > 0)
        {
            lv.ContextMenuStrip = menu;
            ListViewItem f = lv.FocusedItem != null ? lv.FocusedItem : lv.SelectedItems[0];
            menu.Show(lv, new Point(Math.Max(0, f.Bounds.Left + 4), Math.Max(0, f.Bounds.Bottom)));
        }
        else
        {
            lv.ContextMenuStrip = bgMenu;
            bgMenu.Show(lv, new Point(24, 24));
        }
    }

    // ---------------------------------------------------------------- folder
    void LoadFolder(string path)
    {
        UiState beforeUi = suppressUndo ? null : CaptureUiState();
        dynamic f = null;
        try
        {
            path = (path ?? "").Trim().Trim('"');
            if (path.Length == 0) path = Xg.ThisPC;          // 空 = 此电脑，和启动默认一致
            if (path == ".") path = Environment.CurrentDirectory;

            if (path == "..") { try { f = cur.ParentFolder; } catch { f = null; } }
            else if (path == "-")
            {
                if (back.Count == 0) { Msg("没有历史"); return; }
                string p = back[back.Count - 1]; back.RemoveAt(back.Count - 1);
                f = Xg.shell.NameSpace(p);
            }
            else
            {
                bool abs = path.StartsWith("::") || path.Contains(":\\") || path.StartsWith("\\\\") ||
                           path.StartsWith("shell:") || (path.Length == 2 && path[1] == ':');
                if (abs) f = Xg.shell.NameSpace(path);
                if (f == null && Path.IsPathRooted(path)) f = Xg.shell.NameSpace(path);
                if (f == null)
                {
                    try
                    {
                        dynamic it = cur.ParseName(path);
                        if (it != null && (bool)it.IsFolder) f = Xg.shell.NameSpace((string)it.Path);
                    }
                    catch { }
                }
                if (f == null)
                {
                    try
                    {
                        foreach (var c in ReadAll())
                        {
                            if (!c.IsFolder) continue;
                            if (string.Equals(c.Name, path, StringComparison.CurrentCultureIgnoreCase))
                            { f = Xg.shell.NameSpace((string)c.Path); break; }
                        }
                    }
                    catch { }
                }
            }
            if (f == null) { Msg("没有这个位置: " + path); return; }

            string np = (string)f.Self.Path;
            if (curPath != "" && np != curPath)
            {
                if (!suppressHistory) { back.Add(curPath); forward.Clear(); }
            }
            string prevPath = curPath;
            cur = f;
            curPath = np;
            try { curName = (string)f.Self.Name; } catch { curName = np; }
            if (np != prevPath && !suppressTouch) History.Touch(np);   // 只记真正换了地方，F5 不刷次数
            Populate();
            if (beforeUi != null && !suppressUndo && np != prevPath)
                PushUiUndo(beforeUi, "前往 " + curName);
        }
        catch (Exception e) { Msg(e.Message); }
    }

    List<Xg.Item> ReadAll()
    {
        try { return Xg.ReadFolder(cur); }
        catch { cur = Xg.shell.NameSpace(curPath); return Xg.ReadFolder(cur); }
    }

    void Populate()
    {
        rootsView = false;
        // 换目录/刷新后前缀和过滤都作废；allItems 是"当前目录的完整列表"，
        // 过滤（ta search）只是把 items 指向它的一个子集。
        taBuf.Clear(); taTimer.Stop(); EndTypeAheadMirror();
        filtering = false;
        allItems = ReadAll();
        items = allItems;
        ApplySort(items);
        Text = curName + " — xg";
        UpdatePathBar();
        ApplyView();
        if (lv.Items.Count > 0 && lv.SelectedItems.Count == 0) lv.Items[0].Selected = true;
    }

    void ApplyView()
    {
        if (details)
        {
            lv.View = View.Details;
            lv.LargeImageList = null;
            ClearBigImages();          // 明细视图不需要 96px 位图，别占着内存
            AttachImageLists();
        }
        else
        {
            lv.View = View.LargeIcon;
        }
        UpdateHeaders();
        RenderRows();
        FitColumns();
        btnView.Text = details ? "明细" : "图标";
        if (btnSize != null) btnSize.Text = IconLabel();
    }

    void RenderRows()
    {
        var selectedNames = new HashSet<string>();
        foreach (ListViewItem r in lv.SelectedItems) selectedNames.Add(r.Text);

        if (!details) BuildBigImages();

        lv.BeginUpdate();
        lv.Items.Clear();
        int idx = 0;
        foreach (var it in items)
        {
            var row = new ListViewItem(it.Name);
            row.SubItems.Add(it.Modified == DateTime.MinValue || it.Modified.Year < 1900 ? "" : it.Modified.ToString("yyyy-MM-dd HH:mm"));
            row.SubItems.Add(it.Type ?? "");
            row.SubItems.Add(it.IsFolder ? "" : Xg.Human(it.Size));
            row.ImageIndex = details ? it.IconSmall : idx;
            row.Tag = it;
            row.ToolTipText = it.Path ?? it.Name;
            lv.Items.Add(row);
            idx++;
        }
        lv.EndUpdate();

        if (selectedNames.Count > 0)
        {
            lv.BeginUpdate();
            foreach (ListViewItem r in lv.Items)
                if (selectedNames.Contains(r.Text)) r.Selected = true;
            lv.EndUpdate();
        }

        UpdateStatus();
        FitColumns();
        BeginInvoke((Action)delegate { FitColumns(); });
    }

    // ImageList 不复制位图：加进去的 Image 必须一直活着，直到列表被丢弃。
    void ClearBigImages()
    {
        if (lv.LargeImageList == ilBig) lv.LargeImageList = null;
        foreach (var im in bigImages) { try { im.Dispose(); } catch { } }
        bigImages.Clear();
        try { ilBig.Dispose(); } catch { }
        ilBig = new ImageList();
    }

    void BuildBigImages()
    {
        int px = (int)(iconPx * scale);
        if (px < 32) px = 32;
        if (px > 256) px = 256;

        ClearBigImages();
        ilBig.ColorDepth = ColorDepth.Depth32Bit;
        ilBig.ImageSize = new Size(px, px);

        // 超大图标很吃内存，缩略图数量随尺寸收缩
        int thumbCap = px >= 256 ? 120 : px >= 144 ? 300 : 400;

        int thumbs = 0;
        foreach (var it in items)
        {
            Image img = null;
            try
            {
                if (it.Path != null && !it.IsFolder && File.Exists(it.Path) && thumbs < thumbCap)
                {
                    Image raw = Xg.Thumbnail(it.Path, px * 2);
                    if (raw != null)
                    {
                        img = Xg.FitSquare(raw, px);
                        raw.Dispose();
                        thumbs++;
                    }
                }
                if (img == null) img = Xg.IconBitmap(it.Path, it.IsFolder, px);
            }
            catch { }
            if (img == null) img = new Bitmap(px, px);
            bigImages.Add(img);          // 由 bigImages 持有；不要在这里 Dispose
            ilBig.Images.Add(img);
        }

        if (!details)
        {
            lv.LargeImageList = ilBig;
            if (lv.IsHandleCreated)
            {
                // 间距别太肥，否则 256px 时右栏只排得下 2 列
                int sp = px + (int)(34 * scale);
                int packed = (sp & 0xFFFF) | ((sp & 0xFFFF) << 16);
                Xg.SendMessage(lv.Handle, Xg.LVM_SETICONSPACING, IntPtr.Zero, new IntPtr(packed));
            }
        }
    }

    static readonly string[] TextExt = { ".txt", ".md", ".cs", ".json", ".xml", ".yml", ".yaml",
        ".ini", ".log", ".ps1", ".cmd", ".bat", ".py", ".js", ".ts", ".html", ".css", ".csv", ".sql" };

    void DisposePreviewImage()
    {
        Image old = pic.Image;
        pic.Image = null;
        if (old != null) { try { old.Dispose(); } catch { } }
    }

    void RenderPreview()
    {
        DisposePreviewImage();
        pic.Visible = false;
        lblPreview.Text = "";

        if (lv.SelectedItems.Count != 1) return;
        var it = lv.SelectedItems[0].Tag as Xg.Item;
        if (it == null) return;

        string ext = (it.Path == null ? "" : Path.GetExtension(it.Path).ToLowerInvariant());
        var lines = new List<string>();
        lines.Add(it.Name);
        if (it.Path != null) lines.Add(it.Path);
        lines.Add((it.Type ?? "") + (it.IsFolder ? "   目录" : "   " + Xg.Human(it.Size)));
        if (it.Modified != DateTime.MinValue) lines.Add(it.Modified.ToString("yyyy-MM-dd HH:mm:ss"));

        if (it.IsFolder)
        {
            try
            {
                int n = 0;
                bool more = false;
                foreach (var c in Xg.ReadFolder(Xg.shell.NameSpace(it.Path)))
                {
                    n++;
                    if (n >= 2000) { more = true; break; }
                }
                lines.Add(more ? "2000+ 项" : n + " 项");
            }
            catch { }
            lblPreview.Text = string.Join("\n", lines.ToArray());
            return;
        }

        // 1) 图片 / 视频 / PDF：走系统缩略图，尺寸跟着预览栏走（相片想看多大就拉多大）
        bool isText = TextExt.Contains(ext);
        Image img = null;
        if (!isText && it.Path != null && File.Exists(it.Path))
        {
            int h = PreviewBoxHeight();
            int w = split.Panel2.ClientSize.Width - 4;
            int box = Math.Min(w, h);
            if (box < 120) box = 120;
            if (box > 1024) box = 1024;
            pic.Height = h;
            img = Xg.Thumbnail(it.Path, box);
        }
        if (img != null)
        {
            pic.Image = img;
            pic.Visible = true;
        }

        // 2) 文本：读前若干行
        if (img == null && it.Path != null && isText)
        {
            try
            {
                var sb = new StringBuilder();
                using (var sr = new StreamReader(it.Path, Encoding.UTF8, true))
                {
                    for (int i = 0; i < 120 && !sr.EndOfStream; i++)
                    {
                        string line = sr.ReadLine();
                        if (line == null) break;
                        if (line.Length > 400) line = line.Substring(0, 400) + " …";
                        sb.AppendLine(line);
                    }
                }
                lines.Add("");
                lines.Add("────");
                lines.Add(sb.ToString());
            }
            catch { }
        }

        lblPreview.Text = string.Join("\n", lines.ToArray());
    }

    void UpdateStatus()
    {
        int n = lv.Items.Count;
        int sel = lv.SelectedItems.Count;
        string s = n + " 项   ·   " + ColNames[sortCol] + (sortAsc ? " ↑" : " ↓");
        if (sel == 1)
        {
            var it = lv.SelectedItems[0].Tag as Xg.Item;
            if (it != null) s += "   ·   " + it.Name + (it.IsFolder ? "  <目录>" : "   " + Xg.Human(it.Size));
        }
        else if (sel > 1) s += "   ·   已选 " + sel + " 项";
        lblStatus.Text = s;
    }

    void Msg(string s) { lblStatus.Text = "  " + s; }

    // ---------------------------------------------------------------- selection helpers
    List<Xg.Item> Selected()
    {
        var list = new List<Xg.Item>();
        foreach (ListViewItem row in lv.SelectedItems)
        {
            var it = row.Tag as Xg.Item;
            if (it != null) list.Add(it);
        }
        return list;
    }

    Xg.Item SelectedOne()
    {
        if (lv.SelectedItems.Count != 1) return null;
        return lv.SelectedItems[0].Tag as Xg.Item;
    }

    // ---------------------------------------------------------------- actions
    // ---------------------------------------------------------------- 撤销 / 重做
    void PushUndo(string label, Func<string> undo, Func<string> redo)
    {
        var op = new UndoOp();
        op.Label = label; op.Undo = undo; op.Redo = redo;
        undoStack.Add(op);
        if (undoStack.Count > 100) undoStack.RemoveAt(0);
        redoStack.Clear();
    }

    static bool SameList(List<string> a, List<string> b)
    {
        if (a == null || b == null) return a == b;
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }

    UiState CaptureUiState()
    {
        var st = new UiState();
        st.Roots = rootsView;
        st.Path = curPath;
        st.Back = new List<string>(back);
        st.Forward = new List<string>(forward);
        st.Details = details;
        st.IconPx = iconPx;
        st.SortCol = sortCol;
        st.SortAsc = sortAsc;
        st.TaSearch = taSearch;
        st.Selected = new List<string>();
        foreach (var it in Selected())
            if (it != null && it.Path != null) st.Selected.Add(it.Path);
        return st;
    }

    static bool SameUiState(UiState a, UiState b)
    {
        return a.Roots == b.Roots && a.Path == b.Path && a.Details == b.Details && a.IconPx == b.IconPx &&
               a.SortCol == b.SortCol && a.SortAsc == b.SortAsc && a.TaSearch == b.TaSearch &&
               SameList(a.Back, b.Back) && SameList(a.Forward, b.Forward) && SameList(a.Selected, b.Selected);
    }

    // 界面动作入栈：before 是动作前的快照，动作做完后抓 after；没变化就不记
    void PushUiUndo(UiState before, string label)
    {
        if (suppressUndo || before == null) return;
        UiState after = CaptureUiState();
        if (SameUiState(before, after)) return;
        var op = new UndoOp();
        op.Label = label;
        op.Ui = true;
        op.Undo = delegate { return ApplyUiState(before); };
        op.Redo = delegate { return ApplyUiState(after); };
        undoStack.Add(op);
        if (undoStack.Count > 100) undoStack.RemoveAt(0);
        redoStack.Clear();
    }

    // 恢复界面快照：目录、导航历史、视图/排序/图标大小/ta 模式、选中项一起回去
    string ApplyUiState(UiState st)
    {
        bool oldUndo = suppressUndo, oldHist = suppressHistory, oldTouch = suppressTouch;
        suppressUndo = true;
        suppressHistory = true;
        suppressTouch = true;
        try
        {
            details = st.Details;
            iconPx = st.IconPx;
            sortCol = st.SortCol;
            sortAsc = st.SortAsc;
            taSearch = st.TaSearch;
            if (btnSize != null) btnSize.Text = IconLabel();
            back.Clear();
            foreach (var p in st.Back) back.Add(p);
            forward.Clear();
            foreach (var p in st.Forward) forward.Add(p);
            if (st.Roots) Roots();
            else LoadFolder(st.Path);
            if (st.Selected != null && st.Selected.Count > 0) SelectPaths(st.Selected);
            else { lv.SelectedItems.Clear(); UpdateStatus(); }
            return (string)null;
        }
        catch (Exception ex) { return ex.Message; }
        finally
        {
            suppressUndo = oldUndo;
            suppressHistory = oldHist;
            suppressTouch = oldTouch;
        }
    }

    void UndoLast()
    {
        if (undoStack.Count == 0) { Msg("没有可撤销的操作"); return; }
        UndoOp op = undoStack[undoStack.Count - 1];
        string err = null;
        try { err = op.Undo(); } catch (Exception ex) { err = ex.Message; }
        if (!string.IsNullOrEmpty(err)) { Msg("撤销失败: " + op.Label + " —— " + err); return; }
        undoStack.RemoveAt(undoStack.Count - 1);
        redoStack.Add(op);
        if (!op.Ui) Populate();
        Msg("已撤销: " + op.Label + "（Ctrl+Shift+Z 重做）");
    }

    void RedoLast()
    {
        if (redoStack.Count == 0) { Msg("没有可重做的操作"); return; }
        UndoOp op = redoStack[redoStack.Count - 1];
        string err = null;
        try { err = op.Redo(); } catch (Exception ex) { err = ex.Message; }
        if (!string.IsNullOrEmpty(err)) { Msg("重做失败: " + op.Label + " —— " + err); return; }
        redoStack.RemoveAt(redoStack.Count - 1);
        undoStack.Add(op);
        if (!op.Ui) Populate();
        Msg("已重做: " + op.Label + "（Ctrl+Z 撤销）");
    }

    // 移到回收站（撤销/重做复制、新建时用），成功返回 true
    static bool RecyclePath(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else if (File.Exists(path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else return false;
            return !Exists(path);
        }
        catch { return false; }
    }

    // 从回收站按"原目录 + 名字"还原（System.Recycle.DeletedFrom）。
    // 回收站项的动词名是本地化的（中文"还原(&E)"、英文 Restore…），只能按名字匹配再 DoIt。
    static bool RestoreFromRecycleBin(string originalPath)
    {
        try
        {
            string dir = Path.GetDirectoryName(originalPath);
            string name = Path.GetFileName(originalPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return false;
            dynamic rb = Xg.shell.NameSpace(10);
            if (rb == null) return false;
            string wantDir = dir.TrimEnd('\\');
            foreach (dynamic it in rb.Items())
            {
                try
                {
                    string nm = (string)it.Name;
                    if (!string.Equals(nm, name, StringComparison.OrdinalIgnoreCase)) continue;
                    string from = (string)it.ExtendedProperty("System.Recycle.DeletedFrom");
                    if (!string.Equals((from ?? "").TrimEnd('\\'), wantDir, StringComparison.OrdinalIgnoreCase)) continue;
                    dynamic verbs = it.Verbs();
                    if (verbs == null) continue;
                    foreach (dynamic v in verbs)
                    {
                        string vn = (string)v.Name;
                        if (string.IsNullOrEmpty(vn)) continue;
                        string low = vn.ToLowerInvariant();
                        if (vn.IndexOf("还原") >= 0 || vn.IndexOf("還原") >= 0 || vn.IndexOf("恢复") >= 0 ||
                            vn.IndexOf("復原") >= 0 || vn.IndexOf("復元") >= 0 ||
                            vn.IndexOf("원래대로") >= 0 ||
                            low.IndexOf("restore") >= 0 || low.IndexOf("rétablir") >= 0 ||
                            low.IndexOf("wiederherstellen") >= 0 || low.IndexOf("восстанов") >= 0 ||
                            low.IndexOf("restablecer") >= 0 || low.IndexOf("ripristina") >= 0 ||
                            low.IndexOf("przywró") >= 0 || low.IndexOf("herstellen") >= 0 ||
                            low.IndexOf("återställ") >= 0)
                        {
                            v.DoIt();
                            for (int i = 0; i < 20 && !Exists(originalPath); i++)
                                System.Threading.Thread.Sleep(50);
                            return Exists(originalPath);
                        }
                    }
                }
                catch { }
            }
        }
        catch { }
        return false;
    }

    // 撤销 / 重做「移到回收站」：还原走回收站动词，重做再送回收站
    void PushDeleteUndo(List<string[]> gone)
    {
        var list = new List<string[]>(gone);
        PushUndo("移到回收站 " + list.Count + " 项",
            delegate
            {
                foreach (var g in list)
                {
                    if (Exists(g[0])) continue;                 // 重试时跳过已经还原的
                    if (!RestoreFromRecycleBin(g[0])) return "回收站里找不到或无法还原: " + g[0];
                }
                return (string)null;
            },
            delegate
            {
                foreach (var g in list)
                {
                    if (!Exists(g[0])) continue;
                    if (!RecyclePath(g[0])) return "移入回收站失败: " + g[0];
                }
                return (string)null;
            });
    }

    // 撤销 / 重做粘贴：复制 → 把新副本送回收站 / 再复制一份；移动 → 挪回去 / 再挪过来
    void PushPasteUndo(string dir, List<string[]> pairs, bool move)
    {
        if (pairs == null || pairs.Count == 0) return;
        var list = new List<string[]>(pairs);
        PushUndo((move ? "移动 " : "复制 ") + list.Count + " 项 → " + dir,
            delegate
            {
                foreach (var p in list)
                {
                    string src = p[0], dst = p[1];
                    try
                    {
                        if (move)
                        {
                            if (!Exists(dst)) { if (Exists(src)) continue; return "找不到 " + dst; }
                            if (Exists(src)) return "原位置已存在同名项: " + src;
                            MovePath(dst, src, Directory.Exists(dst));
                        }
                        else
                        {
                            if (!Exists(dst)) continue;
                            if (!RecyclePath(dst)) return "移入回收站失败: " + dst;
                        }
                    }
                    catch (Exception ex) { return ex.Message; }
                }
                return (string)null;
            },
            delegate
            {
                foreach (var p in list)
                {
                    string src = p[0], dst = p[1];
                    try
                    {
                        if (Exists(dst)) return "目标已存在: " + dst;
                        if (!Exists(src)) return "找不到源: " + src;
                        if (move) MovePath(src, dst, Directory.Exists(src));
                        else if (Directory.Exists(src)) CopyDir(src, dst);
                        else File.Copy(src, dst, false);
                    }
                    catch (Exception ex) { return ex.Message; }
                }
                return (string)null;
            });
    }

    void DeleteSelected(bool permanent)
    {
        var sel = Selected();
        if (sel.Count == 0) { Msg("没有选中任何项"); return; }

        var names = new List<string>();
        foreach (var it in sel.Take(4)) names.Add(it.Name);
        string head = sel.Count == 1
            ? (permanent ? "永久删除这一项？" : "删除这一项？")
            : (permanent ? "永久删除选中的 " + sel.Count + " 项？" : "删除选中的 " + sel.Count + " 项？");
        if (permanent) head += "\n\n不会进回收站，删掉就没了。";
        if (MessageBox.Show(head + "\n\n" + string.Join("\n", names.ToArray()) + (sel.Count > 4 ? "\n…" : ""),
                permanent ? "永久删除" : "移到回收站", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                permanent ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1)
            != DialogResult.Yes) return;

        DeleteItems(sel, permanent);
    }

    // 确认之后真干活的部分（自检直接调它，不用弹确认框）
    void DeleteItems(List<Xg.Item> sel, bool permanent)
    {
        int ok = 0, fail = 0;
        var errs = new List<string>();
        var gone = new List<string[]>();
        foreach (var it in sel)
        {
            try
            {
                if (Xg.IsFs(it.Path))
                {
                    if (permanent)
                    {
                        if (it.IsFolder)
                        {
                            if (Directory.Exists(it.Path)) Directory.Delete(it.Path, true);
                        }
                        else if (File.Exists(it.Path)) File.Delete(it.Path);
                    }
                    else
                    {
                        if (it.IsFolder)
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(it.Path,
                                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                        else
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(it.Path,
                                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                        if (!Exists(it.Path)) gone.Add(new string[] { it.Path, it.IsFolder ? "1" : "0" });
                    }
                }
                else { it.Com.InvokeVerb("delete"); }
                ok++;
            }
            catch (Exception ex)
            {
                fail++;
                if (errs.Count < 4) errs.Add(it.Name + " —— " + ex.Message);
            }
        }
        if (!permanent && gone.Count > 0) PushDeleteUndo(gone);
        Populate();
        Msg((permanent ? "已永久删除: " : "已移到回收站: ") + ok + (fail > 0 ? "，失败 " + fail : "") +
            (!permanent && gone.Count > 0 ? "（Ctrl+Z 撤销）" : ""));

        // 失败要说清楚原因，不要静默
        if (fail > 0)
        {
            MessageBox.Show("有 " + fail + " 项没能删除：\n\n" + string.Join("\n", errs.ToArray()) +
                            (fail > errs.Count ? "\n…" : ""),
                            "删除失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    void OpenSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (sel.Count == 1) { Open(sel[0]); return; }

        foreach (var it in sel)
            if (!it.IsFolder && it.Path != null) { try { Process.Start(it.Path); } catch { } }
        var f = sel.FirstOrDefault(i => i.IsFolder);
        if (f != null) LoadFolder(f.Path);
    }

    void Open(Xg.Item it)
    {
        if (it.IsFolder) { LoadFolder(it.Path); return; }
        // "此电脑"里有些项（云盘客户端）报 IsFolder=false，Path 其实是目录：
        // 当文件 Start 只会弹出资源管理器，不如直接进它
        if (it.Path != null && Directory.Exists(it.Path)) { LoadFolder(it.Path); return; }
        if (Viewer.IsImage(it.Path)) { OpenViewer(it); return; }
        try { Process.Start(it.Path); Msg("已打开 " + it.Name); }
        catch (Exception e) { Msg(e.Message); }
    }

    // 图片用内置看图窗口打开：←/→ 能在同目录的图片之间切换（系统"照片"单开一张时切不了）
    void OpenViewer(Xg.Item it)
    {
        var paths = new List<string>();
        int at = -1;
        foreach (var x in items)
        {
            if (x == null || x.IsFolder || x.Path == null) continue;
            if (!Viewer.IsImage(x.Path)) continue;
            if (string.Equals(x.Path, it.Path, StringComparison.CurrentCultureIgnoreCase)) at = paths.Count;
            paths.Add(x.Path);
        }
        if (paths.Count == 0) { Process.Start(it.Path); return; }
        if (at < 0) { paths.Insert(0, it.Path); at = 0; }
        try
        {
            using (var v = new Viewer(paths, at))
                v.ShowDialog(this);
        }
        catch (Exception ex) { Msg(ex.Message); }
        txtCmd.Focus();
    }

    // 绕过内置看图，交给系统默认程序（比如"照片"）
    void OpenWithSystem()
    {
        var sel = Selected();
        if (sel.Count == 0) { Msg("没有选中"); return; }
        int n = 0;
        foreach (var it in sel)
        {
            if (it.IsFolder || it.Path == null) continue;
            try { Process.Start(it.Path); n++; } catch { }
        }
        Msg(n > 0 ? "已交给系统程序打开 " + n + " 项" : "没有可打开的文件");
    }

    void OpenTerminal()
    {
        var it = SelectedOne();
        string dir = curPath;
        if (it != null)
        {
            if (it.IsFolder) dir = it.Path;
            else if (it.Path != null) dir = Path.GetDirectoryName(it.Path);
        }
        LaunchTerminal(dir, null);
    }

    // wt [目录|文件] [在里面跑的命令…]
    //   不给参数 → 就在 xg 的当前目录开一个 Windows Terminal
    //   给目录   → 在那个目录开；给文件 → 在文件所在目录开；给显示名 → 先按当前列表里的项找
    //   后面还能跟命令：wt . bash / wt D:\项目 pwsh / wt .. cmd
    void OpenWt(string a1, List<string> rest)
    {
        string dir = curPath;

        if (!string.IsNullOrEmpty(a1))
        {
            string p = FsPath(a1);
            if (Directory.Exists(p)) dir = p;
            else if (File.Exists(p)) dir = Path.GetDirectoryName(p);
            else
            {
                var it = FindItem(a1);
                if (it != null && Xg.IsFs(it.Path))
                    dir = it.IsFolder ? it.Path : Path.GetDirectoryName(it.Path);
                else { Msg("没有这个目录: " + a1); return; }
            }
        }

        LaunchTerminal(dir, rest);
    }

    // 在 Windows Terminal 里打开 dir；没有 wt.exe 就回退 cmd /k cd /d（和右键菜单同一套）
    void LaunchTerminal(string dir, List<string> run)
    {
        if (!Xg.IsFs(dir)) { Msg("当前不是文件系统位置"); return; }

        var line = new StringBuilder("-d ");
        line.Append(QArg(dir));
        bool withCmd = run != null && run.Count > 0;
        if (withCmd) foreach (var r in run) line.Append(' ').Append(QArg(r));

        // 自检/无窗口验证：XG_WT_DRY 非空就只记一行、真不启终端（和 XG_HISTORY 一个路数）
        if (Environment.GetEnvironmentVariable("XG_WT_DRY") != null)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "xg-wt.txt"),
                    line.ToString() + "   @ " + dir + "\r\n", Encoding.UTF8);
            }
            catch { }
            Msg("wt(dry) · " + dir);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo("wt.exe", line.ToString());
            psi.WorkingDirectory = dir;
            psi.UseShellExecute = true;
            Process.Start(psi);
            Msg("wt · " + dir + (withCmd ? " · " + string.Join(" ", run.ToArray()) : ""));
        }
        catch
        {
            try { Process.Start("cmd.exe", "/k cd /d " + QArg(dir)); }
            catch (Exception e) { Msg(e.Message); }
        }
    }

    // 拼命令行用：路径里有空格/中文/& 都不散架
    static string QArg(string s) { return "\"" + s.Replace("\"", "\\\"") + "\""; }

    // ex [目录|文件] [-s]   —— 和 wt 同一套目标解析，只不过开出来的是资源管理器
    //   不给参数 → xg 的当前目录
    //   给目录   → 在那个目录开
    //   给文件   → 在文件所在目录开；加 -s 就直接选中那个文件
    //   给显示名 → 先按当前列表里的项找（"OS (C:)" 这种也认）
    void OpenExplorerAt(string a1, bool select)
    {
        string dir = curPath;
        string pick = null;

        if (!string.IsNullOrEmpty(a1))
        {
            string p = FsPath(a1);
            if (Directory.Exists(p)) dir = p;
            else if (File.Exists(p)) { dir = Path.GetDirectoryName(p); pick = p; }
            else
            {
                var it = FindItem(a1);
                if (it != null && Xg.IsFs(it.Path))
                {
                    if (it.IsFolder) dir = it.Path;
                    else { dir = Path.GetDirectoryName(it.Path); pick = it.Path; }
                }
                else { Msg("没有这个目录: " + a1); return; }
            }
        }

        LaunchExplorer(dir, select ? new string[] { pick } : null);
    }

    // 在资源管理器里打开 dir；select 非空就 /select, 定位到它们（同一文件夹里可以多选定位）
    void LaunchExplorer(string dir, string[] select)
    {
        if (dir == null) dir = curPath;
        if (!Xg.IsFs(dir)) { Msg("当前不是文件系统位置"); return; }

        // 光给目录：explorer.exe 直接开那个目录；给 /select,：它自己会开父目录并选中
        var line = new StringBuilder();
        if (select != null && select.Length > 0)
        {
            line.Append("/select,");
            for (int i = 0; i < select.Length; i++)
            {
                if (i > 0) line.Append(',');
                line.Append(QArg(select[i]));
            }
        }
        else line.Append(QArg(dir));

        // 自检/无窗口验证：XG_EX_DRY 非空就只记一行、真不启资源管理器（和 XG_WT_DRY 一个路数）
        if (Environment.GetEnvironmentVariable("XG_EX_DRY") != null)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "xg-ex.txt"),
                    line.ToString() + "   @ " + dir + "\r\n", Encoding.UTF8);
            }
            catch { }
            Msg("ex(dry) · " + dir);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo("explorer.exe", line.ToString());
            psi.WorkingDirectory = dir;
            psi.UseShellExecute = true;
            Process.Start(psi);
            Msg("ex · " + dir + (select != null && select.Length > 0 ? " · 选中 " + Path.GetFileName(select[0]) : ""));
        }
        catch (Exception e) { Msg(e.Message); }
    }

    void RevealInExplorer()
    {
        var sel = Selected();
        if (sel.Count == 0) { Msg("没有选中任何项"); return; }
        string parent = null;
        var paths = new List<string>();
        foreach (var it in sel)
        {
            if (!Xg.IsFs(it.Path)) { Msg("只有文件系统对象能在资源管理器里显示"); return; }
            string p = null;
            try { p = Path.GetDirectoryName(it.Path); } catch { }
            if (paths.Count == 0) parent = p;
            else if (!string.Equals(parent, p, StringComparison.CurrentCultureIgnoreCase)) { Msg("多选时只能在同一个文件夹里定位"); return; }
            paths.Add(it.Path);
        }
        if (paths.Count > 1 && parent == null) { Msg("多选时不能在盘根定位"); return; }
        // 和 ex 共用一套启动：定位到该项本身；盘根没有父目录，就拿它自己当工作目录
        if (parent == null) { LaunchExplorer(paths[0], null); return; }
        LaunchExplorer(parent, paths.ToArray());
    }

    // 右键文件夹项：「在资源管理器中打开」= 进去（不是定位父目录）
    void ExploreSelectedFolder()
    {
        var it = SelectedOne();
        if (it != null && it.IsFolder && Xg.IsFs(it.Path)) { LaunchExplorer(it.Path, null); return; }
        OpenCurrentInExplorer();
    }

    // 空白处右键：把当前目录交给资源管理器
    void OpenCurrentInExplorer()
    {
        LaunchExplorer(curPath, null);
    }

    void ShowProperties()
    {
        var it = SelectedOne();
        if (it == null) return;
        if (!Xg.IsFs(it.Path))
        {
            try { it.Com.InvokeVerb("properties"); } catch (Exception e) { Msg(e.Message); }
            return;
        }
        ShowPropertiesOf(it.Path);
    }

    // 空白处右键的属性 = 当前文件夹（虚拟命名空间走它的 ShellItem verb）
    void ShowFolderProperties()
    {
        if (curPath.Length == 0) return;
        if (Xg.IsFs(curPath)) { ShowPropertiesOf(curPath); return; }
        try { dynamic self = cur.Self; self.InvokeVerb("properties"); } catch (Exception e) { Msg(e.Message); }
    }

    void ShowPropertiesOf(string path)
    {
        var sei = new Xg.SHELLEXECUTEINFO();
        sei.cbSize = Marshal.SizeOf(typeof(Xg.SHELLEXECUTEINFO));
        sei.fMask = Xg.SEE_MASK_INVOKEIDLIST;
        sei.hwnd = Handle;
        sei.lpVerb = "properties";
        sei.lpFile = path;
        sei.nShow = 1;
        if (!Xg.ShellExecuteEx(ref sei)) Msg("无法打开属性对话框");
    }

    // ---------------------------------------------------------------- 直接输入选择
    // 语义照 Nautilus 的 type-ahead 补丁（nautilus-typeahead）：
    //   · 前缀匹配（大小写不敏感），只选第一个命中项；不改排序、不切搜索视图
    //   · 候选顺序 = 当前列表顺序（也就是当前排序）
    //   · 1 秒没有新输入 → 清空前缀（对应补丁里的 CLEAR_QUERY_EDITOR_TIMEOUT = 1000）
    //   · Backspace 删前缀，Esc 取消，Enter 打开（沿用列表的 Enter）
    bool TypeAheadChar(char c)
    {
        if (char.IsControl(c)) return false;
        // Nautilus 的 query_editor_handle_event 明确把 Space / Menu / keynav 放回视图，
        // 不当作查询字符；空格留给列表（以后接空格预览也顺）
        if (c == ' ') return false;
        if (taBuf.Length >= 32) taBuf.Length = 0;
        taBuf.Append(c);
        if (!taSearch) { taTimer.Stop(); taTimer.Start(); }   // 只有 select 模式才 1 秒清空
        ApplyTypeAhead();
        return true;
    }

    bool TypeAheadBackspace()
    {
        if (taBuf.Length == 0) return false;
        taBuf.Length--;
        if (taBuf.Length == 0) { TypeAheadReset(true); return true; }
        if (!taSearch) { taTimer.Stop(); taTimer.Start(); }
        ApplyTypeAhead();
        return true;
    }

    void ApplyTypeAhead()
    {
        string p = taBuf.ToString();

        // search 模式：把当前目录的完整列表按"名字包含查询"过滤，列表只剩命中项
        // （Nautilus 上游 search；这里先做当前目录，递归搜索留给以后）
        if (taSearch)
        {
            var hits = new List<Xg.Item>();
            foreach (var it in allItems)
            {
                if (it == null || it.Name == null) continue;
                if (p.Length == 0 || Xg.KeywordMatch(it.Name, p))
                    hits.Add(it);
            }
            ApplySort(hits);
            items = hits;
            filtering = true;
            RenderRows();
            if (hits.Count > 0) SelectOnly(0);
            ShowTypeAhead(p, hits.Count);
            PositionImeAtQuery();
            Msg("搜索：" + p + "   ·   " + (hits.Count == 0 ? "没有匹配（Backspace 删字符 · Esc 恢复）"
                                                           : hits.Count + " 项 · Enter 打开 · Esc 恢复列表"));
            return;
        }

        // select 模式：只在当前列表里找前缀，选第一个，不重排、不过滤
        int first = -1, n = 0;
        for (int i = 0; i < lv.Items.Count; i++)
        {
            string name = lv.Items[i].Text;
            if (name != null && name.StartsWith(p, StringComparison.CurrentCultureIgnoreCase))
            {
                if (first < 0) first = i;
                n++;
            }
        }
        if (first >= 0) SelectOnly(first);
        ShowTypeAhead(p, n);
        PositionImeAtQuery();
        Msg("输入选择：" + p + "   ·   " +
            (n == 0
                ? "无匹配（Backspace 删一个字符）"
                : "命中 " + n + " 项 · 继续输入缩小范围 · Enter 打开 · Esc 取消"));
    }

    void TypeAheadReset(bool restoreStatus)
    {
        taBuf.Length = 0;
        imeComposing = false;
        taTimer.Stop();
        EndTypeAheadMirror();
        if (filtering)
        {
            filtering = false;
            items = allItems;
            ApplySort(items);
            RenderRows();
        }
        if (lblTypeAhead != null) lblTypeAhead.Visible = false;
        if (restoreStatus) UpdateStatus();
    }

    // 列表里不再"敲字母就跳命令行"：要打命令按 Ctrl+L（和 Nautilus 的 Ctrl+L 一个意思）
    // 进命令行 = 退出搜索：清前缀、恢复完整列表，避免"命令行里还压着一个 0 命中的过滤"
    void FocusCommand()
    {
        TypeAheadReset(true);
        txtCmd.Focus();
        txtCmd.SelectAll();
    }

    void LvKeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Delete) { DeleteSelected(e.Shift); e.Handled = true; return; }
        if (e.KeyCode == Keys.Enter)
        {
            if (e.Alt) { ShowProperties(); e.Handled = true; return; }
            // 先打开当前选中的命中项，再收掉搜索/前缀；反过来会先还原列表、选中项跑掉
            OpenSelected();
            TypeAheadReset(true);
            e.Handled = true; return;
        }

        // Explorer 的键位：Backspace / Alt+← 后退，Alt+→ 前进，Alt+↑ 上一级
        // 输入选择进行中时，Backspace 先吃掉一个前缀字符；前缀空了才后退
        if (e.KeyCode == Keys.Back)
        {
            if (TypeAheadBackspace()) { e.Handled = true; e.SuppressKeyPress = true; return; }
            if (e.Modifiers == Keys.None) { GoBack(); e.Handled = true; return; }
        }
        if (e.KeyCode == Keys.Left && e.Modifiers == Keys.Alt) { GoBack(); e.Handled = true; return; }
        if (e.KeyCode == Keys.Right && e.Modifiers == Keys.Alt) { GoForward(); e.Handled = true; return; }
        if (e.KeyCode == Keys.Up && e.Modifiers == Keys.Alt) { GoUp(); e.Handled = true; return; }

        if (e.KeyCode == Keys.F2) { RenameSelected(); e.Handled = true; return; }
        if (e.KeyCode == Keys.F5) { Populate(); e.Handled = true; return; }
        if (e.KeyCode == Keys.F4) { ToggleView(); e.Handled = true; return; }
        if (e.KeyCode == Keys.A && e.Control) { SelectAll(); e.Handled = true; return; }
        if (e.KeyCode == Keys.C && e.Control && e.Shift) { CopyPaths(); e.Handled = true; return; }
        if (e.KeyCode == Keys.C && e.Control) { CopySelected(false); e.Handled = true; return; }
        if (e.KeyCode == Keys.X && e.Control) { CopySelected(true); e.Handled = true; return; }
        if (e.KeyCode == Keys.V && e.Control) { PasteClipboard(); e.Handled = true; return; }
        if (e.KeyCode == Keys.Apps) { ShowContextForSelection(); e.Handled = true; return; }

        // Ctrl+L：回命令行（列表里现在用字母做输入选择，命令行走这个口）
        if (e.KeyCode == Keys.L && e.Control) { FocusCommand(); e.Handled = true; return; }

        // Esc：先取消输入选择；没有前缀时把焦点交回命令行
        if (e.KeyCode == Keys.Escape)
        {
            if (taBuf.Length > 0) TypeAheadReset(true); else FocusCommand();
            e.Handled = true; return;
        }

        // 上下键 / 翻页键：
        //   search 模式（列表已被过滤）→ 放行，让键在命中项里挪，别把过滤撤掉；
        //     撤掉了第二个命中就永远选不到（例：hanxi\ 里搜 media 命中 analysis-media + media，
        //     第一个自动选中 analysis-media，按 ↓ 本该选到 media，结果整张列表被恢复）。
        //     要退出搜索用 Esc。
        //   select 模式（不过滤，只选中第一个前缀命中）→ 先清掉前缀，
        //     免得"看着是选中、实际是移动"两套状态打架。
        if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down || e.KeyCode == Keys.PageUp || e.KeyCode == Keys.PageDown)
        {
            if (taBuf.Length > 0 && !filtering) TypeAheadReset(true);
        }
    }

    void GoBack()
    {
        if (back.Count == 0) { Msg("没有可后退的历史"); return; }
        UiState before = CaptureUiState();
        string p = back[back.Count - 1];
        back.RemoveAt(back.Count - 1);
        forward.Add(curPath);
        suppressUndo = true;
        suppressHistory = true;
        try { LoadFolder(p); }
        finally { suppressHistory = false; suppressUndo = false; }
        PushUiUndo(before, "后退到 " + curName);
    }

    void GoForward()
    {
        if (forward.Count == 0) { Msg("没有可前进的历史"); return; }
        UiState before = CaptureUiState();
        string p = forward[forward.Count - 1];
        forward.RemoveAt(forward.Count - 1);
        back.Add(curPath);
        suppressUndo = true;
        suppressHistory = true;
        try { LoadFolder(p); }
        finally { suppressHistory = false; suppressUndo = false; }
        PushUiUndo(before, "前进到 " + curName);
    }

    void GoUp()
    {
        // 文件系统路径自己算父目录（比 Shell 的 ParentFolder 稳，盘根也能正确落到"此电脑"）
        string parent = null;
        try
        {
            if (Xg.IsFs(curPath))
            {
                string t = curPath.TrimEnd('\\');
                if (t.Length > 2) parent = Path.GetDirectoryName(t);
            }
        }
        catch { }

        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) { LoadFolder(parent); return; }
        if (rootsView) { Msg("已经是最上层"); return; }
        if (string.Equals(curPath, Xg.ThisPC, StringComparison.OrdinalIgnoreCase)) { Msg("已经是最上层：此电脑"); return; }
        // 盘根 / 虚拟命名空间 → 此电脑
        LoadFolder(Xg.ThisPC);
    }

    void RenameSelected()
    {
        if (lv.SelectedItems.Count != 1) { Msg("重命名只支持单个对象"); return; }
        var it = SelectedOne();
        if (it == null) return;
        if (!Xg.IsFs(it.Path)) { Msg("虚拟命名空间的项不能重命名"); return; }

        string nn = Microsoft.VisualBasic.Interaction.InputBox("新名称：", "重命名", it.Name);
        if (string.IsNullOrEmpty(nn) || nn == it.Name) return;
        RenameTo(it, nn);
    }

    // 改名并登记撤销（ctrl+z 改回去 / ctrl+shift+z 再改过来）；自检直接调它
    bool RenameTo(Xg.Item it, string nn)
    {
        if (it == null || string.IsNullOrEmpty(nn) || nn == it.Name) return false;
        try
        {
            string src = it.Path;
            string dst = Path.Combine(Path.GetDirectoryName(src), nn);
            bool isDir = it.IsFolder;
            if (isDir) Directory.Move(src, dst); else File.Move(src, dst);
            PushUndo("重命名 " + it.Name + " → " + nn,
                delegate
                {
                    try
                    {
                        if (!Exists(dst)) return "找不到 " + dst;
                        if (Exists(src)) return "原名已存在: " + src;
                        if (isDir) Directory.Move(dst, src); else File.Move(dst, src);
                        return (string)null;
                    }
                    catch (Exception ex) { return ex.Message; }
                },
                delegate
                {
                    try
                    {
                        if (!Exists(src)) return "找不到 " + src;
                        if (Exists(dst)) return "目标已存在: " + dst;
                        if (isDir) Directory.Move(src, dst); else File.Move(src, dst);
                        return (string)null;
                    }
                    catch (Exception ex) { return ex.Message; }
                });
            Populate();
            Msg("已重命名为 " + nn + "（Ctrl+Z 撤销）");
            return true;
        }
        catch (Exception ex) { Msg(ex.Message); return false; }
    }

    void CopyPaths()
    {
        var sel = Selected();
        if (sel.Count == 0) { Msg("没有选中"); return; }
        var paths = new List<string>();
        foreach (var it in sel) if (it.Path != null) paths.Add(it.Path);
        if (paths.Count == 0) { Msg("选中项没有路径"); return; }
        try { Clipboard.SetText(string.Join("\r\n", paths.ToArray())); Msg("已复制 " + paths.Count + " 条路径"); }
        catch (Exception ex) { Msg(ex.Message); }
    }

    void CopyNames()
    {
        var sel = Selected();
        if (sel.Count == 0) { Msg("没有选中"); return; }
        var names = new List<string>();
        foreach (var it in sel) names.Add(it.Name);
        try { Clipboard.SetText(string.Join("\r\n", names.ToArray())); Msg("已复制 " + names.Count + " 个名称"); }
        catch (Exception ex) { Msg(ex.Message); }
    }

    // ---------------------------------------------------------------- 剪贴板（文件）/ 新建 / 打开方式
    // 走 shell 的 CF_HDROP + "Preferred DropEffect"：资源管理器认这份剪贴板，
    // 反过来资源管理器 Ctrl+C 的文件 xg 也能粘贴。effect：1 = 复制，2 = 剪切/移动。
    void CopySelected(bool cut)
    {
        var sel = Selected();
        var paths = new List<string>();
        foreach (var it in sel) if (Xg.IsFs(it.Path)) paths.Add(it.Path);
        if (paths.Count == 0) { Msg(sel.Count == 0 ? "没有选中" : "虚拟命名空间的项不能复制/剪切"); return; }
        if (!SetClipboardFiles(paths, cut)) return;
        Msg((cut ? "已剪切 " : "已复制 ") + paths.Count + " 项 —— 右键空白处或文件夹 → 粘贴");
    }

    bool SetClipboardFiles(List<string> paths, bool cut)
    {
        try
        {
            var sc = new System.Collections.Specialized.StringCollection();
            foreach (var p in paths) sc.Add(p);
            var data = new DataObject();
            data.SetFileDropList(sc);
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 1)));
            Clipboard.SetDataObject(data, true);
            return true;
        }
        catch (Exception ex) { Msg("写剪贴板失败: " + ex.Message); return false; }
    }

    bool ClipboardHasFiles()
    {
        try { return Clipboard.ContainsFileDropList(); } catch { return false; }
    }

    List<string> ClipboardFiles(out bool cut)
    {
        cut = false;
        var files = new List<string>();
        try
        {
            if (!Clipboard.ContainsFileDropList()) return files;
            try
            {
                var d = Clipboard.GetDataObject();
                var ms = d == null ? null : d.GetData("Preferred DropEffect") as MemoryStream;
                if (ms != null)
                {
                    byte[] buf = ms.ToArray();
                    if (buf.Length >= 4 && (BitConverter.ToInt32(buf, 0) & 2) == 2) cut = true;
                }
            }
            catch { }
            foreach (string p in Clipboard.GetFileDropList()) if (!string.IsNullOrEmpty(p)) files.Add(p);
        }
        catch { }
        return files;
    }

    void PasteClipboard() { PasteInto(curPath); }

    void PasteIntoSelectedFolder()
    {
        var it = SelectedOne();
        if (it == null || !it.IsFolder || !Xg.IsFs(it.Path)) { Msg("粘贴到此处：先选中一个文件夹"); return; }
        PasteInto(it.Path);
    }

    void PasteInto(string dir)
    {
        if (!Xg.IsFs(dir) || !Directory.Exists(dir)) { Msg("当前不是文件系统位置"); return; }
        bool cut;
        var files = ClipboardFiles(out cut);
        if (files.Count == 0) { Msg("剪贴板里没有文件"); return; }

        var created = new List<string>();
        var errs = new List<string>();
        var pairs = new List<string[]>();
        int ok = PastePaths(dir, files, cut, created, errs, pairs);
        if (cut && ok > 0) { try { Clipboard.Clear(); } catch { } }
        if (ok > 0) PushPasteUndo(dir, pairs, cut);

        bool inPlace = false;
        try { inPlace = Xg.IsFs(curPath) && string.Equals(NormDir(curPath), NormDir(dir), StringComparison.OrdinalIgnoreCase); } catch { }
        Populate();
        if (inPlace) SelectPaths(created);
        Msg((cut ? "已移动 " : "已复制 ") + ok + " 项 → " + dir + (errs.Count > 0 ? "，失败 " + errs.Count : "") +
            (ok > 0 ? "（Ctrl+Z 撤销）" : ""));
        if (errs.Count > 0)
            MessageBox.Show("有 " + errs.Count + " 项没能粘贴：\n\n" + string.Join("\n", errs.Take(6).ToArray()) +
                            (errs.Count > 6 ? "\n…" : ""), "粘贴失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    // 目录规范化：去掉尾随 \（盘根 "D:\" 保留），避免 Path.Combine("D:", name) 变成相对路径
    static string NormDir(string p)
    {
        string f = Path.GetFullPath(p);
        if (f.Length > 3) f = f.TrimEnd('\\');
        return f;
    }

    // 真正干活的静态核心：selftest 直接调它，不碰剪贴板
    int PastePaths(string dir, List<string> srcs, bool move, List<string> created, List<string> errs)
    {
        return PastePaths(dir, srcs, move, created, errs, null);
    }

    // pairs（可空）：成功项的 { 源, 目标 }，给撤销/重做用
    int PastePaths(string dir, List<string> srcs, bool move, List<string> created, List<string> errs, List<string[]> pairs)
    {
        string fullDir = NormDir(dir);
        string dirPrefix = fullDir.EndsWith("\\") ? fullDir : fullDir + "\\";
        int ok = 0;
        foreach (var src in srcs)
        {
            string name = null;
            try
            {
                if (src == null) continue;
                name = Path.GetFileName(src.TrimEnd('\\'));
                bool isDir = Directory.Exists(src);
                bool isFile = !isDir && File.Exists(src);
                if (!isDir && !isFile) { errs.Add((name ?? src) + " —— 源不存在"); continue; }
                if (name.Length == 0) { errs.Add(src + " —— 无效的源"); continue; }

                string fullSrc = NormDir(src);
                string dst = Path.Combine(fullDir, name);
                if (string.Equals(fullSrc, dst, StringComparison.OrdinalIgnoreCase))
                {
                    if (move) { ok++; continue; }           // 原地移动：无事可做
                    dst = UniqueCopyPath(fullDir, name, isDir);   // 原地复制：出"副本"
                }
                else if (Exists(dst))
                {
                    if (move) { errs.Add(name + " —— 目标已存在同名项"); continue; }
                    dst = UniqueCopyPath(fullDir, name, isDir);
                }
                if (isDir && dirPrefix.StartsWith(fullSrc.EndsWith("\\") ? fullSrc : fullSrc + "\\", StringComparison.OrdinalIgnoreCase))
                { errs.Add(name + " —— 不能粘贴到它自己里面"); continue; }

                if (move) MovePath(src, dst, isDir);
                else if (isDir) CopyDir(src, dst);
                else File.Copy(src, dst, false);

                created.Add(dst);
                if (pairs != null) pairs.Add(new string[] { fullSrc, dst });
                ok++;
            }
            catch (Exception ex) { errs.Add((name ?? src ?? "?") + " —— " + ex.Message); }
        }
        return ok;
    }

    // 同盘 Directory.Move / File.Move；跨盘会抛 IOException，退回"复制 + 删源"
    void MovePath(string src, string dst, bool isDir)
    {
        try { if (isDir) Directory.Move(src, dst); else File.Move(src, dst); }
        catch (IOException)
        {
            if (isDir) CopyDir(src, dst); else File.Copy(src, dst, false);
            if (isDir) Directory.Delete(src, true); else File.Delete(src);
        }
    }

    static bool Exists(string p) { return File.Exists(p) || Directory.Exists(p); }

    // 同名冲突：照资源管理器的"name - 副本" / "name - 副本 (2)"
    static string UniqueCopyPath(string dir, string name, bool isDir)
    {
        string baseName = isDir ? name : Path.GetFileNameWithoutExtension(name);
        string ext = isDir ? "" : Path.GetExtension(name);
        string cand = baseName + " - 副本" + ext;
        int n = 2;
        while (Exists(Path.Combine(dir, cand)))
        {
            cand = baseName + " - 副本 (" + n + ")" + ext;
            n++;
        }
        return Path.Combine(dir, cand);
    }

    // 新建 / 快捷方式的唯一名字："新建文件夹" → "新建文件夹 (2)"
    static string UniqueNewName(string dir, string baseName, string ext)
    {
        string cand = baseName + ext;
        int n = 2;
        while (Exists(Path.Combine(dir, cand)))
        {
            cand = baseName + " (" + n + ")" + ext;
            n++;
        }
        return cand;
    }

    void NewItem(bool folder)
    {
        if (!Xg.IsFs(curPath)) { Msg("当前是虚拟命名空间，不能新建"); return; }
        try
        {
            string name = UniqueNewName(curPath, folder ? "新建文件夹" : "新建文本文档", folder ? "" : ".txt");
            string full = Path.Combine(curPath, name);
            if (folder) Directory.CreateDirectory(full); else File.WriteAllText(full, "");
            bool isDir = folder;
            PushUndo((folder ? "新建文件夹 " : "新建文本文档 ") + name,
                delegate
                {
                    if (!Exists(full)) return "项目已不存在";
                    return RecyclePath(full) ? null : "移入回收站失败";
                },
                delegate
                {
                    try
                    {
                        if (Exists(full)) return "同名项已存在: " + full;
                        if (isDir) Directory.CreateDirectory(full); else File.WriteAllText(full, "");
                        return (string)null;
                    }
                    catch (Exception ex) { return ex.Message; }
                });
            Populate();
            SelectPaths(new List<string> { full });
            Msg((folder ? "新建文件夹: " : "新建文本文档: ") + name + "（F2 重命名 · Ctrl+Z 撤销）");
        }
        catch (Exception ex) { Msg("新建失败: " + ex.Message); }
    }

    void SelectPaths(List<string> full)
    {
        var want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in full) if (p != null) want.Add(p);
        if (want.Count == 0) return;
        lv.BeginUpdate();
        lv.SelectedItems.Clear();
        foreach (ListViewItem row in lv.Items)
        {
            var it = row.Tag as Xg.Item;
            if (it == null || it.Path == null || !want.Contains(it.Path)) continue;
            row.Selected = true;
            row.Focused = true;
            lv.EnsureVisible(row.Index);
        }
        lv.EndUpdate();
        UpdateStatus();
    }

    void SelectAll()
    {
        UiState before = CaptureUiState();
        lv.BeginUpdate();
        foreach (ListViewItem r in lv.Items) r.Selected = true;
        lv.EndUpdate();
        UpdateStatus();
        PushUiUndo(before, "全选");
    }

    // Shell 的「打开方式…」对话框（openas verb）
    void OpenWithDialog()
    {
        var it = SelectedOne();
        if (it == null || it.IsFolder || !Xg.IsFs(it.Path)) { Msg("打开方式只支持单个文件"); return; }
        try
        {
            var psi = new ProcessStartInfo(it.Path);
            psi.Verb = "openas";
            psi.UseShellExecute = true;
            Process.Start(psi);
            Msg("打开方式: " + it.Name);
        }
        catch (Exception ex) { Msg("打开方式失败: " + ex.Message); }
    }

    // .lnk：名字照资源管理器的「<原名> - 快捷方式.lnk」
    void CreateShortcut()
    {
        var it = SelectedOne();
        if (it == null || !Xg.IsFs(it.Path) || !Xg.IsFs(curPath)) { Msg("创建快捷方式只支持文件系统对象"); return; }
        try
        {
            string name = UniqueNewName(curPath, it.Name + " - 快捷方式", ".lnk");
            string lnk = Path.Combine(curPath, name);
            dynamic ws = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic sc = ws.CreateShortcut(lnk);
            sc.TargetPath = it.Path;
            try { sc.WorkingDirectory = it.IsFolder ? it.Path : Path.GetDirectoryName(it.Path); } catch { }
            sc.Save();
            Populate();
            SelectPaths(new List<string> { lnk });
            Msg("已创建快捷方式: " + name);
        }
        catch (Exception ex) { Msg("创建快捷方式失败: " + ex.Message); }
    }

    void ToggleView()
    {
        UiState before = CaptureUiState();
        details = !details;
        ApplyView();
        if (lv.Items.Count > 0)
        {
            if (lv.SelectedItems.Count == 0) lv.Items[0].Selected = true;
            lv.Focus();
        }
        Msg(details ? "明细视图（F4 切换）" : "图标视图 · 真缩略图（F4 切换，Ctrl+滚轮 缩放）");
        PushUiUndo(before, details ? "切到明细视图" : "切到图标视图");
    }

    // ---------------------------------------------------------------- 图标尺寸（看大图 / 相片）
    void CycleIconSize()
    {
        int idx = Array.IndexOf(IconSteps, iconPx);
        if (idx < 0) idx = 1;
        SetIconSize(IconSteps[(idx + 1) % IconSteps.Length]);
    }

    void SetIconSize(int px)
    {
        if (px < 32) px = 32;
        if (px > 256) px = 256;
        UiState before = CaptureUiState();
        bool changed = px != iconPx || details;   // 在明细视图里点尺寸 → 直接切到图标视图
        iconPx = px;
        if (btnSize != null) btnSize.Text = IconLabel();
        if (changed)
        {
            details = false;
            ApplyView();
        }
        Msg("图标大小 " + iconPx + "px   （Ctrl+滚轮 或 icon " + string.Join("|", Array.ConvertAll(IconSteps, i => i.ToString())) + "）");
        PushUiUndo(before, "图标大小 " + iconPx + "px");
    }

    bool ZoomIcons(int dir)
    {
        if (details) { Msg("图标视图里才能缩放（F4 切过去）"); return true; }
        int idx = Array.IndexOf(IconSteps, iconPx);
        if (idx < 0) idx = 1;
        int next = Math.Max(0, Math.Min(IconSteps.Length - 1, idx + dir));
        if (next == idx) { Msg("已经是最" + (dir > 0 ? "大" : "小") + "档：" + iconPx + "px"); return true; }
        SetIconSize(IconSteps[next]);
        return true;
    }

    void FitPreviewBox()
    {
        if (!pic.Visible) return;
        int h = PreviewBoxHeight();
        if (Math.Abs(pic.Height - h) > 2) pic.Height = h;
    }

    // ---------------------------------------------------------------- command line
    void CmdKeyDown(object sender, KeyEventArgs e)
    {
        // 顶部那段是 type-ahead 前缀（不是命令）：Enter 不能拿去执行
        if (taMirror)
        {
            EndTypeAheadMirror();
            FocusList();
            e.Handled = true; e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.Enter)
        {
            string line = txtCmd.Text.Trim();
            txtCmd.Clear();
            if (line.Length == 0) { OpenSelected(); e.Handled = true; return; }
            hist.Add(line); hIdx = hist.Count;
            Run(line);
            txtCmd.Focus();
            e.Handled = true; e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.Tab) { Complete(e.Shift); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.L && e.Control) { txtCmd.SelectAll(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.Escape)
        {
            // 命令行空白时 Esc 回到列表（列表里 Esc 又回命令行，两边都能来回）
            if (txtCmd.TextLength == 0) { FocusList(); e.Handled = true; return; }
            txtCmd.Clear(); e.Handled = true; return;
        }

        // Alt 组合：导航键在命令行里也要能用（焦点默认就在命令行）
        if (e.Alt && e.KeyCode == Keys.Up) { GoUp(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Alt && e.KeyCode == Keys.Left) { GoBack(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Alt && e.KeyCode == Keys.Right) { GoForward(); e.Handled = true; e.SuppressKeyPress = true; return; }
        if (e.Alt && e.KeyCode == Keys.Enter) { ShowProperties(); e.Handled = true; e.SuppressKeyPress = true; return; }

        // 命令行空着的时候，Delete / F2 / F4 / F5 直接作用在列表选中项上
        if (e.KeyCode == Keys.Delete && txtCmd.TextLength == 0) { DeleteSelected(e.Shift); e.Handled = true; return; }
        if (e.KeyCode == Keys.F2 && txtCmd.TextLength == 0) { RenameSelected(); e.Handled = true; return; }
        if (e.KeyCode == Keys.F4) { ToggleView(); e.Handled = true; return; }
        if (e.KeyCode == Keys.F5) { Populate(); e.Handled = true; return; }

        // 命令行空着时，剪贴板快捷键作用在列表选中项上（和 Delete / F2 一个规则）
        if (e.Control && txtCmd.TextLength == 0)
        {
            if (e.KeyCode == Keys.C && e.Shift) { CopyPaths(); e.Handled = true; return; }
            if (e.KeyCode == Keys.C) { CopySelected(false); e.Handled = true; return; }
            if (e.KeyCode == Keys.X) { CopySelected(true); e.Handled = true; return; }
            if (e.KeyCode == Keys.V) { PasteClipboard(); e.Handled = true; return; }
            if (e.KeyCode == Keys.A) { SelectAll(); e.Handled = true; return; }
        }
        if (e.KeyCode == Keys.Apps && txtCmd.TextLength == 0) { ShowContextForSelection(); e.Handled = true; return; }

        // 翻页键也转给列表（焦点默认在命令行，否则 35 项只能看到头几行）
        if ((e.KeyCode == Keys.PageDown || e.KeyCode == Keys.PageUp) && txtCmd.TextLength == 0)
        {
            Xg.SendMessage(lv.Handle, 0x0115 /*WM_VSCROLL*/,
                           (IntPtr)(e.KeyCode == Keys.PageDown ? 3 : 2), IntPtr.Zero);
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.Up)
        {
            if (txtCmd.TextLength == 0 && lv.Items.Count > 0)
            {
                int i = lv.FocusedItem == null ? 0 : lv.FocusedItem.Index;
                SelectOnly(i > 0 ? i - 1 : 0);
            }
            else if (hIdx > 0) { hIdx--; txtCmd.Text = hist[hIdx]; txtCmd.SelectionStart = txtCmd.TextLength; }
            e.Handled = true;
            return;
        }
        if (e.KeyCode == Keys.Down)
        {
            if (txtCmd.TextLength == 0 && lv.Items.Count > 0)
            {
                int i = lv.FocusedItem == null ? -1 : lv.FocusedItem.Index;
                SelectOnly(i < lv.Items.Count - 1 ? i + 1 : lv.Items.Count - 1);
            }
            else if (hIdx < hist.Count - 1) { hIdx++; txtCmd.Text = hist[hIdx]; txtCmd.SelectionStart = txtCmd.TextLength; }
            e.Handled = true;
            return;
        }
    }

    // 上下键在列表里挪动：必须单选。MultiSelect=true 时 .Selected=true 是"加上"，
    // 不先清空的话按几次就变成全选了（Enter 会打开一堆、Delete 会删一堆）。
    void SelectOnly(int index)
    {
        if (index < 0 || index >= lv.Items.Count) return;
        lv.SelectedItems.Clear();
        lv.Items[index].Selected = true;
        lv.Items[index].Focused = true;
        lv.EnsureVisible(index);
    }

    void Complete(bool backwards)
    {
        string text = txtCmd.Text;
        int caret = txtCmd.SelectionStart;
        if (caret > text.Length) caret = text.Length;
        int start = TokenStart(text, caret);
        string head = text.Substring(0, start);
        string token = text.Substring(start, caret - start);
        string tail = text.Substring(caret);
        bool firstWord = head.Trim().Length == 0;

        // 还在上一轮的候选里？token 以 \ 结尾说明要往下一层走，重新算
        if (compCands.Count > 0 && compHead == head && !token.EndsWith("\\"))
        {
            string cur = Unquote(token);
            int at = compCands.FindIndex(delegate(Cand c)
            {
                return string.Equals(c.Text, cur, StringComparison.CurrentCultureIgnoreCase);
            });
            if (at >= 0)
            {
                int next = backwards ? (at - 1 + compCands.Count) % compCands.Count : (at + 1) % compCands.Count;
                ShowCandidate(head, tail, next);
                return;
            }
        }

        compQuote = token.StartsWith("\"");
        var cands = Candidates(Unquote(token), firstWord);
        if (cands.Count == 0)
        {
            compCands.Clear(); compIdx = -1; compHead = null;
            Msg("没有可补全的: " + token);
            return;
        }

        compCands.Clear();
        compCands.AddRange(cands);
        compHead = head;
        compIdx = -1;

        if (cands.Count == 1)
        {
            var c = cands[0];
            string ins = c.Text;
            if (c.IsCommand) ins += " ";
            else if (c.IsDir) ins += "\\";
            // 引号只看名字本身：尾随的空格 / 反斜杠不该触发引号
            bool q = compQuote || NeedsQuote(c.Text);
            ReplaceToken(head, q ? "\"" + ins + "\"" : ins, tail);
            compCands.Clear(); compIdx = -1; compHead = null;
            Msg("补全: " + ins);
            return;
        }

        ShowCandidate(head, tail, backwards ? cands.Count - 1 : 0);
    }

    // ------------------------------------------------ Tab 补全（向 cmd / PowerShell 对齐）
    // 唯一匹配 → 直接插入：命令补空格、目录补 \、文件不补
    // 多个匹配 → 插入当前候选；再按 Tab 循环，Shift+Tab 反向
    // 支持：首词补命令名、路径补子目录、绝对路径、当前列表显示名、带空格的名字加引号
    class Cand
    {
        public string Text;
        public bool IsDir;
        public bool IsCommand;
    }

    static readonly string[] CmdNames = { "ls", "ll", "ic", "icons", "cd", "pwd", "up", "back",
                                          "mkdir", "md", "rm", "del", "rmdir", "mv", "cp", "cat",
                                          "touch", "trash", "hist", "sort", "ta", "typeahead", "sel", "icon", "big", "open",
                                          "wt", "term", "terminal", "ex", "explorer",
                                          "info", "roots", "clear", "help", "exit" };
    readonly List<Cand> compCands = new List<Cand>();
    int compIdx = -1;
    string compHead = null;
    bool compBusy;
    bool compQuote;

    static bool StartsWith(string s, string prefix)
    {
        return s.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase);
    }

    static int TokenStart(string text, int caret)
    {
        bool q = false;
        int last = -1;
        for (int i = 0; i < caret && i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"') { q = !q; continue; }
            if (!q && (c == ' ' || c == '\t')) last = i;
        }
        return last + 1;
    }

    static string Unquote(string s)
    {
        if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"') return s.Substring(1, s.Length - 2);
        if (s.Length >= 1 && s[0] == '"') return s.Substring(1);
        if (s.Length >= 1 && s[s.Length - 1] == '"') return s.Substring(0, s.Length - 1);
        return s;
    }

    static bool NeedsQuote(string s) { return s.IndexOf(' ') >= 0 || s.IndexOf('\t') >= 0; }

    static string Quote(string s) { return NeedsQuote(s) ? "\"" + s + "\"" : s; }

    List<Cand> Candidates(string token, bool firstWord)
    {
        var res = new List<Cand>();
        var seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        Action<Cand> add = delegate(Cand c)
        {
            if (c.Text == null || c.Text.Length == 0) return;
            if (seen.Add(c.Text)) res.Add(c);
        };

        if (firstWord)
            foreach (var c in CmdNames)
                if (StartsWith(c, token)) add(new Cand { Text = c, IsCommand = true });

        string dirPart = "";
        string leaf = token;
        int sep = token.LastIndexOfAny(new[] { '\\', '/' });
        if (sep >= 0) { dirPart = token.Substring(0, sep + 1); leaf = token.Substring(sep + 1); }

        // 1) 文件系统：支持相对子目录与绝对路径
        string baseDir = null;
        try
        {
            if (sep >= 0 && Path.IsPathRooted(dirPart)) baseDir = dirPart;
            else if (Xg.IsFs(curPath)) baseDir = dirPart.Length == 0 ? curPath : Path.Combine(curPath, dirPart);
        }
        catch { baseDir = null; }

        if (baseDir != null)
        {
            try
            {
                if (Directory.Exists(baseDir))
                {
                    foreach (var e in Directory.GetFileSystemEntries(baseDir))
                    {
                        string n = Path.GetFileName(e);
                        if (n.Length == 0) continue;
                        if (leaf.Length > 0 && !StartsWith(n, leaf)) continue;
                        add(new Cand { Text = dirPart + n, IsDir = Directory.Exists(e) });
                    }
                }
            }
            catch { }
        }

        // 2) 当前列表里的显示名：虚拟命名空间 / 驱动器显示名（"OS (C:)"）之类
        if (dirPart.Length == 0 && !(firstWord && token.Length == 0))
        {
            foreach (var it in items)
            {
                if (leaf.Length > 0 && !StartsWith(it.Name, leaf)) continue;
                add(new Cand { Text = it.Name, IsDir = it.IsFolder });
            }
        }

        // 命令在前，目录其次，文件最后；同组按名字
        res.Sort(delegate(Cand a, Cand b)
        {
            int ka = a.IsCommand ? 0 : a.IsDir ? 1 : 2;
            int kb = b.IsCommand ? 0 : b.IsDir ? 1 : 2;
            if (ka != kb) return ka - kb;
            return string.Compare(a.Text, b.Text, StringComparison.CurrentCultureIgnoreCase);
        });
        return res;
    }

    void ReplaceToken(string head, string ins, string tail)
    {
        compBusy = true;
        txtCmd.Text = head + ins + tail;
        txtCmd.SelectionStart = (head + ins).Length;
        compBusy = false;
    }

    string ShowText(Cand c)
    {
        return compQuote ? "\"" + c.Text + "\"" : Quote(c.Text);
    }

    void ShowCandidate(string head, string tail, int idx)
    {
        compIdx = idx;
        var c = compCands[idx];
        ReplaceToken(head, ShowText(c), tail);
        compHead = head;

        var sb = new StringBuilder();
        sb.Append("补全 " + (idx + 1) + "/" + compCands.Count + "   ");
        int from = Math.Max(0, idx - 3);
        int to = Math.Min(compCands.Count, from + 9);
        for (int i = from; i < to; i++)
        {
            string name = compCands[i].Text + (compCands[i].IsDir ? "\\" : "");
            sb.Append(i == idx ? "[" + name + "]  " : name + "  ");
        }
        if (to < compCands.Count) sb.Append("…");
        Msg(sb.ToString());
    }

    List<string> Tok(string s)
    {
        var res = new List<string>();
        var sb = new StringBuilder();
        bool q = false;
        foreach (char c in s)
        {
            if (c == '"') { q = !q; continue; }
            if (!q && (c == ' ' || c == '\t')) { if (sb.Length > 0) { res.Add(sb.ToString()); sb.Length = 0; } continue; }
            sb.Append(c);
        }
        if (sb.Length > 0) res.Add(sb.ToString());
        return res;
    }

    internal void Run(string line)
    {
        var t = Tok(line);
        string v = t[0].ToLowerInvariant();

        // Linux 风格：-l -t -S -r -f -p 按字符拆；单个 "-" 仍是参数（cd -）
        var flags = new HashSet<char>();
        var args = new List<string>();
        for (int i = 1; i < t.Count; i++)
        {
            string a = t[i];
            if (a.Length > 1 && a[0] == '-')
                for (int k = 1; k < a.Length; k++) flags.Add(a[k]);
            else
                args.Add(a);
        }
        string a1 = args.Count > 0 ? args[0] : null;

        switch (v)
        {
            case "ls": case "dir": case "ll": LsCmd(flags, args, v == "ll"); break;
            case "ic": case "icons":
                {
                    UiState beforeIc = CaptureUiState();
                    details = false;
                    ApplyView();
                    PushUiUndo(beforeIc, "图标视图");
                    Msg("图标视图 · 真缩略图（Ctrl+滚轮 缩放）");
                    break;
                }
            case "cd": CdCmd(a1); break;
            case "pwd": Msg(curPath); break;
            case "up": GoUp(); break;
            case "back": GoBack(); break;
            case "mkdir": case "md": MkDirCmd(flags, args); break;
            case "rm": case "del": case "erase": RmCmd(flags, args); break;
            case "rmdir": case "rd": RmDirCmd(args); break;
            case "mv": case "ren": case "move": MvCmd(args); break;
            case "cp": case "copy": CpCmd(flags, args); break;
            case "cat": case "type": CatCmd(a1); break;
            case "touch": TouchCmd(a1); break;
            case "trash": TrashCmd(args); break;
            case "sort": SortCmd(t); break;
            case "ta": case "typeahead": TaCmd(a1); break;
            case "sel": SelCmd(a1); break;
            case "icon": case "size": IconCmd(args); break;
            case "big": CycleIconSize(); break;
            case "open": OpenNamed(a1); break;
            case "wt": case "term": case "terminal":
                OpenWt(a1, args.Count > 1 ? args.GetRange(1, args.Count - 1) : null);
                break;
            case "ex": case "explorer": case "exp":
                OpenExplorerAt(a1, flags.Contains('s'));
                break;
            case "info": Info(a1); break;
            case "roots": Roots(); break;
            case "hist": case "history": HistCmd(flags, args); break;
            case "clear": case "cls": hist.Clear(); hIdx = 0; lblStatus.Text = ""; break;
            case "help": case "?": ShowHelp(); break;
            case "exit": case "q": Close(); break;
            default: Msg("未知命令: " + v + "（help 看列表）"); break;
        }
    }

    // help：状态栏一行装不下——弹一个可滚动的深色帮助窗，内容按用途分组写清楚
    void ShowHelp()
    {
        using (var dlg = new HelpForm())
            dlg.ShowDialog(this);
        txtCmd.Focus();
    }

    // ---------------------------------------------------------------- Linux 风格命令
    static string HomeDir() { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }

    // 用户输入 → 文件系统绝对路径：~ 展开、/ 当 \ 用、相对路径挂到当前目录
    string FsPath(string p)
    {
        if (p == null) return null;
        if (p == "~") return HomeDir();
        if (p.StartsWith("~/") || p.StartsWith("~\\")) p = Path.Combine(HomeDir(), p.Substring(2));
        string q = p.Replace('/', '\\');
        try
        {
            if (Path.IsPathRooted(q)) return Path.GetFullPath(q);
            if (Xg.IsFs(curPath)) return Path.GetFullPath(Path.Combine(curPath, q));
        }
        catch { }
        return q;
    }

    // 不认识的裸名字（"OS (C:)"）要继续走显示名匹配，别急着当路径
    static bool LooksLikePath(string p)
    {
        if (p == null) return false;
        if (p == "." || p == ".." || p == "~") return true;
        if (p.IndexOf('\\') >= 0 || p.IndexOf('/') >= 0) return true;
        if (p.Length >= 2 && p[1] == ':') return true;
        return p.StartsWith("~");
    }

    Xg.Item FindItem(string name)
    {
        if (name == null) return null;
        foreach (var it in items)
        {
            if (it == null) continue;
            if (string.Equals(it.Name, name, StringComparison.CurrentCultureIgnoreCase)) return it;
            if (it.Path != null && string.Equals(it.Path, name, StringComparison.CurrentCultureIgnoreCase)) return it;
        }
        return null;
    }

    // hist：无参弹查询窗；带关键字直接跳到最匹配的一个；-t 最近 / -c 次数 / -x 清空
    void HistCmd(HashSet<char> f, List<string> args)
    {
        string sort = f.Contains('c') ? "count" : f.Contains('t') ? "time" : "score";

        if (f.Contains('x'))
        {
            if (MessageBox.Show("清空文件夹历史？（共 " + History.Count + " 条）", "hist -x",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            History.Clear();
            Msg("历史已清空");
            return;
        }

        if (args.Count > 0)
        {
            string q = string.Join(" ", args.ToArray());
            var hit = History.Snapshot(q, sort);
            if (hit.Count == 0) { Msg("历史里没有匹配: " + q); return; }
            LoadFolder(hit[0].Path);
            Msg("hist: " + hit[0].Path + "   （去过 " + hit[0].Count + " 次）");
            return;
        }

        using (var dlg = new HistForm(sort))
        {
            if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.Chosen))
                LoadFolder(dlg.Chosen);
        }
        txtCmd.Focus();
    }

    void CdCmd(string target)
    {
        if (target == null) { LoadFolder(HomeDir()); return; }       // cd → ~
        if (target == "-") { GoBack(); return; }                      // cd - → 上一处
        if (target == "~") { LoadFolder(HomeDir()); return; }
        if (!LooksLikePath(target)) { LoadFolder(target); return; }   // 显示名，例如 "OS (C:)"
        LoadFolder(FsPath(target));
    }

    void LsCmd(HashSet<char> f, List<string> args, bool longForm)
    {
        UiState before = suppressUndo ? null : CaptureUiState();
        bool oldSuppress = suppressUndo;
        suppressUndo = true;                       // `ls 目录` 是一个组合动作，记一条
        try
        {
            if (args.Count > 0) CdCmd(args[0]);
            details = true;
            if (f.Contains('t')) { sortCol = 1; sortAsc = true; }
            else if (f.Contains('S')) { sortCol = 3; sortAsc = true; }
            else if (f.Contains('r')) sortAsc = !sortAsc;
            if ((f.Contains('t') || f.Contains('S')) && f.Contains('r')) sortAsc = false;
            UpdateHeaders();
            ApplySort(items);
            ApplyView();
            Msg("ls  " + lv.Items.Count + " 项 · " + ColNames[sortCol] + (sortAsc ? " ↑" : " ↓"));
        }
        finally { suppressUndo = oldSuppress; }
        if (before != null) PushUiUndo(before, "ls" + (args.Count > 0 ? " " + args[0] : ""));
    }

    void MkDirCmd(HashSet<char> f, List<string> args)
    {
        if (args.Count == 0) { Msg("用法: mkdir [-p] 目录"); return; }
        if (!Xg.IsFs(curPath)) { Msg("当前是虚拟命名空间"); return; }
        string full = FsPath(args[0]);
        if (string.IsNullOrEmpty(full)) { Msg("mkdir: 目标无效"); return; }
        if (Directory.Exists(full)) { Msg("mkdir: 已存在 " + full); return; }
        if (!f.Contains('p'))
        {
            string parent = null;
            try { parent = Path.GetDirectoryName(full); } catch { }
            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
            { Msg("mkdir: 上级目录不存在（建多级用 mkdir -p）"); return; }
        }
        try
        {
            Directory.CreateDirectory(full);
            PushUndo("mkdir " + full,
                delegate
                {
                    if (!Exists(full)) return "目录已不存在";
                    return RecyclePath(full) ? null : "移入回收站失败";
                },
                delegate
                {
                    try
                    {
                        if (Exists(full)) return "已存在: " + full;
                        Directory.CreateDirectory(full);
                        return (string)null;
                    }
                    catch (Exception ex) { return ex.Message; }
                });
            Populate();
            lv.SelectedItems.Clear();          // 只留新建的这一项，否则 Delete 会把旧选中项一起带走
            foreach (ListViewItem row in lv.Items)
            {
                var it = row.Tag as Xg.Item;
                if (it != null && it.Path != null && string.Equals(it.Path, full, StringComparison.CurrentCultureIgnoreCase))
                { row.Selected = true; row.Focused = true; lv.EnsureVisible(row.Index); }
            }
            Msg("mkdir: 已创建 " + full + "（已选中，Delete 可删 · Ctrl+Z 撤销）");
        }
        catch (Exception ex) { Msg("mkdir: " + ex.Message); }
    }

    // rm 在 Linux 里是永久删除：目录要 -r，-f 不再确认
    void RmCmd(HashSet<char> f, List<string> args)
    {
        if (args.Count == 0) { Msg("用法: rm [-r] [-f] 目标…（进回收站用 trash）"); return; }
        var targets = new List<Xg.Item>();
        foreach (var a in args)
        {
            var it = FindItem(a);
            if (it != null) { targets.Add(it); continue; }
            string p = FsPath(a);
            if (p != null && (File.Exists(p) || Directory.Exists(p)))
            {
                var o = new Xg.Item();
                o.Name = Path.GetFileName(p);
                o.Path = p;
                o.IsFolder = Directory.Exists(p);
                targets.Add(o);
            }
        }
        if (targets.Count == 0) { Msg("rm: 没有匹配的目标"); return; }

        foreach (var it in targets)
            if (it.IsFolder && !f.Contains('r')) { Msg("rm: " + it.Name + " 是目录，用 rm -r"); return; }

        if (!f.Contains('f'))
        {
            var names = new List<string>();
            foreach (var it in targets.Take(5)) names.Add(it.Name);
            if (MessageBox.Show("永久删除 " + targets.Count + " 项？\n\n" + string.Join("\n", names.ToArray()) +
                                "\n\n不会进回收站。",
                    "rm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
        }

        int ok = 0;
        var errs = new List<string>();
        foreach (var it in targets)
        {
            try
            {
                if (!Xg.IsFs(it.Path)) { it.Com.InvokeVerb("delete"); ok++; continue; }
                if (it.IsFolder) Directory.Delete(it.Path, true);
                else File.Delete(it.Path);
                ok++;
            }
            catch (Exception ex) { errs.Add(it.Name + " —— " + ex.Message); }
        }
        Populate();
        Msg("rm: 删除 " + ok + (errs.Count > 0 ? "，失败 " + errs.Count : ""));
        if (errs.Count > 0)
            MessageBox.Show(string.Join("\n", errs.Take(4).ToArray()), "rm 失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    void RmDirCmd(List<string> args)
    {
        if (args.Count == 0) { Msg("用法: rmdir 目录"); return; }
        foreach (var a in args)
        {
            var it = FindItem(a);
            string p = it != null ? it.Path : FsPath(a);
            if (p == null || !Directory.Exists(p)) { Msg("rmdir: 没有这个目录: " + a); return; }
            try { Directory.Delete(p, false); }
            catch (Exception ex) { Msg("rmdir: " + ex.Message); return; }
        }
        Populate();
        Msg("rmdir: 完成");
    }

    void MvCmd(List<string> args)
    {
        if (args.Count != 2) { Msg("用法: mv 源 目标"); return; }
        var src = FindItem(args[0]);
        string sp = src != null ? src.Path : FsPath(args[0]);
        if (sp == null || (!File.Exists(sp) && !Directory.Exists(sp))) { Msg("mv: 没有这个文件: " + args[0]); return; }
        bool isDir = Directory.Exists(sp);
        string dp = FsPath(args[1]);
        if (string.IsNullOrEmpty(dp)) { Msg("mv: 目标无效"); return; }
        try
        {
            if (Directory.Exists(dp)) dp = Path.Combine(dp, Path.GetFileName(sp));   // 移进目录
            if (isDir) Directory.Move(sp, dp); else File.Move(sp, dp);
            string mvSrc = sp, mvDst = dp;
            PushUndo("mv " + Path.GetFileName(sp) + " → " + dp,
                delegate
                {
                    try
                    {
                        if (!Exists(mvDst)) return "找不到 " + mvDst;
                        if (Exists(mvSrc)) return "原位置已存在: " + mvSrc;
                        MovePath(mvDst, mvSrc, Directory.Exists(mvDst));
                        return (string)null;
                    }
                    catch (Exception ex) { return ex.Message; }
                },
                delegate
                {
                    try
                    {
                        if (!Exists(mvSrc)) return "找不到 " + mvSrc;
                        if (Exists(mvDst)) return "目标已存在: " + mvDst;
                        MovePath(mvSrc, mvDst, Directory.Exists(mvSrc));
                        return (string)null;
                    }
                    catch (Exception ex) { return ex.Message; }
                });
            Populate();
            Msg("mv: " + Path.GetFileName(sp) + " → " + dp + "（Ctrl+Z 撤销）");
        }
        catch (Exception ex) { Msg("mv: " + ex.Message); }
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.GetFiles(src))
            File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(src))
            CopyDir(dir, Path.Combine(dst, Path.GetFileName(dir)));
    }

    void CpCmd(HashSet<char> f, List<string> args)
    {
        if (args.Count != 2) { Msg("用法: cp [-r] 源 目标"); return; }
        var src = FindItem(args[0]);
        string sp = src != null ? src.Path : FsPath(args[0]);
        if (sp == null || (!File.Exists(sp) && !Directory.Exists(sp))) { Msg("cp: 没有这个文件: " + args[0]); return; }
        bool isDir = Directory.Exists(sp);
        if (isDir && !f.Contains('r')) { Msg("cp: " + args[0] + " 是目录，用 cp -r"); return; }
        string dp = FsPath(args[1]);
        if (string.IsNullOrEmpty(dp)) { Msg("cp: 目标无效"); return; }
        try
        {
            if (Directory.Exists(dp)) dp = Path.Combine(dp, Path.GetFileName(sp));
            bool dstExisted = Exists(dp);            // 覆盖已有目标时撤销没法恢复原内容，不登记
            if (isDir) CopyDir(sp, dp); else File.Copy(sp, dp, true);
            if (!dstExisted)
            {
                var cpPairs = new List<string[]> { new string[] { sp, dp } };
                PushPasteUndo(Path.GetDirectoryName(dp), cpPairs, false);
            }
            Populate();
            Msg("cp: " + Path.GetFileName(sp) + " → " + dp + (dstExisted ? "" : "（Ctrl+Z 撤销）"));
        }
        catch (Exception ex) { Msg("cp: " + ex.Message); }
    }

    // cat：把文件选中，正文用右侧预览显示（前 120 行）
    void CatCmd(string name)
    {
        if (name == null) { Msg("用法: cat 文件"); return; }
        UiState before = CaptureUiState();
        for (int i = 0; i < lv.Items.Count; i++)
        {
            var it = lv.Items[i].Tag as Xg.Item;
            if (it == null) continue;
            bool hit = string.Equals(it.Name, name, StringComparison.CurrentCultureIgnoreCase) ||
                       (it.Path != null && string.Equals(it.Path, name, StringComparison.CurrentCultureIgnoreCase));
            if (!hit) continue;
            if (it.IsFolder) { Msg("cat: " + name + " 是目录"); return; }
            SelectOnly(i);
            RenderPreview();
            Msg("cat: " + it.Name + "（正文在右侧预览，前 120 行）");
            PushUiUndo(before, "预览 " + it.Name);
            return;
        }
        Msg("cat: 没有这个文件: " + name);
    }

    void TouchCmd(string name)
    {
        if (name == null) { Msg("用法: touch 文件名"); return; }
        if (!Xg.IsFs(curPath)) { Msg("当前是虚拟命名空间"); return; }
        string p = FsPath(name);
        try
        {
            bool existed = File.Exists(p);
            if (existed) File.SetLastWriteTime(p, DateTime.Now);
            else
            {
                File.WriteAllText(p, "");
                string tp = p;
                PushUndo("touch " + tp,
                    delegate
                    {
                        if (!File.Exists(tp)) return "文件已不存在";
                        return RecyclePath(tp) ? null : "移入回收站失败";
                    },
                    delegate
                    {
                        try
                        {
                            if (File.Exists(tp)) return "文件已存在: " + tp;
                            File.WriteAllText(tp, "");
                            return (string)null;
                        }
                        catch (Exception ex) { return ex.Message; }
                    });
            }
            Populate();
            for (int i = 0; i < lv.Items.Count; i++)
            {
                var it = lv.Items[i].Tag as Xg.Item;
                if (it != null && it.Path != null && string.Equals(it.Path, p, StringComparison.CurrentCultureIgnoreCase))
                { SelectOnly(i); break; }
            }
            Msg("touch: " + p + (existed ? "" : "（Ctrl+Z 撤销）"));
        }
        catch (Exception ex) { Msg("touch: " + ex.Message); }
    }

    // trash：走回收站（GUI 的 Delete 同款）
    void TrashCmd(List<string> args)
    {
        if (args.Count == 0) { Msg("用法: trash 目标…"); return; }
        lv.SelectedItems.Clear();
        int n = 0;
        foreach (ListViewItem row in lv.Items)
        {
            var it = row.Tag as Xg.Item;
            if (it == null) continue;
            foreach (var a in args)
                if (string.Equals(it.Name, a, StringComparison.CurrentCultureIgnoreCase)) { row.Selected = true; n++; break; }
        }
        if (n == 0) { Msg("trash: 没有匹配的项"); return; }
        DeleteSelected(false);
    }

    static bool WildMatch(string name, string pat)
    {
        var sb = new StringBuilder("^");
        foreach (char c in pat)
        {
            if (c == '*') sb.Append(".*");
            else if (c == '?') sb.Append('.');
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append("$");
        return Regex.IsMatch(name, sb.ToString(), RegexOptions.IgnoreCase);
    }

    // sel *.md / sel pic.jpg：按名字选（支持 * ?），用来配合预览和批量操作
    void SelCmd(string pat)
    {
        if (pat == null) { Msg("用法: sel 名字或 *.md"); return; }
        UiState before = CaptureUiState();
        var hits = new List<ListViewItem>();
        foreach (ListViewItem r in lv.Items)
        {
            var it = r.Tag as Xg.Item;
            if (it == null) continue;
            if (WildMatch(it.Name, pat)) hits.Add(r);
        }
        lv.SelectedItems.Clear();
        foreach (var r in hits) r.Selected = true;
        if (hits.Count > 0)
        {
            hits[0].Focused = true;
            lv.EnsureVisible(hits[0].Index);
        }
        Msg(hits.Count == 0 ? "没有匹配: " + pat : "选中 " + hits.Count + " 项");
        PushUiUndo(before, "选择 " + pat);
    }

    void IconCmd(List<string> args)
    {
        if (args.Count < 1) { Msg("图标大小 " + iconPx + "px；用法: icon 48|96|144|256"); return; }
        string a = args[0].ToLowerInvariant();
        if (a.EndsWith("px")) a = a.Substring(0, a.Length - 2);
        int px;
        if (!int.TryParse(a, out px) || Array.IndexOf(IconSteps, px) < 0)
        {
            Msg("用法: icon 48|96|144|256（big 依次循环）");
            return;
        }
        SetIconSize(px);
    }

    void SortCmd(List<string> t)    {
        string key = t.Count > 1 ? t[1].ToLowerInvariant() : "";
        int col;
        if (key == "name") col = 0;
        else if (key == "date" || key == "time") col = 1;
        else if (key == "type") col = 2;
        else if (key == "size") col = 3;
        else if (key.Length == 0) { col = sortCol; }
        else { Msg("用法: sort name|date|type|size [asc|desc]"); return; }

        UiState before = CaptureUiState();
        bool asc = sortAsc;
        if (key.Length > 0) { sortCol = col; asc = true; }
        if (t.Count > 2)
        {
            string d = t[2].ToLowerInvariant();
            if (d == "desc" || d == "d" || d == "down") asc = false;
            else if (d == "asc" || d == "a" || d == "up") asc = true;
        }
        sortAsc = asc;
        UpdateHeaders();
        ResortRows();
        Msg("排序：" + ColNames[sortCol] + (sortAsc ? " 升序" : " 降序"));
        PushUiUndo(before, "排序：" + ColNames[sortCol] + (sortAsc ? " 升序" : " 降序"));
    }

    void TaCmd(string mode)
    {
        UiState before = CaptureUiState();
        if (mode != null && mode.Length > 0)
        {
            string m = mode.ToLowerInvariant();
            if (m == "search" || m == "filter") taSearch = true;
            else if (m == "select" || m == "jump") taSearch = false;
            else { Msg("用法: ta [search|select]"); return; }
            TypeAheadReset(true);
        }
        Msg("typeahead: " + (taSearch
            ? "search —— 输入即过滤列表（Nautilus 默认）"
            : "select —— 只选中第一个命中，不过滤（Nautilus 补丁）") +
            "   ·   ta search|select 切换");
        PushUiUndo(before, "typeahead: " + (taSearch ? "search" : "select"));
    }

    void OpenNamed(string name)
    {
        if (name == null) { Msg("用法: open 名字"); return; }
        foreach (ListViewItem row in lv.Items)
        {
            var it = row.Tag as Xg.Item;
            if (it == null) continue;
            if (string.Equals(it.Name, name, StringComparison.CurrentCultureIgnoreCase))
            {
                Open(it);        // 图片会进内置看图（可左右切）
                return;
            }
        }
        Msg("没找到: " + name);
    }

    void Info(string name)
    {
        if (name == null) { Msg("用法: info 名字"); return; }
        foreach (ListViewItem row in lv.Items)
        {
            var it = row.Tag as Xg.Item;
            if (it == null) continue;
            if (string.Equals(it.Name, name, StringComparison.CurrentCultureIgnoreCase))
            {
                Msg(it.Name + "   " + (it.Path ?? "-") + "   " + (it.Type ?? "") + "   " +
                    (it.IsFolder ? "目录" : Xg.Human(it.Size)) +
                    (it.Modified != DateTime.MinValue ? "   " + it.Modified.ToString("yyyy-MM-dd HH:mm") : "") +
                    "   " + (Xg.IsFs(it.Path) ? "filesystem" : "virtual"));
                return;
            }
        }
        Msg("没找到: " + name);
    }

    string Head(int n)
    {
        var names = new List<string>();
        for (int i = 0; i < lv.Items.Count && i < n; i++) names.Add(lv.Items[i].Text);
        return string.Join(", ", names.ToArray());
    }

    // 读某个干跑日志的最后一行（自检看 XG_WT_DRY / XG_EX_DRY 里拼出来的命令行）
    static string LastLine(string path)
    {
        try
        {
            if (!File.Exists(path)) return "(none)";
            var lines = File.ReadAllLines(path, Encoding.UTF8);
            return lines.Length > 0 ? lines[lines.Length - 1] : "(empty)";
        }
        catch (Exception e) { return "ERR " + e.Message; }
    }

    // --selftest：不依赖鼠标，按脚本跑一遍视图 / 排序 / 面包屑 / 右键菜单 / 预览
    string CompText(string line)
    {
        txtCmd.Text = line;
        txtCmd.SelectionStart = txtCmd.TextLength;
        Complete(false);
        return txtCmd.Text;
    }

    string CompTextTimes(string line, int n)
    {
        txtCmd.Text = line;
        txtCmd.SelectionStart = txtCmd.TextLength;
        for (int i = 0; i < n; i++) Complete(false);
        return txtCmd.Text;
    }

    string CompTextBackward(string line)
    {
        txtCmd.Text = line;
        txtCmd.SelectionStart = txtCmd.TextLength;
        Complete(false);
        Complete(true);
        return txtCmd.Text;
    }

    internal void SelfTest(StringBuilder sb)
    {
        sb.AppendLine("path=" + curPath);
        sb.AppendLine("start: view=" + lv.View + " details=" + details + " btn=" + btnView.Text + " rows=" + lv.Items.Count);

        Run("ic");
        sb.AppendLine("after ic: view=" + lv.View + " details=" + details + " btn=" + btnView.Text +
                      " big=" + ilBig.Images.Count + " size=" + ilBig.ImageSize.Width +
                      " rows=" + lv.Items.Count);
        if (ilBig.Images.Count > 0)
            sb.AppendLine("big[0]=" + ilBig.Images[0].Width + "x" + ilBig.Images[0].Height +
                          " attached=" + (lv.LargeImageList == ilBig));

        Run("ls");
        sb.AppendLine("after ls: view=" + lv.View + " details=" + details + " btn=" + btnView.Text);

        // ex：和 wt 一套目标解析，开的是资源管理器。XG_EX_DRY 只记一行、不真弹窗口
        try
        {
            string dry = Path.Combine(Path.GetTempPath(), "xg-ex.txt");
            string probe = Path.Combine(curPath, "__xg_ex_probe");
            string keep = Environment.GetEnvironmentVariable("XG_EX_DRY");
            try { File.Delete(dry); } catch { }
            Environment.SetEnvironmentVariable("XG_EX_DRY", "1");
            try
            {
                Directory.CreateDirectory(probe);
                File.WriteAllText(Path.Combine(probe, "pick.txt"), "ex probe\r\n");
                Run("ex");
                sb.AppendLine("ex          -> " + LastLine(dry));
                Run("ex __xg_ex_probe");
                sb.AppendLine("ex dir      -> " + LastLine(dry));
                Run("ex __xg_ex_probe\\pick.txt");
                sb.AppendLine("ex file     -> " + LastLine(dry));
                Run("ex -s __xg_ex_probe\\pick.txt");
                sb.AppendLine("ex -s file  -> " + LastLine(dry));
                Run("ex __xg_no_such_dir__");
                sb.AppendLine("ex bogus    -> msg=" + lblStatus.Text.Trim() + "  (dry 没多记一行: " +
                              LastLine(dry).StartsWith("/select,\"", StringComparison.Ordinal) + ")");
            }
            finally
            {
                Environment.SetEnvironmentVariable("XG_EX_DRY", keep);
                try { if (Directory.Exists(probe)) Directory.Delete(probe, true); } catch { }
                try { Populate(); } catch { }
            }
        }
        catch (Exception ex) { sb.AppendLine("ex EXCEPTION " + ex.Message); }

        // wt：这轮只改了"起点"，wt 命令本身没动——干跑（XG_WT_DRY）防回归，
        // 目标解析 / 拼出来的命令行要和以前一样，且不真弹终端
        try
        {
            string dryWt = Path.Combine(Path.GetTempPath(), "xg-wt.txt");
            string probeWt = Path.Combine(curPath, "__xg_wt_probe");
            string keepWt = Environment.GetEnvironmentVariable("XG_WT_DRY");
            try { File.Delete(dryWt); } catch { }
            Environment.SetEnvironmentVariable("XG_WT_DRY", "1");
            try
            {
                Directory.CreateDirectory(probeWt);
                File.WriteAllText(Path.Combine(probeWt, "pick.txt"), "wt probe\r\n");
                Run("wt");
                sb.AppendLine("wt          -> " + LastLine(dryWt));
                Run("wt .");
                sb.AppendLine("wt .        -> " + LastLine(dryWt));
                Run("wt ..");
                sb.AppendLine("wt ..       -> " + LastLine(dryWt));
                Run("wt __xg_wt_probe");
                sb.AppendLine("wt dir      -> " + LastLine(dryWt));
                Run("wt __xg_wt_probe\\pick.txt");
                sb.AppendLine("wt file     -> " + LastLine(dryWt));
                Run("wt __xg_wt_probe bash");
                sb.AppendLine("wt dir+cmd  -> " + LastLine(dryWt));
                string beforeBogus = LastLine(dryWt);
                Run("wt __xg_no_such_dir__");
                sb.AppendLine("wt bogus    -> msg=" + lblStatus.Text.Trim() + "  (dry 没多记一行: " +
                              (LastLine(dryWt) == beforeBogus) + ")");
            }
            finally
            {
                Environment.SetEnvironmentVariable("XG_WT_DRY", keepWt);
                try { if (Directory.Exists(probeWt)) Directory.Delete(probeWt, true); } catch { }
                try { Populate(); } catch { }
            }
        }
        catch (Exception ex) { sb.AppendLine("wt EXCEPTION " + ex.Message); }

        Run("sort size desc");
        sb.AppendLine("sort size desc: " + Head(4) + "   header=" + lv.Columns[3].Text);
        Run("sort name asc");
        sb.AppendLine("sort name asc: " + Head(4) + "   header=" + lv.Columns[0].Text);
        Run("sort date desc");
        sb.AppendLine("sort date desc: " + Head(2) + "   header=" + lv.Columns[1].Text);

        var crumbs = new List<string>();
        foreach (Control c in crumb.Controls) crumbs.Add(c.Text);
        sb.AppendLine("crumbs=" + string.Join(" | ", crumbs.ToArray()));

        // Tab 补全：直接调 Complete，不依赖键盘（键盘路径见 CmdBox.IsInputKey）
        sb.AppendLine("tab is input key: " + txtCmd.TabIsInputKey);
        txtCmd.Text = "mk";
        txtCmd.SelectionStart = txtCmd.TextLength;
        CmdKeyDown(txtCmd, new KeyEventArgs(Keys.Tab));
        sb.AppendLine("tab via KeyDown   -> '" + txtCmd.Text + "'");
        sb.AppendLine("compl 'mk'          -> '" + CompText("mk") + "'");
        sb.AppendLine("compl 'wt'          -> '" + CompText("wt") + "'");
        sb.AppendLine("compl 'ex'          -> '" + CompText("ex") + "'");
        sb.AppendLine("compl 'cd ex'       -> '" + CompText("cd ex") + "'");
        sb.AppendLine("compl 'cd xs\\xg.e'  -> '" + CompText("cd xs\\xg.e") + "'");
        sb.AppendLine("compl 'cd 有'       -> '" + CompText("cd 有") + "'");
        sb.AppendLine("compl 'cd ..\\f'    -> '" + CompText("cd ..\\f") + "'");
        sb.AppendLine("compl cycle 'cd 'x3 -> '" + CompTextTimes("cd ", 3) + "'");
        sb.AppendLine("compl shift-tab     -> '" + CompTextBackward("cd ") + "'");
        sb.AppendLine("compl none 'zzz'    -> '" + CompText("cd zzz") + "'");

        // 上下键挪选中：必须单选，不能累加（MultiSelect 下 .Selected=true 是"加上"）
        txtCmd.Clear();
        lv.SelectedItems.Clear();
        lv.Items[0].Selected = true;
        lv.Items[0].Focused = true;
        CmdKeyDown(txtCmd, new KeyEventArgs(Keys.Down));
        CmdKeyDown(txtCmd, new KeyEventArgs(Keys.Down));
        sb.AppendLine("arrow down x2: sel=" + lv.SelectedItems.Count +
                      " focus=" + (lv.FocusedItem == null ? -1 : lv.FocusedItem.Index));
        CmdKeyDown(txtCmd, new KeyEventArgs(Keys.Up));
        sb.AppendLine("arrow up:      sel=" + lv.SelectedItems.Count +
                      " focus=" + (lv.FocusedItem == null ? -1 : lv.FocusedItem.Index));

        // 右键菜单：选中项菜单（打开/打开方式/复制/剪切/复制路径/复制名称/快捷方式...）和空白处菜单
        try
        {
            ListViewItem fileRow = null;
            foreach (ListViewItem row in lv.Items)
            {
                var it = row.Tag as Xg.Item;
                if (it != null && !it.IsFolder && Xg.IsFs(it.Path)) { fileRow = row; break; }
            }
            lv.SelectedItems.Clear();
            if (fileRow != null) { fileRow.Selected = true; fileRow.Focused = true; }

            lv.ContextMenuStrip = menu;
            menu.Show(lv, new Point(20, 20));
            sb.AppendLine("menu: open=" + miOpen.Enabled + " | " + miTerm.Text + " | props=" + miProps.Enabled +
                          " | openas=" + miOpenAs.Enabled + " | copy=" + miCopyFile.Enabled + " | cut=" + miCutFile.Enabled +
                          " | copyPath=" + miCopyPath.Enabled + " | copyName=" + miCopyName.Enabled +
                          " | lns=" + miShortcut.Enabled);
            bool itemOk = fileRow != null && miOpen.Enabled && miOpenAs.Enabled && miCopyFile.Enabled &&
                          miCutFile.Enabled && miCopyPath.Enabled && miCopyName.Enabled && miShortcut.Enabled &&
                          miProps.Enabled && miExplorer.Enabled && miTerm.Enabled;
            CtxCheck(sb, itemOk, "item menu", fileRow == null ? "no file row" : fileRow.Text);
            menu.Close();

            lv.SelectedItems.Clear();
            lv.ContextMenuStrip = bgMenu;
            bgMenu.Show(lv, new Point(20, 20));
            sb.AppendLine("bgmenu: refresh=" + bgRefresh.Enabled + " | paste=" + bgPaste.Enabled +
                          " | newFolder=" + bgNewFolder.Enabled + " | newFile=" + bgNewFile.Enabled +
                          " | all=" + bgSelectAll.Enabled + " | explorer=" + bgExplorer.Enabled +
                          " | props=" + bgProps.Enabled);
            bool bgOk = bgRefresh.Enabled && bgNewFolder.Enabled && bgNewFile.Enabled && bgSelectAll.Enabled &&
                        bgTerm.Enabled && bgExplorer.Enabled && bgProps.Enabled && bgPaste.Enabled == ClipboardHasFiles();
            CtxCheck(sb, bgOk, "bg menu", "curPath=" + curPath);
            bgMenu.Close();
        }
        catch (Exception ex) { sb.AppendLine("menu EXCEPTION " + ex.Message); }

        // 右键里的文件操作（静态核心，不碰剪贴板）：复制 / 重名出"副本" / 剪切 / 新建名字
        string ctxDir = null;
        try
        {
            ctxDir = Path.Combine(curPath, "__xg_ctx_tmp");
            if (Directory.Exists(ctxDir)) Directory.Delete(ctxDir, true);
            Directory.CreateDirectory(ctxDir);
            string srcFile = Path.Combine(ctxDir, "a.txt");
            File.WriteAllText(srcFile, "a\r\n");
            string destDir = Path.Combine(ctxDir, "dest");
            Directory.CreateDirectory(destDir);
            var created = new List<string>();
            var errs = new List<string>();

            int c1 = PastePaths(destDir, new List<string> { srcFile }, false, created, errs);
            CtxCheck(sb, c1 == 1 && File.Exists(Path.Combine(destDir, "a.txt")) && errs.Count == 0,
                     "paste copy", "ok=" + c1 + " exists=" + File.Exists(Path.Combine(destDir, "a.txt")) + " errs=" + errs.Count);

            created.Clear(); errs.Clear();
            int c2 = PastePaths(destDir, new List<string> { srcFile }, false, created, errs);
            bool dup = File.Exists(Path.Combine(destDir, "a - 副本.txt"));
            CtxCheck(sb, c2 == 1 && dup && errs.Count == 0, "paste copy conflict -> 副本",
                     "ok=" + c2 + " dup=" + dup + " errs=" + errs.Count);

            created.Clear(); errs.Clear();
            int c3 = PastePaths(ctxDir, new List<string> { srcFile }, false, created, errs);
            bool dup2 = File.Exists(Path.Combine(ctxDir, "a - 副本.txt"));
            CtxCheck(sb, c3 == 1 && dup2 && File.Exists(srcFile), "paste copy same dir -> 副本",
                     "ok=" + c3 + " dup=" + dup2);

            created.Clear(); errs.Clear();
            int c4 = PastePaths(destDir, new List<string> { srcFile }, true, created, errs);
            CtxCheck(sb, c4 == 0 && errs.Count == 1 && File.Exists(srcFile), "paste move conflict keeps source",
                     "ok=" + c4 + " errs=" + errs.Count + " src=" + File.Exists(srcFile));

            string sub = Path.Combine(ctxDir, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(sub, "b.txt"), "b\r\n");
            created.Clear(); errs.Clear();
            int c5 = PastePaths(destDir, new List<string> { sub }, true, created, errs);
            bool moved = !Directory.Exists(sub) && File.Exists(Path.Combine(destDir, "sub", "b.txt"));
            CtxCheck(sb, c5 == 1 && moved && errs.Count == 0, "paste move dir",
                     "ok=" + c5 + " moved=" + moved + " errs=" + errs.Count);

            string nf1 = UniqueNewName(destDir, "新建文件夹", "");
            Directory.CreateDirectory(Path.Combine(destDir, nf1));
            string nf2 = UniqueNewName(destDir, "新建文件夹", "");
            CtxCheck(sb, nf1 == "新建文件夹" && nf2 == "新建文件夹 (2)", "new name unique", nf1 + " -> " + nf2);
        }
        catch (Exception ex) { sb.AppendLine("ctx EXCEPTION " + ex.Message); }
        finally
        {
            try
            {
                if (ctxDir != null && Directory.Exists(ctxDir)) Directory.Delete(ctxDir, true);
                Populate();
            }
            catch { }
        }

        if (lv.Items.Count > 0)
        {
            lv.SelectedItems.Clear();
            lv.Items[0].Selected = true;
            RenderPreview();
            sb.AppendLine("preview: image=" + (pic.Image != null) + " textLen=" + lblPreview.Text.Length +
                          " first=" + (lblPreview.Text.Length > 0 ? lblPreview.Text.Split('\n')[0] : ""));
        }

        foreach (ListViewItem row in lv.Items)
        {
            var it = row.Tag as Xg.Item;
            if (it == null || it.Path == null) continue;
            if (!it.Path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) continue;
            lv.SelectedItems.Clear();
            row.Selected = true;
            RenderPreview();
            sb.AppendLine("image preview: image=" + (pic.Image != null) +
                          " size=" + (pic.Image != null ? pic.Image.Width + "x" + pic.Image.Height : "-") +
                          " visible=" + pic.Visible);
            break;
        }

        Run("ic");
        sb.AppendLine("ic again: view=" + lv.View + " btn=" + btnView.Text + " rows=" + lv.Items.Count);
        // 从图标视图变回列表：F4（LvKeyDown 真路径）→ 明细视图
        LvKeyDown(lv, new KeyEventArgs(Keys.F4));
        sb.AppendLine((details && lv.View == View.Details ? "view ok:  " : "FAIL view: ") +
                      "F4 icon->list -> view=" + lv.View + " details=" + details + " btn=" + btnView.Text);

        // 图标尺寸档位（看大图 / 相片）
        Run("icon 256");
        sb.AppendLine("icon 256: px=" + iconPx + " imageList=" + ilBig.ImageSize.Width +
                      " btn=" + btnSize.Text + " view=" + lv.View);
        Run("icon 96");
        sb.AppendLine("icon 96:  px=" + iconPx + " imageList=" + ilBig.ImageSize.Width);

        // 上一级：进子目录再 up，应该回到原处
        string before = curPath;
        Run("cd xs");
        string inside = curPath;
        GoUp();
        sb.AppendLine("cd xs -> " + (inside != before) + " ; up -> " + (curPath == before ? "ok" : curPath));

        // Alt+↑ 走真实 KeyDown 路径（焦点在命令行时也该导航）
        Run("cd xs");
        CmdKeyDown(txtCmd, new KeyEventArgs(Keys.Up | Keys.Alt));
        sb.AppendLine("alt+up via KeyDown -> " + (curPath == before ? "ok" : curPath));

        // sel + 预览尺寸
        Run("sel *.md");
        sb.AppendLine("sel *.md -> selected=" + lv.SelectedItems.Count +
                      " previewLen=" + lblPreview.Text.Length);

        // mkdir 之后必须只剩新建的一项被选中（否则 Delete 会连带删掉原来的选中项）
        if (!rootsView)
        {
            try
            {
                Run("mkdir __xg_selftest_tmp");
                sb.AppendLine("mkdir: selected=" + lv.SelectedItems.Count +
                              " first='" + (lv.SelectedItems.Count > 0 ? lv.SelectedItems[0].Text : "-") + "'");
                string tmp = Path.Combine(curPath, "__xg_selftest_tmp");
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Populate();
            }
            catch (Exception ex) { sb.AppendLine("mkdir test EXCEPTION " + ex.Message); }
        }

        // Linux 风格命令：在临时目录里跑一遍，最后清干净
        if (!rootsView)
        {
            string baseDir = curPath;
            string lx = Path.Combine(baseDir, "__xg_lx");
            string lx3 = Path.Combine(baseDir, "__xg_lx3");
            try
            {
                Run("mkdir -p __xg_lx/deep/a");
                sb.AppendLine("mkdir -p: " + Directory.Exists(Path.Combine(lx, "deep\\a")));
                Run("touch __xg_lx/deep/a/x.txt");
                bool made = File.Exists(Path.Combine(lx, "deep\\a\\x.txt"));
                if (made) File.WriteAllText(Path.Combine(lx, "deep\\a\\x.txt"), "hello linux\r\n");
                sb.AppendLine("touch: " + made);

                Run("cd __xg_lx/deep/a");
                Run("cat x.txt");
                sb.AppendLine("cd/cat: in=" + curPath.EndsWith("a") + " previewLen=" + lblPreview.Text.Length);
                Run("cd -");
                sb.AppendLine("cd -: back=" + (curPath == baseDir));

                Run("ls -t");
                sb.AppendLine("ls -t: header=" + lv.Columns[1].Text);

                Run("cp -r __xg_lx __xg_lx2");
                bool copied = Directory.Exists(Path.Combine(baseDir, "__xg_lx2"));
                Run("mv __xg_lx2 __xg_lx3");
                sb.AppendLine("cp -r/mv: copied=" + copied + " moved=" + Directory.Exists(lx3));

                Run("rm -rf __xg_lx __xg_lx3");
                sb.AppendLine("rm -rf: gone=" + (!Directory.Exists(lx) && !Directory.Exists(lx3)));
            }
            catch (Exception ex) { sb.AppendLine("linux cmds EXCEPTION " + ex.Message); }
            finally
            {
                try { if (Directory.Exists(lx)) Directory.Delete(lx, true); } catch { }
                try { if (Directory.Exists(lx3)) Directory.Delete(lx3, true); } catch { }
                try { if (Directory.Exists(Path.Combine(baseDir, "__xg_lx2"))) Directory.Delete(Path.Combine(baseDir, "__xg_lx2"), true); } catch { }
                try { Populate(); } catch { }
            }
        }

        // 历史：进去一次、回来、再按关键字跳回去
        if (!rootsView)
        {
            string hp = Path.Combine(curPath, "__xg_hist_probe");
            try
            {
                Directory.CreateDirectory(hp);
                Run("cd __xg_hist_probe");
                Run("cd ..");
                Run("hist __xg_hist_probe");
                sb.AppendLine("hist: entries=" + History.Count +
                              " jumped=" + curPath.EndsWith("__xg_hist_probe", StringComparison.OrdinalIgnoreCase));

                // 关键词匹配：hist 查询窗与主列表 search 共用 Xg.KeywordMatch（空格分隔多关键词 AND）
                var kwHit = History.Snapshot("__xg_hist_probe probe", "score");
                var kwMiss = History.Snapshot("__xg_hist_probe 没有这个词", "score");
                bool kwOk = kwHit.Any(x => x.Path.EndsWith("__xg_hist_probe", StringComparison.OrdinalIgnoreCase)) &&
                            kwMiss.Count == 0;
                sb.AppendLine((kwOk ? "hist kw ok:  " : "FAIL hist kw: ") +
                              "keywords AND -> hit=" + kwHit.Count + " miss=" + kwMiss.Count);

                // 查询窗里直接敲关键词（WM_CHAR 真进 HistList.WndProc），Backspace 删字符，Esc 清空
                try
                {
                    using (var hf = new HistForm("score"))
                    {
                        foreach (char ch in "hist probe")
                            Xg.SendMessage(hf.ListHandle, 0x0102, (IntPtr)(int)ch, IntPtr.Zero);
                        bool typedOk = hf.KeywordText == "hist probe" &&
                                       hf.Rows.Any(x => x.Path.EndsWith("__xg_hist_probe", StringComparison.OrdinalIgnoreCase));
                        Xg.SendMessage(hf.ListHandle, 0x0102, (IntPtr)8, IntPtr.Zero);   // VK_BACK → WM_CHAR '\b'
                        bool backOk = hf.KeywordText == "hist prob" && hf.Rows.Any(
                            x => x.Path.EndsWith("__xg_hist_probe", StringComparison.OrdinalIgnoreCase));
                        bool clearOk = hf.ClearKeyword() && hf.KeywordText.Length == 0 && !hf.ClearKeyword();
                        Xg.SendMessage(hf.ListHandle, 0x010D, IntPtr.Zero, IntPtr.Zero);   // WM_IME_STARTCOMPOSITION
                        bool imeOk = hf.ImeCalls >= 1;
                        Xg.SendMessage(hf.ListHandle, 0x010E, IntPtr.Zero, IntPtr.Zero);   // WM_IME_ENDCOMPOSITION
                        bool sortOk = hf.SortLabel == "按常用";
                        hf.CycleSort();
                        sortOk = sortOk && hf.SortLabel == "按最近";
                        using (var hfT = new HistForm("time"))
                            sortOk = sortOk && hfT.SortLabel == "按最近";      // hist -t 进来的初始排序
                        hf.CycleSort();
                        sortOk = sortOk && hf.SortLabel == "按次数";
                        sb.AppendLine((typedOk && backOk && clearOk && imeOk && sortOk ? "hist form ok:  " : "FAIL hist form: ") +
                                      "WM_CHAR typed=" + typedOk + " backspace=" + backOk + " escClear=" + clearOk +
                                      " imePos=" + imeOk + " sort=" + sortOk);
                    }
                }
                catch (Exception ex2) { sb.AppendLine("hist form EXCEPTION " + ex2.Message); }
            }
            catch (Exception ex) { sb.AppendLine("hist EXCEPTION " + ex.Message); }
            finally
            {
                Run("cd ..");
                try { if (Directory.Exists(hp)) Directory.Delete(hp, true); } catch { }
            }
        }

        // help：弹窗可滚动、内容完整分组（不再挤在状态栏一行里）
        try
        {
            using (var help = new HelpForm())
            {
                string ht = help.HelpText;
                bool ok = ht.Length > 1000 && ht.IndexOf("Ctrl+Z") >= 0 && ht.IndexOf("F4") >= 0 &&
                          ht.IndexOf("hist") >= 0 && ht.IndexOf("撤销") >= 0;
                sb.AppendLine((ok ? "help ok:  " : "FAIL help: ") +
                              "chars=" + ht.Length + " lines=" + ht.Split('\n').Length +
                              " hasCtrlZ=" + (ht.IndexOf("Ctrl+Z") >= 0) + " hasF4=" + (ht.IndexOf("F4") >= 0));
            }
        }
        catch (Exception exHelp) { sb.AppendLine("help EXCEPTION " + exHelp.Message); }

        // 触控板/滚轮转发：焦点不在列表上（比如在查询框），指针停在列表里也要滚得动
        try
        {
            using (var host = new Form())
            {
                host.ShowInTaskbar = false;
                host.Opacity = 0;
                host.StartPosition = FormStartPosition.Manual;
                host.Location = new Point(0, 0);
                host.Size = new Size(260, 180);
                var lb = new ListBox();
                lb.Dock = DockStyle.Fill;
                for (int i = 0; i < 100; i++) lb.Items.Add("row " + i);
                host.Controls.Add(lb);
                host.Show();
                lb.TopIndex = 0;
                var fwd = new WheelForwarder(lb);
                Rectangle lr = lb.RectangleToScreen(lb.ClientRectangle);
                Message wm = new Message();
                wm.HWnd = host.Handle;                       // 焦点窗口不是列表
                wm.Msg = 0x020A;                             // WM_MOUSEWHEEL
                wm.WParam = (IntPtr)((long)(-120) << 16);    // 向下滚一格
                long lp = ((long)(lr.Left + 10) & 0xFFFF) | ((((long)(lr.Top + 10)) & 0xFFFF) << 16);
                wm.LParam = (IntPtr)lp;
                bool handled = fwd.PreFilterMessage(ref wm);
                bool scrolled = lb.TopIndex > 0;
                sb.AppendLine((handled && scrolled ? "wheel ok:  " : "FAIL wheel: ") +
                              "focus!=list forwarded=" + handled + " topIndex=" + lb.TopIndex);
                host.Close();
            }
        }
        catch (Exception exWheel) { sb.AppendLine("wheel EXCEPTION " + exWheel.Message); }

        // 撤销 / 重做：重命名、新建、粘贴、移到回收站；Ctrl+Z / Ctrl+Shift+Z / Ctrl+Y 走 ProcessCmdKey
        if (!rootsView)
        {
            string undoBack = curPath;
            string undoDir = Path.Combine(curPath, "__xg_undo");
            try
            {
                Directory.CreateDirectory(undoDir);
                txtCmd.Clear();
                LoadFolder(undoDir);

                // 重命名 → 撤销 → 重做 → 撤销
                string a = Path.Combine(undoDir, "a.txt");
                File.WriteAllText(a, "x\r\n");
                Populate();
                var ita = items.FirstOrDefault(x => string.Equals(x.Name, "a.txt", StringComparison.OrdinalIgnoreCase));
                bool renOk = ita != null && RenameTo(ita, "b.txt") && File.Exists(Path.Combine(undoDir, "b.txt"));
                UndoLast();
                bool renUndo = File.Exists(a) && !File.Exists(Path.Combine(undoDir, "b.txt"));
                RedoLast();
                bool renRedo = !File.Exists(a) && File.Exists(Path.Combine(undoDir, "b.txt"));
                UndoLast();
                sb.AppendLine((renOk && renUndo && renRedo ? "undo ok:  " : "FAIL undo: ") +
                              "rename -> rename=" + renOk + " undo=" + renUndo + " redo=" + renRedo);

                // 导航也是动作：进入子目录 → Ctrl+Z 回到上一处 → Ctrl+Shift+Z 再进去
                string navDir = Path.Combine(undoDir, "nav");
                Directory.CreateDirectory(navDir);
                string navBack = curPath;
                LoadFolder(navDir);
                bool navIn = string.Equals(curPath, navDir, StringComparison.OrdinalIgnoreCase);
                UndoLast();
                bool navUndo = string.Equals(curPath, navBack, StringComparison.OrdinalIgnoreCase);
                RedoLast();
                bool navRedo = string.Equals(curPath, navDir, StringComparison.OrdinalIgnoreCase);
                UndoLast();
                sb.AppendLine((navIn && navUndo && navRedo ? "undo ok:  " : "FAIL undo: ") +
                              "navigate -> in=" + navIn + " undo=" + navUndo + " redo=" + navRedo);

                // 视图 / 排序也是动作：ic → 撤销回明细；sort size desc → 撤销回原排序
                bool d0 = details;
                int c0 = sortCol;
                bool a0 = sortAsc;
                Run("ic");
                bool d1 = details;
                UndoLast();
                bool viewUndo = d1 == !d0 && details == d0 && lv.View == (d0 ? View.Details : View.LargeIcon);
                RedoLast();
                bool viewRedo = details == !d0;
                UndoLast();
                Run("sort size desc");
                UndoLast();
                bool sortUndo = sortCol == c0 && sortAsc == a0;
                sb.AppendLine((viewUndo && viewRedo && sortUndo ? "undo ok:  " : "FAIL undo: ") +
                              "view/sort -> viewUndo=" + viewUndo + " viewRedo=" + viewRedo + " sortUndo=" + sortUndo);

                // 新建文件夹：Ctrl+Z 撤销 → Ctrl+Y 重做 → Ctrl+Z → Ctrl+Shift+Z 重做 → Ctrl+Z 收尾
                NewItem(true);
                var made = SelectedOne();
                string madePath = made != null ? made.Path : null;
                bool newMade = madePath != null && Directory.Exists(madePath);
                Message mk = new Message();
                bool hUndo = ProcessCmdKey(ref mk, Keys.Control | Keys.Z);
                bool newUndo = madePath != null && !Directory.Exists(madePath);
                Message yk = new Message();
                bool hRedoY = ProcessCmdKey(ref yk, Keys.Control | Keys.Y);
                bool newRedoY = madePath != null && Directory.Exists(madePath);
                Message mk2 = new Message();
                ProcessCmdKey(ref mk2, Keys.Control | Keys.Z);
                Message sk = new Message();
                bool hRedoS = ProcessCmdKey(ref sk, Keys.Control | Keys.Shift | Keys.Z);
                bool newRedoS = madePath != null && Directory.Exists(madePath);
                Message mk3 = new Message();
                ProcessCmdKey(ref mk3, Keys.Control | Keys.Z);
                bool newGone = madePath != null && !Directory.Exists(madePath);
                sb.AppendLine((newMade && hUndo && newUndo && hRedoY && newRedoY && hRedoS && newRedoS && newGone
                                  ? "undo ok:  " : "FAIL undo: ") +
                              "new folder shortcuts -> made=" + newMade + " undo=" + newUndo +
                              " ctrl+Y=" + newRedoY + " ctrl+shift+Z=" + newRedoS + " gone=" + newGone);

                // 粘贴复制（原地复制出"副本"）→ 撤销（副本进回收站）→ 重做 → 撤销
                string srcDir = Path.Combine(undoDir, "src");
                Directory.CreateDirectory(srcDir);
                string srcFile = Path.Combine(srcDir, "keep.txt");
                File.WriteAllText(srcFile, "k\r\n");
                var cpCreated = new List<string>();
                var cpErrs = new List<string>();
                var cpPairs = new List<string[]>();
                int cpOk = PastePaths(srcDir, new List<string> { srcFile }, false, cpCreated, cpErrs, cpPairs);
                PushPasteUndo(srcDir, cpPairs, false);
                bool copyMade = cpOk == 1 && cpPairs.Count == 1 && File.Exists(cpPairs[0][1]);
                UndoLast();
                bool copyUndo = cpPairs.Count == 1 && !File.Exists(cpPairs[0][1]) && File.Exists(srcFile);
                RedoLast();
                bool copyRedo = cpPairs.Count == 1 && File.Exists(cpPairs[0][1]);
                UndoLast();
                sb.AppendLine((copyMade && copyUndo && copyRedo ? "undo ok:  " : "FAIL undo: ") +
                              "paste copy -> copy=" + copyMade + " undo=" + copyUndo + " redo=" + copyRedo);

                // 粘贴移动 → 撤销（挪回去）→ 重做 → 撤销（收回源处）
                string mvSrc = Path.Combine(undoDir, "mv.txt");
                string mvDir = Path.Combine(undoDir, "dst");
                File.WriteAllText(mvSrc, "m\r\n");
                Directory.CreateDirectory(mvDir);
                var mvCreated = new List<string>();
                var mvErrs = new List<string>();
                var mvPairs = new List<string[]>();
                int mvOk = PastePaths(mvDir, new List<string> { mvSrc }, true, mvCreated, mvErrs, mvPairs);
                PushPasteUndo(mvDir, mvPairs, true);
                bool mvMade = mvOk == 1 && mvPairs.Count == 1 && File.Exists(mvPairs[0][1]);
                UndoLast();
                bool mvUndo = mvPairs.Count == 1 && File.Exists(mvSrc) && !File.Exists(mvPairs[0][1]);
                RedoLast();
                bool mvRedo = mvPairs.Count == 1 && !File.Exists(mvSrc) && File.Exists(mvPairs[0][1]);
                UndoLast();
                sb.AppendLine((mvMade && mvUndo && mvRedo ? "undo ok:  " : "FAIL undo: ") +
                              "paste move -> move=" + mvMade + " undo=" + mvUndo + " redo=" + mvRedo);

                // 移到回收站 → 撤销（从回收站还原）→ 重做（再进回收站）→ 撤销（还原收尾）
                string victimDir = Path.Combine(undoDir, "victim");
                Directory.CreateDirectory(victimDir);
                string victim = Path.Combine(victimDir, "gone.txt");
                File.WriteAllText(victim, "v\r\n");
                LoadFolder(victimDir);
                var vit = items.FirstOrDefault(x => string.Equals(x.Name, "gone.txt", StringComparison.OrdinalIgnoreCase));
                var vsel = new List<Xg.Item>();
                if (vit != null) vsel.Add(vit);
                if (vit != null) DeleteItems(vsel, false);
                bool delMade = vit != null && !File.Exists(victim);
                UndoLast();
                bool delUndo = File.Exists(victim);
                RedoLast();
                bool delRedo = !File.Exists(victim);
                UndoLast();
                sb.AppendLine((delMade && delUndo && delRedo ? "undo ok:  " : "FAIL undo: ") +
                              "trash -> deleted=" + delMade + " undo(restore)=" + delUndo + " redo=" + delRedo);
            }
            catch (Exception ex3) { sb.AppendLine("undo EXCEPTION " + ex3.Message); }
            finally
            {
                undoStack.Clear();
                redoStack.Clear();
                try { LoadFolder(undoBack); } catch { }
                try { if (Directory.Exists(undoDir)) Directory.Delete(undoDir, true); } catch { }
                try { Populate(); } catch { }
            }
        }

        // 直接输入选择（type-ahead）：真建几个文件，按前缀选；顺带验 Backspace / 中文 / 超时 / 换目录清空
        if (!rootsView)
        {
            string taDir = Path.Combine(curPath, "__xg_ta");
            string taBack = curPath;
            try
            {
                Directory.CreateDirectory(taDir);
                File.WriteAllText(Path.Combine(taDir, "alpha.txt"), "a\r\n");
                File.WriteAllText(Path.Combine(taDir, "alpine.txt"), "b\r\n");
                File.WriteAllText(Path.Combine(taDir, "beta.txt"), "c\r\n");
                File.WriteAllText(Path.Combine(taDir, "中文条目.txt"), "d\r\n");
                Run("cd __xg_ta");
                Run("ls");

                TypeAheadReset(true);
                SelectOnly(lv.Items.Count - 1);       // 先把焦点放到最后：证明命中项是按列表顺序从头找的
                TypeAheadChar('a');
                TaCheck(sb, "a -> alpha", FocusedName(), "alpha.txt", taBuf.ToString(), "a");
                sb.AppendLine("typeahead mirror: mirror=" + taMirror + " cmd='" + txtCmd.Text + "' prompt='" + lblPrompt.Text + "'");
                TypeAheadChar('l');
                TaCheck(sb, "al -> alpha", FocusedName(), "alpha.txt", taBuf.ToString(), "al");
                TypeAheadChar('p');
                TaCheck(sb, "alp -> alpha (alpha 也在前缀里)", FocusedName(), "alpha.txt", taBuf.ToString(), "alp");
                TypeAheadChar('i');
                TaCheck(sb, "alpi -> alpine", FocusedName(), "alpine.txt", taBuf.ToString(), "alpi");
                TypeAheadBackspace();
                TaCheck(sb, "backspace -> alp", FocusedName(), "alpha.txt", taBuf.ToString(), "alp");
                TypeAheadBackspace();
                TaCheck(sb, "backspace -> al", FocusedName(), "alpha.txt", taBuf.ToString(), "al");
                sb.AppendLine("typeahead display: mirror=" + taMirror + " cmd='" + txtCmd.Text +
                              "' prompt='" + lblPrompt.Text + "' pill=" + lblTypeAhead.Visible + " text='" + lblTypeAhead.Text + "'");
                TypeAheadReset(true);
                sb.AppendLine("typeahead reset: buf='" + taBuf + "' mirror=" + taMirror +
                              " cmd='" + txtCmd.Text + "' prompt='" + lblPrompt.Text + "' pill=" + lblTypeAhead.Visible);

                TypeAheadChar('中');
                TaCheck(sb, "中文 -> 中文条目", FocusedName(), "中文条目.txt", taBuf.ToString(), "中");
                TypeAheadReset(true);

                TypeAheadChar('z');
                sb.AppendLine("typeahead no match: focus=" + FocusedName() + " cmd='" + txtCmd.Text + "' prompt='" + lblPrompt.Text + "'");
                TypeAheadReset(true);

                TypeAheadChar('b'); TypeAheadChar('e');
                taTimer.Stop();
                TypeAheadReset(true);                  // 等价于 1 秒超时回调
                sb.AppendLine("typeahead timeout: buf='" + taBuf + "' mirror=" + taMirror + " cmd='" + txtCmd.Text + "'");

                // 两条路：Nautilus 默认 search = 过滤列表；补丁 select = 只选中
                Run("ta select");
                TypeAheadChar('a');
                sb.AppendLine("ta select: items=" + items.Count + "/" + allItems.Count + " focus=" + FocusedName());
                TypeAheadReset(true);
                Run("ta search");
                TypeAheadChar('a');
                sb.AppendLine("ta search: items=" + items.Count + "/" + allItems.Count + " focus=" + FocusedName());
                // search 模式下按 ↓ 要在命中项里挪，过滤不能撤（撤了第二个命中永远选不到：
                // hanxi\ 里搜 media 命中 analysis-media + media，第一个自动选中，↓ 本该选到 media）
                FocusList();
                int beforeDown = lv.FocusedItem == null ? -1 : lv.FocusedItem.Index;
                Xg.SendMessage(lv.Handle, 0x0100 /*WM_KEYDOWN*/, (IntPtr)0x28 /*VK_DOWN*/, IntPtr.Zero);
                int afterDown = lv.FocusedItem == null ? -1 : lv.FocusedItem.Index;
                bool downKept = filtering && items.Count == 3 && taBuf.ToString() == "a" &&
                                beforeDown == 0 && afterDown == 1 && lv.SelectedItems.Count == 1;
                sb.AppendLine((downKept ? "typeahead ok:  " : "FAIL typeahead: ") +
                              "search + Down stays in results -> focus " + beforeDown + "->" + afterDown +
                              " name=" + FocusedName() + " filtering=" + filtering + " items=" + items.Count +
                              "/" + allItems.Count + " buf='" + taBuf + "' sel=" + lv.SelectedItems.Count);
                TypeAheadReset(true);
                FocusList();

                // 真实消息路径：WM_CHAR 进 IconList.WndProc（不是直接调 TypeAheadChar）。
                // 原生 ListView 收到 WM_CHAR 会自己找前缀，这一步就是防那套抢输入。
                // 自检里临时绕开 Control.ModifierKeys 检查：用户此刻若真按着 Alt/Ctrl 会让测试假失败。
                Func<char, bool> realTypeChar = lv.TypeChar;
                lv.TypeChar = delegate(char c) { return TypeAheadChar(c); };
                TypeAheadReset(true);
                SelectOnly(0);
                Xg.SendMessage(lv.Handle, 0x0102, (IntPtr)(int)'a', IntPtr.Zero);
                TaCheck(sb, "WM_CHAR a -> alpha", FocusedName(), "alpha.txt", taBuf.ToString(), "a");
                Xg.SendMessage(lv.Handle, 0x0102, (IntPtr)(int)'l', IntPtr.Zero);
                TaCheck(sb, "WM_CHAR al -> alpha", FocusedName(), "alpha.txt", taBuf.ToString(), "al");
                TypeAheadReset(true);
                Xg.SendMessage(lv.Handle, 0x0102, (IntPtr)(int)'中', IntPtr.Zero);
                TaCheck(sb, "WM_CHAR 中 -> 中文条目", FocusedName(), "中文条目.txt", taBuf.ToString(), "中");
                TypeAheadReset(true);
                lv.TypeChar = realTypeChar;

                // IME：WM_IME_STARTCOMPOSITION 进 IconList.WndProc 会触发候选窗定位回调
                int imeHits = 0;
                Action oldIme = lv.ImePosition;
                lv.ImePosition = delegate { imeHits++; PositionImeAtQuery(); };
                Xg.SendMessage(lv.Handle, 0x010D, IntPtr.Zero, IntPtr.Zero);   // WM_IME_STARTCOMPOSITION
                lv.ImePosition = oldIme;
                sb.AppendLine((imeHits >= 1 ? "ime ok:  " : "FAIL ime: ") +
                              "WM_IME_STARTCOMPOSITION -> callback=" + imeHits);

                // Ctrl+L 回命令行；命令行空着按 Esc 再回列表
                TypeAheadChar('a');                     // 先制造一个过滤状态
                bool wasFiltering = filtering;
                LvKeyDown(lv, new KeyEventArgs(Keys.L | Keys.Control));
                sb.AppendLine("ctrl+L -> cmd focus=" + txtCmd.Focused + " selAll=" + (txtCmd.SelectionLength == txtCmd.TextLength) +
                              " filtering=" + filtering + " items=" + items.Count + "/" + allItems.Count + " (was " + wasFiltering + ")");
                CmdKeyDown(txtCmd, new KeyEventArgs(Keys.Escape));
                sb.AppendLine("esc(empty cmd) -> list focus=" + lv.Focused);
                Message msg = new Message();
                ProcessCmdKey(ref msg, Keys.Control | Keys.F);
                sb.AppendLine("ctrl+F -> list focus=" + lv.Focused);

                TypeAheadChar('a');
                Run("cd ..");
                sb.AppendLine("typeahead on cd: buf='" + taBuf + "' mirror=" + taMirror + " cmd='" + txtCmd.Text + "'");
            }
            catch (Exception ex) { sb.AppendLine("typeahead EXCEPTION " + ex.Message); }
            finally
            {
                try { if (Directory.Exists(taDir)) Directory.Delete(taDir, true); } catch { }
                try { LoadFolder(taBack); } catch { }
            }
        }

        Run("roots");
        sb.AppendLine("roots: rows=" + lv.Items.Count + " view=" + lv.View + " crumbs=" + crumb.Controls.Count);

        // 默认起点必须是"此电脑"：打开就能选盘，而不是停在 C 盘
        Run("cd " + Xg.ThisPC);
        int drives = 0;
        foreach (var it in items)
            if (it.Path != null && it.Path.Length >= 2 && it.Path[1] == ':') drives++;
        bool atThisPc = curName == "此电脑" && drives > 0;
        sb.AppendLine((atThisPc ? "thispc ok:  " : "FAIL thispc: ") +
                      "name=" + curName + " rows=" + lv.Items.Count + " drives=" + drives +
                      " crumb='" + (crumb.Controls.Count > 0 ? crumb.Controls[0].Text : "") + "'");

        // 起点判定：wt 里裸敲 = 终端当前目录；别处裸敲 = 此电脑；显式参数永远优先
        string cwdNow = Path.GetTempPath();
        StartCheck(sb, "explicit arg wins", Xg.PickStart(@"D:\x", true, cwdNow), @"D:\x");
        StartCheck(sb, "explicit arg wins (outside wt)", Xg.PickStart(@"D:\x", false, cwdNow), @"D:\x");
        StartCheck(sb, "wt no-arg -> terminal cwd", Xg.PickStart(null, true, cwdNow), cwdNow);
        StartCheck(sb, "outside wt no-arg -> thispc", Xg.PickStart(null, false, cwdNow), Xg.ThisPC);
        StartCheck(sb, "wt + missing cwd -> thispc",
                   Xg.PickStart(null, true, Path.Combine(cwdNow, "__xg_no_such_dir__")), Xg.ThisPC);
    }

    // 自检用：一行 start ok / 一行 FAIL（build.ps1 -Test 会把 FAIL 当失败）
    void StartCheck(StringBuilder sb, string what, string got, string expect)
    {
        bool ok = got == expect;
        sb.AppendLine((ok ? "start ok:  " : "FAIL start: ") + what + " -> " + got +
                      (ok ? "" : "  (expect " + expect + ")"));
    }

    // 自检用：右键菜单 / 文件操作，一行 ctx ok / 一行 FAIL（build.ps1 -Test 会把 FAIL 当失败）
    void CtxCheck(StringBuilder sb, bool ok, string what, string detail)
    {
        sb.AppendLine((ok ? "ctx ok:  " : "FAIL ctx: ") + what + (detail == null ? "" : " -> " + detail));
    }

    // 自检用：当前焦点行的名字
    string FocusedName()
    {
        ListViewItem row = lv.FocusedItem;
        return row == null ? "-" : row.Text;
    }

    // 自检用：一行 ok / 一行 FAIL（build.ps1 -Test 会把 FAIL 当失败）
    void TaCheck(StringBuilder sb, string what, string got, string expect, string buf, string bufExpect)
    {
        bool ok = string.Equals(got, expect, StringComparison.CurrentCultureIgnoreCase) && buf == bufExpect;
        sb.AppendLine((ok ? "typeahead ok:  " : "FAIL typeahead: ") + what +
                      " -> " + got + "  (expect " + expect + ", buf='" + buf + "')");
    }

    void Roots()
    {
        UiState beforeUi = suppressUndo ? null : CaptureUiState();
        var roots = new List<Xg.Item>();
        Action<string, string> add = delegate(string n, string p)
        {
            var o = new Xg.Item();
            o.Name = n; o.Path = p; o.IsFolder = true; o.Type = "命名空间";
            o.IconSmall = Xg.IconIndex(p, true, Xg.SHGFI_SMALLICON);
            roots.Add(o);
        };
        add("此电脑", "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}");
        add("回收站", "::{645FF040-5081-101B-9F08-00AA002F954E}");
        add("控制面板", "::{26EE0668-A00A-44D7-9371-BEB064C98683}");
        add("网络", "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}");
        add("用户目录", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        add("桌面", Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
        foreach (var d in DriveInfo.GetDrives())
            if (d.IsReady) add("盘 " + d.Name, d.Name);

        rootsView = true;
        taBuf.Clear(); taTimer.Stop(); EndTypeAheadMirror();
        filtering = false;
        allItems = roots;
        items = roots;
        ApplySort(items);
        Text = "命名空间根 — xg";
        UpdatePathBar();
        ApplyView();
        Msg("回车进入选中的命名空间");
        if (beforeUi != null) PushUiUndo(beforeUi, "命名空间根");
    }
}

// 深色右键菜单
// 图标视图里 Ctrl+滚轮 缩放（和资源管理器一致），普通滚轮照常滚动
// 全屏看图：←/→ 在同目录图片间切换（系统"照片"单开一张时切不了，这里自己实现）
class Viewer : Form
{
    static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp",
                                          ".tif", ".tiff", ".ico", ".avif" };

    public static bool IsImage(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string e = Path.GetExtension(path).ToLowerInvariant();
        return Array.IndexOf(ImageExt, e) >= 0;
    }

    readonly List<string> paths;
    readonly PictureBox box = new PictureBox();
    readonly Label caption = new Label();
    int idx;
    Image current;
    MemoryStream buf;

    public Viewer(List<string> list, int start)
    {
        paths = list;
        idx = Math.Max(0, Math.Min(list.Count - 1, start));

        Text = "xg 看图";
        BackColor = Color.Black;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        try { Bounds = Screen.FromPoint(Cursor.Position).Bounds; } catch { }
        KeyPreview = true;

        box.Dock = DockStyle.Fill;
        box.SizeMode = PictureBoxSizeMode.Zoom;
        box.BackColor = Color.Black;

        caption.Dock = DockStyle.Bottom;
        caption.Height = 34;
        caption.TextAlign = ContentAlignment.MiddleCenter;
        caption.ForeColor = Color.FromArgb(205, 205, 205);
        caption.BackColor = Color.FromArgb(18, 18, 18);
        caption.Font = new Font("Microsoft YaHei UI", 10f);

        Controls.Add(box);
        Controls.Add(caption);

        KeyDown += ViewerKeyDown;
        MouseWheel += delegate(object s, MouseEventArgs e) { Step(e.Delta > 0 ? -1 : 1); };
        box.DoubleClick += delegate { Close(); };
        Shown += delegate { ShowCurrent(); };
        FormClosed += delegate { ReleaseImage(); };
    }

    void ViewerKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Left: case Keys.Up: case Keys.PageUp: Step(-1); break;
            case Keys.Right: case Keys.Down: case Keys.PageDown: case Keys.Space: Step(1); break;
            case Keys.Home: idx = 0; ShowCurrent(); break;
            case Keys.End: idx = paths.Count - 1; ShowCurrent(); break;
            case Keys.Escape: case Keys.Q: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    void Step(int d)
    {
        if (paths.Count == 0) return;
        idx = (idx + d + paths.Count) % paths.Count;   // 到头绕回，和相册一样
        ShowCurrent();
    }

    void ReleaseImage()
    {
        box.Image = null;
        if (current != null) { try { current.Dispose(); } catch { } current = null; }
        if (buf != null) { try { buf.Dispose(); } catch { } buf = null; }
    }

    void ShowCurrent()
    {
        if (idx < 0 || idx >= paths.Count) return;
        string p = paths[idx];
        ReleaseImage();

        Image img = null;
        try
        {
            if (Path.GetExtension(p).ToLowerInvariant() == ".gif")
            {
                buf = new MemoryStream(File.ReadAllBytes(p));   // 走内存流，保留动画
                img = Image.FromStream(buf);
            }
            else
            {
                int side = Math.Max(box.ClientSize.Width, box.ClientSize.Height);
                if (side < 800) side = 1200;
                img = Xg.Thumbnail(p, Math.Min(side, 2048));
                if (img == null)
                {
                    buf = new MemoryStream(File.ReadAllBytes(p));
                    img = Image.FromStream(buf);
                }
            }
        }
        catch { }

        current = img;
        box.Image = img;
        Text = Path.GetFileName(p) + " — xg 看图";
        caption.Text = (idx + 1) + " / " + paths.Count + "    " + Path.GetFileName(p) +
                       "    ← → 切换 · Home/End 首尾 · Esc 关闭" +
                       (img != null ? "    " + img.Width + "×" + img.Height : "    （预览失败）");
    }
}

// 历史查询窗：打字过滤，↑↓ 选，Enter 跳过去
class HistForm : Form
{
    readonly TextBox filter = new TextBox();
    readonly HistList list = new HistList();
    readonly Label hint = new Label();
    string sort;
    readonly float sc = 1f;
    List<History.Entry> rows = new List<History.Entry>();
    public int ImeCalls;                         // 自检用：WM_IME_* 是否走到定位回调

    public string Chosen;

    public HistForm(string sort)
    {
        this.sort = sort;
        float s = 1f;
        try { s = CreateGraphics().DpiX / 96f; } catch { }
        if (s < 1f) s = 1f;
        sc = s;

        Text = "历史文件夹 — xg";
        Size = new Size((int)(820 * s), (int)(560 * s));
        MinimumSize = new Size((int)(520 * s), (int)(320 * s));
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(30, 30, 30);
        ShowInTaskbar = false;
        KeyPreview = true;
        Font = new Font("Microsoft YaHei UI", 9f * s);

        var pad = new Panel();
        pad.Dock = DockStyle.Top;
        pad.Height = (int)(42 * s);
        pad.Padding = new Padding((int)(10 * s), (int)(8 * s), (int)(10 * s), (int)(6 * s));
        pad.BackColor = Color.FromArgb(24, 24, 24);

        filter.Dock = DockStyle.Fill;
        filter.BorderStyle = BorderStyle.FixedSingle;
        filter.BackColor = Color.FromArgb(16, 16, 16);
        filter.ForeColor = Color.FromArgb(235, 235, 235);
        filter.Font = new Font("Consolas", 11f * s);
        pad.Controls.Add(filter);

        list.Dock = DockStyle.Fill;
        list.BorderStyle = BorderStyle.None;
        list.BackColor = Color.FromArgb(26, 26, 26);
        list.ForeColor = Color.FromArgb(225, 225, 225);
        list.DrawMode = DrawMode.OwnerDrawFixed;
        list.ItemHeight = (int)(27 * s);
        list.IntegralHeight = false;

        hint.Dock = DockStyle.Bottom;
        hint.Height = (int)(26 * s);
        hint.TextAlign = ContentAlignment.MiddleLeft;
        hint.Padding = new Padding((int)(10 * s), 0, 0, 0);
        hint.ForeColor = Color.FromArgb(150, 150, 150);
        hint.BackColor = Color.FromArgb(20, 20, 20);

        Controls.Add(list);
        Controls.Add(hint);
        Controls.Add(pad);

        list.DrawItem += ListDraw;
        list.DoubleClick += delegate { Choose(); };
        list.KeyDown += ListKey;
        list.TypeChar = HistTypeChar;               // 列表里直接打字 = 往关键词里加字符
        list.ImePosition = delegate { PositionImeAtFilter(); ShowImeCaretAtFilter(); };
        list.ImeEnd = delegate { Xg.DestroyImeCaret(list.Handle); };
        list.ImeRequest = HandleImeRequest;
        filter.TextChanged += delegate { Reload(); };
        filter.KeyDown += FilterKey;
        Shown += delegate { Reload(); filter.Focus(); };
        Xg.HookWheelForward(this, list);            // 焦点在查询框时，触控板划列表也要能滚
        FormClosed += delegate { Xg.DestroyImeCaret(IntPtr.Zero); };
        Disposed += delegate { Xg.DestroyImeCaret(IntPtr.Zero); };
        KeyDown += delegate(object s2, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (!ClearKeyword()) Close();       // 有查询先清空恢复完整列表，空了才关窗
            }
        };
    }

    string SortName()
    {
        return sort == "count" ? "按次数" : sort == "time" ? "按最近" : "按常用";
    }

    string SortDesc()
    {
        return sort == "count" ? "按次数（多→少）"
             : sort == "time" ? "按最近（新→旧）"
             : "按常用 = 次数÷(1+天数/14)";
    }

    // 查询窗里直接切排序：按常用 → 按最近 → 按次数 → 按常用（Ctrl+T；命令行参数 hist -t / -c 仍是初始排序）
    public void CycleSort()
    {
        sort = sort == "time" ? "count" : sort == "count" ? "score" : "time";
        Reload();
    }

    // 自检用
    public string SortLabel { get { return SortName(); } }

    void Reload()
    {
        string q = filter.Text.Trim();
        rows = History.Snapshot(q, sort);
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var e in rows) list.Items.Add(e.Path);
        list.EndUpdate();
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        hint.Text = "  " + SortDesc() + " · Ctrl+T 切换 · " + rows.Count + " 条" +
                    (q.Length > 0 ? "（关键词：" + q + "）" : "") +
                    "   ·   直接输入关键词 · ↑↓ 选择 · Enter 跳转 · Esc 清空/关闭   ·   " + History.FilePath;
    }

    // 关键词输入：和主窗口 type-ahead 同一条路——焦点在列表上直接打字也算，
    // 字符追加到查询框（TextChanged → Reload），Backspace 删一个字符。
    // 原生 ListBox 自己的前缀查找在 HistList.WndProc 里被截住，不会再各选各的。
    bool HistTypeChar(char c)
    {
        if (c == '\b')
        {
            if (filter.TextLength == 0) return true;   // 没字可删也吃掉
            filter.Text = filter.Text.Substring(0, filter.TextLength - 1);
            filter.SelectionStart = filter.TextLength;
            return true;
        }
        if (char.IsControl(c)) return false;
        filter.Text = filter.Text + c;
        filter.SelectionStart = filter.TextLength;
        return true;
    }

    // 自检用：和 HistList.WndProc 收到 WM_CHAR 后走的是同一个函数
    public void TypeKeyword(char c) { HistTypeChar(c); }
    public IntPtr ListHandle { get { return list.Handle; } }
    public string KeywordText { get { return filter.Text; } }
    public List<History.Entry> Rows { get { return rows; } }

    // Esc：有查询先清空（列表恢复完整），返回 false 表示已经空了、该关窗
    public bool ClearKeyword()
    {
        if (filter.TextLength == 0) return false;
        filter.Text = "";
        return true;
    }

    // 查询框在列表客户区里的坐标（输入法组合窗 / 候选窗 / 系统 caret 都锚到这里）
    Point FilterImeAnchor()
    {
        int cx = (int)(4 * sc);
        try
        {
            Point cp = filter.GetPositionFromCharIndex(filter.TextLength);
            if (cp.X > 0) cx = cp.X + 2;
        }
        catch { }
        Point anchor = filter.PointToScreen(new Point(cx, filter.ClientSize.Height / 2));
        Point p = list.PointToClient(anchor);
        if (p.Y < 0) p.Y = 0;
        return p;
    }

    // 焦点在历史列表里打中文：输入法候选窗贴到顶部查询框（和主窗口 type-ahead 同一个套路）
    void PositionImeAtFilter()
    {
        ImeCalls++;
        if (list == null || !list.IsHandleCreated) return;
        try
        {
            Point p = FilterImeAnchor();
            Xg.SetImeWindowPos(list.Handle, p.X, p.Y, (int)(6 * sc));
        }
        catch { }
    }

    void ShowImeCaretAtFilter()
    {
        if (list == null || !list.IsHandleCreated) return;
        try
        {
            Point p = FilterImeAnchor();
            Xg.ShowImeCaret(list.Handle, p.X, p.Y, Math.Max(14, (int)(18 * sc)));
        }
        catch { }
    }

    bool HandleImeRequest(int wparam, IntPtr lparam)
    {
        try
        {
            Point p = FilterImeAnchor();
            return Xg.FillImeRequest(wparam, lparam, list, p,
                (int)(6 * sc), Math.Max(14, (int)(18 * sc)));
        }
        catch { return false; }
    }

    void ListDraw(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= rows.Count) return;
        var en = rows[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(sel ? Color.FromArgb(56, 56, 56) : Color.FromArgb(26, 26, 26)))
            e.Graphics.FillRectangle(bg, e.Bounds);

        string meta = en.Count + "×   " + en.Last.ToString("MM-dd HH:mm");
        var rf = new Rectangle(e.Bounds.Right - (int)(160 * sc), e.Bounds.Top, (int)(150 * sc), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, meta, Font, rf, Color.FromArgb(140, 140, 140),
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        var rp = new Rectangle(e.Bounds.Left + (int)(8 * sc), e.Bounds.Top,
                               e.Bounds.Width - (int)(178 * sc), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, en.Path, Font, rp, sel ? Color.White : Color.FromArgb(215, 215, 215),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix);
    }

    void FilterKey(object sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.T) { CycleSort(); e.Handled = true; e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.Down && list.Items.Count > 0)
        {
            list.Focus();
            if (list.SelectedIndex < 0) list.SelectedIndex = 0;
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter) { Choose(); e.Handled = true; }
    }

    void ListKey(object sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.T) { CycleSort(); e.Handled = true; e.SuppressKeyPress = true; }
        else if (e.KeyCode == Keys.Enter) { Choose(); e.Handled = true; }
        else if (e.KeyCode == Keys.Up && list.SelectedIndex <= 0)
        {
            filter.Focus();
            filter.SelectionStart = filter.TextLength;
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.F && e.Control) { filter.Focus(); filter.SelectAll(); e.Handled = true; }
    }

    void Choose()
    {
        if (rows.Count == 0) return;
        int i = list.SelectedIndex;
        if (i < 0) i = 0;
        if (i >= rows.Count) return;
        Chosen = rows[i].Path;
        DialogResult = DialogResult.OK;
        Close();
    }
}

// help 帮助窗：可滚动的深色富文本框，按用途分组；状态栏一行装不下，所以不再挤在那儿
class HelpForm : Form
{
    // 行首标记：# 标题、## 大节、### 小节；其余为正文
    static readonly string[] Lines = new string[]
    {
        "xg 帮助",
        "",
        "xg 把 Windows 命名空间（此电脑 / 盘符 / 文件夹 / 回收站）当命令行来浏览。",
        "打开后焦点在列表：直接打字就是搜索/选择；要敲命令先按 Ctrl+L。",
        "",
        "## 命令",
        "### 导航",
        "  cd [目录] — 进入目录；cd - 回上一处，cd ~ 用户目录，cd .. 上一级",
        "  pwd — 显示当前完整路径",
        "  up / back — 上一级 / 后退",
        "  hist [-t|-c|-x] [关键词…] — 历史文件夹查询窗；-t 按最近、-c 按次数、-x 清空，查询窗里 Ctrl+T 切排序",
        "    默认按常用 = 次数 ÷ (1 + 距今天数/14)（最近去得多排前面）；每条右侧显示次数和最近时间",
        "### 查看",
        "  ls [-l] [目录] — 明细列表；-t 按时间、-S 按大小、-r 反向",
        "  ic / icons — 图标视图（真缩略图）",
        "  icon 48|96|144|256 — 图标大小；big 依次切换",
        "  sort name|date|type|size [asc|desc] — 排序",
        "  cat 文件 — 右侧预览正文（前 120 行）",
        "  info [路径] — 显示位置信息",
        "  roots — 命名空间根：此电脑 / 回收站 / 控制面板 / 网络…",
        "### 文件",
        "  mkdir [-p] 目录 — 新建目录（多级要 -p）",
        "  touch 文件 — 新建空文件 / 刷新修改时间",
        "  mv 源 目标 — 移动或改名",
        "  cp [-r] 源 目标 — 复制（目录要 -r）",
        "  rm [-r] [-f] 目标… — 永久删除（不进回收站）",
        "  rmdir 目录 — 删除空目录",
        "  trash 目标… — 移到回收站（同 Delete 键）",
        "  open [名字] — 用默认程序打开",
        "  sel 名字或 *.md — 按名字 / 通配符（* ?）选中",
        "### 打开位置",
        "  wt [目录|文件] [命令…] — 在 Windows Terminal 打开，后面可接要跑的命令",
        "  ex [-s] [目录|文件] — 在资源管理器中打开；-s 直接选中文件",
        "### 其他",
        "  ta [search|select] — 直接输入模式：search 过滤列表（默认），select 只选中",
        "  clear — 清空命令历史",
        "  help / ? — 打开这份帮助",
        "  exit / q — 退出",
        "",
        "## 快捷键",
        "  F4 — 明细 ↔ 图标视图切换",
        "  Enter — 打开选中项 / 进入目录",
        "  Backspace — 搜索时删一个字符；否则后退",
        "  Alt+← / Alt+→ / Alt+↑ — 后退 / 前进 / 上一级",
        "  Delete — 移到回收站；Shift+Delete — 永久删除",
        "  F2 / F4 / F5 — 重命名 / 切视图 / 刷新",
        "  Ctrl+L — 回到命令行；Ctrl+F — 回到列表继续输入搜索",
        "  Ctrl+Z — 撤销上一步（导航 / 视图 / 排序 / 选择 / 文件操作）；Ctrl+Shift+Z / Ctrl+Y — 重做",
        "  Ctrl+C / Ctrl+X / Ctrl+V — 复制 / 剪切 / 粘贴文件（shell 剪贴板）",
        "  Ctrl+Shift+C — 复制选中项路径；Ctrl+A — 全选",
        "  Alt+Enter — 属性；Ctrl+滚轮 — 图标视图缩放",
        "  Tab — 命令行补全；↑↓ 翻命令历史；Esc — 取消输入选择 / 恢复列表",
        "",
        "## 说明",
        "  · 列表里直接打字：默认 search 按名字包含关键词过滤；ta select 改成前缀选中。",
        "  · 目录永远排在文件前面；点列头排序。",
        "  · 撤销是统一动作历史：进入目录 / 后退 / 切视图 / 排序 / 图标大小 / 选择 / 重命名 / 新建 / 粘贴 / 移到回收站都能回退；",
        "    永久删除（Shift+Delete / rm）和外部程序做的事不能撤销。纯鼠标 / 方向键挪选中、输入搜索不单独入栈。",
    };

    readonly RichTextBox box = new RichTextBox();

    public string HelpText { get { return box.Text; } }   // 自检用

    public HelpForm()
    {
        float s = 1f;
        try { s = CreateGraphics().DpiX / 96f; } catch { }
        if (s < 1f) s = 1f;

        Text = "xg 帮助";
        Size = new Size((int)(820 * s), (int)(680 * s));
        MinimumSize = new Size((int)(560 * s), (int)(380 * s));
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(26, 26, 26);
        ShowInTaskbar = false;
        KeyPreview = true;
        Font = new Font("Microsoft YaHei UI", 9.5f * s);

        box.Dock = DockStyle.Fill;
        box.BorderStyle = BorderStyle.None;
        box.BackColor = Color.FromArgb(26, 26, 26);
        box.ForeColor = Color.FromArgb(225, 225, 225);
        box.WordWrap = true;
        box.ScrollBars = RichTextBoxScrollBars.Vertical;
        box.DetectUrls = false;
        box.Font = Font;
        Controls.Add(box);

        Fill(s);
        box.ReadOnly = true;
        box.SelectionStart = 0;

        KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); }
        };
        Shown += delegate { box.Focus(); };
        Xg.HookWheelForward(this, box);             // 焦点不在正文时，触控板划也能滚
    }

    void Fill(float s)
    {
        var titleFont = new Font("Microsoft YaHei UI", 14f * s, FontStyle.Bold);
        var secFont = new Font("Microsoft YaHei UI", 11f * s, FontStyle.Bold);
        var subFont = new Font("Microsoft YaHei UI", 10f * s, FontStyle.Bold);
        var bodyFont = new Font("Microsoft YaHei UI", 9.5f * s);
        foreach (string raw in Lines)
        {
            string text = raw;
            Font f = bodyFont;
            Color c = Color.FromArgb(215, 215, 215);
            if (raw == "xg 帮助") { f = titleFont; c = Color.FromArgb(120, 190, 255); }
            else if (raw.StartsWith("## ")) { text = raw.Substring(3); f = secFont; c = Color.FromArgb(120, 190, 255); }
            else if (raw.StartsWith("### ")) { text = raw.Substring(4); f = subFont; c = Color.FromArgb(235, 235, 235); }
            box.SelectionStart = box.TextLength;
            box.SelectionFont = f;
            box.SelectionColor = c;
            box.SelectedText = text + "\n";
        }
    }
}

// 历史查询窗的列表：原生 ListBox 收到 WM_CHAR 会做前缀查找（整条路径从头比），
// 这里先截住、交给 HistForm 当关键词输入——和主列表 IconList 截 WM_CHAR 一个路子。
class HistList : ListBox
{
    public Func<char, bool> TypeChar;
    public Action ImePosition;                  // 输入法组合/候选窗定位回调
    public Action ImeEnd;                       // 组合结束 / 失焦：收掉临时 caret
    public Func<int, IntPtr, bool> ImeRequest;  // WM_IME_REQUEST（IMR_QUERYCHARPOSITION 等）

    const int WM_CHAR = 0x0102;
    const int WM_KILLFOCUS = 0x0008;
    const int WM_IME_STARTCOMPOSITION = 0x010D;
    const int WM_IME_ENDCOMPOSITION = 0x010E;
    const int WM_IME_COMPOSITION = 0x010F;
    const int WM_IME_REQUEST = 0x0288;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_IME_REQUEST && ImeRequest != null && ImeRequest(m.WParam.ToInt32(), m.LParam))
        {
            m.Result = (IntPtr)1;
            return;
        }
        if ((m.Msg == WM_IME_ENDCOMPOSITION || m.Msg == WM_KILLFOCUS) && ImeEnd != null) ImeEnd();
        bool imeMsg = m.Msg == WM_IME_STARTCOMPOSITION || m.Msg == WM_IME_COMPOSITION;
        if (imeMsg && ImePosition != null)
            ImePosition();
        if (m.Msg == WM_CHAR && TypeChar != null)
        {
            char c = (char)m.WParam.ToInt32();
            if (TypeChar(c)) return;
        }
        base.WndProc(ref m);
        // ListView 的 base 处理 IME 消息时可能把组合窗位置重置回控件原点——处理完再定一次
        if (imeMsg && ImePosition != null) ImePosition();
    }
}

// 把 WM_MOUSEWHEEL / WM_MOUSEHWHEEL 按鼠标位置转给目标控件（对话框用；主窗口 lv 走 Frm 的 PreFilterMessage）
public class WheelForwarder : IMessageFilter
{
    const int WM_MOUSEWHEEL = 0x020A;
    const int WM_MOUSEHWHEEL = 0x020E;
    readonly Control target;

    public WheelForwarder(Control target) { this.target = target; }

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != WM_MOUSEWHEEL && m.Msg != WM_MOUSEHWHEEL) return false;
        if (target == null || !target.IsHandleCreated) return false;
        if (m.HWnd == target.Handle) return false;       // 目标自己收到的，交给它原生处理
        try
        {
            Rectangle r = target.RectangleToScreen(target.ClientRectangle);
            long lp = m.LParam.ToInt64();
            int x = (short)(lp & 0xFFFF);
            int y = (short)((lp >> 16) & 0xFFFF);
            // lParam 偶尔不带真实鼠标坐标（合成/驱动滚轮消息），再按真实光标位置兜底
            if (!r.Contains(new Point(x, y)) && !r.Contains(Cursor.Position)) return false;
            Xg.SendMessage(target.Handle, (uint)m.Msg, m.WParam, m.LParam);
            return true;
        }
        catch { return false; }
    }
}

class IconList : ListView
{
    public Func<int, bool> Zoom;
    // 返回 true = 这个字符已被消费（不再交给原生 ListView）
    public Func<char, bool> TypeChar;
    public Action ImePosition;                  // 输入法组合/候选窗定位回调
    public Action ImeEnd;                       // 组合结束 / 失焦：收掉临时 caret
    public Action<string> ImeComposition;       // 组合字符串（拼音）预览，空串=组合结束
    public Func<int, IntPtr, bool> ImeRequest;  // WM_IME_REQUEST（IMR_QUERYCHARPOSITION 等）

    const int WM_CHAR = 0x0102;
    const int WM_KILLFOCUS = 0x0008;
    const int WM_IME_STARTCOMPOSITION = 0x010D;
    const int WM_IME_ENDCOMPOSITION = 0x010E;
    const int WM_IME_COMPOSITION = 0x010F;
    const int WM_IME_REQUEST = 0x0288;

    // 原生 ListView 收到 WM_CHAR 会自己找前缀、改选中项；这里先截住，
    // 让 xg 的 type-ahead 独占输入，避免两套查找各选各的。
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_IME_REQUEST && ImeRequest != null && ImeRequest(m.WParam.ToInt32(), m.LParam))
        {
            m.Result = (IntPtr)1;
            return;
        }
        if ((m.Msg == WM_IME_ENDCOMPOSITION || m.Msg == WM_KILLFOCUS) && ImeEnd != null) ImeEnd();
        bool imeMsg = m.Msg == WM_IME_STARTCOMPOSITION || m.Msg == WM_IME_COMPOSITION;
        if (m.Msg == WM_IME_ENDCOMPOSITION && ImeComposition != null) ImeComposition("");
        if (imeMsg && ImePosition != null)
            ImePosition();
        if (m.Msg == WM_CHAR && TypeChar != null)
        {
            char c = (char)m.WParam.ToInt32();
            if (TypeChar(c)) return;
        }
        base.WndProc(ref m);
        if (m.Msg == WM_IME_COMPOSITION && ImeComposition != null && (m.LParam.ToInt32() & 0x0008) != 0)
        {
            string cs = Xg.GetImeComposition(Handle);
            if (cs != null) ImeComposition(cs);
        }
        if (imeMsg && ImePosition != null) ImePosition();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) == Keys.Control && Zoom != null)
        {
            Zoom(e.Delta > 0 ? 1 : -1);
            return;
        }
        base.OnMouseWheel(e);
    }
}

// Tab 必须当普通输入键，否则被当成对话框导航键、焦点先跑掉，KeyDown 里补全也救不回来
class CmdBox : TextBox
{
    public bool TabIsInputKey { get { return IsInputKey(Keys.Tab) && IsInputKey(Keys.Shift | Keys.Tab); } }

    protected override bool IsInputKey(Keys keyData)
    {
        if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab)) return true;
        return base.IsInputKey(keyData);
    }
}

class DarkMenuTable : ProfessionalColorTable{
    static readonly Color Bg = Color.FromArgb(32, 32, 32);
    static readonly Color Sel = Color.FromArgb(56, 56, 56);

    public override Color ToolStripDropDownBackground { get { return Bg; } }
    public override Color ImageMarginGradientBegin { get { return Bg; } }
    public override Color ImageMarginGradientMiddle { get { return Bg; } }
    public override Color ImageMarginGradientEnd { get { return Bg; } }
    public override Color MenuBorder { get { return Color.FromArgb(72, 72, 72); } }
    public override Color MenuItemBorder { get { return Sel; } }
    public override Color MenuItemSelected { get { return Sel; } }
    public override Color MenuItemSelectedGradientBegin { get { return Sel; } }
    public override Color MenuItemSelectedGradientEnd { get { return Sel; } }
    public override Color SeparatorDark { get { return Color.FromArgb(64, 64, 64); } }
    public override Color SeparatorLight { get { return Color.FromArgb(44, 44, 44); } }
}

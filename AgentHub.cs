﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿﻿// AgentHub — 把多个 AI 桌面客户端托管进一个窗口的标签页里
// 编译：csc /target:winexe /win32manifest:app.manifest ...
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Automation;
using System.Web.Script.Serialization;
using AgentHub.Core;
using AgentHub.Workflow;

namespace AgentHub
{
    // ---------------------------------------------------------------- Win32
    static class N
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int idx, int val);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr val);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);
        [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr wParam, StringBuilder lParam, uint flags, uint timeoutMs, out IntPtr result);
        public const uint SMTO_ABORTIFHUNG = 0x0002;
        public const int WM_GETTEXT = 0x000D;
        public const int WM_GETTEXTLENGTH = 0x000E;

        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool f);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, IntPtr dwExtraInfo);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);

        // 前台窗口属于哪个进程（诊断粘贴用）
        public static int ForegroundPid()
        {
            uint p = 0;
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(h, out p);
            return (int)p;
        }
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder buf, ref int size);
        [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        const uint TH32CS_SNAPPROCESS = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32 entry);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32 entry);

        // 快照当前所有进程的 PID → 父 PID，供退出时递归补齐启动器派生的子进程
        public static Dictionary<uint, uint> ParentPids()
        {
            Dictionary<uint, uint> parents = new Dictionary<uint, uint>();
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == new IntPtr(-1)) return parents;
            try
            {
                PROCESSENTRY32 pe = new PROCESSENTRY32();
                pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (!Process32FirstW(snap, ref pe)) return parents;
                do
                {
                    parents[pe.th32ProcessID] = pe.th32ParentProcessID;
                    pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                } while (Process32NextW(snap, ref pe));
            }
            catch { }
            finally { CloseHandle(snap); }
            return parents;
        }

        // 取进程的真实 exe 路径（用受限权限查询，管理员进程也能读到路径，MainModule 未必行）
        public static string ExeOfPid(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    int n = 1024;
                    StringBuilder sb = new StringBuilder(n);
                    if (QueryFullProcessImageName(h, 0, sb, ref n)) return sb.ToString(0, n);
                }
                catch { }
                finally { CloseHandle(h); }
            }
            try { return System.Diagnostics.Process.GetProcessById(pid).MainModule.FileName; }
            catch { return ""; }
        }

        public const int HWND_BOTTOM = 1;
        public const int SW_RESTORE_ = 9;

        // 抢前台：普通 SetForegroundWindow 在前台锁下会失败，这里接一下前台线程的输入队列
        public static void ForceForeground(IntPtr h)
        {
            if (h == IntPtr.Zero || !IsWindow(h)) return;
            uint dummy;
            uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out dummy);
            uint myThread = GetCurrentThreadId();
            bool attached = false;
            if (fgThread != 0 && fgThread != myThread) attached = AttachThreadInput(myThread, fgThread, true);
            if (IsIconic(h)) ShowWindow(h, SW_RESTORE_);
            BringWindowToTop(h);
            SetForegroundWindow(h);
            if (attached) AttachThreadInput(myThread, fgThread, false);
        }

        public const int GWL_HWNDPARENT = -8;
        public const int GW_OWNER = 4;

        // 把窗口设成 hostHw 的“被拥有窗口”：Windows 保证 owned 窗口永远画在 owner 之上
        public static void SetOwner(IntPtr h, IntPtr hostHw)
        {
            if (IntPtr.Size == 4) SetWindowLong(h, GWL_HWNDPARENT, (int)hostHw.ToInt64());
            else SetWindowLongPtr(h, GWL_HWNDPARENT, hostHw);
        }

        public static IntPtr GetOwner(IntPtr h) { return GetWindow(h, GW_OWNER); }

        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const int WS_CAPTION = 0x00C00000;
        public const int WS_THICKFRAME = 0x00040000;
        public const int WS_SYSMENU = 0x00080000;
        public const int WS_MINIMIZEBOX = 0x00020000;
        public const int WS_MAXIMIZEBOX = 0x00010000;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_APPWINDOW = 0x00040000;
        public const int WS_MAXIMIZE = 0x01000000;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_FRAMECHANGED = 0x0020;

        public const int SW_HIDE = 0;
        public const int SW_SHOWNOACTIVATE = 4;
        public const int SW_SHOW = 5;
        public const int SW_RESTORE = 9;
        public const uint WM_CLOSE = 0x0010;
        public const int GW_HWNDPREV = 3;
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }
    }

    // ---------------------------------------------------------------- 窗口信息
    class WinInfo
    {
        public IntPtr H;
        public int Pid;
        public string Cls = "";
        public string Title = "";
        public string Exe = "";
        public N.RECT Rect;
        public bool Visible;
        public bool Tool;           // WS_EX_TOOLWINDOW（托盘/浮层）
        public IntPtr Owner;        // 所属窗口
        public bool OwnerVisible;   // owner 是可见窗口 → 这是对话框，不是主界面

        public override string ToString() { return Title; }
    }

    static class Wins
    {
        public static List<WinInfo> List(int pidFilter)
        {
            List<WinInfo> res = new List<WinInfo>();
            N.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!N.IsWindowVisible(h)) return true;
                StringBuilder tp = new StringBuilder(512);
                if (N.GetWindowText(h, tp, 512) == 0) return true;
                uint pid = 0;
                N.GetWindowThreadProcessId(h, out pid);
                if (pid == 0) return true;
                if (pidFilter > 0 && (int)pid != pidFilter) return true;

                StringBuilder cp = new StringBuilder(256);
                N.GetClassName(h, cp, 256);

                WinInfo w = new WinInfo();
                w.H = h;
                w.Pid = (int)pid;
                w.Cls = cp.ToString();
                w.Title = tp.ToString();
                N.RECT r = new N.RECT();
                if (N.GetWindowRect(h, out r)) w.Rect = r;
                try
                {
                    Process p = Process.GetProcessById((int)pid);
                    w.Exe = p.MainModule.FileName;
                }
                catch { w.Exe = ""; }
                res.Add(w);
                return true;
            }, IntPtr.Zero);
            return res;
        }

        // 轻量版：只按进程枚举，不查 MainModule（定时器里高频调用）
        public static List<WinInfo> ListByPid(int pid, bool withHidden)
        {
            List<WinInfo> res = new List<WinInfo>();
            N.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint p = 0;
                N.GetWindowThreadProcessId(h, out p);
                if ((int)p != pid) return true;
                if (!withHidden && !N.IsWindowVisible(h)) return true;
                WinInfo w = new WinInfo();
                w.H = h;
                w.Pid = (int)p;
                StringBuilder cp = new StringBuilder(256);
                N.GetClassName(h, cp, 256);
                w.Cls = cp.ToString();
                StringBuilder tp = new StringBuilder(512);
                N.GetWindowText(h, tp, 512);
                w.Title = tp.ToString();
                N.RECT r = new N.RECT();
                if (N.GetWindowRect(h, out r)) w.Rect = r;
                res.Add(w);
                return true;
            }, IntPtr.Zero);
            return res;
        }

        // 按进程名找出所有同类窗口（新窗口可能由另一个子进程承载）
        public static List<WinInfo> ListByProcName(string procName, bool withHidden)
        {
            List<WinInfo> res = new List<WinInfo>();
            N.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!withHidden && !N.IsWindowVisible(h)) return true;
                StringBuilder cp = new StringBuilder(256);
                N.GetClassName(h, cp, 256);
                if (!cp.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return true;
                uint p = 0;
                N.GetWindowThreadProcessId(h, out p);
                if ((int)p == 0) return true;
                string pn = "";
                try { pn = Process.GetProcessById((int)p).ProcessName; }
                catch { return true; }
                if (!string.Equals(pn, procName, StringComparison.OrdinalIgnoreCase)) return true;
                WinInfo w = new WinInfo();
                w.H = h;
                w.Pid = (int)p;
                w.Cls = cp.ToString();
                StringBuilder tp = new StringBuilder(512);
                N.GetWindowText(h, tp, 512);
                w.Title = tp.ToString();
                N.RECT r = new N.RECT();
                if (N.GetWindowRect(h, out r)) w.Rect = r;
                res.Add(w);
                return true;
            }, IntPtr.Zero);
            return res;
        }

        public static WinInfo ForExe(string exe, string cls, string titleLike, string procName)
        {
            List<WinInfo> all = List(0);
            WinInfo exact = null;
            WinInfo clsHit = null;
            WinInfo anyHit = null;
            if (!string.IsNullOrEmpty(exe))
            {
                for (int i = 0; i < all.Count; i++)
                {
                    WinInfo w = all[i];
                    if (w.Exe.Length == 0) continue;
                    if (!string.Equals(w.Exe, exe, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Preferred(w, exact)) anyHit = w;
                    if (cls.Length > 0 && string.Equals(w.Cls, cls, StringComparison.Ordinal) && Bigger(w, clsHit)) clsHit = w;
                    if (titleLike.Length > 0 && w.Title.StartsWith(titleLike, StringComparison.OrdinalIgnoreCase) && Bigger(w, exact)) exact = w;
                }
                if (exact != null) return exact;
                if (clsHit != null) return clsHit;
                if (anyHit != null) return anyHit;
            }

            // 兜底：exe 路径可能只是启动器/别名（Store 应用、启动器壳），或者根本没配（换机器、装到别的目录）
            // 就改用进程名匹配——进程名跟安装路径无关
            string bn = procName != null ? procName : "";
            if (bn.Length == 0)
            {
                try { bn = Path.GetFileNameWithoutExtension(exe ?? ""); } catch { }
            }
            if (bn == null || bn.Length == 0) return null;
            anyHit = null;
            clsHit = null;
            exact = null;
            for (int i = 0; i < all.Count; i++)
            {
                WinInfo w = all[i];
                string pn;
                try { pn = Process.GetProcessById(w.Pid).ProcessName; }
                catch { continue; }
                if (!string.Equals(pn, bn, StringComparison.OrdinalIgnoreCase)) continue;
                if (cls.Length > 0 && string.Equals(w.Cls, cls, StringComparison.Ordinal) && Bigger(w, clsHit)) clsHit = w;
                if (titleLike.Length > 0 && w.Title.StartsWith(titleLike, StringComparison.OrdinalIgnoreCase) && Bigger(w, exact)) exact = w;
                if (Bigger(w, anyHit)) anyHit = w;
            }
            if (exact != null) return exact;
            if (clsHit != null) return clsHit;
            return anyHit;
        }

        // 候选窗口排序规则：主界面永远比插件悬浮窗大，所以同分时取面积大的；
        // 太小的（工具条、悬浮球、启动占位图）直接不算候选
        static int AreaOf(WinInfo w)
        {
            if (w == null) return 0;
            int a = (w.Rect.Right - w.Rect.Left) * (w.Rect.Bottom - w.Rect.Top);
            return a > 0 ? a : 0;
        }

        static bool Bigger(WinInfo w, WinInfo cur)
        {
            if (w == null) return false;
            int a = AreaOf(w);
            if (a < 300 * 200) return false;          // 插件悬浮窗/占位图，忽略
            if (w.Title != null && w.Title.StartsWith("AI__plugin", StringComparison.OrdinalIgnoreCase)) return false;
            if (cur == null) return true;
            return a > AreaOf(cur);
        }

        static bool Preferred(WinInfo w, WinInfo cur)
        {
            if (w == null) return false;
            if (w.Title != null && w.Title.StartsWith("AI__plugin", StringComparison.OrdinalIgnoreCase)) return false;
            return Bigger(w, cur);
        }

        // 按进程名找回 exe 的真实路径（进程名与安装位置无关），用于把 exe 字段自愈成真路径
        public static string FindExeByProcess(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return "";
            try
            {
                Process[] ps = Process.GetProcessesByName(procName);
                for (int i = 0; i < ps.Length; i++)
                {
                    try
                    {
                        string f = ps[i].MainModule.FileName;
                        if (!string.IsNullOrEmpty(f) && File.Exists(f)) return f;
                    }
                    catch { }
                }
            }
            catch { }
            return "";
        }
    }

    // ---------------------------------------------------------------- 配置
    public class AgentCfg
    {
        public string id { get; set; }
        public string name { get; set; }
        public string exe { get; set; }
        // 进程名（不带 .exe）：跟安装路径无关，换机器/装到别的目录也能找到窗口
        public string procName { get; set; }
        public string args { get; set; }
        public string cls { get; set; }
        public string titleLike { get; set; }
        public List<string> knownCls { get; set; }
        public List<AccountCfg> accounts { get; set; }
        // 输入框在窗口里的相对位置（用来点输入框）。-1 表示还没校准，按客户端名给默认值
        public double boxX { get; set; }
        public double boxY { get; set; }
        // 总线身份独立于随机标签 id 和可随时修改的显示名；旧配置加载时自动补齐
        public string busId { get; set; }
        // 该标签是否允许被选为自动投递目标；同类型账号标签共享一个总线邮箱
        public bool autoDeliver { get; set; }

        public AgentCfg()
        {
            id = Guid.NewGuid().ToString("N").Substring(0, 8);
            busId = "";
            name = "";
            exe = "";
            args = "";
            cls = "";
            titleLike = "";
            knownCls = new List<string>();
            accounts = new List<AccountCfg>();
            boxX = -1;
            boxY = -1;
            // 新标签默认只保留消息和角标，避免未经确认就模拟粘贴并回车
            autoDeliver = false;
        }
    }

    // 一份账号档案 = 一个独立的数据目录（对应客户端里的一个登录账号）
    public class AccountCfg
    {
        public string name { get; set; }
        public string dir { get; set; }

        public AccountCfg()
        {
            name = "";
            dir = "";
        }
    }

    // ============================================================ WorkBuddy 会话副本（本地同步）
    // 本机实测（2026-11-28）：
    //   1) 会话 = workbuddy.db 的 sessions 行（带 user_id）+ projects/<项目slug>/<会话id>.jsonl（正文）
    //   2) 侧边栏 = <账号uid>/sidebar-list-snapshot.json 里的 items
    //   3) 客户端启动时会把“本地有行、edge 侧没有映射”的会话 migrate 导入当前登录账号
    //      （logs\*\edge-sync.log：[MIGRATE_BATCH_RESULT] ... imported，并写 edge_sync_mapping + convmsg:<uid>）
    // 所以换号恢复 = 把原账号的会话行 + jsonl 写回本地，重启客户端就会自动出现在新账号里。
    // 只读写本机，不碰云端；写之前先备份。

    static class WbSq
    {
        [DllImport("winsqlite3.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_open16(string file, out IntPtr db);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_close(IntPtr db);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr err);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_step(IntPtr stmt);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_column_count(IntPtr stmt);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr sqlite3_column_name(IntPtr stmt, int i);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr sqlite3_column_text16(IntPtr stmt, int i);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_column_type(IntPtr stmt, int i);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern long sqlite3_column_int64(IntPtr stmt, int i);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern double sqlite3_column_double(IntPtr stmt, int i);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int sqlite3_finalize(IntPtr stmt);

        static string U8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int n = 0;
            while (Marshal.ReadByte(p, n) != 0) n++;
            if (n == 0) return "";
            byte[] buf = new byte[n];
            Marshal.Copy(p, buf, 0, n);
            return Encoding.UTF8.GetString(buf);
        }

        public static bool Exec(string path, string sql)
        {
            IntPtr db = IntPtr.Zero;
            try
            {
                if (sqlite3_open16(path, out db) != 0) return false;
                byte[] b = Encoding.UTF8.GetBytes(sql);
                IntPtr err = IntPtr.Zero;
                return sqlite3_exec(db, b, IntPtr.Zero, IntPtr.Zero, out err) == 0;
            }
            catch { return false; }
            finally { if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { } }
        }

        public static List<Dictionary<string, object>> Query(string path, string sql)
        {
            List<Dictionary<string, object>> res = new List<Dictionary<string, object>>();
            IntPtr db = IntPtr.Zero, st = IntPtr.Zero;
            try
            {
                if (sqlite3_open16(path, out db) != 0) return res;
                byte[] b = Encoding.UTF8.GetBytes(sql);
                if (sqlite3_prepare_v2(db, b, b.Length, out st, IntPtr.Zero) != 0) return res;
                int cols = sqlite3_column_count(st);
                while (sqlite3_step(st) == 100)
                {
                    Dictionary<string, object> row = new Dictionary<string, object>();
                    for (int i = 0; i < cols; i++)
                    {
                        string name = U8(sqlite3_column_name(st, i));
                        int t = sqlite3_column_type(st, i);
                        if (t == 5) row[name] = null;
                        else if (t == 1) row[name] = sqlite3_column_int64(st, i);
                        else if (t == 2) row[name] = sqlite3_column_double(st, i);
                        else if (t == 3) row[name] = Marshal.PtrToStringUni(sqlite3_column_text16(st, i));
                        else row[name] = null;   // BLOB 不处理
                    }
                    res.Add(row);
                }
            }
            catch { }
            finally
            {
                if (st != IntPtr.Zero) try { sqlite3_finalize(st); } catch { }
                if (db != IntPtr.Zero) try { sqlite3_close(db); } catch { }
            }
            return res;
        }
    }

    class WbItem
    {
        public string id { get; set; }       // 会话 id
        public string uid { get; set; }      // 原账号
        public string title { get; set; }
        public string cwd { get; set; }
        public string slug { get; set; }     // projects 下的项目目录名
        public string jsonl { get; set; }    // 归档里的相对路径
        public Dictionary<string, object> row { get; set; }
        public Dictionary<string, object> usage { get; set; }

        public WbItem()
        {
            id = ""; uid = ""; title = ""; cwd = ""; slug = ""; jsonl = "";
        }
    }

    class WbManifest
    {
        public List<WbItem> items { get; set; }
        public WbManifest() { items = new List<WbItem>(); }
    }

    static class Wb
    {
        public static string Root
        {
            get
            {
                string r = Environment.GetEnvironmentVariable("AGENTHUB_WBROOT");
                if (r != null && r.Length > 0) return r;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy");
            }
        }
        public static string DbPath { get { return Path.Combine(Root, "workbuddy.db"); } }
        public static string Projects { get { return Path.Combine(Root, "projects"); } }
        public static bool Ready { get { return File.Exists(DbPath); } }
        public static string ArchiveDirOf(string baseDir) { return Path.Combine(baseDir, "wb-archive"); }

        static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
        }

        public static string Str(object o)
        {
            if (o == null) return "";
            return Convert.ToString(o);
        }

        // 当前登录账号 uid：先看最近写过的 <uid>/sidebar-list-snapshot.json，再退回库里最近活跃的 user_id
        public static string CurrentUid()
        {
            string best = "";
            DateTime bt = DateTime.MinValue;
            try
            {
                foreach (string d in Directory.GetDirectories(Root))
                {
                    string nm = Path.GetFileName(d);
                    if (nm.Length != 36 || nm.IndexOf('-') != 8) continue;
                    string snap = Path.Combine(d, "sidebar-list-snapshot.json");
                    FileInfo fi = new FileInfo(snap);
                    DateTime t;
                    try { t = fi.Exists ? fi.LastWriteTimeUtc : Directory.GetLastWriteTimeUtc(d); }
                    catch { t = DateTime.MinValue; }
                    if (t > bt) { bt = t; best = nm; }
                }
            }
            catch { }
            if (best.Length > 0 && (DateTime.UtcNow - bt).TotalMinutes < 30) return best;
            try
            {
                List<Dictionary<string, object>> rows = WbSq.Query(DbPath,
                    "select user_id from sessions where user_id is not null order by last_activity_at desc limit 1");
                if (rows.Count > 0 && Str(rows[0]["user_id"]).Length > 0)
                {
                    string u = Str(rows[0]["user_id"]);
                    if (best.Length == 0) return u;
                    if (u != best) return u;
                }
            }
            catch { }
            return best;
        }

        public static string LocateJsonl(string sid)
        {
            try
            {
                if (!Directory.Exists(Projects)) return "";
                string[] hits = Directory.GetFiles(Projects, sid + ".jsonl", SearchOption.AllDirectories);
                if (hits.Length > 0) return hits[0];
            }
            catch { }
            return "";
        }

        public static WbManifest LoadManifest(string archiveDir)
        {
            string p = Path.Combine(archiveDir, "manifest.json");
            if (!File.Exists(p)) return new WbManifest();
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                WbManifest m = js.Deserialize<WbManifest>(File.ReadAllText(p, Encoding.UTF8));
                if (m == null) m = new WbManifest();
                if (m.items == null) m.items = new List<WbItem>();
                return m;
            }
            catch { return new WbManifest(); }
        }

        public static void SaveManifest(string archiveDir, WbManifest m)
        {
            Directory.CreateDirectory(archiveDir);
            JavaScriptSerializer js = new JavaScriptSerializer();
            File.WriteAllText(Path.Combine(archiveDir, "manifest.json"), js.Serialize(m), new UTF8Encoding(false));
        }

        // 把当前账号的会话整行 + 正文 jsonl 复制到留档区
        public static int Archive(string baseDir, out string msg)
        {
            msg = "";
            if (!Ready)
            {
                msg = "没找到 WorkBuddy 本地库：\r\n" + DbPath;
                return -1;
            }
            string ad = ArchiveDirOf(baseDir);
            string files = Path.Combine(ad, "files");
            Directory.CreateDirectory(files);
            WbManifest man = LoadManifest(ad);

            List<Dictionary<string, object>> sess = WbSq.Query(DbPath, "select * from sessions");
            if (sess.Count == 0)
            {
                msg = "库里有 0 条会话，先正常用一次 WorkBuddy 再留档。";
                return -1;
            }
            List<Dictionary<string, object>> usage = WbSq.Query(DbPath, "select * from session_usage");

            int n = 0, noBody = 0;
            for (int i = 0; i < sess.Count; i++)
            {
                Dictionary<string, object> r = sess[i];
                string sid = Str(r["id"]);
                if (sid.Length == 0) continue;
                string uid0 = Str(r["user_id"]);
                if (uid0.Length == 0) uid0 = "unknown";

                WbItem it = null;
                for (int k = 0; k < man.items.Count; k++)
                    if (man.items[k] != null && string.Equals(man.items[k].id, sid, StringComparison.OrdinalIgnoreCase)) { it = man.items[k]; break; }
                if (it == null) { it = new WbItem(); man.items.Add(it); }

                it.id = sid;
                it.uid = uid0;
                it.title = Str(r["title"]);
                it.cwd = Str(r["cwd"]);
                it.row = r;
                for (int k = 0; k < usage.Count; k++)
                    if (string.Equals(Str(usage[k]["session_id"]), sid, StringComparison.OrdinalIgnoreCase)) { it.usage = usage[k]; break; }

                string src = LocateJsonl(sid);
                if (src.Length > 0)
                {
                    it.slug = Path.GetFileName(Path.GetDirectoryName(src));
                    string dir = Path.Combine(files, uid0);
                    Directory.CreateDirectory(dir);
                    string dst = Path.Combine(dir, sid + ".jsonl");
                    try
                    {
                        FileInfo fs = new FileInfo(src);
                        FileInfo fd = new FileInfo(dst);
                        if (!fd.Exists || fd.Length != fs.Length || fd.LastWriteTimeUtc < fs.LastWriteTimeUtc)
                            File.Copy(src, dst, true);
                        it.jsonl = Path.Combine(uid0, sid + ".jsonl");
                    }
                    catch { }
                }
                else noBody++;
                n++;
            }
            SaveManifest(ad, man);
            msg = "已留档 " + n + " 条会话";
            if (noBody > 0) msg += "（其中 " + noBody + " 条只有记录、没找到正文文件）";
            msg += "\r\n\r\n留档目录：" + ad;
            return n;
        }

        static bool InsertRow(string table, Dictionary<string, object> row)
        {
            if (row == null || row.Count == 0) return false;
            StringBuilder sb = new StringBuilder();
            StringBuilder vb = new StringBuilder();
            sb.Append("insert or replace into ").Append(table).Append(" (");
            bool first = true;
            foreach (KeyValuePair<string, object> kv in row)
            {
                if (!first) { sb.Append(","); vb.Append(","); }
                first = false;
                sb.Append(kv.Key);
                object v = kv.Value;
                if (v == null) vb.Append("NULL");
                else if (v is long || v is int || v is short || v is byte) vb.Append(Convert.ToString(v));
                else if (v is double || v is float || v is decimal) vb.Append(Convert.ToString(v));
                else vb.Append("'").Append(Convert.ToString(v).Replace("'", "''")).Append("'");
            }
            sb.Append(") values (").Append(vb).Append(")");
            return WbSq.Exec(DbPath, sb.ToString());
        }

        // 往当前账号的侧边栏快照里插一条会话项
        static void AddSnapItem(string uid, string cwd, string sid, string title, long now)
        {
            if (uid.Length == 0) return;
            string dir = Path.Combine(Root, uid);
            Directory.CreateDirectory(dir);
            string sp = Path.Combine(dir, "sidebar-list-snapshot.json");
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> root = null;
            if (File.Exists(sp))
            {
                try { root = js.DeserializeObject(File.ReadAllText(sp, Encoding.UTF8)) as Dictionary<string, object>; }
                catch { root = null; }
            }
            if (root == null) root = new Dictionary<string, object>();
            if (!root.ContainsKey("version")) root["version"] = 3;

            ArrayList arr = null;
            object cur = root.ContainsKey("items") ? root["items"] : null;
            if (cur is ArrayList) arr = (ArrayList)cur;
            else if (cur is object[]) arr = new ArrayList((object[])cur);   // JavaScriptSerializer 反序列化数组给的是 object[]
            if (arr == null) { arr = new ArrayList(); }
            bool dup = false;
            for (int i = 0; i < arr.Count; i++)
            {
                Dictionary<string, object> o = arr[i] as Dictionary<string, object>;
                if (o != null && string.Equals(Str(o["id"]), sid, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
            }
            if (!dup)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["id"] = sid;
                item["title"] = title;
                item["state"] = "idle";
                item["transport"] = "local";
                item["kind"] = "task";
                item["lastActivityAt"] = now;
                item["isPinned"] = false;
                item["conversationOrigin"] = "local";
                item["updatedAt"] = now;
                Dictionary<string, object> space = new Dictionary<string, object>();
                space["type"] = "local";
                space["name"] = cwd;
                item["space"] = space;
                arr.Insert(0, item);
            }
            root["items"] = arr;
            root["savedAt"] = now;
            File.WriteAllText(sp, js.Serialize(root), new UTF8Encoding(false));
        }

        public static bool Backup(string baseDir, out string dir)
        {
            dir = "";
            try
            {
                string bk = Path.Combine(ArchiveDirOf(baseDir), "backup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(bk);
                File.Copy(DbPath, Path.Combine(bk, "workbuddy.db"), true);
                string wal = DbPath + "-wal";
                if (File.Exists(wal)) File.Copy(wal, Path.Combine(bk, "workbuddy.db-wal"), true);
                string shm = DbPath + "-shm";
                if (File.Exists(shm)) File.Copy(shm, Path.Combine(bk, "workbuddy.db-shm"), true);
                string uid = CurrentUid();
                if (uid.Length > 0)
                {
                    string snap = Path.Combine(Root, uid, "sidebar-list-snapshot.json");
                    if (File.Exists(snap)) File.Copy(snap, Path.Combine(bk, "sidebar-list-snapshot.json"), true);
                }
                dir = bk;
                return true;
            }
            catch { return false; }
        }

        // 把留档里“当前账号没有”的会话写回本地（加法同步：只补缺，不覆盖不动已有）
        public static int Sync(string baseDir, out int skipped, out string msg)
        {
            skipped = 0;
            msg = "";
            if (!Ready)
            {
                msg = "没找到 WorkBuddy 本地库：\r\n" + DbPath;
                return -1;
            }
            string ad = ArchiveDirOf(baseDir);
            WbManifest man = LoadManifest(ad);
            if (man.items.Count == 0)
            {
                msg = "留档是空的。\r\n先在原账号登录状态下点“留档当前账号的会话”，再来同步。";
                return -1;
            }
            string uid = CurrentUid();
            if (uid.Length == 0)
            {
                msg = "认不出当前登录账号的 uid。\r\n先打开一次 WorkBuddy 让它初始化账号目录，再回来同步。";
                return -1;
            }

            string bkDir;
            if (!Backup(baseDir, out bkDir))
            {
                // 没有可验证的备份就绝不修改数据库或侧边栏；不能带着“备份失败”继续写
                msg = "同步已中止：本地数据库/侧边栏备份失败。\r\n请检查 wb-archive\\backup 目录的磁盘空间和写入权限，确认后再试。";
                return -1;
            }

            List<Dictionary<string, object>> sess = WbSq.Query(DbPath, "select id, title, created_at, user_id from sessions");
            List<string> ids = new List<string>();
            List<string> fps = new List<string>();
            for (int i = 0; i < sess.Count; i++)
            {
                // 只把“当前登录账号名下”的会话算作已存在：换号后旧行往往还在库里，只是 user_id 不同
                if (!string.Equals(Str(sess[i]["user_id"]), uid, StringComparison.OrdinalIgnoreCase)) continue;
                ids.Add(Str(sess[i]["id"]));
                fps.Add(Str(sess[i]["title"]) + "|" + Str(sess[i]["created_at"]));
            }

            long now = NowMs();
            int added = 0, noBody = 0;
            for (int i = 0; i < man.items.Count; i++)
            {
                WbItem it = man.items[i];
                if (it == null || it.id == null || it.id.Length == 0) continue;
                if (ids.Contains(it.id)) { skipped++; continue; }
                string fp = Str(it.title) + "|" + Str(it.row != null && it.row.ContainsKey("created_at") ? it.row["created_at"] : "");
                if (fps.Contains(fp)) { skipped++; continue; }

                string newId = Guid.NewGuid().ToString();
                string slug = (it.slug != null && it.slug.Length > 0) ? it.slug : "";
                if (slug.Length == 0)
                {
                    // 从留档的 jsonl 相对路径反推不了时，按 cwd 生成（WorkBuddy 的 projects 目录名就是 cwd 去掉冒号、换横线）
                    slug = Str(it.cwd).Replace(":", "").Replace("\\", "-").Replace("/", "-").Trim('-');
                }
                if (slug.Length == 0) slug = "unknown";

                // 1) 正文
                string srcJ = it.jsonl != null && it.jsonl.Length > 0 ? Path.Combine(Path.Combine(ad, "files"), it.jsonl) : "";
                bool hasBody = srcJ.Length > 0 && File.Exists(srcJ);
                if (hasBody)
                {
                    string dstDir = Path.Combine(Projects, slug);
                    Directory.CreateDirectory(dstDir);
                    string txt = File.ReadAllText(srcJ, Encoding.UTF8);
                    txt = txt.Replace(it.id, newId);
                    File.WriteAllText(Path.Combine(dstDir, newId + ".jsonl"), txt, new UTF8Encoding(false));
                }
                else noBody++;

                // 2) sessions 行
                Dictionary<string, object> row = new Dictionary<string, object>();
                if (it.row != null) foreach (KeyValuePair<string, object> kv in it.row) row[kv.Key] = kv.Value;
                row["id"] = newId;
                row["user_id"] = uid;
                if (row.ContainsKey("updated_at")) row["updated_at"] = now;
                if (row.ContainsKey("last_activity_at")) row["last_activity_at"] = now;
                if (row.ContainsKey("deleted_at")) row["deleted_at"] = null;
                if (!InsertRow("sessions", row)) continue;

                // 3) 用量行
                if (it.usage != null)
                {
                    Dictionary<string, object> u = new Dictionary<string, object>();
                    foreach (KeyValuePair<string, object> kv in it.usage) u[kv.Key] = kv.Value;
                    u["session_id"] = newId;
                    InsertRow("session_usage", u);
                }

                // 4) 侧边栏项
                AddSnapItem(uid, Str(it.cwd), newId, Str(it.title), now);

                ids.Add(newId);
                fps.Add(fp);
                added++;
            }

            msg = "已写回 " + added + " 条会话到当前账号（uid " + uid + "）";
            if (skipped > 0) msg += "\r\n已存在、跳过 " + skipped + " 条";
            if (noBody > 0) msg += "\r\n其中 " + noBody + " 条没找到正文文件，只有会话条目";
            msg += "\r\n\r\n备份：" + bkDir;
            if (added > 0) msg += "\r\n\r\n现在打开 WorkBuddy，它会自动把这些会话导入到列表里。";
            return added;
        }
    }

    public class WinState
    {
        public bool has { get; set; }
        public int x { get; set; }
        public int y { get; set; }
        public int w { get; set; }
        public int h { get; set; }
    }

    // 持久化的“宿主拥有进程”凭据：PID 必须和启动时间一起校验，避免 PID 复用误杀
    public class OwnedProcessCfg
    {
        public int pid { get; set; }
        public long startedUtcTicks { get; set; }
        public string exe { get; set; }
        public string busId { get; set; }
        // 随机标签 id 用于区分共享 busId 的不同账号；退出宿主时不依赖它
        public string ownerCfgId { get; set; }

        public OwnedProcessCfg()
        {
            exe = "";
            busId = "";
            ownerCfgId = "";
        }
    }

    public class AppConfig
    {
        public List<AgentCfg> agents { get; set; }
        public WinState win { get; set; }
        public string active { get; set; }
        public bool autoStart { get; set; }
        // 协同总开关：关闭后不扫描总线、不刷新角标，也不自动投递
        public bool coopEnabled { get; set; }
        // 自动投递总开关：关闭后仍保留消息和角标，但不让任何 Agent 自动执行
        public bool autoDeliver { get; set; }
        // 即使标签被移除或宿主重启，也要保留尚未确认退出的拥有进程记录
        public List<OwnedProcessCfg> ownedProcesses { get; set; }
        // 项目注册表与窗口级绑定独立保存；旧配置没有这两个字段时按空列表迁移
        public List<ProjectCfg> projects { get; set; }
        public List<WindowBindingCfg> windowBindings { get; set; }

        public AppConfig()
        {
            agents = new List<AgentCfg>();
            win = new WinState();
            active = "";
            coopEnabled = true;
            // 新用户先使用消息通知，主动确认后再开启自动粘贴与回车
            autoDeliver = false;
            ownedProcesses = new List<OwnedProcessCfg>();
            projects = new List<ProjectCfg>();
            windowBindings = new List<WindowBindingCfg>();
        }
    }

    // 宿主与 MCP 必须使用同一套数据目录规则，否则安装目录不可写时会读写两个不同的 bus
    static class AppPaths
    {
        public static string ExeDir
        {
            get { return Path.GetDirectoryName(Path.GetFullPath(Application.ExecutablePath)); }
        }

        public static string DataDir
        {
            get
            {
                // 显式覆盖仅用于隔离验证或便携部署；正常安装不设置时保持原有目录规则。
                string overrideDir = Environment.GetEnvironmentVariable("AGENTHUB_DATA_DIR");
                if (!string.IsNullOrEmpty(overrideDir))
                {
                    string fullOverride = Path.GetFullPath(overrideDir);
                    Directory.CreateDirectory(fullOverride);
                    return fullOverride;
                }
                string dir = ExeDir;
                if (CanWrite(dir)) return dir;
                string local = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentHub");
                Directory.CreateDirectory(local);
                return local;
            }
        }

        public static string BusRoot
        {
            get
            {
                string explicitRoot = Environment.GetEnvironmentVariable("AGENTHUB_BUS");
                if (!string.IsNullOrEmpty(explicitRoot))
                    return Path.GetFullPath(explicitRoot);
                return Path.Combine(DataDir, "bus");
            }
        }

        static bool CanWrite(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
                string probe = Path.Combine(dir, ".agenthub-write-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "1", new UTF8Encoding(false));
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }
    }

    // ---------------------------------------------------------------- 消息总线
    // 三个托管应用彼此看不见上下文，靠这个本地目录交换任务/结论；一条消息一个 json
    class BusMsg
    {
        public string id;
        public string from;
        public string to;
        public string type;
        public string reply_to;
        public string subject;
        public string body;
        public List<string> files = new List<string>();
        public string created;
        public string state;
        public string project_id;
        public string workspace;
        public string workflow_id;
        public string run_id;
        public string step_id;
        public string correlation_id;
        public string delivery_state;
        public string delivery_error;
        public string delivered_at;
        public string task_updated_at;
        public int delivery_attempts;
        public string FilePath;

        public BusMsg()
        {
            id = ""; from = ""; to = ""; type = ""; subject = ""; body = "";
            reply_to = ""; created = ""; state = "new"; FilePath = "";
            project_id = ""; workspace = ""; workflow_id = ""; run_id = "";
            step_id = ""; correlation_id = ""; delivery_state = "pending";
            delivery_error = ""; delivered_at = ""; task_updated_at = "";
        }

        public string OneLine()
        {
            string t = subject != null && subject.Length > 0 ? subject : (body != null ? body : "");
            t = t.Replace("\r", " ").Replace("\n", " ");
            if (t.Length > 60) t = t.Substring(0, 60) + "…";
            return t;
        }
    }

    static class Bus
    {
        public static string Root = "";

        public static void Init(string hubDir)
        {
            try
            {
                // 显式 AGENTHUB_BUS 的优先级最高；否则跟随配置目录，避免宿主与 MCP 各写一份
                Root = AppPaths.BusRoot;
                Directory.CreateDirectory(Root);
                Directory.CreateDirectory(Path.Combine(Root, "inbox"));
                Directory.CreateDirectory(Path.Combine(Root, "archive"));
                string[] ids = { "doubao", "trae", "workbuddy" };
                for (int i = 0; i < ids.Length; i++) Directory.CreateDirectory(Inbox(ids[i]));
            }
            catch { Root = ""; }
        }

        public static bool Ready { get { return Root.Length > 0 && Directory.Exists(Root); } }

        public static string Inbox(string agent)
        {
            // 所有外部身份都先经过白名单式字符清洗，阻止 .. / 分隔符穿出 inbox
            string safe = IdOf(agent);
            if (safe.Length == 0 || safe == "." || safe == "..")
                throw new ArgumentException("无效的 agent id：" + (agent ?? ""));
            return Path.Combine(Path.Combine(Root, "inbox"), safe);
        }

        public static bool ValidType(string type)
        {
            return type == "task" || type == "result" || type == "question" || type == "note";
        }

        public static bool ValidTaskState(string state)
        {
            return state == "new" || state == "read" || state == "working" ||
                state == "input_required" || state == "done" || state == "failed";
        }

        // 将项目 ID 与目录快照发布给 MCP/CLI；这里不发布窗口 HWND、标题或进程路径。
        public static void WriteProjectCatalog(List<ProjectCfg> projects)
        {
            if (!Ready || projects == null) return;
            try
            {
                ProjectCatalog catalog = new ProjectCatalog();
                catalog.projects = projects;
                AtomicWriteText(Path.Combine(Root, "projects.json"),
                    new JavaScriptSerializer().Serialize(catalog), true);
            }
            catch { }
        }

        // 跨进程互斥：宿主角标、MCP 和 CLI 可能同时写同一批消息
        static Mutex Gate()
        {
            return new Mutex(false, @"Local\AgentHub.Bus.v1");
        }

        // 同目录临时文件 + File.Replace，保证读者不会看到只写了一半的 JSON。
        // 目标不存在时用 File.Move 原子发布；不采用先删目标再移动的方式。
        public static void AtomicWriteText(string path, string text, bool overwrite = true)
        {
            string dir = Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            if (!overwrite && File.Exists(path)) throw new IOException("目标文件已存在：" + path);
            string tmp = Path.Combine(dir, ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (StreamWriter sw = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    sw.Write(text);
                    sw.Flush();
                    fs.Flush(true);
                }
                if (overwrite && File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        // id 在任一收件箱或归档（含 YYYY-MM 子目录）里出现过就算用过
        public static bool IdUsedAnywhere(string id)
        {
            try
            {
                string f = id + ".json";
                string inbox = Path.Combine(Root, "inbox");
                if (Directory.Exists(inbox) && Directory.GetFiles(inbox, f, SearchOption.AllDirectories).Length > 0)
                    return true;
                string arch = Path.Combine(Root, "archive");
                if (Directory.Exists(arch) && Directory.GetFiles(arch, f, SearchOption.AllDirectories).Length > 0)
                    return true;
            }
            catch { }
            return false;
        }

        // 标签名 → 总线 id（改名、加后缀都要认得出是哪个应用）
        public static string IdOf(string name)
        {
            if (name == null || name.Length == 0) return "";
            string n = name.ToLowerInvariant();
            if (n.IndexOf("doubao") >= 0 || n.IndexOf("豆包") >= 0) return "doubao";
            if (n.IndexOf("trae") >= 0) return "trae";
            if (n.IndexOf("workbuddy") >= 0 || n.IndexOf("work buddy") >= 0) return "workbuddy";
            string s = Regex.Replace(name, "[^0-9A-Za-z._-]+", "").ToLowerInvariant();
            return s.Length > 0 ? s : "agent";
        }

        // 配置身份只在迁移/显式修改时计算，之后重命名标签不会改变邮箱。
        // 内置客户端按 procName/exe 找回规范类型；自定义客户端优先沿用旧版显示名目录。
        public static string IdOfCfg(AgentCfg c)
        {
            if (c == null) return "";
            if (!string.IsNullOrEmpty(c.busId))
            {
                string configured = IdOf(c.busId);
                // 空串会被 IdOf 归一为 agent，所以必须先判断原始值，不能把无效配置误当成显式身份
                if (configured.Length > 0 && configured != "agent" && configured != "." && configured != "..")
                    return configured;
                if (c.busId == "agent") return "agent";
            }
            string procId = IdOf(c.procName);
            string exeId = "";
            try { exeId = IdOf(Path.GetFileNameWithoutExtension(c.exe ?? "")); }
            catch { exeId = ""; }
            if (procId == "doubao" || procId == "trae" || procId == "workbuddy") return procId;
            if (exeId == "doubao" || exeId == "trae" || exeId == "workbuddy") return exeId;
            if (!string.IsNullOrEmpty(c.name)) return IdOf(c.name);
            if (procId.Length > 0) return procId;
            return exeId == "." || exeId == ".." ? "" : exeId;
        }

        public static string NameOf(string id)
        {
            if (id == "doubao") return "Doubao";
            if (id == "trae") return "Trae CN";
            if (id == "workbuddy") return "WorkBuddy";
            return id;
        }

        // 把当前配置里的稳定总线身份发布给 MCP。多账号标签只发布一条共享邮箱记录。
        public static void WriteAgentRegistry(List<AgentCfg> agents)
        {
            if (!Ready || agents == null) return;
            try
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                List<object> list = new List<object>();
                HashSet<string> seen = new HashSet<string>();
                foreach (AgentCfg a in agents)
                {
                    string bid = IdOfCfg(a);
                    if (bid.Length == 0 || !seen.Add(bid)) continue;
                    Directory.CreateDirectory(Inbox(bid));
                    Dictionary<string, object> g = new Dictionary<string, object>();
                    g["id"] = bid;
                    g["name"] = NameOf(bid);
                    // 能力沿用协议现有字段；不把本机路径、账号目录或随机标签 id 写进总线
                    g["supports"] = new object[] { "task", "result", "question", "note" };
                    list.Add(g);
                }
                root["agents"] = list;
                JavaScriptSerializer js = new JavaScriptSerializer();
                AtomicWriteText(Path.Combine(Root, "agents.json"), js.Serialize(root));
            }
            catch { }
        }

        static string J(string s)
        {
            if (s == null) return "\"\"";
            StringBuilder sb = new StringBuilder("\"");
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            sb.Append("\"");
            return sb.ToString();
        }

        static string Render(BusMsg m)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"id\": ").Append(J(m.id)).Append(",\n");
            sb.Append("  \"from\": ").Append(J(m.from)).Append(",\n");
            sb.Append("  \"to\": ").Append(J(m.to)).Append(",\n");
            sb.Append("  \"type\": ").Append(J(m.type)).Append(",\n");
            sb.Append("  \"reply_to\": ").Append(J(m.reply_to)).Append(",\n");
            sb.Append("  \"subject\": ").Append(J(m.subject)).Append(",\n");
            sb.Append("  \"body\": ").Append(J(m.body)).Append(",\n");
            sb.Append("  \"files\": [");
            for (int i = 0; i < m.files.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(J(m.files[i]));
            }
            sb.Append("],\n");
            sb.Append("  \"created\": ").Append(J(m.created)).Append(",\n");
            sb.Append("  \"state\": ").Append(J(m.state)).Append(",\n");
            sb.Append("  \"project_id\": ").Append(J(m.project_id)).Append(",\n");
            sb.Append("  \"workspace\": ").Append(J(m.workspace)).Append(",\n");
            sb.Append("  \"workflow_id\": ").Append(J(m.workflow_id)).Append(",\n");
            sb.Append("  \"run_id\": ").Append(J(m.run_id)).Append(",\n");
            sb.Append("  \"step_id\": ").Append(J(m.step_id)).Append(",\n");
            sb.Append("  \"correlation_id\": ").Append(J(m.correlation_id)).Append(",\n");
            sb.Append("  \"delivery_state\": ").Append(J(m.delivery_state)).Append(",\n");
            sb.Append("  \"delivery_error\": ").Append(J(m.delivery_error)).Append(",\n");
            sb.Append("  \"delivered_at\": ").Append(J(m.delivered_at)).Append(",\n");
            sb.Append("  \"task_updated_at\": ").Append(J(m.task_updated_at)).Append(",\n");
            sb.Append("  \"delivery_attempts\": ").Append(m.delivery_attempts.ToString()).Append("\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        static string G(Dictionary<string, object> d, string k)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return v as string ?? v.ToString();
            return "";
        }

        public static string ReadAllShared(string path)
        {
            // 允许其他进程替换/删除目标；否则宿主每 3 秒读消息会和 MCP 的原子状态更新互相占用
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                return sr.ReadToEnd();
        }

        public static BusMsg Load(string path)
        {
            try
            {
                string txt = ReadAllShared(path);
                Dictionary<string, object> d = new JavaScriptSerializer().DeserializeObject(txt) as Dictionary<string, object>;
                if (d == null) return null;
                BusMsg m = new BusMsg();
                m.id = G(d, "id");
                m.from = G(d, "from");
                m.to = G(d, "to");
                m.type = G(d, "type");
                m.reply_to = G(d, "reply_to");
                m.subject = G(d, "subject");
                m.body = G(d, "body");
                m.created = G(d, "created");
                m.state = G(d, "state");
                if (m.state.Length == 0) m.state = "new";
                m.project_id = G(d, "project_id");
                m.workspace = G(d, "workspace");
                m.workflow_id = G(d, "workflow_id");
                m.run_id = G(d, "run_id");
                m.step_id = G(d, "step_id");
                m.correlation_id = G(d, "correlation_id");
                m.delivery_state = G(d, "delivery_state");
                m.delivery_error = G(d, "delivery_error");
                m.delivered_at = G(d, "delivered_at");
                m.task_updated_at = G(d, "task_updated_at");
                int attempts;
                if (int.TryParse(G(d, "delivery_attempts"), out attempts)) m.delivery_attempts = attempts;
                // 旧 JSON 缺少新字段时统一转为非 null 字符串，避免路由和界面空引用。
                if (m.project_id == null) m.project_id = "";
                if (m.workspace == null) m.workspace = "";
                if (m.workflow_id == null) m.workflow_id = "";
                if (m.run_id == null) m.run_id = "";
                if (m.step_id == null) m.step_id = "";
                if (m.correlation_id == null) m.correlation_id = "";
                if (m.delivery_state == null) m.delivery_state = "";
                if (m.delivery_error == null) m.delivery_error = "";
                if (m.delivered_at == null) m.delivered_at = "";
                if (m.task_updated_at == null) m.task_updated_at = "";
                if (m.reply_to == null) m.reply_to = "";
                if (m.subject == null) m.subject = "";
                if (m.body == null) m.body = "";
                if (m.from == null) m.from = "";
                if (m.to == null) m.to = "";
                if (m.type == null) m.type = "";
                object fl;
                if (d.TryGetValue("files", out fl) && fl is object[])
                {
                    object[] arr = (object[])fl;
                    for (int i = 0; i < arr.Length; i++) if (arr[i] != null) m.files.Add(arr[i].ToString());
                }
                m.FilePath = path;
                return m;
            }
            catch { return null; }
        }

        public static BusMsg Send(string from, string to, string type, string subject, string body,
            List<string> files, string replyTo)
        {
            string err;
            return Send(from, to, type, subject, body, files, replyTo, null, false, out err);
        }

        public static BusMsg Send(string from, string to, string type, string subject, string body,
            List<string> files, string replyTo, MessageContext context, bool trustedWorkflow, out string err)
        {
            err = "";
            if (!Ready) { err = "总线未初始化"; return null; }
            bool got = false;
            Mutex gate = Gate();
            try
            {
                got = gate.WaitOne(5000);
                if (!got) { err = "总线锁等待超时"; return null; }
                string safeTo = IdOf(to);
                string safeFrom = IdOf(from);
                string msgType = type != null && type.Length > 0 ? type : "task";
                if (!ValidType(msgType)) { err = "不支持的消息类型"; return null; }
                BusMsg m = new BusMsg();
                m.from = safeFrom;
                m.to = safeTo;
                m.type = msgType;
                m.subject = subject != null ? subject : "";
                m.body = body != null ? body : "";
                m.reply_to = replyTo != null ? replyTo : "";
                m.created = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                m.state = "new";
                m.delivery_state = "pending";
                m.task_updated_at = m.created;

                List<ProjectCfg> projects = ReadProjects();
                MessageContext inherited = null;
                if (m.reply_to.Length > 0)
                {
                    BusMsg original = FindMessageById(m.reply_to);
                    if (original == null) { err = "reply_to 原消息不存在：" + m.reply_to; return null; }
                    inherited = new MessageContext();
                    inherited.projectId = original.project_id ?? "";
                    inherited.workspace = original.workspace ?? "";
                    inherited.workflowId = original.workflow_id ?? "";
                    inherited.runId = original.run_id ?? "";
                    inherited.stepId = original.step_id ?? "";
                    inherited.correlationId = original.correlation_id ?? "";
                }

                string requestedProject = context != null ? (context.projectId ?? "") : "";
                if (requestedProject.Length == 0 && inherited != null) requestedProject = inherited.projectId;
                ProjectCfg project = ProjectManager.FindProject(projects, requestedProject);
                if (requestedProject.Length > 0)
                {
                    if (project == null) { err = "project_id 不在项目注册表：" + requestedProject; return null; }
                    m.project_id = project.id;
                    m.workspace = project.rootPath;
                }
                if (inherited != null)
                {
                    if (m.project_id.Length > 0 && inherited.projectId.Length > 0 && m.project_id != inherited.projectId)
                    {
                        err = "reply_to 属于另一个项目，不能改发";
                        return null;
                    }
                    m.workflow_id = inherited.workflowId;
                    m.run_id = inherited.runId;
                    m.step_id = inherited.stepId;
                    m.correlation_id = inherited.correlationId;
                    if (m.project_id.Length == 0) m.workspace = inherited.workspace;
                }
                if (trustedWorkflow && context != null)
                {
                    if (m.workflow_id.Length == 0) m.workflow_id = context.workflowId ?? "";
                    if (m.run_id.Length == 0) m.run_id = context.runId ?? "";
                    if (m.step_id.Length == 0) m.step_id = context.stepId ?? "";
                    if (m.correlation_id.Length == 0) m.correlation_id = context.correlationId ?? "";
                }
                if (files != null) m.files.AddRange(files);

                string dir = Inbox(safeTo);
                Directory.CreateDirectory(dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
                for (int k = 1; k <= 200; k++)
                {
                    string id = stamp + "-" + k.ToString("0000");
                    if (IdUsedAnywhere(id)) continue;
                    m.id = id;
                    string path = Path.Combine(dir, id + ".json");
                    try
                    {
                        AtomicWriteText(path, Render(m), false);
                        m.FilePath = path;
                        return m;
                    }
                    catch (IOException) { }
                }
                err = "消息序号冲突，写入失败";
                return null;
            }
            catch (Exception ex) { err = ex.Message; return null; }
            finally { if (got) { try { gate.ReleaseMutex(); } catch { } } gate.Dispose(); }
        }

        public static List<ProjectCfg> ReadProjects()
        {
            try
            {
                string path = Path.Combine(Root, "projects.json");
                if (!File.Exists(path)) return new List<ProjectCfg>();
                ProjectCatalog catalog = new JavaScriptSerializer().Deserialize<ProjectCatalog>(ReadAllShared(path));
                return catalog != null && catalog.projects != null ? catalog.projects : new List<ProjectCfg>();
            }
            catch { return new List<ProjectCfg>(); }
        }

        public static List<BusMsg> Read(string agent, bool unreadOnly)
        {
            List<BusMsg> list = new List<BusMsg>();
            try
            {
                string dir = Inbox(agent);
                if (!Directory.Exists(dir)) return list;
                string[] fs = Directory.GetFiles(dir, "*.json");
                Array.Sort(fs, StringComparer.Ordinal);
                for (int i = 0; i < fs.Length; i++)
                {
                    BusMsg m = Load(fs[i]);
                    if (m == null) continue;
                    if (unreadOnly && m.state != "new") continue;
                    list.Add(m);
                }
            }
            catch { }
            return list;
        }

        public static int Unread(string agent)
        {
            return Read(agent, true).Count;
        }

        public static BusMsg LatestUnread(string agent)
        {
            List<BusMsg> l = Read(agent, true);
            if (l.Count == 0) return null;
            // Read 是按文件名升序排的，正常情况最后一条就是最新的；
            // 但同一秒发两条时文件名顺序和 created 可能不一致，所以再按 created 挑一遍
            BusMsg best = l[0];
            for (int i = 1; i < l.Count; i++)
                if (string.CompareOrdinal(l[i].created, best.created) > 0) best = l[i];
            return best;
        }

        public static bool Mark(BusMsg m, string state)
        {
            if (m == null || m.FilePath == null || m.FilePath.Length == 0) return false;
            bool got = false;
            Mutex gate = Gate();
            try
            {
                got = gate.WaitOne(5000);
                if (!got) return false;
                // 锁内重读，避免拿扫描时的旧正文覆盖另一个进程刚更新的状态
                BusMsg current = Load(m.FilePath);
                if (current == null) return false;
                if (current.state == "done" && state == "read")
                {
                    m.state = "done";
                    return true;
                }
                current.state = state;
                current.task_updated_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                AtomicWriteText(m.FilePath, Render(current));
                m.state = state;
                m.task_updated_at = current.task_updated_at;
                return true;
            }
            catch { return false; }
            finally { if (got) { try { gate.ReleaseMutex(); } catch { } } gate.Dispose(); }
        }

        // 工作流恢复或结果查询时按 ID 全局查找原消息（含归档）。
        public static BusMsg FindMessageById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try
            {
                string fileName = id + ".json";
                string inbox = Path.Combine(Root, "inbox");
                if (Directory.Exists(inbox))
                {
                    string[] files = Directory.GetFiles(inbox, fileName, SearchOption.AllDirectories);
                    if (files.Length > 0) return Load(files[0]);
                }
                string archive = Path.Combine(Root, "archive");
                if (Directory.Exists(archive))
                {
                    string[] files = Directory.GetFiles(archive, fileName, SearchOption.AllDirectories);
                    if (files.Length > 0) return Load(files[0]);
                }
            }
            catch { }
            return null;
        }

        // 汇总所有 Agent 收件箱与归档中的关联回复。仅用于工作流结果回收，不按正文猜测归属。
        public static List<BusMsg> FindWorkflowReplies(string runId, string stepId, string replyTo)
        {
            List<BusMsg> result = new List<BusMsg>();
            if (string.IsNullOrEmpty(runId) || string.IsNullOrEmpty(stepId)) return result;
            try
            {
                List<string> files = new List<string>();
                string inbox = Path.Combine(Root, "inbox");
                string archive = Path.Combine(Root, "archive");
                if (Directory.Exists(inbox)) files.AddRange(Directory.GetFiles(inbox, "*.json", SearchOption.AllDirectories));
                if (Directory.Exists(archive)) files.AddRange(Directory.GetFiles(archive, "*.json", SearchOption.AllDirectories));
                for (int i = 0; i < files.Count; i++)
                {
                    BusMsg m = Load(files[i]);
                    if (m == null || m.type != "result") continue;
                    if (m.run_id != runId || m.step_id != stepId) continue;
                    if (!string.IsNullOrEmpty(replyTo) && m.reply_to != replyTo) continue;
                    result.Add(m);
                }
                result.Sort(delegate(BusMsg a, BusMsg b)
                {
                    int c = string.CompareOrdinal(a.created, b.created);
                    return c != 0 ? c : string.CompareOrdinal(a.id, b.id);
                });
            }
            catch { }
            return result;
        }

        // 用户取消尚未回车的消息。已 submitted 的消息不能由宿主撤回，因此这里必须拒绝。
        public static bool CancelUndelivered(string messageId, out string error)
        {
            error = "";
            BusMsg snapshot = FindMessageById(messageId);
            if (snapshot == null) { error = "原消息不存在"; return false; }
            if (snapshot.delivery_state == "submitted") { error = "消息已回车，无法由宿主撤回；请在 Agent 窗口中人工处理"; return false; }
            bool got = false;
            Mutex gate = Gate();
            try
            {
                got = gate.WaitOne(5000);
                if (!got) { error = "总线锁等待超时"; return false; }
                BusMsg current = Load(snapshot.FilePath);
                if (current == null) { error = "消息读取失败"; return false; }
                if (current.delivery_state == "submitted") { error = "消息已回车，不能取消投递"; return false; }
                current.state = "failed";
                current.delivery_state = "failed";
                current.delivery_error = "cancelled_by_user: 用户在流程中心取消，未投递";
                current.task_updated_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                AtomicWriteText(current.FilePath, Render(current));
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
            finally { if (got) { try { gate.ReleaseMutex(); } catch { } } gate.Dispose(); }
        }

        // 只更新宿主投递字段。锁内重读可避免覆盖 Agent 刚写入的 working/done 状态。
        public static bool UpdateDelivery(BusMsg snapshot, string deliveryState, string error, bool attempt)
        {
            if (snapshot == null || string.IsNullOrEmpty(snapshot.FilePath)) return false;
            bool got = false;
            Mutex gate = Gate();
            try
            {
                got = gate.WaitOne(5000);
                if (!got) return false;
                BusMsg current = Load(snapshot.FilePath);
                if (current == null) return false;
                if (attempt) current.delivery_attempts++;
                current.delivery_state = deliveryState ?? "";
                current.delivery_error = error ?? "";
                if (deliveryState == "submitted")
                    current.delivered_at = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
                AtomicWriteText(current.FilePath, Render(current));
                snapshot.delivery_state = current.delivery_state;
                snapshot.delivery_error = current.delivery_error;
                snapshot.delivered_at = current.delivered_at;
                snapshot.delivery_attempts = current.delivery_attempts;
                return true;
            }
            catch { return false; }
            finally { if (got) { try { gate.ReleaseMutex(); } catch { } } gate.Dispose(); }
        }

        // 人工为未分配/受阻消息指定项目。已提交消息禁止改投，避免跨项目重复执行。
        public static bool AssignProject(BusMsg snapshot, string projectId, string workspace)
        {
            if (snapshot == null || string.IsNullOrEmpty(snapshot.FilePath)) return false;
            bool got = false;
            Mutex gate = Gate();
            try
            {
                got = gate.WaitOne(5000);
                if (!got) return false;
                BusMsg current = Load(snapshot.FilePath);
                if (current == null || current.delivery_state == "submitted") return false;
                current.project_id = projectId ?? "";
                current.workspace = workspace ?? "";
                current.delivery_state = "pending";
                current.delivery_error = "";
                AtomicWriteText(current.FilePath, Render(current));
                snapshot.project_id = current.project_id;
                snapshot.workspace = current.workspace;
                snapshot.delivery_state = current.delivery_state;
                snapshot.delivery_error = "";
                return true;
            }
            catch { return false; }
            finally { if (got) { try { gate.ReleaseMutex(); } catch { } } gate.Dispose(); }
        }

        public static void Open(string agent)
        {
            try
            {
                string d = Inbox(agent);
                Directory.CreateDirectory(d);
                Process.Start("explorer.exe", "\"" + d + "\"");
            }
            catch { }
        }
    }

    // 一个被接管的窗口（一个应用可能有多窗口：比如 Trae 切换 Agent 模式会再开一个）
    class DockWin
    {
        public IntPtr H;
        public bool Styled;
        public int OrigStyle;
        public int OrigEx;
        public IntPtr OrigOwner;
        public bool HasBefore;
        public N.RECT BeforeRect;
        public bool WasMin;      // 接管前本来是不是最小化状态
    }

    // 为项目路由读取真实 HWND 证据；只枚举和读取，不激活窗口、不发送输入。
    class HostProjectWindowProvider : IProjectWindowProvider
    {
        public WindowEvidence Inspect(long hwnd)
        {
            WindowEvidence ev = new WindowEvidence();
            ev.Hwnd = hwnd;
            IntPtr h = new IntPtr(hwnd);
            ev.Exists = hwnd != 0 && N.IsWindow(h);
            if (!ev.Exists) return ev;
            ev.Visible = N.IsWindowVisible(h);
            uint pid = 0;
            N.GetWindowThreadProcessId(h, out pid);
            ev.ProcessPath = N.ExeOfPid((int)pid);
            StringBuilder sb = new StringBuilder(1024);
            N.GetWindowText(h, sb, sb.Capacity);
            ev.Title = sb.ToString();
            return ev;
        }

        public IList<WindowEvidence> EnumerateClientWindows(string clientType)
        {
            List<WindowEvidence> list = new List<WindowEvidence>();
            string wanted = ProjectManager.NormalizeClient(clientType);
            N.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!N.IsWindowVisible(h)) return true;
                uint pid = 0;
                N.GetWindowThreadProcessId(h, out pid);
                if (pid == 0) return true;
                string processName = "";
                try { processName = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
                catch { return true; }
                if (ProjectManager.NormalizeClient(processName) != wanted) return true;
                WindowEvidence ev = new WindowEvidence();
                ev.Hwnd = h.ToInt64();
                ev.Exists = true;
                ev.Visible = true;
                ev.ProcessPath = N.ExeOfPid((int)pid);
                StringBuilder sb = new StringBuilder(1024);
                N.GetWindowText(h, sb, sb.Capacity);
                ev.Title = sb.ToString();
                list.Add(ev);
                return true;
            }, IntPtr.Zero);
            return list;
        }
    }

    class AgentRuntime
    {
        public AgentCfg Cfg;
        public IntPtr Hwnd = IntPtr.Zero;
        public int Pid;
        public List<DockWin> Docks = new List<DockWin>();
        public bool Starting;
        public int StartPid;
        public DateTime StartAt;
        // 宿主拉起来的进程（含启动器派生的真实进程）；关闭宿主时把这些一并关掉，非宿主启动的不动
        public List<int> Mine = new List<int>();
        // 独立档案实例：只认“自己启动的那个进程”的窗口，绝不按进程名去抢别的实例的窗口
        public bool OwnPidOnly;
        public bool Detached;
        public bool StyleWarned;   // 窗口样式改不动时只提醒一次（通常是权限不一致）
        public Bitmap IconBmp;
        public string Note = "";
        public int Unread;   // 总线里这个应用还没读的消息条数（标签角标用）
        // Trae 的校准只绑定当前窗口对象；即使 Windows 复用句柄，也不会误用旧窗口的确认结果
        public DockWin CalibratedDock;
        public double CalibratedBoxX = -1;
        public double CalibratedBoxY = -1;
        public DockWin CalibrationNoticeDock;
        public HashSet<string> BlockedDeliveryIds = new HashSet<string>();
        public DateTime LastScan = DateTime.MinValue;
        public WinInfo LastFound;
        // 扫描时已见过的顶层窗口：只有“首次见到”的窗口才可能是切换模式新开的，
        // 启动恢复时机器上已存在的旧窗口只登记、不允许参与顶替
        public HashSet<long> SeenHwnds = new HashSet<long>();
        // 本 Agent 是否已完成第一轮扫描：启动第一轮见到的窗口都视为“历史存量”，不参与顶替
        public bool SeenFirstRound;

        public DockWin Find(IntPtr h)
        {
            for (int i = 0; i < Docks.Count; i++) if (Docks[i].H == h) return Docks[i];
            return null;
        }

        public DockWin Add(IntPtr h)
        {
            DockWin d = Find(h);
            if (d != null) return d;
            d = new DockWin();
            d.H = h;
            Docks.Add(d);
            return d;
        }

        public void Prune()
        {
            for (int i = Docks.Count - 1; i >= 0; i--)
                if (!N.IsWindow(Docks[i].H)) Docks.RemoveAt(i);
        }

        // 当前窗口失效时，退回到还活着的上一个窗口
        public IntPtr AliveFallback()
        {
            for (int i = Docks.Count - 1; i >= 0; i--)
                if (N.IsWindow(Docks[i].H)) return Docks[i].H;
            return IntPtr.Zero;
        }

        public bool ProcAlive;     // 进程是否在跑（定时器刷新）：在线状态以此为准
        public bool LaunchedByUs;  // 本次是由工作台点击启动的（用来认领它派生/转交出来的进程）
        public int Status
        {
            get
            {
                if (Hwnd != IntPtr.Zero && N.IsWindow(Hwnd)) return 1;
                // 进程活着就算在线：手动添加的启动器、窗口还没接上的情况也不该显示成灰色
                if (ProcAlive) return 1;
                if (Starting) return 2;
                return 0;
            }
        }
    }

    // ---------------------------------------------------------------- 候选/发现
    class Candidate
    {
        public string Name = "";
        public string Exe = "";
        public bool Running;
        public string Tip = "";
    }

    static class Discovery
    {
        public static string Desc(string exe)
        {
            try
            {
                FileVersionInfo vi = FileVersionInfo.GetVersionInfo(exe);
                string d = vi.FileDescription;
                if (d != null && d.Trim().Length > 0) return d.Trim();
                if (vi.ProductName != null && vi.ProductName.Trim().Length > 0) return vi.ProductName.Trim();
            }
            catch { }
            try { return Path.GetFileNameWithoutExtension(exe); }
            catch { return exe; }
        }

        public static List<Candidate> Running()
        {
            List<Candidate> res = new List<Candidate>();
            Dictionary<string, Candidate> map = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string me = Application.ExecutablePath;
            List<WinInfo> all = Wins.List(0);
            for (int i = 0; i < all.Count; i++)
            {
                WinInfo w = all[i];
                if (w.Exe.Length == 0) continue;
                if (string.Equals(w.Exe, me, StringComparison.OrdinalIgnoreCase)) continue;
                if (winDir.Length > 0 && w.Exe.StartsWith(winDir, StringComparison.OrdinalIgnoreCase)) continue;
                if (!File.Exists(w.Exe)) continue;
                if (map.ContainsKey(w.Exe)) continue;
                Candidate c = new Candidate();
                c.Exe = w.Exe;
                c.Name = Desc(w.Exe);
                c.Running = true;
                c.Tip = w.Title;
                map[w.Exe] = c;
                res.Add(c);
            }
            return res;
        }

        static bool LooksLikeHelper(string exe)
        {
            string n = Path.GetFileNameWithoutExtension(exe).ToLower();
            if (Regex.IsMatch(n, "unins|uninstall|setup|update|upgrade|repair|crash|report|helper|proxy|daemon|host|service|installer|launcher|node|ffmpeg|vc_redist")) return true;
            return false;
        }

        static string[] Roots()
        {
            List<string> r = new List<string>();
            try
            {
                string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (la.Length > 0) r.Add(Path.Combine(la, "Programs"));
            }
            catch { }
            try { r.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)); } catch { }
            try { r.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)); } catch { }
            try
            {
                DriveInfo[] ds = DriveInfo.GetDrives();
                for (int i = 0; i < ds.Length; i++)
                {
                    try
                    {
                        if (ds[i].DriveType != DriveType.Fixed) continue;
                        string s = Path.Combine(ds[i].RootDirectory.FullName, "soft");
                        if (Directory.Exists(s)) r.Add(s);
                    }
                    catch { }
                }
            }
            catch { }
            return r.ToArray();
        }

        public static List<Candidate> Installed()
        {
            List<Candidate> res = new List<Candidate>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] roots = Roots();
            for (int ri = 0; ri < roots.Length; ri++)
            {
                string root = roots[ri];
                if (root.Length == 0 || !Directory.Exists(root)) continue;
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); }
                catch { continue; }
                for (int di = 0; di < dirs.Length; di++)
                {
                    string dir = dirs[di];
                    string[] exes = null;
                    try { exes = Directory.GetFiles(dir, "*.exe"); }
                    catch { }
                    string hit = null;
                    if (exes != null)
                    {
                        for (int ei = 0; ei < exes.Length; ei++)
                        {
                            if (LooksLikeHelper(exes[ei])) continue;
                            try
                            {
                                if (new FileInfo(exes[ei]).Length < 1000000L) continue;
                            }
                            catch { continue; }
                            hit = exes[ei];
                            break;
                        }
                    }
                    if (hit == null)
                    {
                        // 再下一层（例如 doubao\app\Doubao.exe）
                        string[] subs = null;
                        try { subs = Directory.GetDirectories(dir); }
                        catch { }
                        if (subs != null && subs.Length <= 6)
                        {
                            for (int si = 0; si < subs.Length && hit == null; si++)
                            {
                                string[] e2 = null;
                                try { e2 = Directory.GetFiles(subs[si], "*.exe"); }
                                catch { }
                                if (e2 == null) continue;
                                for (int ei = 0; ei < e2.Length; ei++)
                                {
                                    if (LooksLikeHelper(e2[ei])) continue;
                                    try
                                    {
                                        if (new FileInfo(e2[ei]).Length < 2000000L) continue;
                                    }
                                    catch { continue; }
                                    string desc = Desc(e2[ei]);
                                    if (desc.Length < 2) continue;
                                    hit = e2[ei];
                                    break;
                                }
                            }
                        }
                    }
                    if (hit == null) continue;
                    if (seen.Contains(hit)) continue;
                    seen.Add(hit);
                    Candidate c = new Candidate();
                    c.Exe = hit;
                    c.Name = Desc(hit);
                    c.Running = false;
                    res.Add(c);
                }
            }
            return res;
        }

        public static List<AgentCfg> Seed()
        {
            List<AgentCfg> res = new List<AgentCfg>();
            // 测试开关：AGENTHUB_NOSEED=1 → 假装一个客户端都没扫到，用来验证出厂三条的兜底
            if (Environment.GetEnvironmentVariable("AGENTHUB_NOSEED") == "1") return res;
            string[] knownNames = { "trae cn", "trae", "workbuddy", "doubao", "豆包", "codebuddy", "cursor" };
            List<Candidate> all = Running();
            List<Candidate> inst = Installed();
            for (int i = 0; i < inst.Count; i++) all.Add(inst[i]);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count && res.Count < 12; i++)
            {
                Candidate c = all[i];
                string file = Path.GetFileNameWithoutExtension(c.Exe).ToLower();
                string dname = (c.Name == null ? "" : c.Name.ToLower());
                if (file.Contains("launcher") || dname.Contains("launcher")) continue;
                if (file.Contains("helper") || file.Contains("proxy") || file.Contains("daemon")) continue;
                bool hit = false;
                for (int k = 0; k < knownNames.Length; k++)
                {
                    if (file == knownNames[k]) { hit = true; break; }
                }
                if (!hit) continue;
                if (seen.Contains(c.Exe)) continue;
                seen.Add(c.Exe);
                AgentCfg a = new AgentCfg();
                a.name = c.Name;
                a.exe = c.Exe;
                res.Add(a);
            }
            return res;
        }

        // 一个都没扫到（客户端还没装、装在非常规位置、或者三个都没启动）时的出厂三条：
        // 只有进程名 + 默认输入框比例，不写任何路径。点标签会提示选一次程序，之后就能自己认。
        public static List<AgentCfg> Defaults()
        {
            string[,] d = {
                { "Doubao",    "Doubao",    "0.50", "0.905" },
                { "Trae CN",   "Trae CN",   "0.36", "0.915" },
                { "WorkBuddy", "WorkBuddy", "0.61", "0.84"  }
            };
            List<AgentCfg> res = new List<AgentCfg>();
            for (int i = 0; i < d.GetLength(0); i++)
            {
                AgentCfg a = new AgentCfg();
                a.name = d[i, 0];
                a.exe = "";
                a.procName = d[i, 1];
                a.cls = "Chrome_WidgetWin_1";
                a.knownCls.Add("Chrome_WidgetWin_1");
                a.boxX = double.Parse(d[i, 2], System.Globalization.CultureInfo.InvariantCulture);
                a.boxY = double.Parse(d[i, 3], System.Globalization.CultureInfo.InvariantCulture);
                res.Add(a);
            }
            return res;
        }

        // 扫出来的条目里缺了哪些"进程其实在跑"的已知客户端（典型情况：窗口被别的宿主藏起来、
        // 或者客户端刚更新换了目录），补一条只带进程名的出厂条目，让用户至少看得见这个标签
        public static void AddRunningMissing(List<AgentCfg> list)
        {
            List<AgentCfg> def = Defaults();
            for (int i = 0; i < def.Count; i++)
            {
                bool has = false;
                for (int k = 0; k < list.Count; k++)
                {
                    // 扫出来的条目此时只有 exe、没有 procName，所以要把 exe 文件名也算作进程名来比
                    string pn = list[k].procName;
                    if (string.IsNullOrEmpty(pn))
                    {
                        try { pn = Path.GetFileNameWithoutExtension(list[k].exe == null ? "" : list[k].exe); }
                        catch { pn = ""; }
                    }
                    if (string.Equals(pn, def[i].procName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(list[k].name, def[i].name, StringComparison.OrdinalIgnoreCase))
                    { has = true; break; }
                }
                if (has) continue;
                bool running = false;
                try { running = Process.GetProcessesByName(def[i].procName).Length > 0; }
                catch { running = false; }
                if (running) list.Add(def[i]);
            }
        }
    }

    // ---------------------------------------------------------------- 标签条
    // 右键菜单样式：白底圆角 + 1px 细边框 + 浅蓝 hover，跟宿主扁平风一致（不再用系统 3D 灰条）
    class HubMenuRenderer : ToolStripRenderer
    {
        float S = 1f;
        public HubMenuRenderer(float s) { S = s; }
        int Px(int v) { return (int)Math.Round(v * S); }

        public static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(2, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(1, 1, e.ToolStrip.Width - 2, e.ToolStrip.Height - 2);
            using (GraphicsPath p = RoundRect(r, Px(8)))
            using (SolidBrush b = new SolidBrush(Color.White))
                g.FillPath(b, p);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(1, 1, e.ToolStrip.Width - 2, e.ToolStrip.Height - 2);
            using (GraphicsPath p = RoundRect(r, Px(8)))
            using (Pen pen = new Pen(Color.FromArgb(226, 232, 240), 1f))
                g.DrawPath(pen, p);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            ToolStripItem it = e.Item;
            if (!it.Enabled || (!it.Selected && !it.Pressed)) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(Px(4), 1, it.Width - Px(8), it.Height - 2);
            using (GraphicsPath p = RoundRect(r, Px(5)))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(238, 242, 255)))
                g.FillPath(b, p);
            // 左侧一道主色窄条，让"当前悬停项"更明确
            using (SolidBrush b2 = new SolidBrush(Color.FromArgb(59, 110, 245)))
                g.FillRectangle(b2, r.X + Px(2), r.Y + Px(6), Px(2), r.Height - Px(12));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled) e.TextColor = Color.FromArgb(160, 167, 178);
            else if (e.Item.Selected && e.Item.ForeColor.R < 180) e.TextColor = Color.FromArgb(59, 110, 245);
            else e.TextColor = e.Item.ForeColor;
            base.OnRenderItemText(e);
            // 有子菜单的项，右侧补一个轻量箭头
            ToolStripMenuItem mi = e.Item as ToolStripMenuItem;
            if (mi != null && mi.DropDownItems.Count > 0 && e.Item.Enabled)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int x = e.Item.Width - Px(12);
                int y = e.Item.Height / 2;
                using (Pen p = new Pen(Color.FromArgb(150, 158, 170), 1f))
                {
                    g.DrawLine(p, x, y - Px(3), x + Px(4), y);
                    g.DrawLine(p, x + Px(4), y, x, y + Px(3));
                }
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            int y = e.Item.Height / 2;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(240, 242, 245)))
                g.FillRectangle(b, Px(12), y, e.Item.Width - Px(24), 1);
        }
    }

    // 顶栏与设置弹层共用矢量图标，避免 Unicode 字符在不同字体、DPI 下变形或失齐
    static class UiIcons
    {
        public static void Gear(Graphics g, Rectangle r, Color color, float scale)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.Left + r.Width / 2f;
            float cy = r.Top + r.Height / 2f;
            float radius = Math.Min(r.Width, r.Height) * 0.36f;
            double step = Math.PI * 2 / 8;
            PointF[] points = new PointF[32];
            using (GraphicsPath gear = new GraphicsPath())
            using (Pen pen = new Pen(color, Math.Max(1.2f, 1.35f * scale)))
            {
                pen.LineJoin = LineJoin.Round;
                // 每个齿由四个轮廓点构成；不要用放射线代替，否则会被误认成太阳图标
                for (int i = 0; i < 8; i++)
                {
                    double center = -Math.PI / 2 + i * step;
                    double[] offsets = { -step * 0.50, -step * 0.28, step * 0.28, step * 0.50 };
                    float[] radii = { radius * 0.74f, radius, radius, radius * 0.74f };
                    for (int k = 0; k < 4; k++)
                    {
                        double angle = center + offsets[k];
                        points[i * 4 + k] = new PointF(cx + (float)Math.Cos(angle) * radii[k],
                            cy + (float)Math.Sin(angle) * radii[k]);
                    }
                }
                gear.AddLines(points);
                gear.CloseFigure();
                g.DrawPath(pen, gear);
                float hub = radius * 0.28f;
                g.DrawEllipse(pen, cx - hub, cy - hub, hub * 2, hub * 2);
            }
        }

        public static void Plus(Graphics g, Rectangle r, Color color, float scale)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.Left + r.Width / 2f;
            float cy = r.Top + r.Height / 2f;
            float size = Math.Min(r.Width, r.Height) * 0.25f;
            using (Pen pen = new Pen(color, Math.Max(1.2f, 1.45f * scale)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - size, cy, cx + size, cy);
                g.DrawLine(pen, cx, cy - size, cx, cy + size);
            }
        }
    }

    class TabBar : Control
    {
        public List<AgentRuntime> Items = new List<AgentRuntime>();
        public int ActiveIndex = -1;
        public float S = 1f;
        public event EventHandler<int> TabClick;
        public event EventHandler<int> TabRight;
        public event EventHandler GearClick;
        public event EventHandler CoopClick;

        Font fBold, fNorm, fBadge;
        int hover = -1;
        // 添加 Agent 统一放在设置弹层；协同作为核心能力使用独立的文字入口
        Rectangle rGear, rCoop;
        List<Rectangle> rects = new List<Rectangle>();

        public TabBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public void UpdateScale(float s)
        {
            S = s;
            fBold = new Font("Microsoft YaHei UI", 10f * S, FontStyle.Bold);
            fNorm = new Font("Microsoft YaHei UI", 10f * S, FontStyle.Regular);
            fBadge = new Font("Microsoft YaHei UI", 7.5f * S, FontStyle.Bold);
        }

        int Px(int v) { return (int)Math.Round(v * S); }

        static GraphicsPath Round(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void LayoutTabs()
        {
            rects.Clear();
            rGear = new Rectangle(Width - Px(50), Px(9), Px(32), Px(32));
            rCoop = new Rectangle(rGear.Left - Px(74), Px(9), Px(64), Px(32));
            int avail = rCoop.Left - Px(8) - Px(12);
            int x = Px(12);
            int n = Items.Count;
            if (n == 0) return;
            int[] wText = new int[n];
            int[] wTab = new int[n];
            int total = 0;
            for (int i = 0; i < n; i++)
            {
                int tw = TextRenderer.MeasureText(Items[i].Cfg.name, fBold).Width;
                wText[i] = tw;
                wTab[i] = Px(10) + Px(18) + Px(7) + tw + Px(10) + Px(12) + Px(10) + Px(4);
                total += wTab[i] + Px(6);
            }
            float k = 1f;
            if (total > avail && total > 0) k = (float)avail / (float)total;
            for (int i = 0; i < n; i++)
            {
                int w = (int)Math.Round(wTab[i] * k);
                if (w < Px(72)) w = Px(72);
                Rectangle r = new Rectangle(x, Px(8), w, Height - Px(16));
                rects.Add(r);
                x += w + Px(6);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(243, 244, 246));
            if (fNorm == null) UpdateScale(S);
            LayoutTabs();

            for (int i = 0; i < rects.Count; i++)
            {
                Rectangle r = rects[i];
                bool act = i == ActiveIndex;
                if (act)
                {
                    using (GraphicsPath p = Round(r, Px(9)))
                    {
                        g.FillPath(Brushes.White, p);
                        using (Pen pen = new Pen(Color.FromArgb(224, 226, 231)))
                            g.DrawPath(pen, p);
                    }
                }
                else if (i == hover)
                {
                    using (GraphicsPath p = Round(r, Px(9)))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(235, 237, 241)))
                        g.FillPath(b, p);
                }

                int ix = r.X + Px(10);
                AgentRuntime a = Items[i];
                if (a.IconBmp != null)
                    g.DrawImage(a.IconBmp, new Rectangle(ix, r.Y + (r.Height - Px(18)) / 2, Px(18), Px(18)));
                int tx = ix + Px(18) + Px(7);
                int textW = r.Right - Px(10) - Px(12) - Px(10) - tx;
                if (textW < 10) textW = 10;
                Rectangle tr = new Rectangle(tx, r.Y, textW, r.Height);
                TextRenderer.DrawText(g, a.Cfg.name, act ? fBold : fNorm, tr,
                    act ? Color.FromArgb(31, 35, 41) : Color.FromArgb(78, 89, 105),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                if (a.Unread > 0)
                {
                    // 未读消息角标（红色胶囊），压在原来的状态点位置
                    string cnt = a.Unread > 99 ? "99+" : a.Unread.ToString();
                    int tw = TextRenderer.MeasureText(cnt, fBadge).Width;
                    int bw = Math.Max(Px(16), tw + Px(9));
                    int bh = Px(15);
                    Rectangle br = new Rectangle(r.Right - Px(8) - bw, r.Y + (r.Height - bh) / 2, bw, bh);
                    using (GraphicsPath p = Round(br, bh / 2))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(229, 72, 77)))
                        g.FillPath(b, p);
                    TextRenderer.DrawText(g, cnt, fBadge, br, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                else
                {
                    Color dot = Color.FromArgb(192, 196, 204);
                    if (a.Status == 1) dot = Color.FromArgb(43, 164, 113);
                    else if (a.Status == 2) dot = Color.FromArgb(255, 169, 64);
                    int dx = r.Right - Px(10) - Px(6);
                    using (SolidBrush b = new SolidBrush(dot))
                        g.FillEllipse(b, dx, r.Y + r.Height / 2 - Px(3), Px(6), Px(6));
                }
            }

            // 协同使用明确的文字入口；齿轮仍只负责程序设置
            DrawCoop(g, rCoop);
            DrawGhost(g, rGear);

            using (Pen pen = new Pen(Color.FromArgb(232, 234, 238)))
                g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }

        void DrawCoop(Graphics g, Rectangle r)
        {
            bool hv = r.Contains(PointToClient(Cursor.Position));
            using (GraphicsPath p = Round(r, Px(8)))
            using (SolidBrush b = new SolidBrush(hv ? Color.FromArgb(226, 235, 253) : Color.FromArgb(237, 242, 252)))
                g.FillPath(b, p);
            TextRenderer.DrawText(g, "协同", fNorm, r, Color.FromArgb(55, 100, 210),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        void DrawGhost(Graphics g, Rectangle r)
        {
            bool hv = r.Contains(PointToClient(Cursor.Position));
            using (GraphicsPath p = Round(r, Px(8)))
            {
                if (hv)
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(229, 232, 238)))
                        g.FillPath(b, p);
                }
            }
            Color ink = hv ? Color.FromArgb(45, 55, 72) : Color.FromArgb(92, 102, 118);
            UiIcons.Gear(g, r, ink, S);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int nh = -1;
            for (int i = 0; i < rects.Count; i++)
                if (rects[i].Contains(e.Location)) { nh = i; break; }
            if (nh != hover) { hover = nh; Invalidate(); }
            Cursor c = (nh >= 0 || rGear.Contains(e.Location) || rCoop.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
            if (Cursor != c) Cursor = c;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            for (int i = 0; i < rects.Count; i++)
            {
                if (!rects[i].Contains(e.Location)) continue;
                if (e.Button == MouseButtons.Left)
                {
                    if (TabClick != null) TabClick(this, i);
                }
                else if (e.Button == MouseButtons.Right)
                {
                    if (TabRight != null) TabRight(this, i);
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (rCoop.Contains(e.Location) && CoopClick != null) { CoopClick(this, EventArgs.Empty); return; }
            if (rGear.Contains(e.Location) && GearClick != null) GearClick(this, EventArgs.Empty);
        }
    }

    // ---------------------------------------------------------------- 协同中心
    // 全局连接与自动执行集中在这里；标签右键仍只处理当前 Agent 的具体动作
    class CoopCenterPopup : Form
    {
        public delegate void BoolChangedHandler(bool value);
        public delegate void AgentAutoDeliverHandler(AgentRuntime agent, bool enabled);
        public delegate void ConnectorHandler(string id);
        public event BoolChangedHandler CoopChanged;
        public event BoolChangedHandler AutoDeliverChanged;
        public event AgentAutoDeliverHandler AgentAutoDeliverChanged;
        public event ConnectorHandler InstallRequested;
        public event Action SelfCheckRequested;
        public event Action OpenBusRequested;
        public event Action ProjectCenterRequested;

        readonly float S;
        readonly List<AgentRuntime> agents;
        readonly Dictionary<string, string> statuses;
        readonly string[] connectorIds = { "trae", "doubao", "workbuddy" };
        readonly string[] connectorNames = { "Trae CN", "豆包", "WorkBuddy" };
        readonly Font fTitle, fText, fStrong, fSmall;
        readonly Rectangle rCoopCard, rCoopToggle, rAutoCard, rAutoToggle, rSelfCheck, rOpenBus;
        readonly Rectangle[] connectorButtons = new Rectangle[3];
        readonly Rectangle[] agentToggles;
        readonly bool[] connectorHover = new bool[3];
        bool hoverCoop, hoverAuto, hoverCheck, hoverBus;
        int hoverAgent = -1;

        public bool CoopEnabled { get; private set; }
        public bool AutoDeliver { get; private set; }

        public CoopCenterPopup(List<AgentRuntime> current, Dictionary<string, string> connectorStatuses,
            bool coopEnabled, bool autoDeliver, float scale)
        {
            S = scale > 0 ? scale : 1f;
            agents = new List<AgentRuntime>(current);
            statuses = connectorStatuses;
            CoopEnabled = coopEnabled;
            AutoDeliver = autoDeliver;
            agentToggles = new Rectangle[agents.Count];

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            ShowIcon = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.White;

            fTitle = new Font("Microsoft YaHei UI", 10.5f * 96f / 72f * S, FontStyle.Bold, GraphicsUnit.Pixel);
            fText = new Font("Microsoft YaHei UI", 9f * 96f / 72f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            fStrong = new Font("Microsoft YaHei UI", 9f * 96f / 72f * S, FontStyle.Bold, GraphicsUnit.Pixel);
            fSmall = new Font("Microsoft YaHei UI", 7.5f * 96f / 72f * S, FontStyle.Regular, GraphicsUnit.Pixel);

            rCoopCard = Rect(16, 104, 348, 54);
            rCoopToggle = Rect(310, 121, 38, 20);
            rAutoCard = Rect(16, 166, 348, 54);
            rAutoToggle = Rect(310, 183, 38, 20);
            for (int i = 0; i < connectorButtons.Length; i++) connectorButtons[i] = Rect(310, 252 + i * 38, 54, 26);
            for (int i = 0; i < agentToggles.Length; i++) agentToggles[i] = Rect(310, 400 + i * 32, 38, 20);
            int buttonY = 404 + Math.Max(1, agents.Count) * 32;
            rSelfCheck = Rect(16, buttonY, 164, 34);
            rOpenBus = Rect(188, buttonY, 176, 34);
            ClientSize = new Size(Px(380), Px(buttonY + 50));
        }

        int Px(int v) { return (int)Math.Round(v * S); }
        Rectangle Rect(int x, int y, int w, int h) { return new Rectangle(Px(x), Px(y), Px(w), Px(h)); }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void UpdateRegion()
        {
            using (GraphicsPath path = Round(new Rectangle(0, 0, Width, Height), Px(12)))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        public void ShowAt(Point anchor)
        {
            Rectangle area = Screen.FromPoint(anchor).WorkingArea;
            Location = new Point(Math.Max(area.Left, Math.Min(anchor.X - Width + Px(16), area.Right - Width)),
                Math.Max(area.Top, Math.Min(anchor.Y, area.Bottom - Height)));
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); UpdateRegion(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); UpdateRegion(); }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Close(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);
            Color ink = Color.FromArgb(31, 38, 51);
            Color secondary = Color.FromArgb(105, 113, 128);
            Color blue = Color.FromArgb(55, 100, 210);

            TextRenderer.DrawText(g, "协同中心", fTitle, Rect(18, 14, 180, 26), ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "消息、连接器与自动执行", fSmall, Rect(18, 42, 240, 18), secondary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "协同", fStrong, Rect(18, 68, 76, 26), blue,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "能力", fText, Rect(104, 68, 76, 26), Color.FromArgb(170, 176, 186),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            Rectangle rProjectsTab = Rect(190, 68, 92, 26);
            TextRenderer.DrawText(g, "项目与流程", fText, rProjectsTab, Color.FromArgb(105, 113, 128),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            using (SolidBrush b = new SolidBrush(blue)) g.FillRectangle(b, Px(38), Px(94), Px(36), Px(2));

            DrawSwitchCard(g, rCoopCard, rCoopToggle, hoverCoop, CoopEnabled,
                "启用多 Agent 协同", "关闭后停止消息扫描和自动投递");
            DrawSwitchCard(g, rAutoCard, rAutoToggle, hoverAuto, AutoDeliver,
                "允许自动粘贴并回车", "关闭后仅保留收件箱和未读角标");

            DrawSectionTitle(g, "客户端连接器", 228);
            for (int i = 0; i < connectorIds.Length; i++)
            {
                int y = 248 + i * 38;
                string status = statuses[connectorIds[i]];
                bool ok = status.IndexOf("已", StringComparison.Ordinal) >= 0;
                bool bad = status.IndexOf("异常", StringComparison.Ordinal) >= 0 || status.IndexOf("修复", StringComparison.Ordinal) >= 0;
                TextRenderer.DrawText(g, connectorNames[i], fStrong, Rect(18, y, 84, 34), ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, status, fSmall, Rect(104, y, 198, 34),
                    ok ? Color.FromArgb(43, 145, 103) : bad ? Color.FromArgb(202, 74, 83) : secondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                DrawSmallButton(g, connectorButtons[i], ok ? "修复" : "配置", connectorHover[i], false);
            }

            DrawSectionTitle(g, "逐 Agent 自动投递", 370);
            if (agents.Count == 0)
                TextRenderer.DrawText(g, "还没有 Agent，请先在设置中添加", fSmall, Rect(18, 394, 320, 28), secondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            for (int i = 0; i < agents.Count; i++)
            {
                int y = 394 + i * 32;
                TextRenderer.DrawText(g, agents[i].Cfg.name, fText, Rect(20, y, 170, 28), ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, agents[i].Cfg.autoDeliver ? "允许" : "已关闭", fSmall, Rect(196, y, 100, 28), secondary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                DrawToggle(g, agentToggles[i], agents[i].Cfg.autoDeliver, hoverAgent == i);
            }

            using (Pen pen = new Pen(Color.FromArgb(237, 239, 243)))
                g.DrawLine(pen, Px(16), rSelfCheck.Top - Px(10), Px(364), rSelfCheck.Top - Px(10));
            DrawSmallButton(g, rSelfCheck, "协同自检", hoverCheck, true);
            DrawSmallButton(g, rOpenBus, "打开总线目录", hoverBus, true);
        }

        void DrawSectionTitle(Graphics g, string text, int y)
        {
            TextRenderer.DrawText(g, text, fSmall, Rect(18, y, 240, 18), Color.FromArgb(120, 128, 142),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        void DrawSwitchCard(Graphics g, Rectangle card, Rectangle toggle, bool hover, bool on, string title, string subtitle)
        {
            using (GraphicsPath path = Round(card, Px(9)))
            using (SolidBrush brush = new SolidBrush(hover ? Color.FromArgb(240, 244, 252) : Color.FromArgb(247, 248, 250)))
                g.FillPath(brush, path);
            TextRenderer.DrawText(g, title, fStrong, new Rectangle(card.X + Px(14), card.Y + Px(7), Px(260), Px(20)),
                Color.FromArgb(42, 49, 61), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, subtitle, fSmall, new Rectangle(card.X + Px(14), card.Y + Px(29), Px(280), Px(17)),
                Color.FromArgb(112, 120, 134), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            DrawToggle(g, toggle, on, hover);
        }

        void DrawToggle(Graphics g, Rectangle r, bool on, bool hover)
        {
            Color back = on ? Color.FromArgb(55, 100, 210) : Color.FromArgb(194, 200, 210);
            if (hover) back = ControlPaint.Light(back, 0.08f);
            using (GraphicsPath path = Round(r, r.Height / 2))
            using (SolidBrush brush = new SolidBrush(back)) g.FillPath(brush, path);
            int size = r.Height - Px(6);
            int x = on ? r.Right - size - Px(3) : r.Left + Px(3);
            using (SolidBrush knob = new SolidBrush(Color.White))
                g.FillEllipse(knob, x, r.Top + Px(3), size, size);
        }

        void DrawSmallButton(Graphics g, Rectangle r, string text, bool hover, bool filled)
        {
            using (GraphicsPath path = Round(r, Px(7)))
            using (SolidBrush brush = new SolidBrush(filled || hover ? Color.FromArgb(237, 242, 252) : Color.FromArgb(247, 248, 250)))
                g.FillPath(brush, path);
            TextRenderer.DrawText(g, text, fSmall, r, Color.FromArgb(65, 91, 155),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool changed = false;
            bool v = rCoopCard.Contains(e.Location);
            if (v != hoverCoop) { hoverCoop = v; changed = true; }
            v = rAutoCard.Contains(e.Location);
            if (v != hoverAuto) { hoverAuto = v; changed = true; }
            v = rSelfCheck.Contains(e.Location);
            if (v != hoverCheck) { hoverCheck = v; changed = true; }
            v = rOpenBus.Contains(e.Location);
            if (v != hoverBus) { hoverBus = v; changed = true; }
            for (int i = 0; i < connectorButtons.Length; i++)
            {
                v = connectorButtons[i].Contains(e.Location);
                if (v != connectorHover[i]) { connectorHover[i] = v; changed = true; }
            }
            int agent = -1;
            for (int i = 0; i < agentToggles.Length; i++)
                if (agentToggles[i].Contains(e.Location)) { agent = i; break; }
            if (agent != hoverAgent) { hoverAgent = agent; changed = true; }
            Cursor = hoverCoop || hoverAuto || hoverCheck || hoverBus || agent >= 0 || Array.IndexOf(connectorHover, true) >= 0
                ? Cursors.Hand : Cursors.Default;
            if (changed) Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverCoop = hoverAuto = hoverCheck = hoverBus = false;
            for (int i = 0; i < connectorHover.Length; i++) connectorHover[i] = false;
            hoverAgent = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (rCoopCard.Contains(e.Location))
            {
                CoopEnabled = !CoopEnabled;
                if (CoopChanged != null) CoopChanged(CoopEnabled);
                Invalidate();
                return;
            }
            if (rAutoCard.Contains(e.Location))
            {
                AutoDeliver = !AutoDeliver;
                if (AutoDeliverChanged != null) AutoDeliverChanged(AutoDeliver);
                Invalidate();
                return;
            }
            if (Rect(190, 68, 92, 26).Contains(e.Location))
            {
                Close();
                if (ProjectCenterRequested != null) ProjectCenterRequested();
                return;
            }
            for (int i = 0; i < agentToggles.Length; i++)
                if (agentToggles[i].Contains(e.Location))
                {
                    bool on = !agents[i].Cfg.autoDeliver;
                    if (AgentAutoDeliverChanged != null) AgentAutoDeliverChanged(agents[i], on);
                    Invalidate();
                    return;
                }
            for (int i = 0; i < connectorButtons.Length; i++)
                if (connectorButtons[i].Contains(e.Location))
                {
                    string id = connectorIds[i];
                    Close();
                    if (InstallRequested != null) InstallRequested(id);
                    return;
                }
            if (rSelfCheck.Contains(e.Location))
            {
                Close();
                if (SelfCheckRequested != null) SelfCheckRequested();
                return;
            }
            if (rOpenBus.Contains(e.Location))
            {
                Close();
                if (OpenBusRequested != null) OpenBusRequested();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                fTitle.Dispose(); fText.Dispose(); fStrong.Dispose(); fSmall.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------- 设置弹层
    // 不使用系统菜单排版：所有尺寸只按 S 缩放一次，避免高 DPI 下字体与行高再次放大
    class SettingsPopup : Form
    {
        readonly float S;
        readonly string configName;
        readonly Font fTitle, fText, fStrong, fSmall;
        readonly Font fAutoTitle;
        readonly bool ownAutoTitle;
        readonly Rectangle rAuto, rToggle, rAdd, rConfig, rComment, rTitle, rSubtitle, rExit;
        bool hoverAuto, hoverAdd, hoverConfig, hoverExit;

        public bool AutoStart { get; private set; }
        public event EventHandler AutoStartChanged;
        public event EventHandler AddAgentRequested;
        public event EventHandler ExitRequested;

        public SettingsPopup(bool autoStart, string configFileName, float scale)
        {
            S = scale > 0 ? scale : 1f;
            AutoStart = autoStart;
            configName = string.IsNullOrEmpty(configFileName) ? "agents.json" : configFileName;

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            ShowIcon = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.White;

            // 字号统一用像素单位：S 已经包含 DPI 缩放，若再用点单位会被系统再放大一次，
            // 在 125%/150%/175% 缩放下文字会跑出矩形，导致标题、注释被裁切或出现省略号
            fTitle = new Font("Microsoft YaHei UI", 10.5f * 96f / 72f * S, FontStyle.Bold, GraphicsUnit.Pixel);
            fText = new Font("Microsoft YaHei UI", 9f * 96f / 72f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            fStrong = new Font("Microsoft YaHei UI", 9f * 96f / 72f * S, FontStyle.Bold, GraphicsUnit.Pixel);
            fSmall = new Font("Microsoft YaHei UI", 8f * 96f / 72f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            // 标题按可用宽度自适应字号，避免高 DPI 或字体回退时出现截断
            fAutoTitle = FitFont("启动时自动拉起全部 Agent", fStrong, Px(182), out ownAutoTitle);

            // 行高按实际字体度量，雅黑在不同 DPI 下线高差异较大，写死高度会裁掉字形
            int hTitle = TextRenderer.MeasureText("启动", fAutoTitle).Height;
            int hSmall = TextRenderer.MeasureText("AgentHub", fSmall).Height;

            rAuto = new Rectangle(Px(14), Px(52), Px(260), Px(76));
            rToggle = new Rectangle(Px(218), Px(78), Px(42), Px(24));
            rAdd = new Rectangle(Px(14), Px(140), Px(260), Px(42));
            rTitle = new Rectangle(Px(28), Px(60), Px(182), hTitle);
            rSubtitle = new Rectangle(Px(28), rTitle.Bottom + Px(2), Px(182), hSmall);
            // 配置文件行 + 悬停注释：注释单独占一行，与退出项保持间距，避免互相遮挡
            rConfig = new Rectangle(Px(14), Px(196), Px(260), Px(34));
            rComment = new Rectangle(Px(28), rConfig.Bottom + Px(2), Px(232), hSmall + Px(2));
            int dividerY = rComment.Bottom + Px(8);
            rExit = new Rectangle(Px(14), dividerY + Px(6), Px(260), Px(36));
            ClientSize = new Size(Px(288), rExit.Bottom + Px(12));
            UpdateRegion();
        }

        // 在不溢出给定宽度的前提下返回可用字体；未缩放时直接复用基础字体
        static Font FitFont(string text, Font baseFont, int maxWidth, out bool owned)
        {
            owned = false;
            if (TextRenderer.MeasureText(text, baseFont).Width <= maxWidth) return baseFont;
            float size = baseFont.Size;
            Font cur = baseFont;
            while (size > 9f)
            {
                size -= 1f;
                Font next = new Font(baseFont.FontFamily, size, baseFont.Style, baseFont.Unit);
                if (!ReferenceEquals(cur, baseFont)) cur.Dispose();
                cur = next;
                if (TextRenderer.MeasureText(text, cur).Width <= maxWidth)
                {
                    owned = !ReferenceEquals(cur, baseFont);
                    return cur;
                }
            }
            owned = !ReferenceEquals(cur, baseFont);
            return cur;
        }

        int Px(int value) { return (int)Math.Round(value * S); }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW：让无边框弹层与宿主窗口分离
                return cp;
            }
        }

        void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            using (GraphicsPath path = HubMenuRenderer.RoundRect(new Rectangle(0, 0, Width, Height), Px(12)))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            UpdateRegion();
        }

        public void ShowAt(Form owner, Point anchor)
        {
            Rectangle area = Screen.FromPoint(anchor).WorkingArea;
            int margin = Px(8);
            int x = Math.Max(area.Left + margin, Math.Min(anchor.X - Width, area.Right - Width - margin));
            int y = Math.Max(area.Top + margin, Math.Min(anchor.Y, area.Bottom - Height - margin));
            Location = new Point(x, y);
            Show(owner);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);

            // 标题区
            Rectangle titleIcon = new Rectangle(Px(16), Px(13), Px(28), Px(28));
            using (GraphicsPath path = HubMenuRenderer.RoundRect(titleIcon, Px(8)))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(238, 242, 255)))
                g.FillPath(brush, path);
            UiIcons.Gear(g, titleIcon, Color.FromArgb(59, 110, 245), S);
            DrawText(g, "设置", fTitle,
                new Rectangle(Px(54), Px(12), Px(150), Math.Max(Px(30), TextRenderer.MeasureText("设置", fTitle).Height)),
                Color.FromArgb(31, 35, 41), true);

            // 自动启动卡片：整行可点击，右侧开关只负责清晰表达当前状态
            using (GraphicsPath path = HubMenuRenderer.RoundRect(rAuto, Px(10)))
            using (SolidBrush brush = new SolidBrush(hoverAuto ? Color.FromArgb(241, 245, 255) : Color.FromArgb(247, 248, 250)))
                g.FillPath(brush, path);
            DrawText(g, "启动时自动拉起全部 Agent", fAutoTitle,
                rTitle, Color.FromArgb(43, 51, 65), true);
            DrawText(g, "下次打开 AgentHub 时生效", fSmall,
                rSubtitle, Color.FromArgb(126, 136, 151), true);
            DrawToggle(g);

            // 主操作项
            if (hoverAdd)
                using (GraphicsPath path = HubMenuRenderer.RoundRect(rAdd, Px(8)))
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(238, 242, 255)))
                    g.FillPath(brush, path);
            Rectangle addIcon = new Rectangle(Px(24), Px(150), Px(22), Px(22));
            UiIcons.Plus(g, addIcon, Color.FromArgb(59, 110, 245), S);
            DrawText(g, "添加 Agent", fText, new Rectangle(Px(56), Px(140), Px(170), Px(42)),
                Color.FromArgb(43, 51, 65), true);
            DrawChevron(g, rAdd.Right - Px(24), rAdd.Y + rAdd.Height / 2, Color.FromArgb(151, 160, 174));

            // 配置文件只保留一行键值信息，说明性注释改为悬停时才出现，减少视觉噪音
            // 悬停时高亮卡片把注释一起包住，注释占独立行，不会与下方退出项重叠
            if (hoverConfig)
                using (GraphicsPath path = HubMenuRenderer.RoundRect(
                    new Rectangle(Px(14), rConfig.Top - Px(4), Px(260), rComment.Bottom - rConfig.Top + Px(10)), Px(8)))
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(247, 248, 250)))
                    g.FillPath(brush, path);
            DrawText(g, "配置文件", fText,
                new Rectangle(Px(28), rConfig.Top, Px(90), rConfig.Height),
                Color.FromArgb(78, 89, 105), true);
            DrawText(g, configName, fSmall,
                new Rectangle(Px(118), rConfig.Top, Px(136), rConfig.Height),
                Color.FromArgb(126, 136, 151), false, true);
            if (hoverConfig)
                DrawText(g, "AgentHub · 本机多 Agent 工作台", fSmall,
                    rComment, Color.FromArgb(151, 160, 174), true, true);

            int dividerY = rComment.Bottom + Px(8);
            using (Pen pen = new Pen(Color.FromArgb(237, 239, 243)))
                g.DrawLine(pen, Px(18), dividerY, Px(270), dividerY);

            // 退出作为独立的次要危险操作置底，不与常用功能混排
            if (hoverExit)
                using (GraphicsPath path = HubMenuRenderer.RoundRect(rExit, Px(8)))
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(255, 241, 240)))
                    g.FillPath(brush, path);
            Color exitColor = Color.FromArgb(202, 74, 78);
            DrawExit(g, rExit, exitColor);
            DrawText(g, "退出 AgentHub", fText, new Rectangle(Px(56), rExit.Top, Px(180), rExit.Height), exitColor, true);

            using (GraphicsPath border = HubMenuRenderer.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), Px(12)))
            using (Pen pen = new Pen(Color.FromArgb(222, 226, 233)))
                g.DrawPath(pen, border);
        }

        void DrawText(Graphics g, string text, Font font, Rectangle rect, Color color, bool left, bool ellipsis = false)
        {
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            flags |= left ? TextFormatFlags.Left : TextFormatFlags.Right;
            if (ellipsis) flags |= TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, text, font, rect, color, flags);
        }

        void DrawToggle(Graphics g)
        {
            Color track = AutoStart ? Color.FromArgb(59, 110, 245) : Color.FromArgb(190, 197, 208);
            using (GraphicsPath path = HubMenuRenderer.RoundRect(rToggle, rToggle.Height / 2))
            using (SolidBrush brush = new SolidBrush(track))
                g.FillPath(brush, path);
            int knob = rToggle.Height - Px(6);
            int x = AutoStart ? rToggle.Right - knob - Px(3) : rToggle.Left + Px(3);
            using (SolidBrush brush = new SolidBrush(Color.White))
                g.FillEllipse(brush, x, rToggle.Top + Px(3), knob, knob);
        }

        void DrawChevron(Graphics g, int x, int y, Color color)
        {
            using (Pen pen = new Pen(color, Math.Max(1.2f, 1.35f * S)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, x - Px(3), y - Px(4), x + Px(1), y);
                g.DrawLine(pen, x + Px(1), y, x - Px(3), y + Px(4));
            }
        }

        void DrawExit(Graphics g, Rectangle row, Color color)
        {
            int x = row.Left + Px(20);
            int y = row.Top + row.Height / 2;
            using (Pen pen = new Pen(color, Math.Max(1.2f, 1.35f * S)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, x - Px(5), y - Px(7), x - Px(5), y + Px(7));
                g.DrawLine(pen, x - Px(5), y - Px(7), x + Px(1), y - Px(7));
                g.DrawLine(pen, x - Px(5), y + Px(7), x + Px(1), y + Px(7));
                g.DrawLine(pen, x - Px(1), y, x + Px(8), y);
                g.DrawLine(pen, x + Px(4), y - Px(4), x + Px(8), y);
                g.DrawLine(pen, x + Px(8), y, x + Px(4), y + Px(4));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool a = rAuto.Contains(e.Location);
            bool b = rAdd.Contains(e.Location);
            bool cfg = rConfig.Contains(e.Location);
            bool c = rExit.Contains(e.Location);
            if (a != hoverAuto || b != hoverAdd || cfg != hoverConfig || c != hoverExit)
            {
                hoverAuto = a;
                hoverAdd = b;
                hoverConfig = cfg;
                hoverExit = c;
                Invalidate();
            }
            // 配置文件行只承载说明文案，不可点击，因此不切换手型光标
            Cursor = a || b || c ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverAuto = hoverAdd = hoverConfig = hoverExit = false;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (rAuto.Contains(e.Location))
            {
                AutoStart = !AutoStart;
                Invalidate();
                if (AutoStartChanged != null) AutoStartChanged(this, EventArgs.Empty);
            }
            else if (rAdd.Contains(e.Location))
            {
                Close();
                if (AddAgentRequested != null) AddAgentRequested(this, EventArgs.Empty);
            }
            else if (rExit.Contains(e.Location))
            {
                Close();
                if (ExitRequested != null) ExitRequested(this, EventArgs.Empty);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (Visible) Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                fTitle.Dispose();
                fText.Dispose();
                fStrong.Dispose();
                fSmall.Dispose();
                if (ownAutoTitle) fAutoTitle.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------- 输入框
    class TextPrompt : Form
    {
        TextBox tb;
        public string Value { get { return tb.Text; } }

        public TextPrompt(string title, string value, float s)
        {
            Text = title;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size((int)(380 * s), (int)(150 * s));
            BackColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 9.5f);

            tb = new TextBox();
            tb.Text = value;
            tb.SetBounds((int)(18 * s), (int)(20 * s), (int)(344 * s), (int)(30 * s));
            tb.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(tb);

            int bh = (int)(32 * s), bw = (int)(88 * s), bm = (int)(16 * s);
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(ClientSize.Width - bm - bw, ClientSize.Height - bm - bh, bw, bh);
            cancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Controls.Add(cancel);

            Button ok = new Button();
            ok.Text = "确定";
            ok.DialogResult = DialogResult.OK;
            ok.SetBounds(cancel.Left - (int)(8 * s) - bw, ClientSize.Height - bm - bh, bw, bh);
            ok.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Controls.Add(ok);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            tb.Focus();
            tb.SelectAll();
        }
    }

    // ---------------------------------------------------------------- 添加对话框
    class AddAgentDialog : Form
    {
        class Row
        {
            public string Name = "";
            public string Exe = "";
            public int Kind;            // 0=已添加 1=运行中 2=已安装 3=手动指定
            public bool Checked;
            public bool Agent;
        }

        ListBox lb;
        TextBox q;
        CheckBox onlyAgent;
        Label hint, empty;
        ToolTip tip;
        List<Row> all = new List<Row>();
        public List<AgentCfg> Result = new List<AgentCfg>();
        float s;
        Font fName, fPath, fChip;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        // 只把这类程序当成 Agent 候选：常见 AI 客户端 / 编程助手 / 本地推理前端
        static readonly string[] AgentKeys = new string[] {
            "doubao", "豆包", "trae", "workbuddy", "work buddy", "chatgpt", "openai", "gpt",
            "claude", "anthropic", "cursor", "windsurf", "codeium", "copilot", "gemini",
            "kimi", "moonshot", "qwen", "tongyi", "通义", "coze", "扣子", "dify", "n8n",
            "chatbox", "lmstudio", "lm studio", "ollama", "anythingllm", "文心", "ernie",
            "deepseek", "深度求索", "mistral", "cherry", "poe", "perplexity", "hugging",
            "comate", "marscode", "灵码", "智谱", "chatglm", "元宝", "yuanbao", "秘塔",
            "metaso", "星火", "spark", "msty", "continue", "cline", "roo code", "aider",
            "openwebui", "lobehub", "lobe chat", "nextchat", "witsy", "flowith", "monica",
            "maxkb", "ragflow", "fastgpt", "langflow", "goose", "openclaw", "jan", "big-agi"
        };

        static bool LooksAgent(string name, string exe)
        {
            string t = (name == null ? "" : name);
            try { t += " " + Path.GetFileNameWithoutExtension(exe); }
            catch { }
            t = t.ToLowerInvariant();
            for (int i = 0; i < AgentKeys.Length; i++)
                if (t.IndexOf(AgentKeys[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        static Dictionary<string, Bitmap> iconCache = new Dictionary<string, Bitmap>();

        static Bitmap IconOf(string exe)
        {
            Bitmap b;
            if (iconCache.TryGetValue(exe, out b)) return b;
            b = null;
            try
            {
                using (Icon ic = Icon.ExtractAssociatedIcon(exe))
                    if (ic != null) b = ic.ToBitmap();
            }
            catch { }
            iconCache[exe] = b;
            return b;
        }

        int Px(int v) { return (int)Math.Round(v * s); }

        static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        Button Flat(string text, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = primary ? Color.FromArgb(59, 110, 245) : Color.FromArgb(214, 218, 226);
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(48, 96, 224) : Color.FromArgb(244, 246, 250);
            b.BackColor = primary ? Color.FromArgb(59, 110, 245) : Color.White;
            b.ForeColor = primary ? Color.White : Color.FromArgb(78, 89, 105);
            b.Font = new Font("Microsoft YaHei UI", 9.5f);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            return b;
        }

        public AddAgentDialog(List<AgentCfg> existing, float sc)
        {
            s = sc;
            AutoScaleMode = AutoScaleMode.None;
            Text = "AgentHub";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ShowIcon = false;
            BackColor = Color.White;
            ClientSize = new Size(Px(760), Px(516));
            Font = new Font("Microsoft YaHei UI", 9f);

            fName = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            fPath = new Font("Microsoft YaHei UI", 8f);
            fChip = new Font("Microsoft YaHei UI", 8.5f);

            Label title = new Label();
            title.Text = "添加 Agent";
            title.Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(31, 35, 41);
            title.SetBounds(Px(20), Px(14), Px(420), Px(34));
            Controls.Add(title);

            Label sub = new Label();
            sub.Text = "只记录安装路径，点标签时才启动；默认只列 AI / Agent 类应用。";
            sub.ForeColor = Color.FromArgb(112, 122, 138);
            sub.SetBounds(Px(22), Px(50), Px(716), Px(22));
            Controls.Add(sub);

            q = new TextBox();
            q.BorderStyle = BorderStyle.FixedSingle;
            q.Font = new Font("Microsoft YaHei UI", 9.5f);
            q.SetBounds(Px(20), Px(82), Px(320), Px(30));
            q.TextChanged += delegate { Reload(); };
            Controls.Add(q);

            onlyAgent = new CheckBox();
            onlyAgent.Text = "只显示 AI / Agent 应用";
            onlyAgent.Checked = true;
            onlyAgent.ForeColor = Color.FromArgb(78, 89, 105);
            onlyAgent.SetBounds(Px(354), Px(86), Px(240), Px(24));
            onlyAgent.CheckedChanged += delegate { Reload(); };
            Controls.Add(onlyAgent);

            lb = new ListBox();
            lb.BorderStyle = BorderStyle.FixedSingle;
            lb.DrawMode = DrawMode.OwnerDrawFixed;
            lb.ItemHeight = Px(46);
            lb.IntegralHeight = false;
            lb.SetBounds(Px(20), Px(118), Px(720), Px(332));
            lb.DrawItem += DrawRow;
            lb.MouseDown += OnListDown;
            lb.MouseMove += OnListMove;
            lb.KeyDown += delegate(object o, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Space) ToggleSelected();
            };
            lb.ContextMenuStrip = BuildRowMenu();
            Controls.Add(lb);

            empty = new Label();
            empty.Text = "没有匹配的应用";
            empty.TextAlign = ContentAlignment.MiddleCenter;
            empty.ForeColor = Color.FromArgb(160, 168, 180);
            empty.BackColor = Color.White;
            empty.Visible = false;
            empty.SetBounds(Px(22), Px(150), Px(716), Px(40));
            Controls.Add(empty);
            empty.BringToFront();

            hint = new Label();
            hint.ForeColor = Color.FromArgb(140, 148, 160);
            hint.Text = "正在扫描…";
            hint.SetBounds(Px(22), Px(466), Px(280), Px(24));
            Controls.Add(hint);

            Button dir = Flat("打开目录…", false);
            dir.SetBounds(Px(340), Px(462), Px(100), Px(34));
            dir.Click += delegate { PickFolder(); };
            Controls.Add(dir);

            Button browse = Flat("浏览 exe…", false);
            browse.SetBounds(Px(446), Px(462), Px(104), Px(34));
            browse.Click += delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Title = "选择要添加为 Agent 的程序";
                    d.Filter = "可执行文件 (*.exe)|*.exe";
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    PickManual(d.FileName);
                }
            };
            Controls.Add(browse);

            Button ok = Flat("加入", true);
            ok.DialogResult = DialogResult.OK;
            ok.SetBounds(Px(558), Px(462), Px(76), Px(34));
            Controls.Add(ok);

            Button cancel = Flat("取消", false);
            cancel.DialogResult = DialogResult.Cancel;
            cancel.SetBounds(Px(646), Px(462), Px(74), Px(34));
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;

            tip = new ToolTip();
            tip.InitialDelay = 300;
            tip.ReshowDelay = 100;

            for (int i = 0; i < existing.Count; i++)
            {
                Row r = new Row();
                r.Name = existing[i].name;
                r.Exe = existing[i].exe;
                r.Kind = 0;
                r.Agent = true;
                all.Add(r);
            }
            Reload();

            // 测试用：设置环境变量 AGENTHUB_SCANFOLDER 可跳过目录选择框，直接验证目录带出逻辑
            string tf = Environment.GetEnvironmentVariable("AGENTHUB_SCANFOLDER");
            if (tf != null && tf.Length > 0 && Directory.Exists(tf)) ScanFolder(tf);
        }

        // ------------------------------------------------ 列表
        void Reload()
        {
            if (lb == null) return;
            string kw = q.Text.Trim().ToLowerInvariant();
            int hidden = 0;
            List<Row> show = new List<Row>();
            for (int i = 0; i < all.Count; i++)
            {
                Row r = all[i];
                if (onlyAgent.Checked && r.Kind != 0 && r.Kind != 3 && r.Kind != 4 && !r.Agent) { hidden++; continue; }
                if (kw.Length > 0 && (r.Name + " " + r.Exe).ToLowerInvariant().IndexOf(kw) < 0) continue;
                show.Add(r);
            }
            show.Sort(delegate(Row a, Row b)
            {
                if (a.Kind != b.Kind) return a.Kind - b.Kind;
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            lb.BeginUpdate();
            lb.Items.Clear();
            for (int i = 0; i < show.Count; i++) lb.Items.Add(show[i]);
            lb.EndUpdate();
            string t = all.Count == 0 ? "正在扫描本机应用…" : ("共 " + all.Count + " 个 · 显示 " + show.Count + " 个");
            if (hidden > 0) t += "（过滤 " + hidden + " 个）";
            hint.Text = t;
            string full = "共 " + all.Count + " 个候选，当前显示 " + show.Count + " 个";
            if (hidden > 0) full += "；另有 " + hidden + " 个非 Agent 应用被过滤，取消勾选“只显示 AI / Agent 应用”即可看到";
            if (tip != null) tip.SetToolTip(hint, full);
            empty.Visible = show.Count == 0 && all.Count > 0;
        }

        void ToggleSelected()
        {
            int i = lb.SelectedIndex;
            if (i < 0 || i >= lb.Items.Count) return;
            Row r = (Row)lb.Items[i];
            if (r.Kind == 0) return;
            r.Checked = !r.Checked;
            lb.Invalidate();
        }

        Row SelectedRow()
        {
            int i = lb.SelectedIndex;
            if (i < 0 || i >= lb.Items.Count) return null;
            return (Row)lb.Items[i];
        }

        static void OpenFolder(string exe)
        {
            if (exe == null || exe.Length == 0) return;
            try
            {
                if (File.Exists(exe))
                {
                    ProcessStartInfo psi = new ProcessStartInfo("explorer.exe", "/select,\"" + exe + "\"");
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                }
                else
                {
                    string dir = Path.GetDirectoryName(exe);
                    if (dir != null && Directory.Exists(dir))
                    {
                        ProcessStartInfo psi2 = new ProcessStartInfo("explorer.exe", "\"" + dir + "\"");
                        psi2.UseShellExecute = true;
                        Process.Start(psi2);
                    }
                    else
                        MessageBox.Show("这个程序已经找不到：" + exe, "打开目录");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开目录失败：" + ex.Message, "打开目录");
            }
        }

        void Dlg(string text)
        {
            MessageBox.Show(this, text, "提示");
        }

        // 选一个目录，把它（含下一级子目录）里的 exe 全带出来，由用户自己勾
        void PickFolder()
        {
            Row sel = SelectedRow();
            string start = "";
            if (sel != null) { try { start = Path.GetDirectoryName(sel.Exe); } catch { } }
            string picked = VistaFolder(start);
            if (picked.Length == 0) return;
            ScanFolder(picked);
        }

        // 现代文件夹选择框（IFileDialog + FOS_PICKFOLDERS），失败时退回老式目录树
        string VistaFolder(string start)
        {
            try
            {
                IFileOpenDialog d = (IFileOpenDialog)new FileOpenDialogRCW();
                uint fos;
                d.GetOptions(out fos);
                d.SetOptions(fos | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM);
                d.SetTitle("选择安装目录");
                d.SetOkButtonLabel("用这个目录");
                if (start.Length > 0 && Directory.Exists(start))
                {
                    Guid g = typeof(IShellItem).GUID;
                    IShellItem si = null;
                    if (SHCreateItemFromParsingName(start, IntPtr.Zero, ref g, out si) == 0 && si != null)
                        d.SetFolder(si);
                }
                if (d.Show(Handle) != 0) return "";
                IShellItem res = null;
                d.GetResult(out res);
                string p = null;
                res.GetDisplayName(0x80058000, out p);
                return p == null ? "" : p;
            }
            catch
            {
                try
                {
                    using (FolderBrowserDialog fd = new FolderBrowserDialog())
                    {
                        fd.Description = "选一个安装目录，进到里面自己挑程序";
                        fd.ShowNewFolderButton = false;
                        if (start.Length > 0 && Directory.Exists(start)) fd.SelectedPath = start;
                        if (fd.ShowDialog(this) != DialogResult.OK) return "";
                        return fd.SelectedPath;
                    }
                }
                catch { return ""; }
            }
        }

        const uint FOS_PICKFOLDERS = 0x20;
        const uint FOS_FORCEFILESYSTEM = 0x40;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialogRCW { }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attrs);
            void Compare(IShellItem other, uint hint, out int order);
        }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(int c, IntPtr types);
            void SetFileTypeIndex(int i);
            void GetFileTypeIndex(out int i);
            void Advise(IntPtr events, out int cookie);
            void Unadvise(int cookie);
            void SetOptions(uint fos);
            void GetOptions(out uint fos);
            void SetDefaultFolder(IShellItem si);
            void SetFolder(IShellItem si);
            void GetFolder(out IShellItem si);
            void GetCurrentSelection(out IShellItem si);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem si);
            void AddPlace(IShellItem si, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string ext);
            void Close();
            void SetClientGuid(ref Guid g);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IntPtr results);
            void GetSelectedItems(out IntPtr items);
        }

        void ScanFolder(string dir)
        {
            List<string> exes = new List<string>();
            try
            {
                exes.AddRange(Directory.GetFiles(dir, "*.exe"));
                string[] subs = Directory.GetDirectories(dir);
                for (int i = 0; i < subs.Length && i < 24; i++)
                {
                    try { exes.AddRange(Directory.GetFiles(subs[i], "*.exe")); }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Dlg("读不了这个目录：" + ex.Message);
                return;
            }

            // 先按体积排序（主程序通常最大），再剔掉卸载/更新/崩溃上报这类干扰项
            List<KeyValuePair<long, string>> sized = new List<KeyValuePair<long, string>>();
            for (int i = 0; i < exes.Count; i++)
            {
                string name = Path.GetFileNameWithoutExtension(exes[i]).ToLowerInvariant();
                if (Junk(name)) continue;
                long len = 0;
                try { len = new FileInfo(exes[i]).Length; }
                catch { }
                sized.Add(new KeyValuePair<long, string>(len, exes[i]));
            }
            sized.Sort(delegate(KeyValuePair<long, string> a, KeyValuePair<long, string> b)
            {
                return b.Key.CompareTo(a.Key);
            });
            if (sized.Count > 40) sized.RemoveRange(40, sized.Count - 40);

            List<Row> fresh = new List<Row>();
            for (int i = 0; i < sized.Count; i++)
            {
                string exe = sized[i].Value;
                Row hit = null;
                for (int k = 0; k < all.Count; k++)
                    if (string.Equals(all[k].Exe, exe, StringComparison.OrdinalIgnoreCase)) { hit = all[k]; break; }
                if (hit != null)
                {
                    if (hit.Kind == 2) hit.Kind = 4;
                    if (hit.Kind != 0) hit.Checked = true;
                    if (!fresh.Contains(hit)) fresh.Add(hit);
                    continue;
                }
                Row r = new Row();
                r.Exe = exe;
                r.Name = Discovery.Desc(exe);
                if (r.Name == null || r.Name.Trim().Length == 0) r.Name = Path.GetFileNameWithoutExtension(exe);
                r.Kind = 4;
                r.Agent = true;
                all.Add(r);
                fresh.Add(r);
            }
            Reload();
            if (fresh.Count == 0) { Dlg("这个目录里没找到可用的 exe 文件。"); return; }
            for (int i = 0; i < lb.Items.Count; i++)
                if (lb.Items[i] == fresh[0]) { lb.SelectedIndex = i; break; }
            hint.Text = "已从所选目录带出 " + fresh.Count + " 个程序，勾选后点“加入”";
            if (tip != null) tip.SetToolTip(hint, "目录：" + dir + "（含下一级子目录），可用程序 " + fresh.Count + " 个");
        }

        static bool Junk(string nameLower)
        {
            string[] bad = new string[] {
                "unins", "uninstall", "crash", "updat", "setup", "install", "elevate",
                "proxy", "service", "servic", "report", "helper", "squirrel", "dllhost",
                "node_modules", "vc_redist", "vcredist", "dotnet", "chrome_crashpad"
            };
            for (int i = 0; i < bad.Length; i++)
                if (nameLower.IndexOf(bad[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        ContextMenuStrip BuildRowMenu()
        {
            ContextMenuStrip cm = new ContextMenuStrip();
            cm.Font = new Font("Microsoft YaHei UI", 9.5f);
            ToolStripMenuItem open = new ToolStripMenuItem("打开所在目录");
            open.Click += delegate
            {
                Row r = SelectedRow();
                if (r != null) OpenFolder(r.Exe);
            };
            cm.Items.Add(open);
            ToolStripMenuItem copy = new ToolStripMenuItem("复制完整路径");
            copy.Click += delegate
            {
                Row r = SelectedRow();
                if (r == null) return;
                try { Clipboard.SetText(r.Exe); } catch { }
            };
            cm.Items.Add(copy);
            return cm;
        }

        // 悬停时把被截断的完整路径显示出来
        void OnListMove(object sender, MouseEventArgs e)
        {
            int i = lb.IndexFromPoint(e.Location);
            string t = "";
            if (i >= 0 && i < lb.Items.Count) t = ((Row)lb.Items[i]).Exe;
            string cur = lb.Tag as string;
            if (cur != t)
            {
                lb.Tag = t;
                tip.SetToolTip(lb, t);
            }
        }

        void OnListDown(object sender, MouseEventArgs e)
        {
            int i = lb.IndexFromPoint(e.Location);
            if (i < 0) return;
            if (e.Button == MouseButtons.Right) { lb.SelectedIndex = i; return; }
            Row r = (Row)lb.Items[i];
            if (r.Kind == 0) return;
            r.Checked = !r.Checked;
            lb.Invalidate();
        }

        void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= lb.Items.Count) return;
            Row r = (Row)lb.Items[e.Index];
            Graphics g = e.Graphics;
            Rectangle b = e.Bounds;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = e.Index == lb.SelectedIndex ? Color.FromArgb(240, 244, 253)
                      : (e.Index % 2 == 1 ? Color.FromArgb(250, 251, 253) : Color.White);
            using (SolidBrush br = new SolidBrush(bg)) g.FillRectangle(br, b);

            int cs = Px(16);
            Rectangle cb = new Rectangle(b.X + Px(16), b.Y + (b.Height - cs) / 2, cs, cs);
            bool chk = r.Kind == 0 || r.Checked;
            using (GraphicsPath p = RoundRect(cb, Px(4)))
            {
                if (chk)
                {
                    using (SolidBrush br = new SolidBrush(r.Kind == 0 ? Color.FromArgb(203, 208, 216) : Color.FromArgb(59, 110, 245)))
                        g.FillPath(br, p);
                }
                else
                {
                    using (Pen pen = new Pen(Color.FromArgb(198, 204, 214))) g.DrawPath(pen, p);
                }
            }
            if (chk)
            {
                using (Pen pen = new Pen(Color.White, Math.Max(1f, 1.7f * s)))
                {
                    g.DrawLine(pen, cb.X + Px(4), cb.Y + Px(8), cb.X + Px(7), cb.Y + Px(11));
                    g.DrawLine(pen, cb.X + Px(7), cb.Y + Px(11), cb.X + Px(12), cb.Y + Px(5));
                }
            }

            int ix = cb.Right + Px(12);
            int isz = Px(22);
            Bitmap ic = IconOf(r.Exe);
            if (ic != null)
                g.DrawImage(ic, new Rectangle(ix, b.Y + (b.Height - isz) / 2, isz, isz));
            int tx = ix + isz + Px(12);
            int tw = b.Right - Px(112) - tx;
            if (tw < Px(120)) tw = Px(120);
            TextRenderer.DrawText(g, r.Name, fName, new Rectangle(tx, b.Y + Px(5), tw, Px(23)),
                r.Kind == 0 ? Color.FromArgb(150, 158, 170) : Color.FromArgb(31, 35, 41),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, r.Exe, fPath, new Rectangle(tx, b.Y + Px(26), tw, Px(18)),
                Color.FromArgb(140, 148, 160),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix);

            string tag = r.Kind == 0 ? "已添加" : r.Kind == 1 ? "运行中" : r.Kind == 3 ? "手动添加" : r.Kind == 4 ? "所选目录" : "已安装";
            Color tagColor = r.Kind == 0 ? Color.FromArgb(160, 168, 180)
                            : r.Kind == 1 ? Color.FromArgb(43, 164, 113)
                            : r.Kind == 3 ? Color.FromArgb(59, 110, 245)
                            : r.Kind == 4 ? Color.FromArgb(20, 146, 146)
                            : Color.FromArgb(120, 130, 146);
            TextRenderer.DrawText(g, tag, fChip, new Rectangle(b.Right - Px(16) - Px(88), b.Y, Px(88), b.Height), tagColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            using (Pen pen = new Pen(Color.FromArgb(241, 243, 246)))
                g.DrawLine(pen, b.X + Px(16), b.Bottom - 1, b.Right - Px(16), b.Bottom - 1);
        }

        void PickManual(string exe)
        {
            Row found = null;
            for (int i = 0; i < all.Count; i++)
                if (string.Equals(all[i].Exe, exe, StringComparison.OrdinalIgnoreCase)) { found = all[i]; break; }
            if (found != null)
            {
                if (found.Kind != 0) { found.Kind = 3; found.Checked = true; }
            }
            else
            {
                Row r = new Row();
                r.Exe = exe;
                r.Name = Discovery.Desc(exe);
                if (r.Name == null || r.Name.Trim().Length == 0) r.Name = Path.GetFileNameWithoutExtension(exe);
                r.Kind = 3;
                r.Checked = true;
                r.Agent = true;
                all.Add(r);
                found = r;
            }
            Reload();
            onlyAgent.Checked = onlyAgent.Checked;  // 手动指定的行不受过滤影响
            for (int i = 0; i < lb.Items.Count; i++)
                if (lb.Items[i] == found) { lb.SelectedIndex = i; break; }
        }

        void AddCand(Candidate c, int kind)
        {
            if (c == null || c.Exe == null || c.Exe.Length == 0) return;
            for (int i = 0; i < all.Count; i++)
                if (string.Equals(all[i].Exe, c.Exe, StringComparison.OrdinalIgnoreCase)) return;
            Row r = new Row();
            r.Exe = c.Exe;
            r.Name = c.Name;
            if (r.Name == null || r.Name.Trim().Length == 0) r.Name = Path.GetFileNameWithoutExtension(c.Exe);
            r.Kind = kind;
            r.Agent = LooksAgent(r.Name, c.Exe);
            all.Add(r);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            SendMessage(q.Handle, 0x1501, (IntPtr)1, "搜索名称或路径…");
            ThreadPool.QueueUserWorkItem(delegate(object o)
            {
                List<Candidate> run = Discovery.Running();
                List<Candidate> inst = Discovery.Installed();
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        for (int i = 0; i < run.Count; i++) AddCand(run[i], 1);
                        for (int i = 0; i < inst.Count; i++) AddCand(inst[i], 2);
                        Reload();
                    });
                }
                catch { }
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.OK)
            {
                Result.Clear();
                for (int i = 0; i < all.Count; i++)
                {
                    Row r = all[i];
                    if (r.Kind == 0 || !r.Checked) continue;
                    AgentCfg a = new AgentCfg();
                    a.name = r.Name;
                    a.exe = r.Exe;
                    Result.Add(a);
                }
                if (Result.Count == 0)
                {
                    MessageBox.Show(this, "还没有勾选任何应用。", "提示");
                    e.Cancel = true;
                    return;
                }
            }
            base.OnFormClosing(e);
        }
    }

    // ---------------------------------------------------------------- 主窗体
    class MainForm : Form
    {
        float S = 1f;
        TabBar bar;
        Panel content;
        System.Windows.Forms.Timer tick;
        ContextMenuStrip winPicker;   // 「选择窗口」弹层，持有引用避免被 GC
        AppConfig cfg;
        List<AgentRuntime> rt = new List<AgentRuntime>();
        AgentRuntime active;
        string cfgPath;
        DateTime lastBusScan = DateTime.MinValue;
        DateTime lastAutoBind = DateTime.MinValue;
        DateTime lastAliveScan = DateTime.MinValue;
        WorkflowEngine workflowEngine;
        readonly List<WorkflowLoadIssue> workflowIssues = new List<WorkflowLoadIssue>();

        int Px(int v) { return (int)Math.Round(v * S); }

        public MainForm()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) { S = g.DpiX / 96f; }
            if (S < 1f) S = 1f;

            cfgPath = ResolveCfgPath();
            cfg = LoadCfg();
            Bus.Init(Path.GetDirectoryName(cfgPath));
            Bus.WriteAgentRegistry(cfg.agents);
            Bus.WriteProjectCatalog(cfg.projects);
            if (cfg.agents.Count == 0)
            {
                cfg.agents = Discovery.Seed();
                // 一个都没扫到也不能给个空窗口：给三条出厂条目（只有进程名），点了再选程序
                if (cfg.agents.Count == 0) cfg.agents = Discovery.Defaults();
                else Discovery.AddRunningMissing(cfg.agents);
                SaveCfg();
                Bus.WriteAgentRegistry(cfg.agents);
            }

            Text = "AgentHub · 多 Agent 工作台";
            Font = new Font("Microsoft YaHei UI", 9.5f * S);
            BackColor = Color.White;
            KeyPreview = true;
            MinimumSize = new Size(Px(860), Px(560));

            if (cfg.win.has && cfg.win.w > Px(400))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = new Rectangle(cfg.win.x, cfg.win.y, cfg.win.w, cfg.win.h);
            }
            else
            {
                StartPosition = FormStartPosition.CenterScreen;
                Size = new Size(Px(1240), Px(840));
            }

            content = new Panel();
            content.BackColor = Color.White;
            content.Paint += OnContentPaint;
            Controls.Add(content);

            bar = new TabBar();
            bar.UpdateScale(S);
            bar.TabClick += OnTabClick;
            bar.TabRight += OnTabRight;
            bar.GearClick += OnGearClick;
            bar.CoopClick += OnCoopClick;
            Controls.Add(bar);

            LayoutChrome();
            ClientSizeChanged += delegate { LayoutChrome(); };

            BuildRuntime();
            RestoreActive();

            tick = new System.Windows.Forms.Timer();
            tick.Interval = 120;
            tick.Tick += OnTick;
            tick.Start();

            Resize += OnHostResize;
            Activated += delegate
            {
                if (active != null && !active.Detached) Sync(active);
            };
            StartWorkflowEngine();
        }

        void StartWorkflowEngine()
        {
            WorkflowEngineHost host = new WorkflowEngineHost();
            host.Projects = cfg.projects;
            host.DataDirectory = AppPaths.DataDir;
            host.Log = PasteLog;
            host.SendAiStep = CreateWorkflowMessage;
            host.FindMessage = FindWorkflowMessage;
            host.FindResult = FindWorkflowResult;
            host.SetMessageState = SetWorkflowMessageState;
            host.CancelMessage = CancelWorkflowMessage;
            host.RequeueMessage = RequeueWorkflowMessage;
            workflowEngine = new WorkflowEngine(host);
            workflowIssues.AddRange(workflowEngine.Reload());
            workflowEngine.Start();
        }

        string CreateWorkflowMessage(WorkflowStep step, WorkflowRun run, string prompt)
        {
            string client = ProjectManager.NormalizeClient(step.ai.client);
            string agentId = Bus.IdOf(client);
            if (agentId.Length == 0) throw new Exception("无法识别 AI 客户端：" + step.ai.client);
            MessageContext context = new MessageContext();
            context.projectId = run.Step(step.id).projectId;
            context.workflowId = run.workflowId;
            context.runId = run.id;
            context.stepId = step.id;
            context.correlationId = run.id + ":" + step.id;
            string err = "";
            BusMsg m = Bus.Send("workflow", agentId, "task", step.name, prompt,
                new List<string>(), "", context, true, out err);
            if (m == null) throw new Exception(err);
            return m.id;
        }

        BusMessageSnapshot FindWorkflowMessage(string messageId, string agentId)
        {
            // messageId 全局唯一，优先按 ID 精确查找，避免把项目 ID 误当成 Agent bus ID。
            BusMsg m = Bus.FindMessageById(messageId);
            if (m == null)
            {
                string id = Bus.IdOf(agentId);
                if (id.Length == 0) return null;
                List<BusMsg> messages = Bus.Read(id, false);
                for (int i = 0; i < messages.Count; i++)
                    if (messages[i].id == messageId) { m = messages[i]; break; }
            }
            if (m == null) return null;
            BusMessageSnapshot s = new BusMessageSnapshot();
            s.Id = m.id; s.State = m.state; s.DeliveryState = m.delivery_state;
            s.DeliveryError = m.delivery_error; s.ProjectId = m.project_id;
            s.RunId = m.run_id; s.StepId = m.step_id; s.ResultBody = m.body;
            s.DeliveredAt = m.delivered_at ?? "";
            s.TaskUpdatedAt = m.task_updated_at ?? "";
            return s;
        }

        // 查找某个 AI 步骤通过 reply_to 产生的结果消息。只接受 run/step 完全匹配的结果，
        // 不能仅凭同一项目或同一 Agent 就把正文当作当前步骤结果。
        BusMessageSnapshot FindWorkflowResult(string runId, string stepId, string replyTo)
        {
            List<BusMsg> results = Bus.FindWorkflowReplies(runId, stepId, replyTo);
            if (results.Count == 0) return null;
            BusMsg m = results[results.Count - 1];
            BusMessageSnapshot s = new BusMessageSnapshot();
            s.Id = m.id; s.State = m.state; s.DeliveryState = m.delivery_state;
            s.ProjectId = m.project_id; s.RunId = m.run_id; s.StepId = m.step_id;
            s.ResultBody = m.body; s.DeliveredAt = m.delivered_at ?? "";
            return s;
        }

        bool SetWorkflowMessageState(string messageId, string state)
        {
            try
            {
                BusMsg m = Bus.FindMessageById(messageId);
                return m != null && Bus.Mark(m, state);
            }
            catch (Exception ex)
            {
                PasteLog("set workflow message state failed: " + ex.Message);
                return false;
            }
        }

        string CancelWorkflowMessage(string messageId)
        {
            string error;
            Bus.CancelUndelivered(messageId, out error);
            return error;
        }

        bool RequeueWorkflowMessage(string messageId)
        {
            try
            {
                BusMsg m = Bus.FindMessageById(messageId);
                if (m == null || m.delivery_state == "submitted") return false;
                bool saved = Bus.UpdateDelivery(m, "pending", "用户在流程中心继续等待，重新检查路由", false);
                if (saved) seenIds.Remove(messageId);
                return saved;
            }
            catch (Exception ex)
            {
                PasteLog("requeue workflow message failed: " + ex.Message);
                return false;
            }
        }

        string CheckProjectDeletion(string projectId)
        {
            try
            {
                if (workflowEngine != null)
                {
                    List<WorkflowDefinition> definitions = workflowEngine.Definitions();
                    for (int i = 0; i < definitions.Count; i++)
                    {
                        WorkflowDefinition wf = definitions[i];
                        bool uses = wf.project_id == projectId;
                        for (int k = 0; k < wf.steps.Count; k++)
                            if (wf.steps[k].projectId == projectId) uses = true;
                        if (uses) return "流程「" + wf.name + "」仍引用该项目，请先修改或停用对应 YAML。";
                    }
                    List<WorkflowRun> runs = workflowEngine.RecentRuns(200);
                    for (int i = 0; i < runs.Count; i++)
                    {
                        WorkflowRun run = runs[i];
                        if (run.projectId != projectId) continue;
                        if (run.state == "running" || run.state == "queued" || run.state == "waiting_input" ||
                            run.state == "cancelling" || run.state == "interrupted" || run.state == "blocked")
                            return "Run " + run.id + " 尚未终结或需要人工处理，请先取消/完成后再删除项目。";
                    }
                }
                for (int i = 0; i < rt.Count; i++)
                {
                    string agentId = Bus.IdOfCfg(rt[i].Cfg);
                    if (agentId.Length == 0) continue;
                    List<BusMsg> messages = Bus.Read(agentId, false);
                    for (int k = 0; k < messages.Count; k++)
                    {
                        BusMsg m = messages[k];
                        if (m.project_id != projectId) continue;
                        // 已回车但尚未 done/failed 的任务同样依赖该项目，不能因 delivery_state=submitted 而放行删除。
                        if (DeliveryQueuePolicy.IsOpen(m.state) || m.delivery_state == "blocked" || m.delivery_state == "pending")
                            return "消息 " + m.id + " 仍未完成或未投递，请先处理、取消或改派后再删除项目。";
                    }
                }
                return "";
            }
            catch (Exception ex) { return "删除前检查失败，已阻止删除：" + ex.Message; }
        }

        void LayoutChrome()
        {
            int barH = Px(50);
            if (bar == null || content == null) return;
            bar.SetBounds(0, 0, ClientSize.Width, barH);
            content.SetBounds(0, barH, ClientSize.Width, Math.Max(0, ClientSize.Height - barH));
        }

        // ------------------------------------------------ 配置读写
        string ResolveCfgPath()
        {
            // 与 MCP 的可写目录回退规则保持一致；AGENTHUB_BUS 只覆盖消息目录，不强行改配置位置
            return Path.Combine(AppPaths.DataDir, "agents.json");
        }

        AppConfig LoadCfg()
        {
            try
            {
                if (File.Exists(cfgPath))
                {
                    string txt = File.ReadAllText(cfgPath, Encoding.UTF8);
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    AppConfig c = js.Deserialize<AppConfig>(txt);
                    if (c != null)
                    {
                        if (c.agents == null) c.agents = new List<AgentCfg>();
                        if (c.win == null) c.win = new WinState();
                        if (c.ownedProcesses == null) c.ownedProcesses = new List<OwnedProcessCfg>();
                        if (c.projects == null) c.projects = new List<ProjectCfg>();
                        if (c.windowBindings == null) c.windowBindings = new List<WindowBindingCfg>();
                        foreach (ProjectCfg p in c.projects)
                        {
                            if (p == null) continue;
                            if (p.name == null) p.name = "";
                            if (p.rootPath == null) p.rootPath = "";
                            if (p.id == null) p.id = "";
                        }
                        foreach (WindowBindingCfg b in c.windowBindings)
                        {
                            if (b == null) continue;
                            if (b.agentConfigId == null) b.agentConfigId = "";
                            if (b.clientType == null) b.clientType = "";
                            if (b.processPath == null) b.processPath = "";
                            if (b.windowTitle == null) b.windowTitle = "";
                            if (b.projectId == null) b.projectId = "";
                        }

                        // JavaScriptSerializer 无法区分“旧配置没有 autoDeliver 字段”和“显式 false”，
                        // 所以单独读原始 JSON 的属性存在性，只给旧条目补 true，尊重用户已经做出的关闭选择。
                        HashSet<int> legacyAuto = new HashSet<int>();
                        try
                        {
                            Dictionary<string, object> root = js.DeserializeObject(txt) as Dictionary<string, object>;
                            object agentsObj;
                            object[] rawAgents = root != null && root.TryGetValue("agents", out agentsObj)
                                ? agentsObj as object[] : null;
                            if (rawAgents != null)
                            {
                                for (int i = 0; i < rawAgents.Length && i < c.agents.Count; i++)
                                {
                                    Dictionary<string, object> raw = rawAgents[i] as Dictionary<string, object>;
                                    if (raw != null && !raw.ContainsKey("autoDeliver")) legacyAuto.Add(i);
                                }
                            }
                        }
                        catch { }

                        bool changed = false;
                        for (int i = 0; i < c.agents.Count; i++)
                        {
                            AgentCfg a = c.agents[i];
                            if (a.cls == null) a.cls = "";
                            if (a.titleLike == null) a.titleLike = "";
                            if (a.args == null) a.args = "";
                            if (a.name == null) a.name = "";
                            if (a.procName == null) a.procName = "";
                            if (a.exe == null) a.exe = "";
                            if (a.busId == null) a.busId = "";
                            if (a.busId.Length == 0)
                            {
                                a.busId = Bus.IdOfCfg(a);
                                changed = true;
                            }
                            if (legacyAuto.Contains(i)) { a.autoDeliver = true; changed = true; }
                            if (a.boxX < 0 || a.boxY < 0) BoxDefault(a);
                        }
                        // 只在确有迁移时立即写回，避免每次启动都重写用户配置
                        if (changed)
                        {
                            try { File.WriteAllText(cfgPath, js.Serialize(c), Encoding.UTF8); }
                            catch { }
                        }
                        return c;
                    }
                }
            }
            catch { }
            return new AppConfig();
        }

        // 输入框位置默认值：按客户端名给（都是从真机上量出来的，UIA 只用来首次确认）
        void BoxDefault(AgentCfg a)
        {
            string low = ((a.exe == null ? "" : a.exe) + " " + (a.name == null ? "" : a.name)).ToLower();
            if (low.IndexOf("workbuddy") >= 0) { a.boxX = 0.61; a.boxY = 0.84; }
            else if (low.IndexOf("trae") >= 0) { a.boxX = 0.36; a.boxY = 0.915; }
            else { a.boxX = 0.50; a.boxY = 0.905; }
        }

        void SaveCfg()
        {
            try
            {
                cfg.active = active != null ? active.Cfg.id : "";
                if (WindowState == FormWindowState.Normal && IsHandleCreated
                    && Bounds.Width >= MinimumSize.Width && Bounds.Height >= MinimumSize.Height)
                {
                    cfg.win.has = true;
                    cfg.win.x = Bounds.X;
                    cfg.win.y = Bounds.Y;
                    cfg.win.w = Bounds.Width;
                    cfg.win.h = Bounds.Height;
                }
                JavaScriptSerializer js = new JavaScriptSerializer();
                // 配置包含项目绑定证据，和消息一样原子替换，避免宿主退出时留下半截 JSON
                Bus.AtomicWriteText(cfgPath, js.Serialize(cfg), true);
                // 标签新增/删除/改名后同步总线注册表；只包含稳定身份，不包含账号路径
                Bus.WriteAgentRegistry(cfg.agents);
                Bus.WriteProjectCatalog(cfg.projects);
            }
            catch { }
        }

        // ------------------------------------------------ 运行时
        void BuildRuntime()
        {
            rt.Clear();
            for (int i = 0; i < cfg.agents.Count; i++)
            {
                AgentRuntime a = new AgentRuntime();
                a.Cfg = cfg.agents[i];
                // 老配置搬家：把之前记下的主窗口类名当成已知类名
                if (a.Cfg.knownCls == null) a.Cfg.knownCls = new List<string>();
                if (a.Cfg.cls != null && a.Cfg.cls.Length > 0 && !a.Cfg.knownCls.Contains(a.Cfg.cls))
                    a.Cfg.knownCls.Add(a.Cfg.cls);
                // 首次运行自动扫出来的条目只有 name/exe，没有进程名和输入框比例：
                // 这里补齐，否则新机器上 boxX/boxY 是 -1，投递会点不到输入框
                if (a.Cfg.cls == null) a.Cfg.cls = "";
                if (a.Cfg.procName == null || a.Cfg.procName.Length == 0)
                {
                    string pn = "";
                    try { pn = Path.GetFileNameWithoutExtension(a.Cfg.exe == null ? "" : a.Cfg.exe); }
                    catch { }
                    if (pn.Length > 0) a.Cfg.procName = pn;
                }
                if (a.Cfg.boxX < 0 || a.Cfg.boxY < 0) BoxDefault(a.Cfg);
                a.IconBmp = LoadIcon(a.Cfg.exe);
                // 带独立档案目录的条目，重启后只认自己启动的进程，不去抢别的账号实例的窗口
                a.OwnPidOnly = ProfileDirOf(a.Cfg).Length > 0;
                rt.Add(a);
            }
            bar.Items = rt;
            bar.Invalidate();
            content.Invalidate();
        }

        Bitmap LoadIcon(string exe)
        {
            try
            {
                if (!File.Exists(exe)) return null;
                using (Icon ic = Icon.ExtractAssociatedIcon(exe))
                {
                    if (ic == null) return null;
                    using (Bitmap src = ic.ToBitmap())
                    {
                        Bitmap b = new Bitmap(Px(24), Px(24));
                        using (Graphics g = Graphics.FromImage(b))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height));
                        }
                        return b;
                    }
                }
            }
            catch { return null; }
        }

        void RestoreActive()
        {
            // 测试开关：AGENTHUB_WBTEST=archive|sync → 跑一次 WorkBuddy 会话留档/同步，写日志后退出
            string wbt = Environment.GetEnvironmentVariable("AGENTHUB_WBTEST");
            if (wbt != null && wbt.Length > 0)
            {
                string blog = Environment.GetEnvironmentVariable("AGENTHUB_WBLOG");
                string bdir = Environment.GetEnvironmentVariable("AGENTHUB_WBBASE");
                if (bdir == null || bdir.Length == 0) bdir = Path.GetDirectoryName(cfgPath);
                StringBuilder sb = new StringBuilder();
                try
                {
                    if (wbt == "archive")
                    {
                        string m1;
                        int n1 = Wb.Archive(bdir, out m1);
                        sb.Append("ARCHIVE_OK=").Append(n1).Append("\r\n").Append(m1);
                    }
                    else
                    {
                        int sk;
                        string m2;
                        int n2 = Wb.Sync(bdir, out sk, out m2);
                        sb.Append("SYNC_OK=").Append(n2).Append(" SKIPPED=").Append(sk).Append("\r\n").Append(m2);
                    }
                }
                catch (Exception ex) { sb.Append("ERR=").Append(ex.ToString()); }
                try { if (blog != null && blog.Length > 0) File.WriteAllText(blog, sb.ToString(), Encoding.UTF8); } catch { }
                Environment.Exit(0);
                return;
            }
            // 测试开关：AGENTHUB_PROMPTTEST=1 → 弹一个“新窗口名称”输入框，检查按钮是否在可见区域内
            if ("1".Equals(Environment.GetEnvironmentVariable("AGENTHUB_PROMPTTEST")))
            {
                TextPrompt tp = new TextPrompt("新窗口名称（它登录另一个账号）", "WorkBuddy · 账号2", S);
                tp.Show(this);
            }
            if (cfg.active != null && cfg.active.Length > 0)
            {
                for (int i = 0; i < rt.Count; i++)
                {
                    if (rt[i].Cfg.id == cfg.active) { active = rt[i]; bar.ActiveIndex = i; break; }
                }
            }
            if (active == null && rt.Count > 0) { active = rt[0]; bar.ActiveIndex = 0; }
            if (cfg.autoStart)
            {
                for (int i = 0; i < rt.Count; i++) Launch(rt[i]);
            }
            // 测试开关：启动后自动接管当前已运行的窗口
            string ab = Environment.GetEnvironmentVariable("AGENTHUB_AUTOBIND");
            if (ab == "1")
            {
                for (int i = 0; i < rt.Count; i++)
                {
                    WinInfo w = Wins.ForExe(rt[i].Cfg.exe, rt[i].Cfg.cls, rt[i].Cfg.titleLike, rt[i].Cfg.procName);
                    if (w == null) continue;
                    Bind(rt[i], w);
                    if (rt[i] == active) ShowWindow_(rt[i]);
                    break;
                }
            }
            // 测试开关：AGENTHUB_CLONE=原标签名 → 启动时直接克隆一个独立账号实例（跳过输入框）
            string ck = Environment.GetEnvironmentVariable("AGENTHUB_CLONE");
            // 测试开关：AGENTHUB_ACCOUNT=标签名|档案名 → 启动时直接切到该账号档案（不存在就建）
            string ak = Environment.GetEnvironmentVariable("AGENTHUB_ACCOUNT");
            if (ak != null && ak.IndexOf('|') > 0)
            {
                string tab = ak.Substring(0, ak.IndexOf('|'));
                string accName = ak.Substring(ak.IndexOf('|') + 1);
                for (int i = 0; i < rt.Count; i++)
                {
                    if (!string.Equals(rt[i].Cfg.name, tab, StringComparison.OrdinalIgnoreCase)) continue;
                    DefaultAccount(rt[i].Cfg);
                    AccountCfg target = null;
                    for (int k = 0; k < rt[i].Cfg.accounts.Count; k++)
                        if (rt[i].Cfg.accounts[k] != null && string.Equals(rt[i].Cfg.accounts[k].name, accName, StringComparison.OrdinalIgnoreCase))
                        { target = rt[i].Cfg.accounts[k]; break; }
                    if (target == null)
                    {
                        target = new AccountCfg();
                        target.name = accName;
                        target.dir = NewProfileDir(rt[i].Cfg.name + "-" + accName);
                        rt[i].Cfg.accounts.Add(target);
                        SaveCfg();
                    }
                    SwitchAccount(rt[i], target);
                    break;
                }
            }
            if (ck != null && ck.Length > 0)
            {
                // 测试开关：AGENTHUB_CLONEDELAY=秒 → 延后执行克隆，模拟“宿主已在前台时点另开窗口”的真实场景
                int ckd = 0;
                try { ckd = int.Parse(Environment.GetEnvironmentVariable("AGENTHUB_CLONEDELAY") ?? "0"); }
                catch { ckd = 0; }
                for (int i = 0; i < rt.Count; i++)
                {
                    if (!string.Equals(rt[i].Cfg.name, ck, StringComparison.OrdinalIgnoreCase)) continue;
                    int ci = i;
                    if (ckd > 0)
                    {
                        System.Windows.Forms.Timer ct = new System.Windows.Forms.Timer();
                        ct.Interval = ckd * 1000;
                        ct.Tick += delegate
                        {
                            ct.Stop();
                            ct.Dispose();
                            try { N.SetForegroundWindow(Handle); } catch { }
                            CloneAsAccount(rt[ci], ck + " · 账号2");
                        };
                        ct.Start();
                    }
                    else CloneAsAccount(rt[i], ck + " · 账号2");
                    break;
                }
            }
            // 测试开关：AGENTHUB_COOPTEST=目标标签名[:paste] → 启动后直接走一次「把剪贴板内容发给目标」
            // 用来在没有可靠鼠标定位的环境里验证总线写入、角标和粘贴链路（正常启动不会触发）
            string cts = Environment.GetEnvironmentVariable("AGENTHUB_COOPTEST");
            if (cts != null && cts.Length > 0)
            {
                bool doPaste = cts.EndsWith(":paste", StringComparison.OrdinalIgnoreCase);
                string tname = doPaste ? cts.Substring(0, cts.Length - 6) : cts;
                System.Windows.Forms.Timer coopT = new System.Windows.Forms.Timer();
                coopT.Interval = 4000;
                coopT.Tick += delegate
                {
                    coopT.Stop();
                    coopT.Dispose();
                    AgentRuntime target = null;
                    for (int i = 0; i < rt.Count; i++)
                        if (string.Equals(rt[i].Cfg.name, tname, StringComparison.OrdinalIgnoreCase)) { target = rt[i]; break; }
                    if (target != null) CoopTestSend(target, doPaste);
                };
                coopT.Start();
            }
            // 测试开关：AGENTHUB_MENUTEST=标签名 → 启动后自动在该标签上弹出右键菜单（用来验证菜单不会被秒销毁）
            string mt = Environment.GetEnvironmentVariable("AGENTHUB_MENUTEST");
            if (mt != null && mt.Length > 0)
            {
                for (int i = 0; i < rt.Count; i++)
                {
                    if (!string.Equals(rt[i].Cfg.name, mt, StringComparison.OrdinalIgnoreCase)) continue;
                    int idx = i;
                    System.Windows.Forms.Timer tm = new System.Windows.Forms.Timer();
                    tm.Interval = 2500;
                    tm.Tick += delegate
                    {
                        tm.Stop();
                        tm.Dispose();
                        try { OnTabRight(null, idx); }
                        catch (Exception ex)
                        {
                            try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(cfgPath), "menu-debug.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + ex + "\r\n"); } catch { }
                        }
                    };
                    tm.Start();
                    break;
                }
            }
        }

        // ------------------------------------------------ 绘制空态
        void OnContentPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Color.White);
            if (rt.Count == 0)
            {
                string t1 = "还没有 Agent";
                string t2 = "点右上角 + ，把本机已装的 AI 客户端加进来";
                using (Font f1 = new Font("Microsoft YaHei UI", 13f * S, FontStyle.Bold))
                using (Font f2 = new Font("Microsoft YaHei UI", 9.5f * S))
                {
                    Rectangle r1 = new Rectangle(0, content.Height / 2 - Px(40), content.Width, Px(40));
                    TextRenderer.DrawText(g, t1, f1, r1, Color.FromArgb(31, 35, 41), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    Rectangle r2 = new Rectangle(0, content.Height / 2, content.Width, Px(30));
                    TextRenderer.DrawText(g, t2, f2, r2, Color.FromArgb(140, 148, 160), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                return;
            }
            if (active != null && active.Starting)
            {
                using (Font f1 = new Font("Microsoft YaHei UI", 11f * S))
                {
                    Rectangle r1 = new Rectangle(0, 0, content.Width, content.Height);
                    TextRenderer.DrawText(g, "正在启动 " + active.Cfg.name + " …", f1, r1,
                        Color.FromArgb(120, 130, 145), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                return;
            }
            if (active != null && !active.Detached && active.Hwnd != IntPtr.Zero && !N.IsWindow(active.Hwnd))
            {
                using (Font f1 = new Font("Microsoft YaHei UI", 9.5f * S))
                {
                    Rectangle r1 = new Rectangle(0, 0, content.Width, content.Height);
                    TextRenderer.DrawText(g, "窗口已关闭，点一下标签页重新打开", f1, r1,
                        Color.FromArgb(140, 148, 160), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                return;
            }
            if (active != null && !active.Detached && active.Hwnd == IntPtr.Zero)
            {
                using (Font f1 = new Font("Microsoft YaHei UI", 12f * S, FontStyle.Bold))
                using (Font f2 = new Font("Microsoft YaHei UI", 9.5f * S))
                {
                    Rectangle r1 = new Rectangle(0, content.Height / 2 - Px(38), content.Width, Px(34));
                    TextRenderer.DrawText(g, active.Cfg.name, f1, r1, Color.FromArgb(31, 35, 41),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    Rectangle r2 = new Rectangle(0, content.Height / 2 + Px(2), content.Width, Px(28));
                    TextRenderer.DrawText(g, "点一下上面这个标签，就把它的界面接到这里来", f2, r2,
                        Color.FromArgb(140, 148, 160), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }

        // ------------------------------------------------ 标签交互
        void OnTabClick(object sender, int index)
        {
            if (index < 0 || index >= rt.Count) return;
            AgentRuntime a = rt[index];
            if (active != null && active != a) HideWindow(active);
            active = a;
            bar.ActiveIndex = index;
            bar.Invalidate();

            if (a.Detached) { a.Detached = false; }

            if (a.Hwnd != IntPtr.Zero && N.IsWindow(a.Hwnd))
            {
                ShowWindow_(a);
                return;
            }
            a.Prune();
            IntPtr back = a.AliveFallback();
            if (back != IntPtr.Zero)
            {
                a.Hwnd = back;
                ShowWindow_(a);
                return;
            }
            WinInfo w = FindWin(a, true);
            PasteLog("tabclick " + a.Cfg.name + " hwnd=" + a.Hwnd + " found=" +
                (w == null ? "null" : (w.H.ToString() + " vis=" + N.IsWindowVisible(w.H) + " title=" + w.Title)));
            if (w != null)
            {
                Bind(a, w);
                ShowWindow_(a);
                return;
            }
            if (!a.Starting) Launch(a);
            content.Invalidate();
            SaveCfg();
        }

        // 统一的菜单外观
        void MenuStyle(ContextMenuStrip m)
        {
            m.Renderer = new HubMenuRenderer(S);
            // 注意：RenderMode 不能手动设成 Custom（会抛 NotSupportedException），设 Renderer 就已经生效
            // 首选思源黑体（Noto Sans SC），没有就退回雅黑，避免在别的机器上掉成系统默认字体
            Font mf = new Font("Noto Sans SC", 8.5f * S);
            if (mf.Name != "Noto Sans SC")
            {
                mf.Dispose();
                mf = new Font("Microsoft YaHei UI", 8.5f * S);
            }
            m.Font = mf;
            m.Padding = new Padding(0, Px(9), 0, Px(9));
            m.BackColor = Color.White;
            m.ShowImageMargin = false;
            m.ShowItemToolTips = false;
            m.Opened += delegate
            {
                try { m.Region = new Region(HubMenuRenderer.RoundRect(new Rectangle(0, 0, m.Width, m.Height), Px(9))); } catch { }
            };
        }

        void ItemStyle(ToolStripItem it)
        {
            it.Padding = new Padding(Px(14), Px(4), Px(16), Px(4));
            if (it.ForeColor == SystemColors.ControlText) it.ForeColor = Color.FromArgb(31, 35, 41);
        }

        // 二级菜单也跟着换皮肤（系统默认会带一条左侧图标栏，很难看）
        void DropStyle(ToolStripMenuItem owner)
        {
            if (owner.DropDownItems.Count == 0) return;
            ToolStripDropDown dd = owner.DropDown;
            if (dd == null) return;
            dd.Renderer = new HubMenuRenderer(S);
            dd.BackColor = Color.White;
            ToolStripDropDownMenu dm = dd as ToolStripDropDownMenu;
            if (dm != null) { dm.ShowImageMargin = false; dm.ShowCheckMargin = false; dm.Padding = new Padding(0, Px(4), 0, Px(4)); }
            dd.Opened += delegate
            {
                try { dd.Region = new Region(HubMenuRenderer.RoundRect(new Rectangle(0, 0, dd.Width, dd.Height), Px(9))); } catch { }
            };
            for (int i = 0; i < owner.DropDownItems.Count; i++)
            {
                ToolStripItem s = owner.DropDownItems[i];
                if (s is ToolStripSeparator) continue;
                ItemStyle(s);
            }
        }

        void ApplyMenuSkin(ContextMenuStrip m)
        {
            for (int i = 0; i < m.Items.Count; i++)
            {
                ToolStripItem it = m.Items[i];
                if (it is ToolStripSeparator) continue;
                ItemStyle(it);
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi != null) DropStyle(mi);
            }
        }

        void OnTabRight(object sender, int index)
        {
            if (index < 0 || index >= rt.Count) return;
            AgentRuntime a = rt[index];
            ContextMenuStrip m = new ContextMenuStrip();
            MenuStyle(m);

            ToolStripMenuItem ren = new ToolStripMenuItem("重命名");
            ren.Tag = "\uE8AC";
            ren.Click += delegate
            {
                using (TextPrompt p = new TextPrompt("重命名", a.Cfg.name, S))
                {
                    if (p.ShowDialog(this) == DialogResult.OK && p.Value.Trim().Length > 0)
                    {
                        a.Cfg.name = p.Value.Trim();
                        bar.Invalidate();
                        SaveCfg();
                    }
                }
            };
            m.Items.Add(ren);

            AccountCfg curAcc = CurrentAccount(a.Cfg);
            ToolStripMenuItem accM = new ToolStripMenuItem("账号档案（" + (curAcc != null ? curAcc.name : "自定义目录") + "）");
            accM.Tag = "\uE77B";
            for (int i = 0; i < a.Cfg.accounts.Count; i++)
            {
                AccountCfg ac = a.Cfg.accounts[i];
                if (ac == null) continue;
                ToolStripMenuItem it = new ToolStripMenuItem(ac.name + (ac == curAcc ? "（当前）" : ""));
                it.Checked = ac == curAcc;
                AccountCfg target = ac;
                it.Click += delegate { SwitchAccount(a, target); };
                accM.DropDownItems.Add(it);
            }
            accM.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem accNew = new ToolStripMenuItem("新建账号档案…");
            accNew.Tag = "\uE710";
            accNew.Click += delegate { NewAccountFor(a); };
            accM.DropDownItems.Add(accNew);
            if (curAcc != null && curAcc.dir != null && curAcc.dir.Length > 0)
            {
                ToolStripMenuItem accDel = new ToolStripMenuItem("删除这个账号档案…");
                AccountCfg target2 = curAcc;
                accDel.Click += delegate { DeleteAccountFor(a, target2); };
                accM.DropDownItems.Add(accDel);
            }
            m.Items.Add(accM);
            m.Items.Add(new ToolStripSeparator());

            // 协同：把任务/结论在三个应用之间传（走本地总线，不碰对方的登录态）
            ToolStripMenuItem coop = new ToolStripMenuItem("协同");
            coop.Tag = "\uE8F2";
            coop.Enabled = cfg.coopEnabled;
            ToolStripMenuItem sendM = new ToolStripMenuItem("把剪贴板内容发给");
            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime target = rt[i];
                if (target == a) continue;
                ToolStripMenuItem ti = new ToolStripMenuItem(Bus.NameOf(Bus.IdOfCfg(target.Cfg)));
                ti.Tag = "\uE724";
                ti.Click += delegate { SendClipboardTo(target, a); };
                sendM.DropDownItems.Add(ti);
            }
            if (sendM.DropDownItems.Count == 0)
            {
                ToolStripMenuItem none = new ToolStripMenuItem("（没有其他应用）");
                none.Enabled = false;
                sendM.DropDownItems.Add(none);
            }
            coop.DropDownItems.Add(sendM);

            string selfId = Bus.IdOfCfg(a.Cfg);
            ToolStripMenuItem inb = new ToolStripMenuItem("我的收件箱（" + Bus.Unread(selfId) + " 条未读）");
            ToolStripMenuItem pasteIt = new ToolStripMenuItem("粘到当前输入框");
            pasteIt.Tag = "\uE77F";
            pasteIt.Click += delegate { PasteLatestTo(a); };
            inb.DropDownItems.Add(pasteIt);
            ToolStripMenuItem copyIt = new ToolStripMenuItem("复制到剪贴板");
            copyIt.Tag = "\uE8C8";
            copyIt.Click += delegate
            {
                BusMsg bm = Bus.LatestUnread(selfId);
                if (bm == null) { MessageBox.Show(this, "收件箱里没有未读消息。", "协同"); return; }
                try { Clipboard.SetText(bm.body); } catch { }
            };
            inb.DropDownItems.Add(copyIt);
            inb.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem markAll = new ToolStripMenuItem("全部标记为已读");
            markAll.Click += delegate
            {
                List<BusMsg> l = Bus.Read(selfId, true);
                for (int k = 0; k < l.Count; k++) Bus.Mark(l[k], "read");
                RefreshUnread();
            };
            inb.DropDownItems.Add(markAll);
            ToolStripMenuItem openIn = new ToolStripMenuItem("打开收件箱目录");
            openIn.Tag = "\uE8B7";
            openIn.Click += delegate { Bus.Open(selfId); };
            inb.DropDownItems.Add(openIn);
            coop.DropDownItems.Add(inb);

            // 自动投递：新消息一到就直接送到对方输入框并回车，人不在也能被自己的 agent 接走
            ToolStripMenuItem autoM = new ToolStripMenuItem("自动投递当前 Agent（" + (a.Cfg.autoDeliver ? "已开" : "已关") + "）");
            autoM.Tag = "\uE7BA";
            autoM.Click += delegate
            {
                a.Cfg.autoDeliver = !a.Cfg.autoDeliver;
                SaveCfg();
                MessageBox.Show(this,
                    a.Cfg.autoDeliver
                        ? "已允许自动投递到 " + a.Cfg.name + "。\r\n还需要协同总开关和自动投递总开关都打开，才会真正执行。"
                        : "已关闭 " + a.Cfg.name + " 的自动投递。\r\n消息仍保留在收件箱，可以人工处理。",
                    "协同");
            };
            coop.DropDownItems.Add(autoM);
            ToolStripMenuItem deliverNow = new ToolStripMenuItem("现在投递最新一条（含回车）");
            deliverNow.Tag = "\uE724";
            deliverNow.Click += delegate { PasteLatestTo(a, true); };
            coop.DropDownItems.Add(deliverNow);

            coop.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem calib = new ToolStripMenuItem(IsTrae(a)
                ? "校准当前 Trae 聊天输入框…"
                : "校准输入框（把鼠标放到它的输入框上）…");
            calib.Tag = "\uE9D9";
            calib.Click += delegate { CalibrateBox(a); };
            coop.DropDownItems.Add(calib);
            ToolStripMenuItem selfChk = new ToolStripMenuItem("协同自检…");
            selfChk.Tag = "\uE9D5";
            selfChk.Click += delegate { CoopSelfCheck(); };
            coop.DropDownItems.Add(selfChk);

            // 测试开关：AGENTHUB_MENUDUMP=1 → 把「协同」子菜单条目写进 menu-dump.log，便于无人值守核对
            if (Environment.GetEnvironmentVariable("AGENTHUB_MENUDUMP") == "1")
            {
                StringBuilder dm = new StringBuilder("menu " + a.Cfg.name + ":");
                for (int mi = 0; mi < coop.DropDownItems.Count; mi++)
                    dm.Append("\r\n  - " + coop.DropDownItems[mi].Text);
                try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(cfgPath), "menu-dump.log"), dm.ToString() + "\r\n"); }
                catch { }
            }

            m.Items.Add(coop);
            m.Items.Add(new ToolStripSeparator());

            // WorkBuddy 专用：换号后把原账号的会话按本地副本搬回新账号（只做加法，不覆盖）
            string exeName = ProcOf(a.Cfg).ToLower();
            if (exeName.IndexOf("workbuddy") >= 0)
            {
                ToolStripMenuItem wbM = new ToolStripMenuItem("WorkBuddy 会话副本");
                wbM.Tag = "\uE8C8";
                ToolStripMenuItem wbArc = new ToolStripMenuItem("留档当前账号的会话");
                wbArc.Tag = "\uE74E";
                wbArc.Click += delegate { WbArchiveNow(a); };
                wbM.DropDownItems.Add(wbArc);
                ToolStripMenuItem wbSync = new ToolStripMenuItem("换号后同步到当前账号");
                wbSync.Tag = "\uE895";
                wbSync.Click += delegate { WbSyncNow(a); };
                wbM.DropDownItems.Add(wbSync);
                wbM.DropDownItems.Add(new ToolStripSeparator());
                ToolStripMenuItem wbOpen = new ToolStripMenuItem("打开留档目录");
                wbOpen.Tag = "\uE8B7";
                wbOpen.Click += delegate
                {
                    string d = Wb.ArchiveDirOf(Path.GetDirectoryName(cfgPath));
                    try { Directory.CreateDirectory(d); Process.Start("explorer.exe", "\"" + d + "\""); } catch { }
                };
                wbM.DropDownItems.Add(wbOpen);
                m.Items.Add(wbM);
                m.Items.Add(new ToolStripSeparator());
            }

            ToolStripMenuItem another = new ToolStripMenuItem("换号登录（先退出当前账号）");
            another.Tag = "\uE710";
            another.Click += delegate { CloneAsAccount(a); };
            m.Items.Add(another);

            if (a.Docks.Count > 1)
            {
                ToolStripMenuItem wins = new ToolStripMenuItem("这个应用的其他窗口");
                for (int i = 0; i < a.Docks.Count; i++)
                {
                    IntPtr h = a.Docks[i].H;
                    if (!N.IsWindow(h)) continue;
                    StringBuilder sb = new StringBuilder(200);
                    N.GetWindowText(h, sb, 200);
                    string label = sb.ToString();
                    if (label.Length == 0) label = "窗口 " + (i + 1);
                    if (label.Length > 20) label = label.Substring(0, 20) + "…";
                    if (h == a.Hwnd) label = "● " + label;
                    ToolStripMenuItem it = new ToolStripMenuItem(label);
                    it.Click += delegate { SwitchTo(a, h); };
                    wins.DropDownItems.Add(it);
                }
                if (wins.DropDownItems.Count > 0) m.Items.Add(wins);
            }

            ToolStripMenuItem pickWin = new ToolStripMenuItem("选择窗口…（自动没认出来时用）");
            pickWin.Tag = "\uE8A7";
            pickWin.Click += delegate { ShowWindowPicker(a); };
            m.Items.Add(pickWin);

            ToolStripMenuItem rebind = new ToolStripMenuItem("刷新绑定");
            rebind.Tag = "\uE72C";
            rebind.Click += delegate
            {
                UnstyleAll(a);
                a.Docks.Clear();
                a.Hwnd = IntPtr.Zero;
                WinInfo w = FindWin(a, true);
                if (w != null) { Bind(a, w); if (agent_active(a)) ShowWindow_(a); }
                // 进程开着却没找到窗口：不再傻启动（单实例客户端会把它吞掉），改成让用户指认
                else if (AnyAlive(ProcOf(a.Cfg))) ShowWindowPicker(a);
                else { a.Hwnd = IntPtr.Zero; Launch(a); }
                bar.Invalidate();
            };
            m.Items.Add(rebind);

            ToolStripMenuItem detach = new ToolStripMenuItem("放到独立窗口");
            detach.Tag = "\uE8A7";
            detach.Click += delegate
            {
                if (a.Hwnd != IntPtr.Zero && N.IsWindow(a.Hwnd))
                {
                    UnstyleAll(a);
                    for (int i = 0; i < a.Docks.Count; i++)
                        if (N.IsWindow(a.Docks[i].H)) N.ShowWindow(a.Docks[i].H, N.SW_SHOW);
                    a.Detached = true;
                }
            };
            m.Items.Add(detach);
            m.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem closeApp = new ToolStripMenuItem("关闭这个应用");
            closeApp.Tag = "\uE8BB";
            closeApp.Click += delegate
            {
                for (int i = 0; i < a.Docks.Count; i++)
                {
                    IntPtr h = a.Docks[i].H;
                    if (N.IsWindow(h)) N.PostMessage(h, N.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
                a.Docks.Clear();
                a.Hwnd = IntPtr.Zero;
                bar.Invalidate();
                content.Invalidate();
            };
            m.Items.Add(closeApp);

            ToolStripMenuItem del = new ToolStripMenuItem("从列表中移除");
            del.Tag = "\uE74D";
            del.ForeColor = Color.FromArgb(220, 38, 38);
            del.Click += delegate
            {
                string pdir = ProfileDirOf(a.Cfg);
                bool killProf = false;
                if (pdir.Length > 0 && Directory.Exists(pdir))
                {
                    killProf = MessageBox.Show(this,
                        "同时删除这个账号的本地数据目录吗？\r\n删掉就得重新登录，那个账号的聊天缓存也没了。\r\n\r\n" + pdir,
                        "移除", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                }
                RemoveAgent(a, killProf);
            };
            m.Items.Add(del);

            m.Items.Add(new ToolStripSeparator());
            string exeFull = a.Cfg.exe != null ? a.Cfg.exe : "";
            if (exeFull.Length == 0) exeFull = ProcOf(a.Cfg) + ".exe";
            ToolStripMenuItem info = new ToolStripMenuItem("程序： " + Path.GetFileName(exeFull));
            info.Enabled = false;
            info.ToolTipText = exeFull;
            info.Font = new Font("Microsoft YaHei UI", 8f * S);
            m.Items.Add(info);

            ApplyMenuSkin(m);

            // 右键菜单：Show() 是非模态的，紧跟一句 Dispose 会把菜单当场销毁（表现就是一闪就没了）；
            // 而改成在 Closed 里 Dispose 更糟 —— ToolStripManager 的模态菜单过滤器会在激活变化时
            // 再次访问这个菜单，已释放就抛 ObjectDisposedException 把整个程序打崩。
            // 所以这里干脆不 Dispose，交给 GC 回收。
            Point pos = Cursor.Position;
            try
            {
                Size sz = m.GetPreferredSize(Size.Empty);
                Rectangle scr = Screen.FromPoint(pos).WorkingArea;
                if (pos.X + sz.Width > scr.Right) pos.X = scr.Right - sz.Width;
                if (pos.X < scr.Left) pos.X = scr.Left;
                if (pos.Y + sz.Height > scr.Bottom) pos.Y = scr.Bottom - sz.Height;
                if (pos.Y < scr.Top) pos.Y = scr.Top;
            }
            catch { }
            m.Show(pos);
        }

        // ------------------------------------------------ 协同（总线）
        // ---- 自动投递：新消息到了不等人在，直接把它送进对方的输入框并回车
        // 省 token 的两条规矩：note（闲聊/通知）不唤醒；同一个 agent 60 秒内只唤醒一次，多条合并成一条
        bool delivering = false;
        HashSet<string> baselined = new HashSet<string>();
        HashSet<string> seenIds = new HashSet<string>();
        Dictionary<string, DateTime> lastDeliverAt = new Dictionary<string, DateTime>();
        // 同一 busId 的多个账号标签共享邮箱；记录本轮选中的标签，失败重试也沿用它
        Dictionary<string, AgentRuntime> deliverTargets = new Dictionary<string, AgentRuntime>();
        const int DeliverCooldownSec = 60;

        // ---- 本地失败重投：只有粘贴校验或回车明确失败才进入这里。
        // 已经成功回车的任务不根据远端 state 重投，避免 Trae 执行时间较长时重复干活。
        class PendingDeliver
        {
            public List<string> ids = new List<string>();
            public int attempt;
            public string agentId = "";
            public string projectId = "";
            public long hwnd;
        }
        Dictionary<string, PendingDeliver> pending = new Dictionary<string, PendingDeliver>();
        const int DeliverMaxRetry = 2;

        void RefreshUnread()
        {
            if (!Bus.Ready) return;
            bool changed = false;
            if (!cfg.coopEnabled)
            {
                // 总开关关闭后不读总线；仅清理界面上的旧角标，消息文件保持不动
                for (int i = 0; i < rt.Count; i++)
                    if (rt[i].Unread != 0) { rt[i].Unread = 0; changed = true; }
                if (changed) bar.Invalidate();
                return;
            }
            for (int i = 0; i < rt.Count; i++)
            {
                int n = Bus.Unread(Bus.IdOfCfg(rt[i].Cfg));
                if (n != rt[i].Unread) { rt[i].Unread = n; changed = true; }
            }
            if (changed) bar.Invalidate();
            if (cfg.autoDeliver && !delivering) AutoDeliverPass();
        }

        // 找到拥有指定 HWND 的运行时对象。一个客户端配置可托管多个窗口，不能按当前 active 猜测。
        AgentRuntime RuntimeForHwnd(long hwnd)
        {
            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                if (a.Hwnd.ToInt64() == hwnd) return a;
                for (int k = 0; k < a.Docks.Count; k++)
                    if (a.Docks[k].H.ToInt64() == hwnd) return a;
            }
            return null;
        }

        // 项目路由的唯一入口。存在任何项目时都禁止旧版“当前窗口/第一个同类型窗口”兜底。
        ProjectResolveResult ChooseProjectTarget(string client, string projectId)
        {
            return ProjectManager.ResolveTarget(cfg.projects, cfg.windowBindings, client, projectId,
                new HostProjectWindowProvider());
        }

        // 为兼容旧的手动重试代码保留签名，但自动投递不再允许无项目回退。
        AgentRuntime ChooseDeliverTarget(string id, bool requireEnabled)
        {
            if (cfg.projects != null && cfg.projects.Count > 0) return null;
            List<AgentRuntime> candidates = new List<AgentRuntime>();
            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                if (Bus.IdOfCfg(a.Cfg) != id) continue;
                if (requireEnabled && !a.Cfg.autoDeliver) continue;
                if (a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd)) continue;
                candidates.Add(a);
            }
            if (candidates.Count == 0) return null;
            if (active != null && candidates.Contains(active) && (!requireEnabled || active.Cfg.autoDeliver))
                return active;
            AgentRuntime last;
            if (deliverTargets.TryGetValue(id, out last) && candidates.Contains(last) &&
                (!requireEnabled || last.Cfg.autoDeliver)) return last;
            for (int i = 0; i < candidates.Count; i++)
                if (candidates[i].Cfg.autoDeliver) return candidates[i];
            return requireEnabled ? null : candidates[0];
        }

        // 读取同一邮箱全部消息用于忙碌判断；不能只读 new，否则 read/working 会被误认为已释放。
        List<BusMsg> ReadQueueSnapshot(string id)
        {
            return Bus.Read(id, false);
        }

        bool IsProjectIsolationEnabled()
        {
            return cfg.projects != null && cfg.projects.Count > 0;
        }

        void MarkBlocked(BusMsg m, string code, string error)
        {
            if (m == null || m.delivery_state == "submitted") return;
            string prefix = code + ":";
            // 排队和冷却不是人工阻塞：保持 pending，下一轮或前序任务完成后可以自动继续。
            bool waiting = code == "waiting_previous_task" || code == "cooldown";
            string deliveryState = waiting ? "pending" : "blocked";
            if (m.delivery_state != deliveryState || m.delivery_error == null ||
                !m.delivery_error.StartsWith(prefix, StringComparison.Ordinal))
                Bus.UpdateDelivery(m, deliveryState, code + ": " + error, false);
        }

        void AutoDeliverPass()
        {
            if (!Bus.Ready || !cfg.coopEnabled || !cfg.autoDeliver || rt.Count == 0) return;
            HashSet<string> scanned = new HashSet<string>();
            bool isolation = IsProjectIsolationEnabled();
            for (int i = 0; i < rt.Count; i++)
            {
                string id = Bus.IdOfCfg(rt[i].Cfg);
                if (id.Length == 0 || !scanned.Add(id)) continue;
                List<BusMsg> all = ReadQueueSnapshot(id);
                List<BusMsg> unread = new List<BusMsg>();
                for (int k = 0; k < all.Count; k++)
                {
                    BusMsg candidate = all[k];
                    bool isWorkflow = candidate.workflow_id.Length > 0 || candidate.run_id.Length > 0;
                    // 普通消息只投递 new；工作流消息若在回车前已被标记 read/working，
                    // 仍需根据 delivery_state 判断。已 submitted 的消息在下方被硬性排除。
                    if (candidate.state == "new" ||
                        (isWorkflow && candidate.delivery_state != "submitted" &&
                         !DeliveryQueuePolicy.IsTerminal(candidate.state)))
                        unread.Add(candidate);
                }
                if (!baselined.Contains(id))
                {
                    // 第一次见到只记基线：宿主刚启动时别把历史未读一口气全塞进去。
                    // 新协议中已 submitted 的消息即使重启也永远不会再次进入候选。
                    baselined.Add(id);
                    for (int k = 0; k < unread.Count; k++)
                    {
                        // 工作流消息有明确 run/step，重启后必须继续路由，不能被普通历史消息基线吞掉。
                        if (unread[k].workflow_id.Length == 0 && unread[k].run_id.Length == 0)
                            seenIds.Add(unread[k].id);
                    }
                    PasteLog("baseline " + id + "=" + unread.Count);
                    continue;
                }

                for (int k = 0; k < unread.Count; k++)
                {
                    BusMsg m = unread[k];
                    if (m.delivery_state == "submitted") { seenIds.Add(m.id); continue; }
                    bool workflowMessage = m.workflow_id.Length > 0 || m.run_id.Length > 0;
                    // 工作流消息由 Run.messageId 跟踪；重启后即使已读过或首次建基线，也必须继续路由。
                    if (seenIds.Contains(m.id) && m.delivery_state != "blocked" && !workflowMessage) continue;
                    if (m.type == "note")
                    {
                        seenIds.Add(m.id);
                        if (m.project_id.Length > 0)
                        {
                            ProjectResolveResult nr = ChooseProjectTarget(id, m.project_id);
                            if (!nr.Ok) MarkBlocked(m, nr.Code, nr.Error);
                        }
                        continue;
                    }

                    if (isolation && m.project_id.Length == 0)
                    {
                        MarkBlocked(m, "project_missing", "未分配项目；请在协同中心明确指定项目，禁止猜测目录或改投当前窗口");
                        continue;
                    }

                    AgentRuntime a = null;
                    ProjectResolveResult route = null;
                    string routeKey = id;
                    if (isolation)
                    {
                        route = ChooseProjectTarget(id, m.project_id);
                        routeKey = DeliveryQueuePolicy.Key(id, m.project_id);
                        if (!route.Ok)
                        {
                            MarkBlocked(m, route.Code, route.Error);
                            continue;
                        }
                        if (route.Project != null && route.Project.deliveryPaused)
                        {
                            MarkBlocked(m, "project_paused", "项目队列已暂停；请在项目与窗口界面明确恢复");
                            continue;
                        }
                        a = RuntimeForHwnd(route.Binding.hwnd);
                        if (a == null && !string.IsNullOrEmpty(route.Binding.agentConfigId))
                        {
                            // 允许绑定“尚未接入 Dock”的可见窗口；只按明确的 agentConfigId 找运行时。
                            for (int rIndex = 0; rIndex < rt.Count; rIndex++)
                                if (rt[rIndex].Cfg.id == route.Binding.agentConfigId) { a = rt[rIndex]; break; }
                        }
                        if (a == null && rt.Count > 0 && string.IsNullOrEmpty(route.Binding.agentConfigId))
                        {
                            for (int rIndex = 0; rIndex < rt.Count; rIndex++)
                                if (Bus.IdOfCfg(rt[rIndex].Cfg) == id) { a = rt[rIndex]; break; }
                        }
                        if (a == null)
                        {
                            MarkBlocked(m, "runtime_missing", "目标窗口所属 Agent 配置不存在，请重新绑定");
                            continue;
                        }
                        if (!a.Cfg.autoDeliver)
                        {
                            MarkBlocked(m, "auto_deliver_disabled", "该窗口所属 Agent 已关闭自动投递");
                            continue;
                        }
                        if (a.Hwnd.ToInt64() != route.Binding.hwnd)
                        {
                            IntPtr targetHwnd = new IntPtr(route.Binding.hwnd);
                            DockWin targetDock = a.Find(targetHwnd);
                            if (targetDock == null) targetDock = a.Add(targetHwnd);
                            // 只切换到已经通过证据校验的绑定 HWND，不重新枚举或猜测其他窗口。
                            a.Hwnd = targetDock.H;
                            uint targetPid = 0;
                            N.GetWindowThreadProcessId(targetDock.H, out targetPid);
                            a.Pid = (int)targetPid;
                            bar.ActiveIndex = rt.IndexOf(a);
                        }
                    }
                    else
                    {
                        a = ChooseDeliverTarget(id, true);
                        if (a == null) { MarkBlocked(m, "target_unbound", "没有可用的同类型 Agent 窗口"); continue; }
                    }

                    if (IsTrae(a) && !TraeDeliveryReady(a, false))
                    {
                        MarkBlocked(m, "calibration_required", "目标 Trae 窗口尚未校准输入框");
                        a.BlockedDeliveryIds.Add(m.id);
                        continue;
                    }

                    if (isolation && DeliveryQueuePolicy.HasRunningTask(ConvertQueue(all), m.project_id, m.id))
                    {
                        MarkBlocked(m, "waiting_previous_task", "同项目前一任务尚未 done/failed，按顺序排队，不插入当前输入框");
                        continue;
                    }

                    DateTime last = lastDeliverAt.ContainsKey(routeKey) ? lastDeliverAt[routeKey] : DateTime.MinValue;
                    bool workflowStep = m.workflow_id.Length > 0 || m.run_id.Length > 0;
                    if (!workflowStep && (DateTime.Now - last).TotalSeconds < DeliverCooldownSec)
                    {
                        MarkBlocked(m, "cooldown", "普通通知处于 60 秒冷却，稍后合并投递");
                        continue;
                    }

                    // 工作流步骤绝不合并，避免丢失 run/step 与消息 ID 的一一关联。
                    List<BusMsg> batch = new List<BusMsg>();
                    batch.Add(m);
                    if (!workflowStep)
                    {
                        for (int j = k + 1; j < unread.Count && batch.Count < 8; j++)
                        {
                            BusMsg other = unread[j];
                            if (other.state != "new" || other.type == "note") continue;
                            if (other.delivery_state == "submitted" || seenIds.Contains(other.id)) continue;
                            if (other.project_id != m.project_id ||
                                other.workflow_id.Length > 0 || other.run_id.Length > 0) continue;
                            batch.Add(other);
                        }
                    }

                    for (int j = 0; j < batch.Count; j++)
                    {
                        seenIds.Add(batch[j].id);
                        if (batch[j].delivery_attempts == 0)
                            Bus.UpdateDelivery(batch[j], "pending", "", true);
                    }
                    lastDeliverAt[routeKey] = DateTime.Now;
                    deliverTargets[routeKey] = a;
                    DeliverBatch(a, batch, false, routeKey);
                    return; // 一轮只操作一个前台窗口
                }
            }
        }

        List<QueueTask> ConvertQueue(List<BusMsg> messages)
        {
            List<QueueTask> list = new List<QueueTask>();
            for (int i = 0; i < messages.Count; i++)
            {
                BusMsg m = messages[i];
                QueueTask q = new QueueTask();
                q.Id = m.id;
                q.ProjectId = m.project_id;
                q.Type = m.type;
                q.State = m.state;
                q.DeliveryState = m.delivery_state;
                list.Add(q);
            }
            return list;
        }

        // 每轮总线扫描只重试本地明确失败的消息；项目消息始终沿原 HWND/项目路由。
        void CheckPendingDeliver()
        {
            if (pending.Count == 0 || delivering) return;
            foreach (string queueKey in new List<string>(pending.Keys))
            {
                PendingDeliver p = pending[queueKey];
                List<BusMsg> still = new List<BusMsg>();
                List<BusMsg> all = Bus.Read(p.agentId, false);
                for (int k = 0; k < all.Count; k++)
                {
                    BusMsg m = all[k];
                    if (!p.ids.Contains(m.id)) continue;
                    if (m.delivery_state == "submitted" || DeliveryQueuePolicy.IsTerminal(m.state)) continue;
                    still.Add(m);
                }
                if (still.Count == 0)
                {
                    pending.Remove(queueKey);
                    continue;
                }
                if (p.attempt >= DeliverMaxRetry)
                {
                    foreach (BusMsg m in still)
                        MarkBlocked(m, "retry_exhausted", "本地投递重试次数已用尽，请检查窗口后手动继续");
                    pending.Remove(queueKey);
                    continue;
                }

                AgentRuntime a = null;
                if (IsProjectIsolationEnabled() && p.projectId.Length > 0)
                {
                    ProjectResolveResult route = ChooseProjectTarget(p.agentId, p.projectId);
                    if (!route.Ok)
                    {
                        foreach (BusMsg m in still) MarkBlocked(m, route.Code, route.Error);
                        pending.Remove(queueKey);
                        continue;
                    }
                    a = RuntimeForHwnd(route.Binding.hwnd);
                    if (a == null) continue;
                    if (a.Hwnd.ToInt64() != route.Binding.hwnd)
                    {
                        DockWin dock = a.Find(new IntPtr(route.Binding.hwnd));
                        if (dock == null) continue;
                        a.Hwnd = dock.H;
                        uint retryPid = 0;
                        N.GetWindowThreadProcessId(dock.H, out retryPid);
                        a.Pid = (int)retryPid;
                    }
                }
                else
                {
                    a = ChooseDeliverTarget(p.agentId, false);
                    AgentRuntime preferred;
                    if (deliverTargets.TryGetValue(queueKey, out preferred) && preferred != null && rt.Contains(preferred))
                        a = preferred;
                }
                if (a == null) continue;
                p.attempt++;
                foreach (BusMsg m in still) Bus.UpdateDelivery(m, "pending", "本地明确失败后的第 " + p.attempt + " 次重试", true);
                PasteLog("local retry " + queueKey + " attempt=" + p.attempt + " still=" + still.Count);
                lastDeliverAt[queueKey] = DateTime.Now;
                DeliverBatch(a, still, true, queueKey);
                return;
            }
        }

        string QueueKeyOf(AgentRuntime a, List<BusMsg> list)
        {
            string client = Bus.IdOfCfg(a.Cfg);
            if (list != null && list.Count > 0 && IsProjectIsolationEnabled())
                return DeliveryQueuePolicy.Key(client, list[0].project_id);
            return client;
        }

        void DeliverBatch(AgentRuntime a, List<BusMsg> list, bool retry, string queueKey = null)
        {
            if (a == null || list == null || list.Count == 0) return;
            string selfId = Bus.IdOfCfg(a.Cfg);
            delivering = true;
            try
            {
                string head = retry ? "【AgentHub 总线·重投】这条此前已投递过，若你已处理请直接标记，不要重复干活。\r\n" : "";
                string txt;
                if (list.Count == 1)
                {
                    BusMsg m = list[0];
                    txt = head + "【AgentHub 总线】来自 " + Bus.NameOf(m.from) + " 的消息（id " + m.id + "，" + m.type + "）\r\n"
                        + "主题：" + m.subject + "\r\n"
                        + "正文：\r\n" + (m.body == null ? "" : m.body)
                        + "\r\n\r\n处理完请执行：AgentHubMcp.exe --cli mark --agent " + selfId + " --id " + m.id + " --state done";
                }
                else
                {
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    sb.Append(head + "【AgentHub 总线】你有 " + list.Count + " 条未读（合并成这一条）：\r\n\r\n");
                    for (int k = 0; k < list.Count; k++)
                    {
                        BusMsg m = list[k];
                        string body = m.body == null ? "" : m.body.Replace("\r", " ").Replace("\n", " ");
                        if (body.Length > 160) body = body.Substring(0, 160) + "…";
                        sb.Append((k + 1) + ") " + Bus.NameOf(m.from) + " | " + m.type + " | " + m.id + "\r\n"
                            + "   主题：" + m.subject + "\r\n"
                            + "   正文：" + body + "\r\n");
                    }
                    sb.Append("\r\n每条处理完各标一次：AgentHubMcp.exe --cli mark --agent " + selfId + " --id <上面的 id> --state done");
                    txt = sb.ToString();
                }
                bool ok = DeliverPaste(a, txt);
                if (ok)
                {
                    // 回车已明确发出即结束本地投递；远端任务执行多久都不触发重复消息。
                    // 逐条持久化 submitted，宿主重启后也不会再次进入候选。
                    for (int k = 0; k < list.Count; k++)
                    {
                        Bus.UpdateDelivery(list[k], "submitted", "", false);
                        a.BlockedDeliveryIds.Remove(list[k].id);
                    }
                    pending.Remove(QueueKeyOf(a, list));
                    return;
                }
                if (!TraeDeliveryReady(a, false))
                {
                    // 未校准不是可盲目重试的点击失败：保留这些 id，校准成功后再重新排队
                    pending.Remove(QueueKeyOf(a, list));
                    for (int k = 0; k < list.Count; k++)
                    {
                        a.BlockedDeliveryIds.Add(list[k].id);
                        MarkBlocked(list[k], "calibration_required", "目标窗口未确认输入框");
                    }
                    PasteLog("delivery blocked until Trae calibration -> " + selfId);
                    return;
                }
                for (int k = 0; k < list.Count; k++)
                    Bus.UpdateDelivery(list[k], "pending", "本地粘贴或回车校验失败，等待有限重试", false);
                PendingDeliver p = new PendingDeliver();
                // CheckPendingDeliver 已在调用前递增次数；这里必须保留，否则重试上限永远停在 0
                queueKey = queueKey ?? QueueKeyOf(a, list);
                p.attempt = pending.ContainsKey(queueKey) ? pending[queueKey].attempt : 0;
                p.agentId = selfId;
                p.projectId = list[0].project_id;
                p.hwnd = a.Hwnd.ToInt64();
                for (int k = 0; k < list.Count; k++) p.ids.Add(list[k].id);
                pending[queueKey] = p;
            }
            catch (Exception ex)
            {
                PasteLog("deliver fail -> " + selfId + " " + ex.GetType().Name + " " + ex.Message);
                for (int k = 0; k < list.Count; k++)
                    Bus.UpdateDelivery(list[k], "pending", ex.GetType().Name + ": " + ex.Message, false);
            }
            finally { delivering = false; }
        }

        // ---- 输入框校准：让用户把鼠标放到对方输入框上，记下窗口内相对位置 ----
        // 换机器、换分辨率、客户端改版后，不用改 JSON，校准一次就行
        void CalibrateBox(AgentRuntime a)
        {
            if (a == null) return;
            bool testMode = Environment.GetEnvironmentVariable("AGENTHUB_CALTEST") == "1";
            Action<string> Say = delegate(string s)
            {
                PasteLog("calibrate " + a.Cfg.name + " " + s);
                if (!testMode) MessageBox.Show(this, s, "校准输入框");
            };
            ResolveExe(a.Cfg);
            if (a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd))
            {
                WinInfo w0 = FindWin(a, true);
                if (w0 == null)
                {
                    Say("还没接上窗口。先点它的标签让它出来（或「刷新绑定」），再回来校准。");
                    return;
                }
                Bind(a, w0);
            }
            if (active != a)
            {
                AgentRuntime old = active;
                active = a;
                bar.ActiveIndex = rt.IndexOf(a);
                bar.Invalidate();
                if (old != null) HideWindow(old);
            }
            a.Detached = false;
            ShowWindow_(a);
            N.AllowSetForegroundWindow(-1);
            N.SetForegroundWindow(a.Hwnd);
            Application.DoEvents();
            System.Threading.Thread.Sleep(400);

            if (!testMode)
            {
                MessageBox.Show(this,
                    "接下来：把鼠标移到 " + a.Cfg.name + " 的输入框（平时打字那一块）中心，\r\n然后别点、别动鼠标，也别切窗口。\r\n\r\n点「确定」后有 3 秒倒计时，到点自动记录位置。",
                    "校准输入框", MessageBoxButtons.OK, MessageBoxIcon.Information);

                DateTime t0 = DateTime.Now;
                while ((DateTime.Now - t0).TotalSeconds < 3)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(50);
                }
            }

            Point p = Cursor.Position;
            N.RECT r = new N.RECT();
            if (!N.GetWindowRect(a.Hwnd, out r) || r.Right <= r.Left || r.Bottom <= r.Top)
            {
                Say("没取到窗口位置。先「刷新绑定」再校准一次。");
                return;
            }
            if (p.X < r.Left || p.X > r.Right || p.Y < r.Top || p.Y > r.Bottom)
            {
                Say("鼠标不在窗口里。窗口范围：" + r.Left + "," + r.Top + " → " + r.Right + "," + r.Bottom + "（再来一次，别移窗口）");
                return;
            }

            double rx = (double)(p.X - r.Left) / (r.Right - r.Left);
            double ry = (double)(p.Y - r.Top) / (r.Bottom - r.Top);
            a.Cfg.boxX = Math.Round(rx, 4);
            a.Cfg.boxY = Math.Round(ry, 4);
            clickMemo.Remove(ClickMemoKey(a));
            if (IsTrae(a))
            {
                // 校准绑定当前 hwnd，重启或切换窗口后不会误用旧窗口的确认结果
                a.CalibratedDock = a.Find(a.Hwnd);
                a.CalibratedBoxX = a.Cfg.boxX;
                a.CalibratedBoxY = a.Cfg.boxY;
                string id = Bus.IdOfCfg(a.Cfg);
                // 仅重新排队“因未校准而阻断”的消息，已经成功投递的历史消息不会重发
                foreach (string blockedId in a.BlockedDeliveryIds) seenIds.Remove(blockedId);
                a.BlockedDeliveryIds.Clear();
                pending.Remove(id);
                lastDeliverAt.Remove(id);
            }
            SaveCfg();
            PasteLog("calibrate " + a.Cfg.name + " hwnd=" + a.Hwnd + " box=" + a.Cfg.boxX.ToString("0.###") + "/" + a.Cfg.boxY.ToString("0.###"));
            if (!testMode)
            {
                bool trae = IsTrae(a);
                string scope = trae
                    ? "\r\n（仅对当前 Trae 窗口有效；切换窗口或重启宿主后需重新校准）"
                    : "\r\n（窗口内相对位置，换分辨率不用重校）";
                string next = trae ? "下次只投递到这个已确认的位置，不会向其他区域试探。"
                    : "下次投递会先点这里，点不准还会自动往上换档。";
                MessageBox.Show(this,
                    "已记录：" + a.Cfg.name + "\r\n输入框 = " + a.Cfg.boxX.ToString("0.###") + " / " + a.Cfg.boxY.ToString("0.###")
                    + scope + "\r\n\r\n" + next,
                    "校准输入框");
            }
        }

        // ---- 协同自检：把「能不能协同」的每一环都说清楚，省得猜 ----
        void CoopSelfCheck()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("总线目录：" + (Bus.Ready ? Bus.Root : "不可用（检查 bus 目录是否有写权限）"));
            sb.AppendLine("协同总开关：" + (cfg.coopEnabled ? "已开" : "已关（不会扫描消息）"));
            sb.AppendLine("自动投递总开关：" + (cfg.autoDeliver ? "已开" : "已关（只保留消息和角标）"));
            sb.AppendLine();

            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                ResolveExe(a.Cfg);
                string pn = ProcOf(a.Cfg);
                bool proc = false;
                int cnt = 0;
                try { Process[] ps = pn.Length > 0 ? Process.GetProcessesByName(pn) : null; if (ps != null) { cnt = ps.Length; proc = cnt > 0; } } catch { }
                bool bound = a.Hwnd != IntPtr.Zero && N.IsWindow(a.Hwnd);
                if (!bound) bound = FindWin(a, true) != null;

                sb.AppendLine("• " + a.Cfg.name + "（" + (pn.Length > 0 ? pn : "进程名没配") + "）");
                sb.AppendLine("   自动投递：" + (a.Cfg.autoDeliver ? "允许" : "已对此 Agent 关闭"));
                sb.AppendLine("   进程：" + (proc ? "在跑（" + cnt + " 个）" : "没找到 → 先把它打开"));
                sb.AppendLine("   窗口：" + (bound ? "能找到" : "找不到 → 点「刷新绑定」，或右键「打开所在目录」手动启动"));
                bool ready = TraeDeliveryReady(a, false);
                sb.AppendLine("   输入框：" + (IsTrae(a)
                    ? (ready ? "当前窗口已校准，允许自动投递" : "当前窗口未确认 → 自动投递已锁定，请校准聊天输入框")
                    : a.Cfg.boxX.ToString("0.###") + " / " + a.Cfg.boxY.ToString("0.###") +
                        (a.Cfg.boxX > 0 && a.Cfg.boxY > 0 ? "" : " → 还没校准，右键「校准输入框」")));
                if (pn.ToLower().IndexOf("workbuddy") >= 0)
                    sb.AppendLine("   开关：WorkBuddy 要打开「允许完全访问」，否则它跑不了 --cli，回执链路会断");
                sb.AppendLine();
            }

            // 自检与协同中心共用同一套状态口径，避免一个显示已装、另一个却报缺失
            sb.AppendLine("Trae CN：" + ConnectorStatus("trae") + "（修改后需重开 Trae）");
            sb.AppendLine("豆包：" + ConnectorStatus("doubao"));
            sb.AppendLine("WorkBuddy：" + ConnectorStatus("workbuddy") + "；客户端还需打开「允许完全访问」");

            PasteLog("selfcheck:\r\n" + sb.ToString());
            MessageBox.Show(this, sb.ToString(), "协同自检");
        }

        // 自动投递：点击位置记住上一次成功坐标；粘贴前后优先轻量读取焦点输入框，
        // 只有确认原本为空且文本已落地时才回车，避免误发草稿或重复粘贴。
        Dictionary<string, Point> clickMemo = new Dictionary<string, Point>();

        bool DeliverPaste(AgentRuntime a, string text)
        {
            // 只恢复调用前能读到的剪贴板；若原来是非文本数据，也尽量整体放回，避免覆盖文件复制等内容
            string oldText = null;
            bool hadText = false;
            IDataObject oldData = null;
            try
            {
                if (Clipboard.ContainsText()) { oldText = Clipboard.GetText(); hadText = true; }
                else oldData = Clipboard.GetDataObject();
            }
            catch { }
            try { return DeliverPasteCore(a, text); }
            finally
            {
                // 任何提前返回/异常路径都不能让 Ctrl 等修饰键停留在按下状态
                ReleasePasteModifiers();
                try
                {
                    if (hadText) Clipboard.SetText(oldText ?? "");
                    else if (oldData != null) Clipboard.SetDataObject(oldData, true);
                }
                catch { /* 剪贴板被其他进程占用时不影响主流程 */ }
            }
        }

        // SendKeys 在某些桌面/远程输入环境中可能不恢复修饰键；投递前后显式发送 key-up 兜底
        static void ReleasePasteModifiers()
        {
            try
            {
                N.keybd_event(0x11, 0, 2, IntPtr.Zero); // Ctrl
                N.keybd_event(0x10, 0, 2, IntPtr.Zero); // Shift
                N.keybd_event(0x12, 0, 2, IntPtr.Zero); // Alt
            }
            catch { }
        }

        // 显式 Ctrl+组合键；结束后必须收到 key-up，避免污染后续 Ctrl+V / Enter
        void PasteCtrlKey(byte vk, int holdMs = 40)
        {
            ReleasePasteModifiers();
            try
            {
                N.keybd_event(0x11, 0, 0, IntPtr.Zero);
                N.keybd_event(vk, 0, 0, IntPtr.Zero);
                System.Threading.Thread.Sleep(holdMs);
                N.keybd_event(vk, 0, 2, IntPtr.Zero);
                System.Threading.Thread.Sleep(30);
                N.keybd_event(0x11, 0, 2, IntPtr.Zero);
            }
            finally { ReleasePasteModifiers(); }
        }

        void PasteEndKey()
        {
            ReleasePasteModifiers();
            N.keybd_event(0x23, 0, 0, IntPtr.Zero); // End
            System.Threading.Thread.Sleep(30);
            N.keybd_event(0x23, 0, 2, IntPtr.Zero);
            ReleasePasteModifiers();
        }

        bool TargetForeground(AgentRuntime a)
        {
            if (a == null || a.Hwnd == IntPtr.Zero) return false;
            IntPtr fg = N.GetForegroundWindow();
            if (fg == a.Hwnd) return true;
            // 某些 Electron 版本的前台顶层窗口可能是同应用的另一个已绑定窗口
            return fg != IntPtr.Zero && a.Find(fg) != null;
        }

        // 清空剪贴板后全选复制，避免把旧剪贴板内容误当成焦点区域里的文字。
        // false 表示快捷键或剪贴板本身失败，调用方必须中止，不能把空字符串当成“输入框为空”。
        bool TryReadSelectedText(out string text)
        {
            text = "";
            try
            {
                Clipboard.Clear();
                uint copySeq = N.GetClipboardSequenceNumber();
                System.Threading.Thread.Sleep(80);
                PasteCtrlKey(0x41, 100); // Ctrl+A
                System.Threading.Thread.Sleep(150);
                PasteCtrlKey(0x43, 100); // Ctrl+C
                System.Threading.Thread.Sleep(230);
                // 序列号不变说明复制命令没有更新剪贴板。此时无法区分“输入框为空”和
                // “Ctrl+C 根本没生效”，必须返回失败让调用方中止，不能把空文本当成空草稿。
                if (N.GetClipboardSequenceNumber() == copySeq) return false;
                if (Clipboard.ContainsText()) text = Clipboard.GetText() ?? "";
                return true;
            }
            catch { return false; }
        }

        bool DeliverPasteCore(AgentRuntime a, string text)
        {
            if (a == null) return false;
            string key = a.Cfg.name;
            DateTime tp = DateTime.Now;
            Action<string> S = delegate(string s) { PasteLog("step " + s + " +" + (int)((DateTime.Now - tp).TotalMilliseconds) + "ms"); };
            if (a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd))
            {
                a.Prune();
                IntPtr back = a.AliveFallback();
                if (back != IntPtr.Zero) a.Hwnd = back;
                else
                {
                    WinInfo w = FindWin(a, true);
                    if (w != null) Bind(a, w);
                }
            }
            if (a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd))
            {
                PasteLog("deliver -> " + key + " 没找到窗口，跳过");
                return false;
            }
            // Trae 必须对当前 Agent 聊天窗口做过校准；默认坐标不代表 IDE 或其他项目可投递
            if (!TraeDeliveryReady(a, true)) return false;
            string memoKey = ClickMemoKey(a);
            S("win");
            if (active != a)
            {
                AgentRuntime old = active;
                active = a;
                bar.ActiveIndex = rt.IndexOf(a);
                bar.Invalidate();
                if (old != null) HideWindow(old);
            }
            a.Detached = false;
            ShowWindow_(a);
            N.AllowSetForegroundWindow(-1);
            // 自动投递常由后台定时器触发，单用 SetForegroundWindow 可能被前台锁拒绝；
            // 复用窗口接管流程的前台线程附着逻辑，避免“窗口可见但键盘仍发给别的程序”
            N.ForceForeground(a.Hwnd);
            Application.DoEvents();
            System.Threading.Thread.Sleep(400);
            S("show");
            if (!TargetForeground(a))
            {
                PasteLog("deliver abort -> " + key + " 目标客户端未处于前台，禁止发送按键");
                return false;
            }

            // 一次投递内本地探测多个高度（零 token、无副作用）：先按校准点，再依次往上换档。
            // 每档都"点一下 → 粘贴 → Ctrl+A/Ctrl+C 读回比对"，只有文本真的进了输入框才按回车发送，
            // 所以点空、点到聊天区都不会把内容发出去。
            bool trae = IsTrae(a);
            double baseRx = trae ? a.CalibratedBoxX : (a.Cfg.boxX > 0 ? a.Cfg.boxX : 0.5);
            double baseRy = trae ? a.CalibratedBoxY : (a.Cfg.boxY > 0 ? a.Cfg.boxY : 0.905);
            double[] cand = trae
                ? new double[] { baseRy } // Trae 只点已确认的聊天输入框，不向其他区域试探
                : new double[] { baseRy, baseRy - 0.14, baseRy - 0.28, baseRy - 0.42 };
            string want = NormText(text);
            bool landed = false;
            Point pt = Point.Empty;
            for (int ci = 0; ci < cand.Length; ci++)
            {
                double ry = Math.Max(0.30, cand[ci]);
                N.RECT wr = new N.RECT();
                bool hasRect = N.GetWindowRect(a.Hwnd, out wr) && wr.Right > wr.Left && wr.Bottom > wr.Top;
                Point expected = Point.Empty;
                if (hasRect)
                    expected = new Point(wr.Left + (int)((wr.Right - wr.Left) * baseRx), wr.Top + (int)((wr.Bottom - wr.Top) * ry));
                // 缓存只在同一 HWND 且窗口位置/大小未变时使用；移动、缩放后必须重新计算
                if (ci == 0 && clickMemo.ContainsKey(memoKey) && hasRect &&
                    Math.Abs(clickMemo[memoKey].X - expected.X) <= 2 &&
                    Math.Abs(clickMemo[memoKey].Y - expected.Y) <= 2)
                    pt = clickMemo[memoKey];
                else
                {
                    if (hasRect) pt = expected;
                    else
                    {
                        Rectangle cr2 = ContentScreenRect();
                        pt = new Point(cr2.Left + (int)(cr2.Width * baseRx), cr2.Top + (int)(cr2.Height * ry));
                    }
                    if (ci == 0) clickMemo[memoKey] = pt;
                }
                S("pt" + ci);
                PasteClick(pt.X, pt.Y);
                S("click" + ci);
                N.ForceForeground(a.Hwnd);
                System.Threading.Thread.Sleep(220);
                S("fg" + ci);
                if (!TargetForeground(a))
                {
                    PasteLog("deliver abort -> " + key + " 点击后前台窗口已改变，停止后续按键");
                    return false;
                }
                string existing;
                bool canReadExisting = TryReadFocusedText(a.Hwnd, out existing);
                if (!canReadExisting) canReadExisting = TryReadSelectedText(out existing);
                if (!canReadExisting)
                {
                    PasteLog("deliver abort -> " + key + " 无法确认焦点区域是否为空，停止粘贴");
                    // 回退读回可能已经执行过 Ctrl+A；即使读取失败也要收起选区，避免用户随后输入覆盖草稿
                    PasteEndKey();
                    return false;
                }
                if (NormText(existing).Length > 0)
                {
                    PasteLog("deliver abort -> " + key + " 焦点区域已有内容，可能是草稿或正文；不覆盖、不回车");
                    PasteEndKey();
                    return false;
                }
                try { Clipboard.SetText(text == null ? "" : text); }
                catch (Exception ex) { PasteLog("deliver 剪贴板失败 " + ex.Message); return false; }
                S("clip" + ci);
                PasteCtrlV();
                System.Threading.Thread.Sleep(480);
                S("paste" + ci);
                // 清空预置文本再读回：否则点空时 Ctrl+C 不改变剪贴板，会把旧文本误判为粘贴成功
                try { Clipboard.Clear(); }
                catch (Exception ex) { PasteLog("deliver 清空剪贴板失败 " + ex.Message); return false; }
                // 落地校验：优先直接读取焦点输入框，避免 Ctrl+C 模拟失效造成误判和重复粘贴；
                // 读不到时才回退到 Ctrl+A/C 剪贴板读回。
                try
                {
                    string probe = null;
                    bool hasProbeText = false;
                    bool readDirect = TryReadFocusedText(a.Hwnd, out probe);
                    if (readDirect)
                    {
                        hasProbeText = NormText(probe).Length > 0;
                    }
                    else
                    {
                        uint beforeCopy = N.GetClipboardSequenceNumber();
                        PasteCtrlKey(0x41, 100); // Ctrl+A
                        System.Threading.Thread.Sleep(150);
                        PasteCtrlKey(0x43, 100); // Ctrl+C
                        System.Threading.Thread.Sleep(230);
                        if (N.GetClipboardSequenceNumber() == beforeCopy)
                        {
                            // 粘贴后无法读回校验：必须停止，不能换一个点击位置再粘同一段文本。
                            PasteLog("deliver abort -> " + key + " 粘贴后复制读回未更新剪贴板，无法确认落地");
                            PasteEndKey();
                            return false;
                        }
                        try
                        {
                            hasProbeText = Clipboard.ContainsText();
                            if (hasProbeText) probe = Clipboard.GetText();
                        }
                        catch { }
                    }
                    string got = NormText(probe);
                    landed = want.Length > 0 && (got == want || (got.Length >= 40 && want.IndexOf(got.Substring(0, 40)) >= 0));
                    if (!landed)
                    {
                        // 读回非空但不是刚投递的文本：可能是用户原有草稿，也可能是焦点在别处。
                        // 一律不删除、不继续点击其他区域，避免破坏未发送内容。
                        bool uncertain = hasProbeText && got.Length > 0;
                        if (uncertain)
                        {
                            PasteLog("deliver abort -> " + key + " 读回到非预期文本，可能存在原草稿；不清理、不回车");
                            PasteEndKey();
                            return false;
                        }
                    }
                }
                catch (Exception ex) { PasteLog("deliver verify fail " + ex.Message); return false; }
                S("verify" + ci);
                if (landed) { PasteLog("deliver hit -> " + key + " ry=" + ry.ToString("0.###") + " click=" + pt.X + "," + pt.Y); break; }
                // 只有读回为空才允许换一档；不再对未知编辑区执行 Ctrl+A / Delete
                PasteLog("deliver miss -> " + key + " ry=" + ry.ToString("0.###") + " click=" + pt.X + "," + pt.Y);
            }
            if (!landed)
            {
                PasteLog("deliver MISS -> " + key + " 候选位置都未通过输入框校验，本次不发");
                PasteEndKey();
                return false;
            }
            PasteEndKey();
            System.Threading.Thread.Sleep(80);
            // 回车发送与粘贴一样走显式 keybd_event，避免 SendKeys 留下修饰键或受输入法状态影响
            try { PasteEnter(false); }
            catch (Exception ex)
            {
                PasteLog("deliver enter fail " + ex.Message);
                return false;
            }
            S("enter");
            System.Threading.Thread.Sleep(400);
            PasteLog("deliver -> " + key + " click=" + pt.X + "," + pt.Y + " fgpid=" + N.ForegroundPid() + " landed=1");
            return true;
        }

        static string NormText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\u00a0", " ").Trim();
        }

        void SendClipboardTo(AgentRuntime target, AgentRuntime self)
        {
            if (target == null || !Bus.Ready) return;
            string txt = "";
            try { if (Clipboard.ContainsText()) txt = Clipboard.GetText(); }
            catch { }
            txt = txt ?? "";
            if (txt.Trim().Length == 0)
            {
                MessageBox.Show(this, "剪贴板里没有文字。先把要发的内容复制一下，再来发。", "协同");
                return;
            }
            string to = Bus.IdOfCfg(target.Cfg);
            string from = self != null ? Bus.IdOfCfg(self.Cfg)
                : (active != null ? Bus.IdOfCfg(active.Cfg) : "");
            string subj = txt.Replace("\r", "").Split('\n')[0];
            if (subj.Length > 40) subj = subj.Substring(0, 40) + "…";
            BusMsg m = Bus.Send(from, to, "task", subj, txt, null, "");
            if (m == null)
            {
                MessageBox.Show(this, "写总线失败：\r\n" + (Bus.Root.Length > 0 ? Bus.Root : "（bus 目录不可用）"), "协同");
                return;
            }
            RefreshUnread();
            if (MessageBox.Show(this,
                "已写进 " + Bus.NameOf(to) + " 的收件箱（" + target.Unread + " 条未读）。\r\n\r\n" +
                "现在把这条内容粘到它的输入框吗？粘进去不会自动发送，你检查完自己回车。",
                "协同", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            PasteInto(target, txt);
        }

        // 测试钩子用：和「把剪贴板内容发给」同一条路径，只是不弹确认框
        void CoopTestSend(AgentRuntime target, bool doPaste)
        {
            if (target == null || !Bus.Ready) return;
            string txt = "";
            try { if (Clipboard.ContainsText()) txt = Clipboard.GetText(); }
            catch { }
            if (txt.Trim().Length == 0) return;
            string to = Bus.IdOfCfg(target.Cfg);
            string from = "";
            for (int i = 0; i < rt.Count; i++)
                if (rt[i] != target) { from = Bus.IdOfCfg(rt[i].Cfg); break; }
            string subj = txt.Replace("\r", "").Split('\n')[0];
            if (subj.Length > 40) subj = subj.Substring(0, 40) + "…";
            BusMsg m = Bus.Send(from, to, "task", subj, txt, null, "");
            RefreshUnread();
            if (doPaste && m != null) PasteInto(target, txt);
        }

        void PasteLatestTo(AgentRuntime a)
        {
            PasteLatestTo(a, false);
        }

        void PasteLatestTo(AgentRuntime a, bool send)
        {
            if (a == null) return;
            BusMsg m = Bus.LatestUnread(Bus.IdOfCfg(a.Cfg));
            if (m == null)
            {
                MessageBox.Show(this, "收件箱里没有未读消息。", "协同");
                return;
            }
            if (!send) PasteInto(a, m.body);
            else
            {
                List<BusMsg> one = new List<BusMsg>();
                one.Add(m);
                lastDeliverAt[Bus.IdOfCfg(a.Cfg)] = DateTime.Now;
                clickMemo.Remove(ClickMemoKey(a));   // 手动投递：仅清当前窗口缓存，不影响其他 Trae 窗口
                DeliverBatch(a, one, false);
            }
        }

        // 把文本放进目标应用的输入框：切标签 → 抢前台 → 写剪贴板 → Ctrl+V
        // 默认只粘贴不回车：粘完由人检查再发送；send=true 时粘完直接回车，让它自己的 agent 开始跑
        void PasteInto(AgentRuntime a, string text)
        {
            PasteInto(a, text, 0, false);
        }

        void PasteInto(AgentRuntime a, string text, bool send)
        {
            PasteInto(a, text, 0, send);
        }

        void PasteInto(AgentRuntime a, string text, int attempt)
        {
            PasteInto(a, text, attempt, false);
        }

        void PasteInto(AgentRuntime a, string text, int attempt, bool send)
        {
            if (a == null) return;
            // 窗口丢了就先找回来：退回到还活着的旧窗口，或认领一个没人管的同类窗口
            if (a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd))
            {
                a.Prune();
                IntPtr back = a.AliveFallback();
                if (back != IntPtr.Zero) a.Hwnd = back;
                else
                {
                    WinInfo w = FindWin(a, true);
                    if (w != null) { Bind(a, w); if (agent_active(a)) ShowWindow_(a); }
                }
            }
            if (a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd))
            {
                // 第一次找不到窗口就先把它唤起来（Electron 的二次启动会把已有实例的主窗口显示出来），
                // 2.5 秒后再试一次；还不行才提示，绝不猜着粘。
                if (attempt == 0)
                {
                    Launch(a);
                    System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer();
                    retry.Interval = 2500;
                    retry.Tick += delegate
                    {
                        retry.Stop();
                        retry.Dispose();
                        PasteInto(a, text, 1, send);
                    };
                    retry.Start();
                    return;
                }
                MessageBox.Show(this, "没找到 " + Bus.NameOf(Bus.IdOfCfg(a.Cfg)) +
                    " 的窗口，正在唤起它的主窗口。\r\n等界面出来后，再点一次「粘到输入框」。", "协同");
                return;
            }
            if (active != a)
            {
                AgentRuntime old = active;
                active = a;
                bar.ActiveIndex = rt.IndexOf(a);
                bar.Invalidate();
                if (old != null) HideWindow(old);
            }
            a.Detached = false;
            ShowWindow_(a);
            N.AllowSetForegroundWindow(-1);
            N.SetForegroundWindow(a.Hwnd);
            Application.DoEvents();
            System.Threading.Thread.Sleep(600);
            // 先点一下输入框，让客户端自己的输入框拿到焦点（Electron 的输入框不会自动聚焦，
            // 焦点还停在宿主时 Ctrl+V 会被宿主吃掉）。
            // 优先用 UI Automation 精确找到输入框（WorkBuddy 这类欢迎页把输入框放在中间的客户端靠它）；
            // 拿不到（比如 Trae 没开无障碍树）就退回“内容区底部正中那一块”——对话界面输入框都在那儿。
            Rectangle box;
            int cx, cy;
            bool uia = TryFindInputBox(a.Hwnd, out box, 900);
            if (uia) { cx = box.Left + box.Width / 2; cy = box.Top + box.Height / 2; }
            else
            {
                Rectangle cr = ContentScreenRect();
                cx = cr.Left + cr.Width / 2;
                cy = cr.Top + cr.Height - Px(72);
            }
            PasteClick(cx, cy);
            // 点完再抢一次前台，确保接下来的按键真的落到目标窗口
            N.SetForegroundWindow(a.Hwnd);
            System.Threading.Thread.Sleep(250);
            try { Clipboard.SetText(text == null ? "" : text); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "写剪贴板失败：" + ex.Message + "\r\n你可以用「复制到剪贴板」再手动粘贴。", "协同");
                return;
            }
            PasteCtrlV();
            System.Threading.Thread.Sleep(350);
            // 能读到输入框内容就核对一下；没粘上时补一次（只补一次，不反复重试）
            string got = TryReadInputValue(a.Hwnd, 900);
            string head = (text == null || text.Length == 0) ? "" : text.Substring(0, Math.Min(10, text.Length));
            bool ok = head.Length == 0 || (got != null && got.IndexOf(head, StringComparison.Ordinal) >= 0);
            if (!ok && uia && text != null && text.Length > 0)
            {
                PasteClick(cx, cy);
                System.Threading.Thread.Sleep(300);
                N.keybd_event(0x11, 0, 0, IntPtr.Zero);
                N.keybd_event(0x41, 0, 0, IntPtr.Zero);
                System.Threading.Thread.Sleep(40);
                N.keybd_event(0x41, 0, 2, IntPtr.Zero);
                N.keybd_event(0x11, 0, 2, IntPtr.Zero);
                System.Threading.Thread.Sleep(80);
                N.keybd_event(0x2E, 0, 0, IntPtr.Zero);
                System.Threading.Thread.Sleep(40);
                N.keybd_event(0x2E, 0, 2, IntPtr.Zero);
                System.Threading.Thread.Sleep(200);
                PasteCtrlV();
                System.Threading.Thread.Sleep(350);
                got = TryReadInputValue(a.Hwnd, 900);
                ok = got != null && got.IndexOf(head, StringComparison.Ordinal) >= 0;
            }
            PasteLog("paste -> " + a.Cfg.name + " hwnd=" + a.Hwnd + " uia=" + uia + " click=" + cx + "," + cy +
                " fgpid=" + N.ForegroundPid() + " ok=" + ok + " send=" + send + " got='" +
                (got == null ? "" : (got.Length > 30 ? got.Substring(0, 30) : got)).Replace("\r", " ").Replace("\n", " ") + "'");

            // send=true：粘完直接回车，把消息真的发出去（不然对方 agent 永远不知道有事要做）
            if (send)
            {
                if (!ok)
                {
                    PasteLog("send skipped: paste not verified");
                    return;
                }
                PasteEnter(false);
                System.Threading.Thread.Sleep(700);
                if (uia && text != null && text.Length > 0)
                {
                    string after = TryReadInputValue(a.Hwnd, 900);
                    if (after != null && after.IndexOf(head, StringComparison.Ordinal) >= 0)
                    {
                        // 这个客户端的 Enter 只是换行，改用 Ctrl+Enter 发送
                        PasteEnter(true);
                        System.Threading.Thread.Sleep(500);
                        after = ReadInputValue(a.Hwnd);
                    }
                    bool sent = after == null || after.IndexOf(head, StringComparison.Ordinal) < 0;
                    PasteLog("send -> " + a.Cfg.name + " sent=" + sent + " left='" +
                        (after == null ? "" : (after.Length > 30 ? after.Substring(0, 30) : after)) + "'");
                }
                else PasteLog("send -> " + a.Cfg.name + " enter (no uia verify)");
            }
        }

        // 回车（ctrl=true 时 Ctrl+Enter）
        void PasteEnter(bool ctrl)
        {
            ReleasePasteModifiers();
            if (ctrl) N.keybd_event(0x11, 0, 0, IntPtr.Zero);
            N.keybd_event(0x0D, 0, 0, IntPtr.Zero);
            System.Threading.Thread.Sleep(40);
            N.keybd_event(0x0D, 0, 2, IntPtr.Zero);
            if (ctrl) N.keybd_event(0x11, 0, 2, IntPtr.Zero);
            ReleasePasteModifiers();
        }

        void PasteClick(int x, int y)
        {
            N.SetCursorPos(x, y);
            N.mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
            System.Threading.Thread.Sleep(30);
            N.mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
            System.Threading.Thread.Sleep(800);
        }

        // Ctrl+V（0x11=Ctrl，0x56=V）；keybd_event 比 SendKeys 更少受输入法状态影响
        void PasteCtrlV()
        {
            // 先松开所有修饰键，再执行完整 Ctrl+V，避免上一次 SendKeys 留下卡住的 Ctrl
            PasteCtrlKey(0x56, 60);
        }

        // UIA 在宿主进程里可能一卡就是几十秒（Chromium 没开无障碍树），所以放到后台线程里调，
        // 超时就当没找到、退回几何位置，绝不阻塞界面。
        bool TryFindInputBox(IntPtr hwnd, out Rectangle rect, int ms)
        {
            rect = Rectangle.Empty;
            Rectangle r = Rectangle.Empty;
            bool ok = false;
            try
            {
                System.Threading.Thread t = new System.Threading.Thread(delegate() { ok = FindInputBox(hwnd, out r); });
                t.IsBackground = true;
                t.Start();
                if (!t.Join(ms)) return false;
                rect = r;
                return ok;
            }
            catch { return false; }
        }

        string TryReadInputValue(IntPtr hwnd, int ms)
        {
            string v = "";
            try
            {
                System.Threading.Thread t = new System.Threading.Thread(delegate() { v = ReadInputValue(hwnd); });
                t.IsBackground = true;
                t.Start();
                if (!t.Join(ms)) return "";
                return v;
            }
            catch { return ""; }
        }

        // 用 UI Automation 找目标窗口里面积最大的可见 Edit 控件（= 输入框）。Chromium 没开无障碍树时会返回 false
        bool FindInputBox(IntPtr hwnd, out Rectangle rect)
        {
            rect = Rectangle.Empty;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root == null) return false;
                Condition c = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
                AutomationElementCollection els = root.FindAll(TreeScope.Descendants, c);
                double best = 0;
                for (int i = 0; i < els.Count; i++)
                {
                    AutomationElement e = els[i];
                    if (e.Current.IsOffscreen) continue;
                    System.Windows.Rect r = e.Current.BoundingRectangle;
                    if (r.Width <= 0 || r.Height <= 0) continue;
                    double area = r.Width * r.Height;
                    if (area > best)
                    {
                        best = area;
                        rect = new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
                    }
                }
                return best > 0;
            }
            catch { return false; }
        }

        // 读取当前焦点控件文本。Win32 能读时不需要 Ctrl+A/C，既不会改变选区，
        // 也避免某些 Chromium/远程桌面环境对模拟 Ctrl+C 不响应而导致重复粘贴。
        bool TryReadFocusedText(IntPtr hwnd, out string text)
        {
            text = "";
            try
            {
                uint pid;
                uint tid = N.GetWindowThreadProcessId(hwnd, out pid);
                N.GUITHREADINFO info = new N.GUITHREADINFO();
                info.cbSize = Marshal.SizeOf(typeof(N.GUITHREADINFO));
                if (tid == 0 || !N.GetGUIThreadInfo(tid, ref info) || info.hwndFocus == IntPtr.Zero)
                    return false;
                IntPtr focus = info.hwndFocus;

                // 这里不调用 UIA TextPattern：Chromium 的无障碍文本读取曾可能卡住几十秒。
                // 跨进程使用带超时的 SendMessageTimeout，目标卡死时不能拖死宿主投递线程。
                IntPtr msgLen;
                if (N.SendMessageTimeout(focus, N.WM_GETTEXTLENGTH, IntPtr.Zero, null,
                    N.SMTO_ABORTIFHUNG, 300, out msgLen) == IntPtr.Zero) return false;
                int len = msgLen.ToInt32();
                if (len < 0) len = 0;
                if (len > 0)
                {
                    StringBuilder sb = new StringBuilder(len + 2);
                    IntPtr copied;
                    if (N.SendMessageTimeout(focus, N.WM_GETTEXT, (IntPtr)(len + 2), sb,
                        N.SMTO_ABORTIFHUNG, 500, out copied) == IntPtr.Zero) return false;
                    if (copied.ToInt32() > 0 || sb.Length > 0) { text = sb.ToString(); return true; }
                    return false;
                }

                // 空 Edit 也必须返回“读取成功且为空”，不能把“读不到”误当空输入框
                StringBuilder cls = new StringBuilder(256);
                if (N.GetClassName(focus, cls, cls.Capacity) > 0 &&
                    cls.ToString().IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                return false;
            }
            catch { return false; }
        }

        // 读输入框当前内容（能读就用来核对粘贴是否真的进去了；读不到返回空）
        string ReadInputValue(IntPtr hwnd)
        {
            try
            {
                AutomationElement root = AutomationElement.FromHandle(hwnd);
                if (root == null) return "";
                Condition c = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
                AutomationElementCollection els = root.FindAll(TreeScope.Descendants, c);
                for (int i = 0; i < els.Count; i++)
                {
                    object vp = null;
                    if (!els[i].TryGetCurrentPattern(ValuePattern.Pattern, out vp)) continue;
                    try
                    {
                        string v = ((ValuePattern)vp).Current.Value;
                        if (v != null && v.Length > 0) return v;
                    }
                    catch { }
                }
            }
            catch { }
            return "";
        }

        // 粘贴诊断日志（只在 COOPTEST 或 AGENTHUB_PASTELOG=1 时写，平时不落盘）
        void PasteLog(string s)
        {
            if (Environment.GetEnvironmentVariable("AGENTHUB_COOPTEST") == null &&
                Environment.GetEnvironmentVariable("AGENTHUB_PASTELOG") != "1") return;
            try
            {
                string p = Path.Combine(Application.StartupPath, "paste.log");
                File.AppendAllText(p, DateTime.Now.ToString("HH:mm:ss ") + s + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        bool agent_active(AgentRuntime a) { return active == a; }

        // 进程名：配置里显式写了就用它，否则从 exe 路径里取；都没有就空
        static string ProcOf(AgentCfg c)
        {
            if (c == null) return "";
            if (!string.IsNullOrEmpty(c.procName)) return c.procName;
            try { return Path.GetFileNameWithoutExtension(c.exe ?? ""); }
            catch { return ""; }
        }

        static bool IsTrae(AgentRuntime a)
        {
            if (a == null || a.Cfg == null) return false;
            // 不依赖可修改的显示名：规范 busId、进程名和真实 exe 任一能确认即可
            if (Bus.IdOfCfg(a.Cfg) == "trae") return true;
            if (ProcOf(a.Cfg).IndexOf("trae", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            try
            {
                string exe = a.Cfg.exe ?? "";
                if (exe.Length == 0 && a.Pid > 0) exe = N.ExeOfPid(a.Pid);
                return Path.GetFileNameWithoutExtension(exe).IndexOf("trae", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        static string ClickMemoKey(AgentRuntime a)
        {
            // 显示名可以随意改；缓存按稳定 busId + 窗口句柄隔离，避免改名后误用旧坐标
            return Bus.IdOfCfg(a.Cfg) + "@" + a.Hwnd.ToInt64().ToString("X");
        }

        bool TraeDeliveryReady(AgentRuntime a, bool notify)
        {
            if (!IsTrae(a)) return true;
            bool validWindow = a.Hwnd != IntPtr.Zero && N.IsWindow(a.Hwnd);
            DockWin current = validWindow ? a.Find(a.Hwnd) : null;
            if (current != null && ReferenceEquals(a.CalibratedDock, current) &&
                a.CalibratedBoxX > 0 && a.CalibratedBoxX <= 1 &&
                a.CalibratedBoxY > 0 && a.CalibratedBoxY <= 1) return true;
            if (!notify || current == null || ReferenceEquals(a.CalibrationNoticeDock, current)) return false;
            a.CalibrationNoticeDock = current;
            MessageBox.Show(this,
                "为避免把任务写进 IDE，当前 Trae 窗口还没有确认聊天输入框。\r\n\r\n" +
                "请先在 Trae 里打开 Agent 聊天界面；如果宿主接入了其他窗口，通过右键 Trae 标签 →「这个应用的其他窗口」手动选择。\r\n" +
                "然后打开「协同」→「校准当前 Trae 聊天输入框」。\r\n\r\n" +
                "校准前不会粘贴或回车，消息会保留在收件箱。",
                "Trae 安全投递", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        // exe 自愈：配置里的 exe 为空或已失效（换机器、装到别的目录、版本升级换了路径）时，
        // 按进程名从正在跑的进程里把真实 exe 路径找回来并写回 agents.json。
        // 所以 agents.json 里可以完全不出现绝对路径，装在哪台机器都能自己认。
        void ResolveExe(AgentCfg c)
        {
            if (c == null) return;
            if (!string.IsNullOrEmpty(c.exe) && File.Exists(c.exe)) return;
            string pn = ProcOf(c);
            if (pn.Length == 0) return;
            string found = Wins.FindExeByProcess(pn);
            if (found.Length == 0) return;
            string old = c.exe == null ? "" : c.exe;
            c.exe = found;
            if (!string.Equals(old, found, StringComparison.OrdinalIgnoreCase))
            {
                try { SaveCfg(); } catch { }
                PasteLog("resolve exe " + c.name + " -> " + found);
            }
        }

        // 找窗口：先照老办法找可见窗口；找不到时允许翻出“被客户端藏起来/收到托盘”的主窗口
        // （Trae CN 关窗后会把主窗口 hide 掉而进程常驻，IsWindowVisible=false，老逻辑因此永远找不到）
        WinInfo FindWin(AgentRuntime a, bool allowHidden)
        {
            if (a == null) return null;
            ResolveExe(a.Cfg);
            WinInfo w = Wins.ForExe(a.Cfg.exe, a.Cfg.cls, a.Cfg.titleLike, a.Cfg.procName);
            if (w != null || !allowHidden) return w;
            string bn = ProcOf(a.Cfg);
            if (bn == null || bn.Length == 0) return null;
            List<Process> ps = new List<Process>();
            try { ps.AddRange(Process.GetProcessesByName(bn)); } catch { }
            WinInfo best = null;
            for (int i = 0; i < ps.Count; i++)
            {
                List<WinInfo> ws = Wins.ListByPid(ps[i].Id, true);
                for (int k = 0; k < ws.Count; k++)
                {
                    WinInfo c = ws[k];
                    if (!c.Cls.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) continue;
                    if (c.Title.Length == 0) continue;
                    // Trae 的插件悬浮窗不是主界面
                    if (c.Title.StartsWith("AI__plugin", StringComparison.OrdinalIgnoreCase)) continue;
                    if (a.Cfg.titleLike.Length > 0 && c.Title.StartsWith(a.Cfg.titleLike, StringComparison.OrdinalIgnoreCase)) return c;
                    if (best == null) best = c;
                }
            }
            return best;
        }

        // 在同一个应用的多个窗口之间切换（例如 Trae 切换 Agent 模式后多出来的窗口）
        void SwitchTo(AgentRuntime a, IntPtr h)
        {
            if (!N.IsWindow(h)) return;
            if (a.Find(h) == null) return;
            IntPtr old = a.Hwnd;
            a.Hwnd = h;
            if (old != IntPtr.Zero && old != h && N.IsWindow(old)) N.ShowWindow(old, N.SW_HIDE);
            if (active == a) ShowWindow_(a);
            bar.Invalidate();
            content.Invalidate();
        }

        Point MousePositionOnBar(int index)
        {
            return Cursor.Position;
        }

        // ------------------------------------------------ 添加/设置
        void OnAddClick(object sender, EventArgs e)
        {
            using (AddAgentDialog d = new AddAgentDialog(cfg.agents, S))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                for (int i = 0; i < d.Result.Count; i++)
                {
                    AgentCfg a = d.Result[i];
                    bool dup = false;
                    for (int k = 0; k < cfg.agents.Count; k++)
                        if (string.Equals(cfg.agents[k].exe, a.exe, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    if (dup) continue;
                    cfg.agents.Add(a);
                }
                BuildRuntime();
                if (active == null && rt.Count > 0) { active = rt[0]; bar.ActiveIndex = 0; }
                SaveCfg();
            }
            if (active != null && active.Hwnd != IntPtr.Zero) Raise(active.Hwnd);
        }

        void OnCoopClick(object sender, EventArgs e)
        {
            Dictionary<string, string> statuses = new Dictionary<string, string>();
            statuses["trae"] = ConnectorStatus("trae");
            statuses["doubao"] = ConnectorStatus("doubao");
            statuses["workbuddy"] = ConnectorStatus("workbuddy");

            CoopCenterPopup popup = new CoopCenterPopup(rt, statuses, cfg.coopEnabled, cfg.autoDeliver, S);
            popup.CoopChanged += delegate(bool on)
            {
                cfg.coopEnabled = on;
                if (!on) pending.Clear();
                SaveCfg();
                RefreshUnread();
            };
            popup.AutoDeliverChanged += delegate(bool on)
            {
                cfg.autoDeliver = on;
                if (!on) pending.Clear();
                SaveCfg();
            };
            popup.AgentAutoDeliverChanged += delegate(AgentRuntime a, bool on)
            {
                a.Cfg.autoDeliver = on;
                SaveCfg();
            };
            popup.InstallRequested += InstallConnector;
            popup.ProjectCenterRequested += delegate
            {
                using (ProjectCenterForm form = new ProjectCenterForm(cfg.projects, cfg.windowBindings, rt, S, delegate
                {
                    SaveCfg();
                    RefreshUnread();
                }, workflowEngine, AppPaths.DataDir, CheckProjectDeletion))
                {
                    form.ShowDialog(this);
                }
            };
            popup.SelfCheckRequested += CoopSelfCheck;
            popup.OpenBusRequested += delegate
            {
                if (!Bus.Ready) { MessageBox.Show(this, "总线目录当前不可用，请检查写入权限。", "协同中心"); return; }
                try { Process.Start("explorer.exe", "\"" + Bus.Root + "\""); }
                catch (Exception ex) { MessageBox.Show(this, "打不开总线目录：" + ex.Message, "协同中心"); }
            };
            popup.ShowAt(bar.PointToScreen(new Point(bar.Width - Px(46), bar.Height - Px(4))));
            popup.Show();
        }

        static string ConnectorStatus(string id)
        {
            if (id == "trae")
            {
                try
                {
                    string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Trae CN", "User", "mcp.json");
                    if (!File.Exists(file)) return "MCP · 未配置";
                    Dictionary<string, object> root = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object>;
                    object serversObj;
                    if (root == null || !root.TryGetValue("mcpServers", out serversObj)) return "MCP · 未配置";
                    Dictionary<string, object> servers = serversObj as Dictionary<string, object>;
                    object entryObj;
                    if (servers == null || !servers.TryGetValue("agenthub", out entryObj)) return "MCP · 未配置";
                    Dictionary<string, object> entry = entryObj as Dictionary<string, object>;
                    object commandObj;
                    string command = entry != null && entry.TryGetValue("command", out commandObj) ? commandObj as string : "";
                    string expected = Path.Combine(Application.StartupPath, "AgentHubMcp.exe");
                    return string.Equals(command, expected, StringComparison.OrdinalIgnoreCase) ? "MCP · 已配置" : "MCP · 需要修复";
                }
                catch { return "MCP · 读取异常"; }
            }
            string skill = id == "doubao"
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Doubao", "User Data", "Default", ".doubao", "agent_mode", "workspace", ".user_skills", "agenthub-bus", "SKILL.md")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy", "skills", "agenthub-bus", "SKILL.md");
            return File.Exists(skill) ? "Skill · 已安装" : "Skill · 未安装";
        }

        void InstallConnector(string id)
        {
            string script = Path.Combine(Application.StartupPath, "install.ps1");
            if (!File.Exists(script)) { MessageBox.Show(this, "当前目录缺少 install.ps1，无法配置连接器。", "协同中心"); return; }
            string args = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"";
            if (id == "trae") args += " -SkipSkill";
            else args += " -SkipTrae -SkillTarget " + (id == "doubao" ? "Doubao" : "WorkBuddy");
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", args);
                psi.WorkingDirectory = Application.StartupPath;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex) { MessageBox.Show(this, "启动连接器配置失败：" + ex.Message, "协同中心"); }
        }

        void OnGearClick(object sender, EventArgs e)
        {
            SettingsPopup popup = new SettingsPopup(cfg.autoStart, Path.GetFileName(cfgPath), S);
            popup.AutoStartChanged += delegate
            {
                cfg.autoStart = popup.AutoStart;
                SaveCfg();
                if (cfg.autoStart) { for (int i = 0; i < rt.Count; i++) Launch(rt[i]); }
            };
            popup.AddAgentRequested += delegate { OnAddClick(null, EventArgs.Empty); };
            popup.ExitRequested += delegate { Close(); };

            // 弹层右缘与顶栏按钮区对齐，并自动处理屏幕边缘，避免菜单被裁切
            Point anchor = bar.PointToScreen(new Point(bar.Width - Px(12), Px(48)));
            popup.ShowAt(this, anchor);
        }

        // ------------------------------------------------ 启动与绑定
        void Launch(AgentRuntime a)
        {
            if (a.Starting) return;
            // 换机器/装到别的目录时 exe 可能是空的：先按进程名找，找不到就让用户选一次程序
            ResolveExe(a.Cfg);
            if (a.Cfg.exe == null || a.Cfg.exe.Length == 0 || !File.Exists(a.Cfg.exe))
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "选择 " + a.Cfg.name + " 的程序";
                    dlg.Filter = "程序 (*.exe)|*.exe";
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    a.Cfg.exe = dlg.FileName;
                    a.Cfg.procName = Path.GetFileNameWithoutExtension(dlg.FileName);
                    SaveCfg();
                    a.IconBmp = LoadIcon(a.Cfg.exe);
                }
            }
            try
            {
                // 先把“允许抢前台”的权限交出去，否则新客户端一创建就被工作台压在下面，点都点不到
                N.AllowSetForegroundWindow(-1);
                ProcessStartInfo psi = new ProcessStartInfo(a.Cfg.exe);
                psi.UseShellExecute = true;
                if (a.Cfg.args != null && a.Cfg.args.Length > 0) psi.Arguments = a.Cfg.args;
                Process p = Process.Start(psi);
                if (p != null) { try { N.AllowSetForegroundWindow(p.Id); } catch { } }
                a.Starting = true;
                a.StartPid = p != null ? p.Id : 0;
                a.StartAt = DateTime.Now;
                a.LaunchedByUs = true;   // 这次是点击工作台启动的，之后出现的窗口进程都算我们的
                // 记下这次启动的进程；顺手清掉已经退出的旧 pid，避免 pid 复用误判
                for (int i = a.Mine.Count - 1; i >= 0; i--) if (!AliveProc(a.Mine[i])) a.Mine.RemoveAt(i);
                if (a.StartPid > 0) RememberOwned(a.StartPid, a);
                a.Note = "";
                bar.Invalidate();
                content.Invalidate();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "启动失败：" + ex.Message, "启动失败");
            }
        }

        // ------------------------------------------------ 多账号（独立档案实例）
        static string ProfileDirOf(AgentCfg c)
        {
            if (c == null || c.args == null) return "";
            Match m = Regex.Match(c.args, "--user-data-dir=\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : "";
        }

        string NewProfileDir(string name)
        {
            string baseDir = "";
            try { baseDir = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "profiles"); }
            catch { baseDir = ""; }
            if (baseDir.Length == 0)
                baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentHub", "profiles");
            string slug = Regex.Replace(name, "[^0-9A-Za-z\\u4e00-\\u9fa5_-]+", "");
            if (slug.Length == 0) slug = "account";
            if (slug.Length > 20) slug = slug.Substring(0, 20);
            string dir = Path.Combine(baseDir, slug + "-" + DateTime.Now.ToString("MMddHHmmss"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        void CloneAsAccount(AgentRuntime a)
        {
            using (TextPrompt p = new TextPrompt("新窗口名称（它登录另一个账号）", a.Cfg.name + " · 账号2", S))
            {
                if (p.ShowDialog(this) != DialogResult.OK) return;
                string nm = p.Value.Trim();
                if (nm.Length == 0) return;
                CloneAsAccount(a, nm);
            }
        }

        void CloneAsAccount(AgentRuntime a, string nm)
        {
            string dir = NewProfileDir(nm);
            AgentCfg c = new AgentCfg();
            c.name = nm;
            c.busId = a.Cfg.busId;
            c.procName = a.Cfg.procName;
            // 账号克隆仍属于同一客户端类型，共享原总线邮箱；自动投递允许独立配置
            c.autoDeliver = a.Cfg.autoDeliver;
            c.exe = a.Cfg.exe;
            c.cls = a.Cfg.cls;
            c.titleLike = "";
            c.knownCls = new List<string>();
            if (a.Cfg.knownCls != null) c.knownCls.AddRange(a.Cfg.knownCls);
            string oldArgs = a.Cfg.args == null ? "" : a.Cfg.args.Trim();
            c.args = (oldArgs.Length > 0 ? oldArgs + " " : "") + "--user-data-dir=\"" + dir + "\"";
            cfg.agents.Add(c);
            BuildRuntime();
            SaveCfg();
            AgentRuntime nr = null;
            for (int i = 0; i < rt.Count; i++) if (rt[i].Cfg == c) { nr = rt[i]; break; }
            if (nr == null) return;
            nr.OwnPidOnly = true;
            AgentRuntime prev = active;
            active = nr;
            bar.ActiveIndex = rt.IndexOf(nr);
            bar.Invalidate();
            if (prev != null && prev != nr)
            {
                // 这些客户端（Trae / WorkBuddy）都是单实例的：旧实例还在，新实例的启动请求会被它吞掉，
                // 新窗口根本不会出现——这就是“点了另开账号窗口，结果什么都没有”的真正原因。
                // 所以这里先让旧实例体面退出，再用新档案目录启动，等于“换号”而不是“并行多开”。
                HideWindow(prev);
                int oldPid = prev.Pid;
                RequestExit(prev);
                WaitExitThenLaunch(nr, oldPid);
                return;
            }
            Launch(nr);
        }

        // 请求这个应用正常退出（Electron 收到 WM_CLOSE 会走自己的退出流程）
        void RequestExit(AgentRuntime a)
        {
            List<int> pids = new List<int>();
            for (int i = 0; i < a.Docks.Count; i++)
            {
                IntPtr h = a.Docks[i].H;
                if (!N.IsWindow(h)) continue;
                uint pid = 0;
                N.GetWindowThreadProcessId(h, out pid);
                if (pid > 0 && !pids.Contains((int)pid)) pids.Add((int)pid);
            }
            if (a.Pid > 0 && !pids.Contains(a.Pid)) pids.Add(a.Pid);
            for (int i = 0; i < a.Mine.Count; i++) if (AliveProc(a.Mine[i]) && !pids.Contains(a.Mine[i])) pids.Add(a.Mine[i]);
            for (int i = 0; i < pids.Count; i++)
            {
                try { Process.GetProcessById(pids[i]).CloseMainWindow(); }
                catch { }
            }
            a.Docks.Clear();
            a.Hwnd = IntPtr.Zero;
            a.Pid = 0;
            a.Starting = false;
        }

        // 等旧实例真的退干净再启动新实例，最多等 9 秒，超时就强关
        void WaitExitThenLaunch(AgentRuntime nr, int oldPid)
        {
            int ticks = 0;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 300;
            t.Tick += delegate
            {
                ticks++;
                bool alive = oldPid > 0 && AliveProc(oldPid);
                if (alive && ticks < 30) return;
                t.Stop();
                t.Dispose();
                if (alive)
                {
                    try { Process.GetProcessById(oldPid).Kill(); } catch { }
                    System.Threading.Thread.Sleep(800);
                }
                Launch(nr);
            };
            t.Start();
        }

        // 独立档案实例没起来自己的窗口：先看能不能捡一个没人认领的同类窗口，否则判定不支持
        WinInfo FreeWindowOf(AgentRuntime a)
        {
            string bn = ExeBase(a.Cfg);
            if (bn.Length == 0) return null;
            List<WinInfo> all = Wins.ListByProcName(bn, false);
            for (int i = 0; i < all.Count; i++)
            {
                WinInfo w = all[i];
                if (w.Rect.Right - w.Rect.Left < Px(320) || w.Rect.Bottom - w.Rect.Top < Px(220)) continue;
                if (N.GetOwner(w.H) != IntPtr.Zero) continue;
                bool used = false;
                for (int k = 0; k < rt.Count; k++)
                    if (rt[k] != a && rt[k].Pid == w.Pid && rt[k].Pid != 0) { used = true; break; }
                if (!used) return w;
            }
            return null;
        }

        void FailClone(AgentRuntime a)
        {
            string nm = a.Cfg.name;
            WinInfo free = FreeWindowOf(a);
            if (free != null) { Bind(a, free); if (active == a) ShowWindow_(a); return; }
            // 账号档案切换失败（客户端不认 --user-data-dir）：退回默认账号，别把整个标签删掉
            if (a.Cfg.accounts != null && a.Cfg.accounts.Count > 1)
            {
                MessageBox.Show(this,
                    "这个客户端不能单独用一份数据目录（被它自己的单实例锁拦住了），换不了账号。\r\n\r\n已经退回默认账号。",
                    "切换账号");
                SwitchAccount(a, DefaultAccount(a.Cfg));
                return;
            }
            string dir = ProfileDirOf(a.Cfg);
            RemoveAgent(a, false);
            if (dir.Length > 0 && Directory.Exists(dir))
            {
                try { if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir); } catch { }
            }
            MessageBox.Show(this,
                "这个客户端没有同时开两份（它不认 --user-data-dir，被自己的单实例锁拦住了）。\r\n\r\n" + nm + " 已经移除。",
                "多账号");
        }

        void RemoveAgent(AgentRuntime a, bool deleteProfile)
        {
            string dir = ProfileDirOf(a.Cfg);
            UnstyleAll(a);
            for (int i = 0; i < a.Docks.Count; i++)
                if (N.IsWindow(a.Docks[i].H)) N.ShowWindow(a.Docks[i].H, N.SW_SHOW);
            a.Docks.Clear();
            a.Hwnd = IntPtr.Zero;
            cfg.agents.Remove(a.Cfg);
            int idx = rt.IndexOf(a);
            if (idx >= 0) rt.RemoveAt(idx);
            if (active == a)
            {
                active = rt.Count > 0 ? rt[Math.Min(Math.Max(idx, 0), rt.Count - 1)] : null;
                bar.ActiveIndex = active != null ? rt.IndexOf(active) : -1;
                if (active != null) ShowWindow_(active);
            }
            bar.Items = rt;
            bar.Invalidate();
            content.Invalidate();
            SaveCfg();
            if (deleteProfile && dir.Length > 0 && Directory.Exists(dir))
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        // WorkBuddy：把当前账号的会话整行 + 正文复制到本机的留档区
        void WbArchiveNow(AgentRuntime a)
        {
            string baseDir = Path.GetDirectoryName(cfgPath);
            string msg;
            int n = Wb.Archive(baseDir, out msg);
            MessageBox.Show(this, msg, "WorkBuddy 会话副本", MessageBoxButtons.OK,
                n > 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        // WorkBuddy：把留档区里当前账号没有的会话写回本地，重启客户端后自动出现在列表里
        void WbSyncNow(AgentRuntime a)
        {
            string baseDir = Path.GetDirectoryName(cfgPath);
            string bn = ExeBase(a.Cfg);
            if (bn.Length > 0 && AnyAlive(bn))
            {
                DialogResult dr = MessageBox.Show(this,
                    "同步前要先退出 WorkBuddy，避免两边同时写库。\r\n\r\n点“确定”我帮你关掉它再继续。",
                    "WorkBuddy 会话副本", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (dr != DialogResult.OK) return;
                QuitClientForSwitch(a);
                System.Threading.Thread.Sleep(600);
            }
            if (bn.Length > 0 && AnyAlive(bn))
            {
                MessageBox.Show(this, "WorkBuddy 还在运行，请手动退出后再试。",
                    "WorkBuddy 会话副本", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            int skipped = 0;
            string msg;
            int n = Wb.Sync(baseDir, out skipped, out msg);
            MessageBox.Show(this, msg, "WorkBuddy 会话副本", MessageBoxButtons.OK,
                n >= 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        // ------------------------------------------------ 账号档案：切号不丢记录        // 一个客户端挂多份数据目录，每份对应一个登录账号。切号 = 关掉客户端 → 换目录 → 重新启动；
        // 切回旧档案时聊天记录、上下文、登录态都还在（服务端按账号分的，只有整份档案才是完整的一号）。

        static string BaseArgs(string args)
        {
            string a = args == null ? "" : args;
            return Regex.Replace(a, "\\s*--user-data-dir=\"[^\"]*\"", "").Trim();
        }

        static AccountCfg DefaultAccount(AgentCfg c)
        {
            if (c.accounts == null) c.accounts = new List<AccountCfg>();
            for (int i = 0; i < c.accounts.Count; i++)
                if (c.accounts[i] != null && c.accounts[i].dir != null && c.accounts[i].dir.Length == 0) return c.accounts[i];
            AccountCfg d = new AccountCfg();
            d.name = "默认账号";
            d.dir = "";
            c.accounts.Insert(0, d);
            return d;
        }

        static AccountCfg CurrentAccount(AgentCfg c)
        {
            DefaultAccount(c);
            string d = ProfileDirOf(c);
            if (d.Length == 0) return DefaultAccount(c);
            for (int i = 0; i < c.accounts.Count; i++)
                if (c.accounts[i] != null && string.Equals(c.accounts[i].dir, d, StringComparison.OrdinalIgnoreCase))
                    return c.accounts[i];
            return null;
        }

        static bool AnyAlive(string procName)
        {
            if (procName.Length == 0) return false;
            try { return Process.GetProcessesByName(procName).Length > 0; }
            catch { return false; }
        }

        // 可信窗口类：Chromium 家族，或该 Agent 之前接管过的类名（首窗接管时会学习记录）
        bool TrustedCls(AgentRuntime a, string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            if (cls.StartsWith(CHROME_PREFIX, StringComparison.Ordinal)) return true;
            if (a.Cfg.knownCls == null) return false;
            for (int i = 0; i < a.Cfg.knownCls.Count; i++)
                if (string.Equals(a.Cfg.knownCls[i], cls, StringComparison.Ordinal)) return true;
            return false;
        }

        // 主界面级大窗口：Trae 切换 Agent/IDE 模式时旧窗口不关闭也不隐藏，
        // 而是同进程新开一个独立大窗口（无 owner、面积与主界面相当）。
        // 用“独立无 owner + 面积 ≥ 当前绑定窗口的 60%”识别这类窗口，
        // 临时面板/弹窗达不到这个体量，不会被误认。
        // 调用前提：w 已通过可信类名检查，且是当前激活标签的窗口
        bool MainSizedWin(AgentRuntime a, WinInfo w)
        {
            // owner 只能是“无”或宿主自己：有其它可见 owner 的是对话框/附属窗
            if (w.Owner != IntPtr.Zero && w.Owner != Handle) return false;
            N.RECT cur = new N.RECT();
            if (a.Hwnd == IntPtr.Zero || !N.GetWindowRect(a.Hwnd, out cur)) return false;
            long curArea = (long)(cur.Right - cur.Left) * (cur.Bottom - cur.Top);
            if (curArea <= 0) return false;
            long newArea = (long)(w.Rect.Right - w.Rect.Left) * (w.Rect.Bottom - w.Rect.Top);
            return newArea * 10 >= curArea * 6;   // 新窗口面积 ≥ 当前绑定窗口的 60%
        }

        // 判断某个 Agent 的客户端进程是否活着：绑定的 pid、本程序拉起的 pid、进程名、同安装目录进程，任意命中即可
        static bool AgentRunning(AgentRuntime a)
        {
            if (a.Pid > 0 && AliveProc(a.Pid)) return true;
            for (int i = 0; i < a.Mine.Count; i++)
                if (AliveProc(a.Mine[i])) return true;
            string bn = ProcOf(a.Cfg);
            if (bn.Length > 0 && AnyAlive(bn)) return true;
            // 手动添加时配置的可能是启动器/别的 exe：同安装目录下有进程在跑也算在线
            if (string.IsNullOrEmpty(a.Cfg.exe)) return false;
            try
            {
                int me = Process.GetCurrentProcess().Id;
                Process[] ps = Process.GetProcesses();
                for (int i = 0; i < ps.Length; i++)
                {
                    if (ps[i].Id == me) continue;
                    if (NearExe(a.Cfg, ps[i].Id)) return true;
                }
            }
            catch { }
            return false;
        }

        // 只收集当前账号标签的进程，不能按进程名把同客户端的其他账号窗口一起关掉
        List<int> SwitchTrackedPids(AgentRuntime a)
        {
            List<int> pids = new List<int>();
            Action<int> add = delegate(int pid)
            {
                if (pid > 0 && AliveProc(pid) && !pids.Contains(pid)) pids.Add(pid);
            };
            add(a.Pid);
            add(a.StartPid);
            for (int i = 0; i < a.Docks.Count; i++) add(PidOfWin(a.Docks[i].H));
            for (int i = 0; i < a.Mine.Count; i++)
                if (IsOwnedPid(a.Mine[i])) add(a.Mine[i]);
            // 宿主重启后 a.Mine 为空；从持久化记录恢复当前标签的进程，不能按共享 busId 误收其他账号
            for (int i = 0; i < cfg.ownedProcesses.Count; i++)
            {
                OwnedProcessCfg o = cfg.ownedProcesses[i];
                if (o.ownerCfgId == a.Cfg.id && IsOwnedPid(o.pid)) add(o.pid);
            }
            return pids;
        }

        static bool AnyAlive(List<int> pids)
        {
            for (int i = 0; i < pids.Count; i++) if (AliveProc(pids[i])) return true;
            return false;
        }

        // 非宿主拥有的进程可能还有其他项目窗口，只关闭当前标签接管的 HWND，不能按 PID 全关
        void CloseLabelWindowsOfPid(AgentRuntime a, int pid)
        {
            List<IntPtr> windows = new List<IntPtr>();
            if (a.Hwnd != IntPtr.Zero && PidOfWin(a.Hwnd) == pid) windows.Add(a.Hwnd);
            for (int i = 0; i < a.Docks.Count; i++)
            {
                IntPtr h = a.Docks[i].H;
                if (h != IntPtr.Zero && PidOfWin(h) == pid && !windows.Contains(h)) windows.Add(h);
            }
            for (int i = 0; i < windows.Count; i++)
                if (N.IsWindow(windows[i])) N.PostMessage(windows[i], N.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        // 换档案前必须让当前标签的客户端退出，否则目录被占用；不影响同应用的其他账号/窗口
        bool QuitClientForSwitch(AgentRuntime a)
        {
            List<int> pids = SwitchTrackedPids(a);
            for (int i = 0; i < pids.Count; i++)
            {
                int pid = pids[i];
                if (IsOwnedPid(pid)) CloseWindowsOfPid(pid);
                else CloseLabelWindowsOfPid(a, pid);
            }
            DateTime t0 = DateTime.Now;
            while ((DateTime.Now - t0).TotalMilliseconds < 8000)
            {
                if (!AnyAlive(pids)) return true;
                System.Threading.Thread.Sleep(60);
            }
            // 还赖着：只强制结束“宿主自己拉起来的”进程；用户手动打开的绑定窗口不 Kill
            for (int i = 0; i < pids.Count; i++)
            {
                int pid = pids[i];
                if (!a.Mine.Contains(pid) || !IsOwnedPid(pid)) continue;
                try { Process.GetProcessById(pid).Kill(); } catch { }
            }
            DateTime t1 = DateTime.Now;
            while ((DateTime.Now - t1).TotalMilliseconds < 4000)
            {
                if (!AnyAlive(pids)) return true;
                System.Threading.Thread.Sleep(60);
            }
            return !AnyAlive(pids);
        }

        static string ProcNameOfPid(int pid)
        {
            try { return Process.GetProcessById(pid).ProcessName; }
            catch { return ""; }
        }

        void SwitchAccount(AgentRuntime a, AccountCfg acc)
        {
            if (a == null || acc == null) return;
            AccountCfg cur = CurrentAccount(a.Cfg);
            if (cur == acc)
            {
                if (a.Hwnd == IntPtr.Zero) Launch(a);
                return;
            }
            if (!QuitClientForSwitch(a))
            {
                MessageBox.Show(this,
                    "这个客户端没能自己退出干净（可能还挂在托盘里）。\r\n先手动退掉它，再切账号。",
                    "切换账号");
                return;
            }
            UnstyleAll(a);
            a.Docks.Clear();
            a.Hwnd = IntPtr.Zero;
            a.Detached = false;
            a.Mine.Clear();
            a.StartPid = 0;
            a.Pid = 0;
            a.Starting = false;
            a.Note = "";

            string bargs = BaseArgs(a.Cfg.args);
            string dir = acc.dir == null ? "" : acc.dir.Trim();
            if (dir.Length > 0)
            {
                try { Directory.CreateDirectory(dir); } catch { }
                bargs = (bargs.Length > 0 ? bargs + " " : "") + "--user-data-dir=\"" + dir + "\"";
            }
            a.Cfg.args = bargs;
            a.OwnPidOnly = dir.Length > 0;
            SaveCfg();
            bar.Invalidate();
            content.Invalidate();
            Launch(a);
        }

        void NewAccountFor(AgentRuntime a)
        {
            DefaultAccount(a.Cfg);
            string def = "账号" + (a.Cfg.accounts.Count + 1);
            string nm;
            using (TextPrompt p = new TextPrompt("新建账号档案（这份目录单独记一个登录账号）", def, S))
            {
                if (p.ShowDialog(this) != DialogResult.OK) return;
                nm = p.Value.Trim();
            }
            if (nm.Length == 0) return;
            for (int i = 0; i < a.Cfg.accounts.Count; i++)
                if (a.Cfg.accounts[i] != null && string.Equals(a.Cfg.accounts[i].name, nm, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "已经有同名的账号档案了，换个名字。", "新建账号");
                    return;
                }
            AccountCfg ac = new AccountCfg();
            ac.name = nm;
            ac.dir = NewProfileDir(a.Cfg.name + "-" + nm);
            a.Cfg.accounts.Add(ac);
            SaveCfg();
            SwitchAccount(a, ac);
        }

        void DeleteAccountFor(AgentRuntime a, AccountCfg acc)
        {
            if (acc == null || acc.dir == null || acc.dir.Length == 0) return;
            if (MessageBox.Show(this,
                    "删除账号档案《" + acc.name + "》？\r\n\r\n这份目录里的登录态和聊天记录会一起删掉。\r\n" + acc.dir,
                    "删除账号档案", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            bool wasCur = CurrentAccount(a.Cfg) == acc;
            a.Cfg.accounts.Remove(acc);
            SaveCfg();
            if (wasCur) SwitchAccount(a, DefaultAccount(a.Cfg));
            try { if (Directory.Exists(acc.dir)) Directory.Delete(acc.dir, true); } catch { }
            bar.Invalidate();
        }

        void Bind(AgentRuntime a, WinInfo w, bool force = false)
        {
            // 启动图、小面板这类窗口不收，等真正的主界面出来；手动指定窗口时跳过这个限制
            int ww = w.Rect.Right - w.Rect.Left;
            int hh = w.Rect.Bottom - w.Rect.Top;
            if (!force && (ww < Px(320) || hh < Px(220))) return;
            a.Pid = w.Pid;
            ClaimWindowProc(a, w.Pid);   // 手动选窗口 / 自动找回时，同样记住“这是本程序拉起的进程”
            DockWin d = a.Add(w.H);
            a.Hwnd = w.H;
            a.Detached = false;
            a.Starting = false;
            LearnClass(a, w.Cls);
            // 最大化窗口不响应移动，先还原
            d.WasMin = N.IsIconic(a.Hwnd);
            if (IsMax(a.Hwnd)) N.ShowWindow(a.Hwnd, N.SW_RESTORE);
            // 记住原始位置，解除托管时还原
            N.RECT r = new N.RECT();
            if (N.GetWindowRect(w.H, out r)) { d.BeforeRect = r; d.HasBefore = true; }
            if (a.Cfg.cls == null || a.Cfg.cls.Length == 0) a.Cfg.cls = w.Cls;
            // 这里不再自动把窗口标题塞进 titleLike：豆包/浏览器的窗口标题是"当前会话名"，
            // 写进去就等于把这台机器的某个会话写死，换会话或换机器就认不出来了。
            // 认窗口靠 exe / 进程名 + 按面积挑最大主窗（Wins.ForExe 里做的）。
            ApplyStyle(a, d);
            Sync(a);
            SaveCfg();
            bar.Invalidate();
            content.Invalidate();
        }

        // 兜底：自动扫描认不出主窗口时，把这个进程的所有顶层窗口列出来让用户指认。
        // 换机器、客户端换框架（Tauri/WebView2/WinForms）、改了窗口类名，都能靠这一步接进来。
        void ShowWindowPicker(AgentRuntime a)
        {
            string bn = ProcOf(a.Cfg);
            List<int> pids = new List<int>();
            if (a.Pid > 0) pids.Add(a.Pid);
            if (bn.Length > 0)
            {
                try
                {
                    Process[] ps = Process.GetProcessesByName(bn);
                    for (int i = 0; i < ps.Length; i++)
                        if (!pids.Contains(ps[i].Id)) pids.Add(ps[i].Id);
                }
                catch { }
            }
            // 配置里是启动器/旧 exe 时，同安装目录下的主程序也要列出来
            try
            {
                Process[] procs = Process.GetProcesses();
                for (int i = 0; i < procs.Length; i++)
                {
                    int id = procs[i].Id;
                    if (pids.Contains(id)) continue;
                    if (NearExe(a.Cfg, id)) pids.Add(id);
                }
            }
            catch { }

            List<WinInfo> all = new List<WinInfo>();
            HashSet<IntPtr> seen = new HashSet<IntPtr>();
            for (int i = 0; i < pids.Count; i++)
            {
                List<WinInfo> ws = Wins.ListByPid(pids[i], true);
                for (int k = 0; k < ws.Count; k++)
                {
                    WinInfo w = ws[k];
                    if (w.H == Handle || seen.Contains(w.H)) continue;
                    if (IsJunkWindowClass(w.Cls)) continue;
                    if (w.Rect.Right - w.Rect.Left < 80 || w.Rect.Bottom - w.Rect.Top < 40) continue;
                    seen.Add(w.H);
                    all.Add(w);
                }
            }

            if (all.Count == 0)
            {
                // 最后兜底：连进程都没对上时，把所有可见顶层窗口列出来，由用户自己认。
                // 手动添加选错 exe、客户端换了安装位置，都能靠这一步救回来。
                int me = Process.GetCurrentProcess().Id;
                N.EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    if (h == Handle || seen.Contains(h)) return true;
                    if (!N.IsWindowVisible(h)) return true;
                    int pid = PidOfWin(h);
                    if (pid <= 0 || pid == me) return true;
                    string cls = ClsOf(h);
                    if (IsJunkWindowClass(cls)) return true;
                    N.RECT r = new N.RECT();
                    if (!N.GetWindowRect(h, out r)) return true;
                    if (r.Right - r.Left < 120 || r.Bottom - r.Top < 80) return true;
                    StringBuilder tb = new StringBuilder(300);
                    if (N.GetWindowText(h, tb, 300) == 0) return true;
                    WinInfo w = new WinInfo();
                    w.H = h;
                    w.Pid = pid;
                    w.Cls = cls;
                    w.Rect = r;
                    w.Visible = true;
                    w.Title = tb.ToString();
                    seen.Add(h);
                    all.Add(w);
                    return true;
                }, IntPtr.Zero);
                if (all.Count == 0)
                {
                    MessageBox.Show(this,
                        "没找到 " + a.Cfg.name + " 的窗口。\r\n\r\n先确认它已经启动，并且没有隐藏到托盘。",
                        "选择窗口");
                    return;
                }
            }

            all.Sort(delegate(WinInfo x, WinInfo y) { return Area(y).CompareTo(Area(x)); });
            if (winPicker != null) { winPicker.Dispose(); winPicker = null; }
            ContextMenuStrip pick = new ContextMenuStrip();
            winPicker = pick;
            MenuStyle(pick);
            for (int i = 0; i < all.Count; i++)
            {
                WinInfo w = all[i];
                string title = w.Title.Length == 0 ? w.Cls : w.Title;
                if (title.Length > 36) title = title.Substring(0, 36) + "…";
                string label = (w.Visible ? "" : "（隐藏）") + title + "  ·  " + w.Cls + "  ·  "
                    + (w.Rect.Right - w.Rect.Left) + "×" + (w.Rect.Bottom - w.Rect.Top);
                ToolStripMenuItem it = new ToolStripMenuItem(label);
                WinInfo target = w;
                it.Click += delegate
                {
                    // 用户手选就是最可靠的答案：把真实 exe 和进程名记下来，下次自动就能认
                    LearnFromWindow(a, target);
                    Bind(a, target, true);
                    if (agent_active(a)) ShowWindow_(a);
                    bar.Invalidate();
                    content.Invalidate();
                };
                pick.Items.Add(it);
            }
            pick.Show(Cursor.Position);
        }

        // 手动选定窗口后，把这个窗口所属进程的真实 exe 记进配置，
        // 之后换机器/重开也能按 exe 或同目录直接自动识别
        void LearnFromWindow(AgentRuntime a, WinInfo w)
        {
            string exe = N.ExeOfPid(w.Pid);
            if (exe.Length > 0 && File.Exists(exe))
            {
                a.Cfg.exe = exe;
                a.Cfg.procName = Path.GetFileNameWithoutExtension(exe);
            }
            LearnClass(a, w.Cls);
            SaveCfg();
        }

        void ApplyStyle(AgentRuntime a, DockWin d)
        {
            if (d.Styled || !N.IsWindow(d.H)) return;
            d.OrigStyle = N.GetWindowLong(d.H, N.GWL_STYLE);
            d.OrigEx = N.GetWindowLong(d.H, N.GWL_EXSTYLE);
            d.OrigOwner = N.GetOwner(d.H);
            int style = d.OrigStyle & ~(N.WS_CAPTION | N.WS_THICKFRAME | N.WS_MINIMIZEBOX | N.WS_MAXIMIZEBOX | N.WS_SYSMENU);
            int ex = (d.OrigEx | N.WS_EX_TOOLWINDOW) & ~N.WS_EX_APPWINDOW;
            N.SetWindowLong(d.H, N.GWL_STYLE, style);
            N.SetWindowLong(d.H, N.GWL_EXSTYLE, ex);
            N.SetWindowPos(d.H, IntPtr.Zero, 0, 0, 0, 0,
                N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOZORDER | N.SWP_NOACTIVATE | N.SWP_FRAMECHANGED);
            // 关键：变成“宿主拥有的窗口”，Windows 保证它永远画在宿主之上，不用再抢 z 序
            // 独立账号窗口同样如此：真正的遮挡源是同一 owned 组里的旧窗口，克隆时已用 HideWindow 收起来
            N.SetOwner(d.H, Handle);
            d.Styled = true;

            // 校验是否真的改成功：客户端以管理员身份运行、而宿主不是时，上面几个调用会静默失败，
            // 表现就是“标签变绿了但窗口还浮在外面”。这里给出一次明确提示，而不是让用户猜。
            if (!a.StyleWarned && (N.GetWindowLong(d.H, N.GWL_STYLE) & N.WS_CAPTION) != 0)
            {
                a.StyleWarned = true;
                MessageBox.Show(this,
                    "找到了 " + a.Cfg.name + " 的窗口，但 Windows 不允许修改它的窗口样式。\r\n\r\n"
                    + "通常是权限不一致：客户端以管理员身份运行，而 AgentHub 不是。\r\n"
                    + "解决办法：右键 AgentHub → 以管理员身份运行；或者普通权限重启客户端。\r\n\r\n"
                    + "也可以右键标签 →「选择窗口…」手动指定。",
                    "窗口接管");
            }
        }

        void Unstyle(AgentRuntime a, DockWin d)
        {
            if (!d.Styled) return;
            if (N.IsWindow(d.H))
            {
                // 先断开所有权，避免宿主退出时把用户正在用的客户端窗口连带销毁
                N.SetOwner(d.H, d.OrigOwner);
                N.SetWindowLong(d.H, N.GWL_STYLE, d.OrigStyle);
                N.SetWindowLong(d.H, N.GWL_EXSTYLE, d.OrigEx);
                N.SetWindowPos(d.H, IntPtr.Zero, 0, 0, 0, 0,
                    N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOZORDER | N.SWP_NOACTIVATE | N.SWP_FRAMECHANGED);
                // 有的客户端（Electron）在我们隐藏它之后会自己最小化到托盘，还原回来
                if (!d.WasMin && N.IsIconic(d.H)) N.ShowWindow(d.H, N.SW_RESTORE);
                if (d.HasBefore)
                {
                    N.SetWindowPos(d.H, IntPtr.Zero, d.BeforeRect.Left, d.BeforeRect.Top,
                        d.BeforeRect.Right - d.BeforeRect.Left, d.BeforeRect.Bottom - d.BeforeRect.Top,
                        N.SWP_NOZORDER | N.SWP_NOACTIVATE);
                }
            }
            d.Styled = false;
        }

        // 把这个应用的所有托管窗口全部还原（关闭/移除标签时用）
        void UnstyleAll(AgentRuntime a)
        {
            for (int i = 0; i < a.Docks.Count; i++) Unstyle(a, a.Docks[i]);
        }

        Rectangle ContentScreenRect()
        {
            return content.RectangleToScreen(content.ClientRectangle);
        }

        static bool IsMax(IntPtr h)
        {
            return (N.GetWindowLong(h, N.GWL_STYLE) & N.WS_MAXIMIZE) != 0;
        }

        void Sync(AgentRuntime a)
        {
            if (a == null) return;
            if (a.Detached) return;
            if (a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd)) return;
            if (WindowState == FormWindowState.Minimized) return;
            if (IsMax(a.Hwnd)) N.ShowWindow(a.Hwnd, N.SW_RESTORE);
            if (N.IsIconic(a.Hwnd)) N.ShowWindow(a.Hwnd, N.SW_RESTORE);
            Rectangle cr = ContentScreenRect();
            N.RECT r = new N.RECT();
            if (!N.GetWindowRect(a.Hwnd, out r)) return;
            if (r.Left == cr.X && r.Top == cr.Y && r.Right == cr.Right && r.Bottom == cr.Bottom) return;
            clickMemo.Remove(ClickMemoKey(a)); // 窗口几何变化后，旧屏幕坐标立即失效
            N.SetWindowPos(a.Hwnd, IntPtr.Zero, cr.X, cr.Y, cr.Width, cr.Height,
                N.SWP_NOZORDER | N.SWP_NOACTIVATE);
        }

        void Raise(IntPtr h)
        {
            Rectangle cr = ContentScreenRect();
            N.SetWindowPos(h, IntPtr.Zero, cr.X, cr.Y, cr.Width, cr.Height, N.SWP_NOACTIVATE);
        }        void ShowWindow_(AgentRuntime a)
        {
            if (a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd)) return;
            if (IsMax(a.Hwnd)) N.ShowWindow(a.Hwnd, N.SW_RESTORE);
            if (N.IsIconic(a.Hwnd)) N.ShowWindow(a.Hwnd, N.SW_RESTORE);
            N.ShowWindow(a.Hwnd, N.SW_SHOW);
            Sync(a);
            N.SetWindowPos(a.Hwnd, IntPtr.Zero, ContentScreenRect().X, ContentScreenRect().Y,
                ContentScreenRect().Width, ContentScreenRect().Height, N.SWP_NOACTIVATE);
            N.SetForegroundWindow(a.Hwnd);
            content.Invalidate();
            bar.Invalidate();
        }

        void HideWindow(AgentRuntime a)
        {
            if (a == null) return;
            for (int i = 0; i < a.Docks.Count; i++)
                if (N.IsWindow(a.Docks[i].H)) N.ShowWindow(a.Docks[i].H, N.SW_HIDE);
            if (a.Hwnd != IntPtr.Zero && N.IsWindow(a.Hwnd)) N.ShowWindow(a.Hwnd, N.SW_HIDE);
        }

        // ------------------------------------------------ 定时器
        void OnTick(object sender, EventArgs e)
        {
            bool dirty = false;
            // 每 2 秒刷新一次“进程是否在跑”：圆点在线状态以进程为准，而不是只看窗口有没有接上
            if ((DateTime.Now - lastAliveScan).TotalSeconds >= 2)
            {
                lastAliveScan = DateTime.Now;
                for (int i = 0; i < rt.Count; i++)
                {
                    bool v = AgentRunning(rt[i]);
                    if (v != rt[i].ProcAlive) { rt[i].ProcAlive = v; dirty = true; }
                }
            }
            // 每 3 秒扫一次总线未读，刷新标签角标（目录很小，代价可忽略）
            if ((DateTime.Now - lastBusScan).TotalSeconds >= 3)
            {
                lastBusScan = DateTime.Now;
                for (int i = 0; i < rt.Count; i++) ResolveExe(rt[i].Cfg);   // exe 为空/失效时按进程名自愈
                if (Environment.GetEnvironmentVariable("AGENTHUB_SELFCHECK") == "1")
                {
                    Environment.SetEnvironmentVariable("AGENTHUB_SELFCHECK", "0");
                    try { CoopSelfCheck(); } catch { }
                }
                // 测试钩子：AGENTHUB_CALTEST_ONE=标签名 → 启动时跑一次校准（配合 AGENTHUB_CALTEST=1 免弹窗）
                string calOne = Environment.GetEnvironmentVariable("AGENTHUB_CALTEST_ONE");
                if (calOne != null && calOne.Length > 0)
                {
                    Environment.SetEnvironmentVariable("AGENTHUB_CALTEST_ONE", "");
                    for (int i = 0; i < rt.Count; i++)
                        if (string.Equals(rt[i].Cfg.name, calOne, StringComparison.OrdinalIgnoreCase)) { try { CalibrateBox(rt[i]); } catch (Exception ex) { PasteLog("caltest fail " + ex.Message); } break; }
                }
                RefreshUnread();
                if (cfg.coopEnabled && cfg.autoDeliver) CheckPendingDeliver();
            }
            // 当前标签还没接上窗口时，主动去找（含被客户端藏到后台的主窗口）：
            // 客户端关窗只是 hide 掉窗口、进程还在，光靠“找可见窗口”永远接不上，
            // 用户就会看到一片空白并以为没反应
            if (active != null && !active.Detached && active.Hwnd == IntPtr.Zero && !active.Starting &&
                (DateTime.Now - lastAutoBind).TotalSeconds >= 3)
            {
                lastAutoBind = DateTime.Now;
                // 顺便把各 agent 的 exe 路径自愈一遍（配置里可以只有进程名，不写绝对路径）
                for (int i = 0; i < rt.Count; i++) ResolveExe(rt[i].Cfg);
                WinInfo w0 = FindWin(active, true);
                if (w0 != null) { Bind(active, w0); ShowWindow_(active); dirty = true; }
            }
            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                if (!a.Starting) continue;
                double waited = (DateTime.Now - a.StartAt).TotalSeconds;
                if (a.OwnPidOnly && waited > 25)
                {
                    // 独立档案实例没起来自己的窗口：多半这个客户端不支持 --user-data-dir（单实例锁住了）
                    a.Starting = false;
                    FailClone(a);
                    dirty = true;
                    continue;
                }
                if (waited > 60)
                {
                    a.Starting = false;
                    a.Note = "启动超时";
                    dirty = true;
                    continue;
                }
                WinInfo w = null;
                // 启动期轮询放慢到 400ms，避免反复枚举窗口拖慢主线程
                if ((DateTime.Now - a.LastScan).TotalMilliseconds >= 400)
                {
                    a.LastScan = DateTime.Now;
                    if (a.StartPid > 0)
                    {
                        List<WinInfo> ws = Wins.List(a.StartPid);
                        // 启动时会先出一个小尺寸的启动图/占位窗，别把它当成主界面
                        WinInfo best = null;
                        long bestArea = 0;
                        for (int k = 0; k < ws.Count; k++)
                        {
                            WinInfo cw = ws[k];
                            int ww = cw.Rect.Right - cw.Rect.Left;
                            int hh = cw.Rect.Bottom - cw.Rect.Top;
                            if (ww < Px(320) || hh < Px(220)) continue;
                            long area = (long)ww * hh;
                            if (area > bestArea) { bestArea = area; best = cw; }
                        }
                        w = best;
                    }
                    if (w == null && !a.OwnPidOnly) w = Wins.ForExe(a.Cfg.exe, a.Cfg.cls, a.Cfg.titleLike, a.Cfg.procName);
                    a.LastFound = w;
                }
                else
                {
                    w = a.LastFound;
                }
                if (w != null)
                {
                    bool wasStarting = a.Starting;
                    // 启动器壳（如 Doubao Launcher）会派生真正的应用进程：只把“启动之后才起来”的进程算作我们拉起的
                    if (a.Starting) MarkMine(a, w.Pid);
                    a.Starting = false;
                    // 刚被拉起的客户端窗口先抢一次前台：不这样的话它出生在工作台下面，用户根本点不到
                    if (wasStarting) N.ForceForeground(w.H);
                    Bind(a, w);
                    if (active == a) ShowWindow_(a);
                    dirty = true;
                }
            }
            if (active != null && !active.Detached)
            {
                if (active.Hwnd != IntPtr.Zero && !N.IsWindow(active.Hwnd))
                {
                    active.Prune();
                    active.Hwnd = active.AliveFallback();
                    if (active.Hwnd != IntPtr.Zero) ShowWindow_(active);
                    dirty = true;
                }
                else
                {
                    Sync(active);
                }
            }

            // 扫描每个已托管应用是否又开了新窗口（Trae 切换 Agent 模式、Ctrl+N 新窗口等）
            if (ScanWindows()) dirty = true;

            if (dirty) { bar.Invalidate(); content.Invalidate(); }
        }

        // 判断是不是一个值得接管的“主窗口”（排除菜单/工具提示/IME 之类）
        bool LooksLikeMainWin(WinInfo w)
        {
            if (w.Cls == null || !w.Cls.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return false;
            int cw = w.Rect.Right - w.Rect.Left;
            int ch = w.Rect.Bottom - w.Rect.Top;
            if (cw < Px(320) || ch < Px(220)) return false;
            if (w.H == Handle) return false;
            return true;
        }

        static string ExeBase(AgentCfg c){ return ProcOf(c); }

        static string ExeBase(string exe)
        {
            try { return Path.GetFileNameWithoutExtension(exe); }
            catch { return ""; }
        }

        // 手动从文件夹里添加时，容易选到启动器/旧版本 exe，真正的界面由同目录下另一个 exe 创建。
        // 因此除了进程名，还允许“同一个安装目录”的进程算作这个 Agent。
        static bool SameInstallDir(string exeA, string exeB)
        {
            if (string.IsNullOrEmpty(exeA) || string.IsNullOrEmpty(exeB)) return false;
            try
            {
                string d1 = Path.GetDirectoryName(Path.GetFullPath(exeA));
                string d2 = Path.GetDirectoryName(Path.GetFullPath(exeB));
                if (d1 == null || d2 == null) return false;
                d1 = d1.TrimEnd('\\');
                d2 = d2.TrimEnd('\\');
                if (string.Equals(d1, d2, StringComparison.OrdinalIgnoreCase)) return true;
                // 允许一层子目录：启动器在安装根目录，主程序在 app\ 之类
                return d1.StartsWith(d2 + "\\", StringComparison.OrdinalIgnoreCase)
                    || d2.StartsWith(d1 + "\\", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static bool NearExe(AgentCfg c, int pid)
        {
            if (c == null || pid <= 0) return false;
            string we = N.ExeOfPid(pid);
            if (we.Length == 0) return false;
            return SameInstallDir(c.exe, we);
        }

        // ---- 扫描用的廉价工具：不分配字符串、不查 MainModule ----
        static readonly StringBuilder scanBuf = new StringBuilder(256);
        const string CHROME_PREFIX = "Chrome_WidgetWin";

        static bool IsChromeWin(IntPtr h)
        {
            scanBuf.Length = 0;
            if (N.GetClassName(h, scanBuf, 256) <= 0) return false;
            if (scanBuf.Length < CHROME_PREFIX.Length) return false;
            for (int i = 0; i < CHROME_PREFIX.Length; i++)
                if (scanBuf[i] != CHROME_PREFIX[i]) return false;
            return true;
        }

        // pid -> 进程名缓存，避免每轮扫描都 Process.GetProcessById
        static readonly Dictionary<int, string> pidName = new Dictionary<int, string>();

        static string PidName(int pid)
        {
            string s;
            if (pidName.TryGetValue(pid, out s)) return s;
            try { s = Process.GetProcessById(pid).ProcessName; }
            catch { s = ""; }
            pidName[pid] = s;
            return s;
        }

        static string ClsOf(IntPtr h)
        {
            scanBuf.Length = 0;
            if (N.GetClassName(h, scanBuf, 256) <= 0) return "";
            return scanBuf.ToString();
        }


        // 客户端的辅助窗口：输入法、托盘、崩溃上报、消息泵——按类名直接排除，
        // 这样“不看类名收编主窗口”时也不会把这些东西当成主界面
        static bool IsJunkWindowClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return true;
            if (cls == "IME" || cls == "MSCTFIME UI") return true;
            if (cls.StartsWith("crashpad_", StringComparison.Ordinal)) return true;
            if (cls.EndsWith("_StatusTrayWindow", StringComparison.Ordinal)) return true;
            if (cls == "Base_PowerMessageWindow") return true;
            if (cls.IndexOf("MessageWindow", StringComparison.Ordinal) >= 0) return true;
            if (cls == "Electron_SystemPreferencesHostWindow") return true;
            if (cls.StartsWith("tooltips_class32", StringComparison.Ordinal)) return true;
            return false;
        }

        static long Area(WinInfo w)
        {
            return (long)(w.Rect.Right - w.Rect.Left) * (w.Rect.Bottom - w.Rect.Top);
        }

        bool BelongsTo(AgentRuntime a, int pid)
        {
            if (pid > 0 && a.Pid == pid) return true;
            string bn = ExeBase(a.Cfg);
            if (bn.Length > 0 && string.Equals(bn, PidName(pid), StringComparison.OrdinalIgnoreCase)) return true;
            // 手动添加时选到的是启动器：同安装目录下的主程序也算这个 Agent
            return NearExe(a.Cfg, pid);
        }

        // 记住这个 agent 的窗口类，之后它再开同类窗口就能自动收编
        void LearnClass(AgentRuntime a, string cls)
        {
            if (string.IsNullOrEmpty(cls)) return;
            if (a.Cfg.knownCls == null) a.Cfg.knownCls = new List<string>();
            for (int i = 0; i < a.Cfg.knownCls.Count; i++)
                if (string.Equals(a.Cfg.knownCls[i], cls, StringComparison.Ordinal)) return;
            a.Cfg.knownCls.Add(cls);
        }

        // 一次枚举，把所有“该接管但还没接管”的窗口收集出来
        DateTime lastScanAll = DateTime.MinValue;

        bool ScanWindows()
        {
            bool changed = false;
            DateTime now = DateTime.Now;
            if ((now - lastScanAll).TotalMilliseconds < 600) return false;
            lastScanAll = now;
            if (rt.Count == 0) return false;

            HashSet<int> pids = new HashSet<int>();
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                if (a.Detached) continue;
                if (a.Pid > 0) pids.Add(a.Pid);
                // 未绑定的应用也要参与按进程名匹配，否则启动时残留的窗口收不回来
                string bn = ExeBase(a.Cfg);
                if (bn.Length > 0) names.Add(bn);
            }

            Rectangle cr = ContentScreenRect();
            int minW = Px(320), minH = Px(220);
            List<WinInfo> hits = new List<WinInfo>(8);

            N.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (h == Handle) return true;
                uint pid = 0;
                N.GetWindowThreadProcessId(h, out pid);
                int ip = (int)pid;
                if (ip == 0) return true;

                bool byPid = pids.Contains(ip);
                if (!byPid)
                {
                    // 先按进程名匹配；手动添加选了启动器/别的 exe 时，允许同安装目录的进程
                    string pn = PidName(ip);
                    bool nameHit = pn.Length > 0 && names.Contains(pn);
                    if (!nameHit)
                    {
                        bool dirHit = false;
                        for (int k = 0; k < rt.Count; k++)
                        {
                            if (rt[k].Detached) continue;
                            if (NearExe(rt[k].Cfg, ip)) { dirHit = true; break; }
                        }
                        if (!dirHit) return true;
                    }
                }

                // owner 是可见窗口 → 这是对话框/附属窗，不收；
                // owner 隐藏（有的客户端会挂一个隐藏消息窗当 owner）或已销毁 → 按正常窗口处理
                IntPtr owner = N.GetOwner(h);
                if (owner != IntPtr.Zero && owner != Handle && N.IsWindow(owner) && N.IsWindowVisible(owner)) return true;
                if (owner != IntPtr.Zero && owner != Handle && !N.IsWindow(owner)) N.SetOwner(h, IntPtr.Zero);

                string cls = ClsOf(h);
                if (IsJunkWindowClass(cls)) return true;

                N.RECT r = new N.RECT();
                if (!N.GetWindowRect(h, out r)) return true;
                if (r.Right - r.Left < minW || r.Bottom - r.Top < minH) return true;

                bool vis = N.IsWindowVisible(h);
                // 自动扫描只认可见窗口；隐藏/托盘窗口留给点击标签时的 FindWin(allowHidden) 处理
                if (!vis) return true;

                StringBuilder tb = new StringBuilder(300);
                N.GetWindowText(h, tb, 300);

                WinInfo w = new WinInfo();
                w.H = h;
                w.Pid = ip;
                w.Cls = cls;
                w.Rect = r;
                w.Visible = vis;
                w.Title = tb.ToString();
                w.Owner = owner;
                w.OwnerVisible = owner != IntPtr.Zero && N.IsWindow(owner) && N.IsWindowVisible(owner);
                w.Tool = (N.GetWindowLong(h, N.GWL_EXSTYLE) & N.WS_EX_TOOLWINDOW) != 0;
                hits.Add(w);
                return true;
            }, IntPtr.Zero);

            if (hits.Count == 0) return false;

            // 面积大的优先：没绑定窗口时，同一进程的多个可见窗口里挑最像主界面的那个
            hits.Sort(delegate(WinInfo x, WinInfo y) { return Area(y).CompareTo(Area(x)); });

            for (int i = 0; i < hits.Count; i++)
            {
                WinInfo w = hits[i];
                AgentRuntime a = FindOwner(w);
                if (a == null || a.Detached) continue;
                if (a.Find(w.H) != null) continue;
                // 登记并判断是否首次见到：顶替只认“刚开出来的新窗口”，
                // 避免宿主重启恢复时，早已存在的旧大窗口把刚接管的界面又顶掉
                bool fresh = a.SeenHwnds.Add(w.H.ToInt64());
                // owner 是可见窗口 → 这是某个界面的附属对话框，不接管
                if (w.OwnerVisible) continue;
                bool unbound = a.Hwnd == IntPtr.Zero || !N.IsWindow(a.Hwnd);
                if (unbound)
                {
                    // 未绑定：不再要求窗口类名必须是 Chrome_WidgetWin。
                    // Tauri / WebView2 / WinForms 等非 Chromium 客户端也能接进来，
                    // 托盘、IME、崩溃上报等辅助窗口已在 IsJunkWindowClass 里排掉。
                    if (w.Tool) continue;
                }
                else
                {
                    // 已绑定主窗口后，默认不收编其它顶层窗口，避免把应用弹出的临时面板藏掉。
                    // 例外一：当前界面的窗口已经不可见（应用自己隐藏了旧窗口），可信类名的新窗口顶替。
                    // 例外二：Trae 切换 Agent/IDE 模式时旧窗口不关闭也不隐藏，而是同进程新开一个
                    //         主界面级大窗口；运行期新出现的大窗口直接顶替，旧窗口隐藏后保留可切回。
                    //         启动第一轮（历史存量窗口）不顶替，避免恢复时两个旧大窗口互相争抢。
                    if (active != a) continue;
                    if (w.Tool) continue;
                    if (!TrustedCls(a, w.Cls)) continue;
                    if (N.IsWindowVisible(a.Hwnd) &&
                        !(fresh && a.SeenFirstRound && IsTrae(a) && MainSizedWin(a, w))) continue;
                }
                if (Adopt(a, w, cr, w.Visible)) changed = true;
            }

            // 应用自己重新显示旧窗口时跟过去切换显示
            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                if (a.Detached) continue;
                for (int k = 0; k < a.Docks.Count; k++)
                {
                    DockWin d = a.Docks[k];
                    if (!N.IsWindow(d.H)) continue;
                    if (d.H == a.Hwnd) continue;
                    if (!N.IsWindowVisible(d.H)) continue;
                    if (IsTrae(a))
                    {
                        // Trae 主动显示已接管的旧窗口 = 用户切回了那个模式/会话（Trae 会反复 Show）。
                        // 这里藏回去只会跟 Trae 的显示逻辑打架：窗口每隔几秒闪烁一次，完全没法操作。
                        // 正在看这个标签就跟随顶替；看别的标签时照旧藏掉（owned 窗口会浮在宿主上）。
                        if (active == a) SwitchTo(a, d.H);
                        else N.ShowWindow(d.H, N.SW_HIDE);
                    }
                    else if (active == a) SwitchTo(a, d.H);
                    else N.ShowWindow(d.H, N.SW_HIDE);   // 藏起来不用整屏重绘
                }
            }

            // 所有权可能被应用自己改回去，所有被托管的窗口都补一遍
            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                if (a.Detached) continue;
                for (int k = 0; k < a.Docks.Count; k++)
                {
                    DockWin d = a.Docks[k];
                    if (!d.Styled || !N.IsWindow(d.H)) continue;
                    if (N.GetOwner(d.H) != Handle) N.SetOwner(d.H, Handle);
                }
                // 已见窗口集合里失效的句柄顺手清掉，长期挂机也不会积累
                if (a.SeenHwnds.Count > 0)
                    a.SeenHwnds.RemoveWhere(delegate(long h) { return !N.IsWindow((IntPtr)h); });
                // 第一轮扫描结束：此后才把“首次见到的窗口”当作新开窗口、允许参与顶替
                a.SeenFirstRound = true;
            }
            return changed;
        }

        AgentRuntime FindOwner(WinInfo w)
        {
            for (int i = 0; i < rt.Count; i++)
                if (rt[i].Pid == w.Pid && rt[i].Pid != 0) return rt[i];
            string pn = PidName(w.Pid);
            if (pn.Length > 0)
            {
                // 按进程名兜底时：先给还没绑过窗口的实例，独立档案实例不参与（避免抢另一个账号的窗口）
                for (int i = 0; i < rt.Count; i++)
                {
                    if (rt[i].OwnPidOnly || rt[i].Pid > 0) continue;
                    string bn = ExeBase(rt[i].Cfg);
                    if (bn.Length > 0 && string.Equals(bn, pn, StringComparison.OrdinalIgnoreCase)) return rt[i];
                }
                for (int i = 0; i < rt.Count; i++)
                {
                    if (rt[i].OwnPidOnly) continue;
                    string bn = ExeBase(rt[i].Cfg);
                    if (bn.Length > 0 && string.Equals(bn, pn, StringComparison.OrdinalIgnoreCase)) return rt[i];
                }
            }
            // 进程名对不上：退回“同一个安装目录”的匹配，覆盖手动添加时选到启动器的情况
            for (int i = 0; i < rt.Count; i++)
            {
                if (rt[i].OwnPidOnly || rt[i].Pid > 0) continue;
                if (NearExe(rt[i].Cfg, w.Pid)) return rt[i];
            }
            for (int i = 0; i < rt.Count; i++)
            {
                if (rt[i].OwnPidOnly) continue;
                if (NearExe(rt[i].Cfg, w.Pid)) return rt[i];
            }
            return null;
        }

        bool Adopt(AgentRuntime a, WinInfo w, Rectangle cr, bool visible)
        {
            DockWin d = a.Add(w.H);
            // 首次接管和“顶替”（如 Trae 切 Agent 模式）都按新窗口为准；旧窗口隐藏后仍留在列表里可切回
            a.Pid = w.Pid;
            ClaimWindowProc(a, w.Pid);   // 认领这次启动派生出来的进程，退出宿主时一并关闭
            a.Starting = false;   // 扫到并接管了窗口，就不该一直显示“启动中”
            LearnClass(a, w.Cls);
            SaveCfg();
            d.WasMin = N.IsIconic(w.H);
            if (d.WasMin || IsMax(w.H)) N.ShowWindow(w.H, N.SW_RESTORE);
            N.RECT r = new N.RECT();
            if (N.GetWindowRect(w.H, out r)) { d.BeforeRect = r; d.HasBefore = true; }
            ApplyStyle(a, d);
            N.SetWindowPos(w.H, IntPtr.Zero, cr.X, cr.Y, cr.Width, cr.Height,
                N.SWP_NOZORDER | N.SWP_NOACTIVATE);

            if (visible)
            {
                IntPtr old = a.Hwnd;
                a.Hwnd = w.H;
                if (active == a)
                {
                    if (old != IntPtr.Zero && old != w.H && N.IsWindow(old)) N.ShowWindow(old, N.SW_HIDE);
                    ShowWindow_(a);
                }
                else
                {
                    N.ShowWindow(w.H, N.SW_HIDE);
                }
            }
            return true;
        }

        void OnHostResize(object sender, EventArgs e)
        {
            if (active == null) return;
            if (active.Hwnd == IntPtr.Zero || !N.IsWindow(active.Hwnd)) return;
            if (WindowState == FormWindowState.Minimized)
            {
                N.ShowWindow(active.Hwnd, N.SW_HIDE);
            }
            else
            {
                if (!active.Detached)
                {
                    N.ShowWindow(active.Hwnd, N.SW_SHOWNOACTIVATE);
                    Sync(active);
                }
            }
        }

        // ------------------------------------------------ 快捷键
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Tab) && rt.Count > 0)
            {
                int i = bar.ActiveIndex < 0 ? 0 : (bar.ActiveIndex + 1) % rt.Count;
                OnTabClick(bar, i);
                return true;
            }
            int code = (int)(keyData & Keys.KeyCode);
            if ((keyData & Keys.Control) == Keys.Control && code >= (int)Keys.D1 && code <= (int)Keys.D9)
            {
                int idx = code - (int)Keys.D1;
                if (idx < rt.Count)
                {
                    OnTabClick(bar, idx);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ------------------------------------------------ 关闭
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (workflowEngine != null) workflowEngine.Stop();
            CommandStepRunner.KillAllOwnProcesses();
            SaveCfg();
            List<int> killWait = new List<int>();

            // 关闭依据是持久化的拥有记录，而不是当前标签是否还在；移除标签不会解除进程归属
            for (int i = 0; i < cfg.ownedProcesses.Count; i++)
            {
                int pid = cfg.ownedProcesses[i].pid;
                if (IsOwnedPid(pid) && !killWait.Contains(pid)) killWait.Add(pid);
            }
            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                for (int m = 0; m < a.Mine.Count; m++)
                {
                    int pid = a.Mine[m];
                    if (IsOwnedPid(pid) && !killWait.Contains(pid)) killWait.Add(pid);
                }
            }
            ExpandOwnedDescendants(killWait);

            for (int i = 0; i < rt.Count; i++)
            {
                AgentRuntime a = rt[i];
                for (int k = 0; k < a.Docks.Count; k++)
                {
                    DockWin d = a.Docks[k];
                    if (!N.IsWindow(d.H)) continue;
                    int pid = PidOfWin(d.H);
                    bool mine = pid > 0 && killWait.Contains(pid);
                    // 先恢复标题栏、断开 owner：确认框才有地方显示，也不会被宿主连带销毁
                    Unstyle(a, d);
                    if (!N.IsWindow(d.H)) continue;
                    if (!mine && !a.Detached) N.ShowWindow(d.H, N.SW_SHOW);
                }
            }

            for (int i = 0; i < killWait.Count; i++) CloseWindowsOfPid(killWait[i]);
            List<int> left = killWait.Count > 0 ? WaitOrKill(killWait) : new List<int>();

            // 已退出或 PID 已复用的记录清掉；仍无法关闭的保留，下次退出继续尝试
            for (int i = cfg.ownedProcesses.Count - 1; i >= 0; i--)
            {
                OwnedProcessCfg o = cfg.ownedProcesses[i];
                // 已退出才删除；启动时间可读且不匹配说明 PID 已复用。
                // 仍存活但暂时读不到时间/路径时保留记录，不能因权限不足误删归属。
                if (!AliveProc(o.pid)) { cfg.ownedProcesses.RemoveAt(i); continue; }
                long nowTicks = ProcStartTicks(o.pid);
                if (nowTicks > 0 && o.startedUtcTicks > 0 && nowTicks != o.startedUtcTicks)
                    cfg.ownedProcesses.RemoveAt(i);
            }
            for (int i = 0; i < left.Count; i++) RememberOwned(left[i], null, false);
            SaveCfg();

            if (left.Count > 0)
            {
                List<string> names = new List<string>();
                for (int i = 0; i < left.Count; i++)
                {
                    string n = ProcNameOfPid(left[i]);
                    if (n.Length > 0 && !names.Contains(n)) names.Add(n);
                }
                MessageBox.Show(this,
                    "有客户端没能关闭：" + string.Join("、", names.ToArray()) + "\r\n\r\n"
                    + "如果它是以管理员身份运行的，AgentHub 也需要以管理员身份运行，才能关闭它。",
                    "关闭客户端");
            }
            base.OnFormClosing(e);
        }

        // ------------------------------------------------ 托管进程表
        static bool AliveProc(int pid)
        {
            if (pid <= 0) return false;
            try { return !Process.GetProcessById(pid).HasExited; }
            catch { return false; }
        }

        static int PidOfWin(IntPtr h)
        {
            uint p = 0;
            N.GetWindowThreadProcessId(h, out p);
            return (int)p;
        }

        static long ProcStartTicks(int pid)
        {
            // PROCESS_QUERY_LIMITED_INFORMATION(0x1000) 可读取多数更高权限进程的创建时间
            IntPtr h = N.OpenProcess(0x1000, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    long created, exit, kernel, user;
                    if (N.GetProcessTimes(h, out created, out exit, out kernel, out user) && created > 0)
                        return DateTime.FromFileTimeUtc(created).Ticks;
                }
                catch { }
                finally { N.CloseHandle(h); }
            }
            try { return Process.GetProcessById(pid).StartTime.ToUniversalTime().Ticks; }
            catch { return 0; }
        }

        static string NormalizeExe(string path)
        {
            try { return string.IsNullOrEmpty(path) ? "" : Path.GetFullPath(path).TrimEnd('\\').ToLowerInvariant(); }
            catch { return (path ?? "").ToLowerInvariant(); }
        }

        bool SameExe(string a, string b)
        {
            string x = NormalizeExe(a), y = NormalizeExe(b);
            return x.Length > 0 && y.Length > 0 && x == y;
        }

        bool SameAppDirectory(string a, string b)
        {
            try
            {
                string x = NormalizeExe(a), y = NormalizeExe(b);
                if (x.Length == 0 || y.Length == 0) return false;
                return string.Equals(Path.GetDirectoryName(x), Path.GetDirectoryName(y), StringComparison.Ordinal);
            }
            catch { return false; }
        }

        // 校验持久化记录是否仍指向原进程；exe 不一致时也不认领，降低 PID 复用风险
        bool IsOwnedPid(int pid)
        {
            if (pid <= 0) return false;
            long ticks = ProcStartTicks(pid);
            if (ticks == 0) return false;
            for (int i = 0; i < cfg.ownedProcesses.Count; i++)
            {
                OwnedProcessCfg o = cfg.ownedProcesses[i];
                if (o.pid != pid || o.startedUtcTicks <= 0 || o.startedUtcTicks != ticks) continue;
                if (!string.IsNullOrEmpty(o.exe))
                {
                    string nowExe = N.ExeOfPid(pid);
                    if (!string.IsNullOrEmpty(nowExe) && !SameExe(o.exe, nowExe)) continue;
                }
                return true;
            }
            return false;
        }

        // 登记拥有凭据。PID 相同但启动时间不同说明 PID 已被系统复用，必须覆盖旧记录。
        void RememberOwned(int pid, AgentRuntime a, bool persist = true)
        {
            if (pid <= 0 || pid == Process.GetCurrentProcess().Id) return;
            long ticks = ProcStartTicks(pid);
            if (ticks == 0) return;
            string exe = N.ExeOfPid(pid);
            string bid = a != null ? Bus.IdOfCfg(a.Cfg) : "";
            string ownerCfgId = a != null && a.Cfg != null ? (a.Cfg.id ?? "") : "";
            bool changed = false;
            bool foundCurrent = false;
            for (int i = cfg.ownedProcesses.Count - 1; i >= 0; i--)
            {
                OwnedProcessCfg o = cfg.ownedProcesses[i];
                if (o.pid != pid) continue;
                if (o.startedUtcTicks == ticks)
                {
                    foundCurrent = true;
                    if (string.IsNullOrEmpty(o.exe) && exe.Length > 0) { o.exe = exe; changed = true; }
                    if (string.IsNullOrEmpty(o.busId) && bid.Length > 0) { o.busId = bid; changed = true; }
                    if (string.IsNullOrEmpty(o.ownerCfgId) && ownerCfgId.Length > 0)
                    { o.ownerCfgId = ownerCfgId; changed = true; }
                }
                else { cfg.ownedProcesses.RemoveAt(i); changed = true; }
            }
            if (!foundCurrent)
            {
                cfg.ownedProcesses.Add(new OwnedProcessCfg
                {
                    pid = pid, startedUtcTicks = ticks, exe = exe, busId = bid, ownerCfgId = ownerCfgId
                });
                changed = true;
            }
            if (a != null && !a.Mine.Contains(pid)) a.Mine.Add(pid);
            // 启动器/子进程出现后尽快落盘，宿主异常退出也还能在下次退出时找到记录
            if (changed && persist) SaveCfg();
        }

        bool IsDescendantOfOwned(int pid, Dictionary<uint, uint> parents)
        {
            if (pid <= 0 || parents == null) return false;
            HashSet<uint> owned = new HashSet<uint>();
            // 父 PID 也必须匹配仍存活的拥有凭据，不能只看旧 PID 数字，否则 PID 复用会误判血缘
            for (int i = 0; i < cfg.ownedProcesses.Count; i++)
                if (IsOwnedPid(cfg.ownedProcesses[i].pid)) owned.Add((uint)cfg.ownedProcesses[i].pid);
            uint cur = (uint)pid;
            HashSet<uint> seen = new HashSet<uint>();
            while (parents.ContainsKey(cur) && seen.Add(cur))
            {
                uint parent = parents[cur];
                if (parent == 0) break;
                if (owned.Contains(parent)) return true;
                cur = parent;
            }
            return false;
        }

        bool IsSameAppAsOwner(int pid, AgentRuntime a)
        {
            string childExe = N.ExeOfPid(pid);
            if (childExe.Length == 0) return false;
            string baseExe = a.Cfg.exe;
            if (string.IsNullOrEmpty(baseExe) && a.StartPid > 0) baseExe = N.ExeOfPid(a.StartPid);
            if (string.IsNullOrEmpty(baseExe))
            {
                for (int i = 0; i < cfg.ownedProcesses.Count; i++)
                {
                    OwnedProcessCfg o = cfg.ownedProcesses[i];
                    if (o.busId == Bus.IdOfCfg(a.Cfg) && !string.IsNullOrEmpty(o.exe))
                    { baseExe = o.exe; break; }
                }
            }
            // 只补杀同应用目录的子孙进程，避免把 Agent 在工作区里启动的 node/python 一并结束
            return SameAppDirectory(childExe, baseExe);
        }

        // 认领“本次启动之后出现”的进程，或已拥有启动器在同目录派生的子进程
        void MarkMine(AgentRuntime a, int pid)
        {
            if (pid <= 0 || a.Mine.Contains(pid)) return;
            if (IsOwnedPid(pid))
            {
                a.Mine.Add(pid);
                return;
            }
            DateTime start = DateTime.MinValue;
            try { start = Process.GetProcessById(pid).StartTime; }
            catch { }
            // 只认启动后两分钟内出现的进程；更晚手动打开的同应用实例不能仅凭“晚于 StartAt”被收养
            bool startsAfterLaunch = a.StartAt != DateTime.MinValue && start != DateTime.MinValue
                && start.AddSeconds(2) >= a.StartAt && start <= a.StartAt.AddMinutes(2);
            if (startsAfterLaunch || (IsDescendantOfOwned(pid, N.ParentPids()) && IsSameAppAsOwner(pid, a)))
                RememberOwned(pid, a);
        }

        // 单实例客户端可能把启动请求转交给已有进程。启动早于本次操作、又不是我们子孙进程的，不认领。
        void ClaimWindowProc(AgentRuntime a, int pid)
        {
            if (pid <= 0) return;
            MarkMine(a, pid);
            a.LaunchedByUs = false;
        }

        // 依据当前父进程快照，把同应用目录的子孙进程加入关闭集合
        void ExpandOwnedDescendants(List<int> pids)
        {
            Dictionary<uint, uint> parents = N.ParentPids();
            if (parents.Count == 0) return;
            for (int pass = 0; pass < 8; pass++)
            {
                bool changed = false;
                List<int> roots = new List<int>(pids);
                foreach (KeyValuePair<uint, uint> kv in parents)
                {
                    int child = (int)kv.Key;
                    if (child == Process.GetCurrentProcess().Id || pids.Contains(child)) continue;
                    if (!roots.Contains((int)kv.Value)) continue;
                    string exe = N.ExeOfPid(child);
                    bool sameApp = false;
                    for (int i = 0; i < cfg.agents.Count && !sameApp; i++)
                    {
                        AgentRuntime a = rt.Find(x => x.Cfg == cfg.agents[i]);
                        if (a != null && IsSameAppAsOwner(child, a)) sameApp = true;
                    }
                    // 找不到对应运行时，但其 exe 与任一拥有进程同目录，也属于应用自身进程
                    if (!sameApp)
                    {
                        for (int i = 0; i < cfg.ownedProcesses.Count; i++)
                            if (SameAppDirectory(exe, cfg.ownedProcesses[i].exe)) { sameApp = true; break; }
                    }
                    if (!sameApp) continue;
                    pids.Add(child);
                    changed = true;
                }
                if (!changed) break;
            }
        }

        // 给某个进程的所有顶层窗口发关闭消息（不依赖窗口有没有被接管）
        static void CloseWindowsOfPid(int pid)
        {
            if (pid <= 0) return;
            N.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (PidOfWin(h) != pid) return true;
                N.PostMessage(h, N.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);
        }

        static bool HasVisibleWin(int pid)
        {
            bool found = false;
            N.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (PidOfWin(h) != pid) return true;
                if (N.IsWindowVisible(h)) { found = true; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        // 等它们自己退出；超过时限还没退的直接结束进程（由宿主拉起的客户端应当随宿主一起关闭）
        List<int> WaitOrKill(List<int> pids)
        {
            List<int> left = new List<int>();
            // 记录本轮最初确认过的启动时间；等待期间 PID 若被复用，就不再发 Kill
            Dictionary<int, long> verifiedStart = new Dictionary<int, long>();
            for (int i = 0; i < pids.Count; i++)
            {
                long ticks = ProcStartTicks(pids[i]);
                if (ticks > 0) verifiedStart[pids[i]] = ticks;
            }
            DateTime t0 = DateTime.Now;
            while ((DateTime.Now - t0).TotalMilliseconds < 2500)
            {
                bool allDead = true;
                for (int i = 0; i < pids.Count; i++) if (AliveProc(pids[i])) { allDead = false; break; }
                if (allDead) return left;
                System.Threading.Thread.Sleep(30);
            }
            for (int i = 0; i < pids.Count; i++)
            {
                int pid = pids[i];
                if (!AliveProc(pid) || !verifiedStart.ContainsKey(pid)) continue;
                // 二次核对启动时间；PID 已被复用时保留新进程，绝不能按数字直接结束
                if (ProcStartTicks(pid) != verifiedStart[pid]) continue;
                try { Process.GetProcessById(pid).Kill(); } catch { }
            }
            DateTime t1 = DateTime.Now;
            while ((DateTime.Now - t1).TotalMilliseconds < 1500)
            {
                bool allDead = true;
                for (int i = 0; i < pids.Count; i++) if (AliveProc(pids[i])) { allDead = false; break; }
                if (allDead) return left;
                System.Threading.Thread.Sleep(30);
            }
            for (int i = 0; i < pids.Count; i++) if (AliveProc(pids[i])) left.Add(pids[i]);
            return left;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            bar.Invalidate();
            if (active != null && active.Hwnd != IntPtr.Zero && !active.Detached)
            {
                ShowWindow_(active);
            }
        }
    }

    // ---------------------------------------------------------------- 入口
    static class Program
    {
        [DllImport("kernel32.dll")] static extern bool FreeConsole();
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int n);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        delegate bool EnumProc(IntPtr h, IntPtr l);

        // 已有实例就把它叫到前台，自己退出（Mutex 在某些情况下会漏判，这里再查一次进程）
        static bool ActivateExisting()
        {
            int me = Process.GetCurrentProcess().Id;
            Process[] ps = Process.GetProcessesByName("AgentHub");
            bool found = false;
            for (int i = 0; i < ps.Length; i++)
            {
                if (ps[i].Id == me) continue;
                found = true;
                int other = ps[i].Id;
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    uint pid = 0;
                    GetWindowThreadProcessId(h, out pid);
                    if ((int)pid != other) return true;
                    StringBuilder sb = new StringBuilder(256);
                    GetClassName(h, sb, 256);
                    if (!sb.ToString().StartsWith("WindowsForms10.Window")) return true;
                    ShowWindow(h, 9);      // SW_RESTORE
                    SetForegroundWindow(h);
                    return false;
                }, IntPtr.Zero);
            }
            return found;
        }

        [STAThread]
        static void Main()
        {
            // 先从可能继承来的控制台脱钩：否则拉起的 Electron 客户端可能拿到已失效的管道，
            // 它一写日志就抛 "EPIPE: broken pipe" 并弹 JS 错误框
            try { FreeConsole(); }
            catch { }
            if (ActivateExisting()) return;
            bool created = false;
            Mutex mu = new Mutex(true, "AgentHub_single_9f3a", out created);
            if (!created)
            {
                ActivateExisting();
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                MainForm form = new MainForm();
                string closeAfter = Environment.GetEnvironmentVariable("AGENTHUB_SELF_TEST_CLOSE_MS");
                int closeMs;
                if (int.TryParse(closeAfter, out closeMs) && closeMs > 0)
                {
                    System.Windows.Forms.Timer selfTestTimer = new System.Windows.Forms.Timer();
                    selfTestTimer.Interval = Math.Max(500, closeMs);
                    selfTestTimer.Tick += delegate
                    {
                        selfTestTimer.Stop();
                        selfTestTimer.Dispose();
                        try { form.Close(); } catch { }
                    };
                    selfTestTimer.Start();
                }
                Application.Run(form);
            }
            catch (Exception ex)
            {
                MessageBox.Show("AgentHub 启动失败：\r\n" + ex.ToString(), "AgentHub");
            }
        }
    }
}


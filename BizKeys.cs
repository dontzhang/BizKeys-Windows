// BizKeys.cs — 让商务本上“没人管”的协作键重新工作
//
// 背景：
//   惠普 EliteBook / ZBook / ProBook 等商务本，键盘右上角 F12 之后往往有
//   三个“协作键”：共享屏幕(显示器图标)、接听电话、挂断电话（F12 本身是日历键）。
//   它们原本是给 Skype for Business 用的；Skype 退役后这些键就“没反应”了，
//   惠普也没有给它们提供“可编程键”式的设置界面。
//
//   这些键不是普通扫描码按键，而是通过惠普 BIOS 的 WMI 硬件事件类
//   root\wmi: hpqBEvnt（EventID / EventData）上报的，系统里负责接住它们的
//   是 HP Hotkey Support 的 QLBController.exe。其他品牌的商务本可能走
//   普通扫描码（低频的“怪”扫描码），所以本程序同时支持两种事件源：
//     1) HP-WMI  事件：hpqBEvnt  -> 配置写法 hpwmi:0x<EventID>[:0x<EventData>]
//     2) 键盘扫描码  ：WH_KEYBOARD_LL -> 配置写法 scan:0x<扫描码>（扩展键 0xE0xx）
//
// 用法（详见 README.md）：
//   BizKeys.exe              后台运行（托盘图标），按 BizKeys.ini 执行映射
//   BizKeys.exe --learn      直接打开“识别按键（学习模式）”窗口
//   BizKeys.exe --config x.ini
//   BizKeys.exe --install    开机自启（写入 HKCU\...\Run）
//   BizKeys.exe --uninstall  取消开机自启
//   BizKeys.exe --run-action "open=notepad.exe"   测试动作执行
//   BizKeys.exe --selftest   自检（结果写入 %LOCALAPPDATA%\BizKeys\selftest.log）
//   BizKeys.exe --help
//
// 目标框架：.NET Framework 4.x（Win10/11 自带），无需安装任何运行时，C# 5 语法。
// 许可证：MIT
//
// 作者：BizKeys contributors（开源，欢迎 PR 补充各品牌机型的按键事件表）

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Management;
using Microsoft.Win32;

namespace BizKeys
{
    // =====================================================================
    //  日志
    // =====================================================================
    static class Log
    {
        static readonly object Lk = new object();
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BizKeys");
        public static readonly string FilePath = Path.Combine(Dir, "bizkeys.log");

        public static void W(string msg)
        {
            try
            {
                lock (Lk)
                {
                    Directory.CreateDirectory(Dir);
                    FileInfo fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        try { File.Delete(FilePath); } catch { }
                    }
                    File.AppendAllText(FilePath,
                        string.Format("{0:yyyy-MM-dd HH:mm:ss.fff}  {1}\r\n", DateTime.Now, msg),
                        new UTF8Encoding(false));
                }
            }
            catch { }
        }
    }

    // =====================================================================
    //  配置
    // =====================================================================
    class WmiRule
    {
        public uint Id;
        public bool HasData;
        public uint Data;
        public string Action = "";
        public string RawKey = "";
    }

    class ScanRule
    {
        public uint Code;      // 扫描码；扩展键 = 0xE000 | scan
        public string Action = "";
        public string RawKey = "";
    }

    class Config
    {
        public readonly Dictionary<string, WmiRule> WmiByPair = new Dictionary<string, WmiRule>(); // "id:data"
        public readonly Dictionary<uint, WmiRule> WmiById = new Dictionary<uint, WmiRule>();      // 只写了 id 的规则
        public readonly Dictionary<uint, ScanRule> Scan = new Dictionary<uint, ScanRule>();
        public readonly List<string> Warnings = new List<string>();
        public string BaseDir = "";
        public string FilePath = "";
        public int RuleCount = 0;

        public static Config Load(string path)
        {
            Config c = new Config();
            c.FilePath = path;
            c.BaseDir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!File.Exists(path))
            {
                c.Warnings.Add("配置文件不存在: " + path);
                return c;
            }
            string[] lines;
            try { lines = File.ReadAllLines(path, Encoding.UTF8); }
            catch (Exception ex) { c.Warnings.Add("读取配置失败: " + ex.Message); return c; }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (line[0] == '#' || line[0] == ';') continue;
                if (line[0] == '[') continue; // 忽略节名

                int eq = line.IndexOf('=');
                if (eq <= 0) { c.Warnings.Add("第 " + (i + 1) + " 行缺少 '='，已忽略"); continue; }

                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string val = line.Substring(eq + 1).Trim();
                val = StripInlineComment(val);
                if (val.Length == 0) { c.Warnings.Add("第 " + (i + 1) + " 行动作为空，已忽略"); continue; }

                try
                {
                    if (key.StartsWith("hpwmi:"))
                    {
                        string[] parts = key.Substring(6).Split(':');
                        uint id = ParseHex(parts[0]);
                        WmiRule r = new WmiRule();
                        r.Id = id;
                        r.RawKey = key;
                        r.Action = val;
                        if (parts.Length >= 2 && parts[1].Length > 0)
                        {
                            r.HasData = true;
                            r.Data = ParseHex(parts[1]);
                            c.WmiByPair[PairKey(id, r.Data)] = r;
                        }
                        else
                        {
                            c.WmiById[id] = r;
                        }
                        c.RuleCount++;
                    }
                    else if (key.StartsWith("scan:"))
                    {
                        uint code = ParseHex(key.Substring(5));
                        ScanRule r = new ScanRule();
                        r.Code = code;
                        r.RawKey = key;
                        r.Action = val;
                        c.Scan[code] = r;
                        c.RuleCount++;
                    }
                    else
                    {
                        c.Warnings.Add("第 " + (i + 1) + " 行事件类型不认识: " + key);
                    }
                }
                catch (Exception ex)
                {
                    c.Warnings.Add("第 " + (i + 1) + " 行解析失败: " + ex.Message);
                }
            }
            return c;
        }

        static string StripInlineComment(string v)
        {
            // 仅去掉行尾 “  # 注释”（前面有空格的 #），避免误伤路径里的 #
            int idx = v.IndexOf("  #", StringComparison.Ordinal);
            if (idx > 0) v = v.Substring(0, idx).Trim();
            return v;
        }

        static string PairKey(uint id, uint data)
        {
            return id.ToString("X") + ":" + data.ToString("X");
        }

        public static uint ParseHex(string s)
        {
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            return uint.Parse(s, System.Globalization.NumberStyles.HexNumber);
        }

        public bool TryMatchWmi(uint id, uint data, out WmiRule rule)
        {
            if (WmiByPair.TryGetValue(PairKey(id, data), out rule)) return true;
            if (WmiById.TryGetValue(id, out rule)) return true;
            rule = null;
            return false;
        }
    }

    // =====================================================================
    //  动作执行器
    // =====================================================================
    static class Actions
    {
        // 注入事件标记，避免自家 hook 拦截自家发出的按键
        public static readonly IntPtr InjectMagic = new IntPtr(0x425A4B59); // 'BZKY'

        public static void Execute(string actionList, string baseDir)
        {
            if (string.IsNullOrEmpty(actionList)) return;
            foreach (string raw in actionList.Split(';'))
            {
                string piece = raw.Trim();
                if (piece.Length == 0) continue;
                int eq = piece.IndexOf('=');
                string verb = (eq < 0 ? piece : piece.Substring(0, eq)).Trim().ToLowerInvariant();
                string val = (eq < 0 ? "" : piece.Substring(eq + 1).Trim());
                try
                {
                    if (verb == "none") { }
                    else if (verb == "run") RunProgram(val, baseDir);
                    else if (verb == "open") OpenTarget(val, baseDir);
                    else if (verb == "hotkey") SendHotkey(val);
                    else if (verb == "text") SendText(val);
                    else Log.W("未知动作类型: " + verb);
                }
                catch (Exception ex)
                {
                    Log.W(string.Format("动作执行失败 [{0}]: {1}", piece, ex.Message));
                }
            }
        }

        public static void ParseCommandLine(string val, out string exe, out string args)
        {
            exe = val; args = "";
            if (val.Length > 0 && val[0] == '"')
            {
                int q = val.IndexOf('"', 1);
                if (q > 0)
                {
                    exe = val.Substring(1, q - 1);
                    args = val.Substring(q + 1).Trim();
                }
            }
            else
            {
                int sp = val.IndexOf(' ');
                if (sp > 0)
                {
                    exe = val.Substring(0, sp);
                    args = val.Substring(sp + 1).Trim();
                }
            }
        }

        static void RunProgram(string val, string baseDir)
        {
            string exe, args;
            ParseCommandLine(val, out exe, out args);
            exe = Environment.ExpandEnvironmentVariables(exe);
            if (!Path.IsPathRooted(exe) && !string.IsNullOrEmpty(baseDir))
            {
                string cand = Path.Combine(baseDir, exe);
                if (File.Exists(cand)) exe = cand;
            }
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = exe;
            psi.Arguments = args;
            psi.UseShellExecute = true;
            try
            {
                string dir = Path.GetDirectoryName(exe);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) psi.WorkingDirectory = dir;
            }
            catch { }
            Log.W("run: " + exe + " " + args);
            Process.Start(psi);
        }

        static void OpenTarget(string val, string baseDir)
        {
            string t = Environment.ExpandEnvironmentVariables(val);
            if (!Path.IsPathRooted(t) && !string.IsNullOrEmpty(baseDir) && !LooksLikeUrl(t))
            {
                string cand = Path.Combine(baseDir, t);
                if (File.Exists(cand) || Directory.Exists(cand)) t = cand;
            }
            Log.W("open: " + t);
            ProcessStartInfo psi = new ProcessStartInfo(t);
            psi.UseShellExecute = true;
            Process.Start(psi);
        }

        static bool LooksLikeUrl(string s)
        {
            int idx = s.IndexOf("://", StringComparison.Ordinal);
            return idx > 0;
        }

        // ---------------- 发送组合键 ----------------
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT
        {
            public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT
        {
            public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
        }
        [StructLayout(LayoutKind.Explicit)]
        struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }
        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        const uint INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_KEYUP = 0x0002;
        const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        const uint KEYEVENTF_UNICODE = 0x0004;

        static INPUT MakeVk(ushort vk, bool keyUp, bool extended)
        {
            INPUT inp = new INPUT();
            inp.type = INPUT_KEYBOARD;
            inp.u.ki.wVk = vk;
            inp.u.ki.wScan = 0;
            inp.u.ki.dwFlags = (keyUp ? KEYEVENTF_KEYUP : 0) | (extended ? KEYEVENTF_EXTENDEDKEY : 0);
            inp.u.ki.time = 0;
            inp.u.ki.dwExtraInfo = InjectMagic;
            return inp;
        }

        static INPUT MakeUnicode(char ch, bool keyUp)
        {
            INPUT inp = new INPUT();
            inp.type = INPUT_KEYBOARD;
            inp.u.ki.wVk = 0;
            inp.u.ki.wScan = ch;
            inp.u.ki.dwFlags = KEYEVENTF_UNICODE | (keyUp ? KEYEVENTF_KEYUP : 0);
            inp.u.ki.time = 0;
            inp.u.ki.dwExtraInfo = InjectMagic;
            return inp;
        }

        static void SendInputs(INPUT[] arr)
        {
            if (arr.Length == 0) return;
            int size = Marshal.SizeOf(typeof(INPUT));
            uint sent = SendInput((uint)arr.Length, arr, size);
            if (sent == 0) Log.W("SendInput 失败: " + Marshal.GetLastWin32Error());
        }

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vKey);

        /// <summary>
        /// 关键：惠普这类协作键在发出触发键之前，会先合成按下 Ctrl / Alt（接听键还会带一个 Win）。
        /// 这些修饰键的“抬起”事件在触发键之后约 100~150ms 才到达系统。
        /// 若立刻发送 hotkey/text，会变成 Ctrl+Alt+Win+Shift+S 这种错误组合而失效。
        /// 所以发送前先等这些修饰键都真正松开（最多等 500ms）。
        /// </summary>
        static void WaitModifiersReleased(int maxMs)
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < maxMs)
            {
                bool down =
                    (GetAsyncKeyState(0x11) & 0x8000) != 0 ||  // VK_CONTROL
                    (GetAsyncKeyState(0x12) & 0x8000) != 0 ||  // VK_MENU (Alt)
                    (GetAsyncKeyState(0x10) & 0x8000) != 0 ||  // VK_SHIFT
                    (GetAsyncKeyState(0x5B) & 0x8000) != 0 ||  // VK_LWIN
                    (GetAsyncKeyState(0x5C) & 0x8000) != 0;    // VK_RWIN
                if (!down) return;
                Thread.Sleep(15);
            }
        }

        public static void SendHotkey(string combo)
        {
            WaitModifiersReleased(500);
            string[] parts = combo.Split('+');
            List<INPUT> inputs = new List<INPUT>();
            List<INPUT> releases = new List<INPUT>();
            for (int i = 0; i < parts.Length; i++)
            {
                string name = parts[i].Trim().ToLowerInvariant();
                if (name.Length == 0) continue;
                if (name == "ctrl" || name == "control") { inputs.Add(MakeVk(0x11, false, false)); releases.Insert(0, MakeVk(0x11, true, false)); continue; }
                if (name == "alt") { inputs.Add(MakeVk(0x12, false, false)); releases.Insert(0, MakeVk(0x12, true, false)); continue; }
                if (name == "shift") { inputs.Add(MakeVk(0x10, false, false)); releases.Insert(0, MakeVk(0x10, true, false)); continue; }
                if (name == "win" || name == "lwin") { inputs.Add(MakeVk(0x5B, false, true)); releases.Insert(0, MakeVk(0x5B, true, true)); continue; }

                bool ext;
                ushort vk = KeyNameToVk(name, out ext);
                if (vk == 0) { Log.W("不认识的按键名: " + name); return; }
                inputs.Add(MakeVk(vk, false, ext));
                releases.Insert(0, MakeVk(vk, true, ext));
            }
            if (inputs.Count == 0) return;
            inputs.AddRange(releases);
            SendInputs(inputs.ToArray());
        }

        public static void SendText(string text)
        {
            if (text == null) return;
            WaitModifiersReleased(500);
            text = text.Replace("\\n", "\n").Replace("\\r", "\r");
            List<INPUT> inputs = new List<INPUT>();
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\n') { inputs.Add(MakeVk(0x0D, false, false)); inputs.Add(MakeVk(0x0D, true, false)); continue; }
                if (ch == '\r') continue;
                inputs.Add(MakeUnicode(ch, false));
                inputs.Add(MakeUnicode(ch, true));
            }
            SendInputs(inputs.ToArray());
        }

        static ushort KeyNameToVk(string name, out bool extended)
        {
            extended = false;
            if (name.Length == 1)
            {
                char c = char.ToUpperInvariant(name[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return (ushort)c;
                if (c == '-') return 0xBD;
                if (c == '=') return 0xBB;
                if (c == '[') return 0xDB;
                if (c == ']') return 0xDD;
                if (c == ',') return 0xBC;
                if (c == '.') return 0xBE;
                if (c == '/') return 0xBF;
                if (c == '`') return 0xC0;
                return 0;
            }
            if (name.Length >= 2 && name[0] == 'f')
            {
                int n;
                if (int.TryParse(name.Substring(1), out n) && n >= 1 && n <= 24) return (ushort)(0x70 + n - 1);
            }
            switch (name)
            {
                case "enter": case "return": return 0x0D;
                case "esc": case "escape": return 0x1B;
                case "tab": return 0x09;
                case "space": return 0x20;
                case "backspace": case "bs": return 0x08;
                case "capslock": return 0x14;
                case "numlock": extended = true; return 0x90;
                case "scrolllock": return 0x91;
                case "printscreen": case "prtsc": extended = true; return 0x2C;
                case "pause": return 0x13;
                case "insert": case "ins": extended = true; return 0x2D;
                case "delete": case "del": extended = true; return 0x2E;
                case "home": extended = true; return 0x24;
                case "end": extended = true; return 0x23;
                case "pageup": case "pgup": extended = true; return 0x21;
                case "pagedown": case "pgdn": extended = true; return 0x22;
                case "up": extended = true; return 0x26;
                case "down": extended = true; return 0x28;
                case "left": extended = true; return 0x25;
                case "right": extended = true; return 0x27;
                case "menu": case "apps": extended = true; return 0x5D;
                case "volumeup": extended = true; return 0xAF;
                case "volumedown": extended = true; return 0xAE;
                case "volumemute": case "mute": extended = true; return 0xAD;
                case "medianext": extended = true; return 0xB0;
                case "mediaprev": extended = true; return 0xB1;
                case "mediastop": extended = true; return 0xB2;
                case "mediaplaypause": case "playpause": extended = true; return 0xB3;
                case "browserhome": extended = true; return 0xAC;
                case "browserback": extended = true; return 0xA6;
                case "browserforward": extended = true; return 0xA7;
                case "browserrefresh": extended = true; return 0xA8;
                case "browsersearch": extended = true; return 0xA5;
                case "browserfavorites": extended = true; return 0xAB;
            }
            return 0;
        }
    }

    // =====================================================================
    //  HP BIOS WMI 事件监听（root\wmi : hpqBEvnt）
    // =====================================================================
    class HpWmiWatcher : IDisposable
    {
        ManagementEventWatcher watcher;
        public string StartStatus = "未启动";
        public bool Running = false;
        public event Action<uint, uint, string> EventArrived;

        public bool Start()
        {
            try
            {
                ManagementScope scope = new ManagementScope("\\\\.\\root\\wmi");
                WqlEventQuery q = new WqlEventQuery("SELECT * FROM hpqBEvnt");
                watcher = new ManagementEventWatcher(scope, q);
                watcher.EventArrived += OnArrived;
                watcher.Start();
                Running = true;
                StartStatus = "已启动";
                return true;
            }
            catch (Exception ex)
            {
                Running = false;
                StartStatus = ex.Message;
                watcher = null;
                return false;
            }
        }

        void OnArrived(object sender, EventArrivedEventArgs e)
        {
            try
            {
                PropertyDataCollection p = e.NewEvent.Properties;
                uint id = ToUInt(p["EventID"].Value);
                uint data = ToUInt(p["EventData"].Value);
                string name = Convert.ToString(p["InstanceName"].Value);
                Action<uint, uint, string> h = EventArrived;
                if (h != null) h(id, data, name);
            }
            catch (Exception ex)
            {
                Log.W("WMI 事件解析失败: " + ex.Message);
            }
        }

        static uint ToUInt(object o)
        {
            try { return Convert.ToUInt32(o); } catch { return 0; }
        }

        public void Dispose()
        {
            try
            {
                if (watcher != null)
                {
                    watcher.EventArrived -= OnArrived;
                    watcher.Stop();
                    watcher.Dispose();
                }
            }
            catch { }
            watcher = null;
            Running = false;
        }
    }

    // =====================================================================
    //  低级键盘钩子（WH_KEYBOARD_LL）——处理以扫描码出现的“怪键”
    // =====================================================================
    class KeyboardHook : IDisposable
    {
        delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr GetModuleHandle(string lpModuleName);

        const int WH_KEYBOARD_LL = 13;
        IntPtr hookId = IntPtr.Zero;
        LowLevelKeyboardProc proc;
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        readonly HashSet<uint> swallowUps = new HashSet<uint>();   // 已吃掉的键，其抬起事件也一并吃掉
        long winSuppressUntilMs = -1;                              // 触发后短时间内的 LWin（某些 HP 机型接听键会跟一个 Win 键），吃掉防止弹出开始菜单
        const uint VK_LWIN_CODE = 0xE05B;

        /// <summary>按下任意键时触发：code = scanCode | (extended ? 0xE000 : 0)</summary>
        public event Action<uint, uint, bool> RawKeyDown;
        /// <summary>返回 true 表示吃掉这个键（不再传给系统）</summary>
        public Func<uint, bool> Intercept;
        public bool Running = false;

        public bool Start()
        {
            proc = HookProc;
            hookId = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
            Running = hookId != IntPtr.Zero;
            return Running;
        }

        IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                bool isDown = (msg == 0x0100 || msg == 0x0104); // WM_KEYDOWN / WM_SYSKEYDOWN
                bool isUp = (msg == 0x0101 || msg == 0x0105);   // WM_KEYUP   / WM_SYSKEYUP
                if (isDown || isUp)
                {
                    KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    if (k.dwExtraInfo == Actions.InjectMagic) return CallNextHookEx(hookId, nCode, wParam, lParam);
                    bool ext = (k.flags & 0x01) != 0;
                    uint code = k.scanCode | (ext ? 0xE000u : 0u);
                    long now = clock.ElapsedMilliseconds;

                    if (isDown)
                    {
                        // 已吃掉的键还处于按下状态时，后续的“自动重复”按下事件直接吞掉（不重复触发动作）
                        if (swallowUps.Contains(code)) return (IntPtr)1;
                        if (code == VK_LWIN_CODE && now <= winSuppressUntilMs)
                        {
                            swallowUps.Add(code);
                            return (IntPtr)1;
                        }
                        Action<uint, uint, bool> raw = RawKeyDown;
                        if (raw != null) { try { raw(code, k.vkCode, ext); } catch { } }
                        Func<uint, bool> ic = Intercept;
                        if (ic != null)
                        {
                            try
                            {
                                if (ic(code))
                                {
                                    swallowUps.Add(code);
                                    winSuppressUntilMs = now + 500;
                                    return (IntPtr)1;
                                }
                            }
                            catch { }
                        }
                    }
                    else // key up
                    {
                        if (swallowUps.Remove(code)) return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(hookId, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hookId);
                hookId = IntPtr.Zero;
            }
            Running = false;
        }
    }

    // =====================================================================
    //  学习模式窗口：按一下键，告诉你配置怎么写
    // =====================================================================
    class LearnForm : Form
    {
        TextBox box;
        readonly List<string> lineKeys = new List<string>();

        public LearnForm()
        {
            Text = "BizKeys — 按键识别（学习模式）";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(920, 560);
            MinimumSize = new Size(640, 360);
            Icon = SystemIcons.Application;

            Label tip = new Label();
            tip.Dock = DockStyle.Top;
            tip.AutoSize = false;
            tip.Height = 108;
            tip.Padding = new Padding(10, 8, 10, 4);
            tip.BackColor = Color.FromArgb(245, 248, 255);
            tip.Text =
                "请依次按一下你想重新定义的键（F12、显示器/共享键、接听键、挂断键……）。\r\n" +
                "每按一次，下面会出现一行记录：\r\n" +
                "   • HP-WMI —— 惠普 BIOS 硬件事件（hpqBEvnt），惠普 EliteBook / ZBook / ProBook 等多数商务本走这条\r\n" +
                "   • KEY    —— 键盘扫描码（其他品牌或走普通扫描码的机型）\r\n" +
                "选中一行 → 点“复制该行配置写法” → 粘贴到 BizKeys.ini 的等号左边，再写上动作（run= / open= / hotkey= / text=），\r\n" +
                "保存后在托盘图标右键菜单里点“重新加载配置”即可生效。";

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 46;

            Button btnCopyLine = new Button();
            btnCopyLine.Text = "复制该行配置写法";
            btnCopyLine.Width = 150;
            btnCopyLine.Height = 30;
            btnCopyLine.Location = new Point(10, 8);
            btnCopyLine.Click += delegate
            {
                int idx = box.GetLineFromCharIndex(box.SelectionStart);
                if (idx >= 0 && idx < lineKeys.Count)
                {
                    try { Clipboard.SetText(lineKeys[idx] + " = "); } catch { }
                }
                else MessageBox.Show(this, "请先用鼠标点一下（选中）要复制的那一行。", "BizKeys");
            };

            Button btnCopyAll = new Button();
            btnCopyAll.Text = "复制全部记录";
            btnCopyAll.Width = 110;
            btnCopyAll.Height = 30;
            btnCopyAll.Location = new Point(168, 8);
            btnCopyAll.Click += delegate
            {
                try { Clipboard.SetText(box.Text); } catch { }
            };

            Button btnClear = new Button();
            btnClear.Text = "清空";
            btnClear.Width = 70;
            btnClear.Height = 30;
            btnClear.Location = new Point(286, 8);
            btnClear.Click += delegate { box.Clear(); lineKeys.Clear(); };

            Button btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.Width = 80;
            btnClose.Height = 30;
            btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnClose.Location = new Point(bottom.Width - 92, 8);
            btnClose.Click += delegate { Hide(); };
            bottom.Resize += delegate { btnClose.Left = bottom.Width - btnClose.Width - 10; };

            bottom.Controls.Add(btnCopyLine);
            bottom.Controls.Add(btnCopyAll);
            bottom.Controls.Add(btnClear);
            bottom.Controls.Add(btnClose);

            box = new TextBox();
            box.Dock = DockStyle.Fill;
            box.Multiline = true;
            box.ReadOnly = true;
            box.WordWrap = false;
            box.ScrollBars = ScrollBars.Both;
            box.BackColor = Color.White;
            box.Font = new Font("Consolas", 9.5f);
            box.BackColor = Color.White;

            Controls.Add(box);
            Controls.Add(bottom);
            Controls.Add(tip);
        }

        public void AddWmi(uint id, uint data, string instanceName)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<uint, uint, string>(AddWmi), id, data, instanceName); } catch { }
                return;
            }
            string key = string.Format("hpwmi:0x{0:X}:0x{1:X}", id, data);
            string line = string.Format("[{0:HH:mm:ss}]  HP-WMI   EventID=0x{1:X} ({1})   EventData=0x{2:X} ({2})   ==>  {3} =",
                DateTime.Now, id, data, key);
            Log.W("[learn] " + line);
            AppendLine(line, key);
        }

        public void AddKey(uint code, uint vk, bool ext)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<uint, uint, bool>(AddKey), code, vk, ext); } catch { }
                return;
            }
            bool isExt = code >= 0xE000;
            uint scan = isExt ? (code & 0xFF) : code;
            string key = isExt ? string.Format("scan:0x{0:X}", code) : string.Format("scan:0x{0:X2}", scan);
            string line = string.Format("[{0:HH:mm:ss}]  KEY      scan=0x{1:X2}  extended={2,-3}  vk=0x{3:X2}   ==>  {4} =",
                DateTime.Now, scan, ext ? "yes" : "no", vk, key);
            Log.W("[learn] " + line);
            AppendLine(line, key);
        }

        void AppendLine(string line, string key)
        {
            if (box.TextLength > 400000) { box.Clear(); lineKeys.Clear(); }
            if (box.TextLength > 0) box.AppendText("\r\n");
            box.AppendText(line);
            lineKeys.Add(key);
            box.SelectionStart = box.TextLength;
            box.ScrollToCaret();
        }
    }

    // =====================================================================
    //  托盘应用主体
    // =====================================================================
    class TrayApp : ApplicationContext
    {
        NotifyIcon tray;
        ToolStripMenuItem miAutostart;
        ToolStripMenuItem miLearn;
        readonly string configPath;
        Config cfg;
        HpWmiWatcher wmi;
        KeyboardHook kb;
        LearnForm learn;
        readonly Dictionary<string, long> lastFire = new Dictionary<string, long>();
        readonly object fireLock = new object();

        public TrayApp(string cfgPath, bool openLearn)
        {
            configPath = cfgPath;
            BuildTray();
            cfg = LoadCfg();
            StartEngines();
            if (openLearn) ShowLearn();
            ShowBalloon("BizKeys 已运行", string.Format("已加载 {0} 条按键映射。右键托盘图标可打开“识别按键”。", cfg.RuleCount));
        }

        Config LoadCfg()
        {
            if (!File.Exists(configPath))
            {
                try { File.WriteAllText(configPath, DefaultIni(), new UTF8Encoding(false)); Log.W("已生成默认配置: " + configPath); }
                catch (Exception ex) { Log.W("生成默认配置失败: " + ex.Message); }
            }
            Config c = Config.Load(configPath);
            foreach (string w in c.Warnings) Log.W("配置警告: " + w);
            Log.W(string.Format("配置已加载: {0}   规则数: {1}   WMI: {2} 键: {3}", configPath, c.RuleCount, c.WmiByPair.Count + c.WmiById.Count, c.Scan.Count));
            return c;
        }

        void BuildTray()
        {
            tray = new NotifyIcon();
            tray.Icon = SystemIcons.Application;
            tray.Text = "BizKeys";
            tray.Visible = true;

            ContextMenuStrip menu = new ContextMenuStrip();

            miLearn = new ToolStripMenuItem("识别按键（学习模式）…");
            miLearn.Font = new Font(miLearn.Font, FontStyle.Bold);
            miLearn.Click += delegate { ShowLearn(); };
            menu.Items.Add(miLearn);

            ToolStripMenuItem miOpenCfg = new ToolStripMenuItem("打开配置文件");
            miOpenCfg.Click += delegate
            {
                try { Process.Start("notepad.exe", "\"" + configPath + "\""); }
                catch (Exception ex) { Log.W("打开配置失败: " + ex.Message); }
            };
            menu.Items.Add(miOpenCfg);

            ToolStripMenuItem miReload = new ToolStripMenuItem("重新加载配置");
            miReload.Click += delegate
            {
                cfg = LoadCfg();
                ShowBalloon("BizKeys", "配置已重新加载，共 " + cfg.RuleCount + " 条映射。");
            };
            menu.Items.Add(miReload);

            miAutostart = new ToolStripMenuItem("开机自启动");
            miAutostart.Checked = Program.IsAutostart();
            miAutostart.Click += delegate
            {
                bool target = !miAutostart.Checked;
                Program.SetAutostart(target);
                miAutostart.Checked = Program.IsAutostart();
            };
            menu.Items.Add(miAutostart);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miLog = new ToolStripMenuItem("查看日志");
            miLog.Click += delegate
            {
                try { if (File.Exists(Log.FilePath)) Process.Start("notepad.exe", "\"" + Log.FilePath + "\""); }
                catch (Exception ex) { Log.W("打开日志失败: " + ex.Message); }
            };
            menu.Items.Add(miLog);

            ToolStripMenuItem miAbout = new ToolStripMenuItem("关于 BizKeys");
            miAbout.Click += delegate
            {
                MessageBox.Show(
                    "BizKeys " + Program.Version + "\r\n\r\n" +
                    "把商务本上被 Skype for Business 遗弃的协作键（F12 日历 / 共享屏幕 / 接听 / 挂断）\r\n" +
                    "重新映射成启动软件、打开文件或网址、发送快捷键等。\r\n\r\n" +
                    "事件源：HP BIOS WMI 事件（root\\wmi: hpqBEvnt）+ 低级键盘钩子。\r\n" +
                    "配置文件：" + configPath + "\r\n" +
                    "开源协议：MIT",
                    "关于 BizKeys", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            menu.Items.Add(miAbout);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { ExitThread(); };
            menu.Items.Add(miExit);

            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowLearn(); };
        }

        void ShowBalloon(string title, string text)
        {
            try { tray.ShowBalloonTip(2500, title, text, ToolTipIcon.Info); } catch { }
        }

        void ShowLearn()
        {
            if (learn == null || learn.IsDisposed) learn = new LearnForm();
            if (!learn.Visible) learn.Show();
            learn.Activate();
        }

        void StartEngines()
        {
            wmi = new HpWmiWatcher();
            wmi.EventArrived += OnWmiEvent;
            bool wok = wmi.Start();
            Log.W("HP-WMI 监听: " + (wok ? "已启动 (root\\wmi: hpqBEvnt)" : "启动失败: " + wmi.StartStatus));

            kb = new KeyboardHook();
            kb.RawKeyDown += OnRawKeyDown;
            kb.Intercept = OnIntercept;
            bool kok = kb.Start();
            Log.W("键盘钩子: " + (kok ? "已安装" : "安装失败"));
        }

        void OnWmiEvent(uint id, uint data, string name)
        {
            if (learn != null && !learn.IsDisposed) learn.AddWmi(id, data, name);
            WmiRule rule;
            if (cfg != null && cfg.TryMatchWmi(id, data, out rule))
            {
                string k = "wmi:" + id + ":" + data;
                if (Debounce(k))
                {
                    Log.W(string.Format("触发 HP-WMI EventID=0x{0:X} EventData=0x{1:X} -> {2}", id, data, rule.Action));
                    Actions.Execute(rule.Action, cfg.BaseDir);
                }
            }
        }

        void OnRawKeyDown(uint code, uint vk, bool ext)
        {
            if (learn != null && !learn.IsDisposed) learn.AddKey(code, vk, ext);
        }

        bool OnIntercept(uint code)
        {
            ScanRule rule;
            if (cfg != null && cfg.Scan.TryGetValue(code, out rule))
            {
                if (Debounce("scan:" + code))
                {
                    Log.W(string.Format("触发扫描码 0x{0:X} -> {1}", code, rule.Action));
                    string act = rule.Action;
                    string bd = cfg.BaseDir;
                    ThreadPool.QueueUserWorkItem(delegate { Actions.Execute(act, bd); });
                }
                return true; // 吃掉这个键，避免输入乱七八糟的字符
            }
            return false;
        }

        bool Debounce(string key)
        {
            long now = Environment.TickCount;
            lock (fireLock)
            {
                long last;
                if (lastFire.TryGetValue(key, out last) && unchecked(now - last) < 350) return false;
                lastFire[key] = now;
                return true;
            }
        }

        public static string DefaultIni()
        {
            return
                "# BizKeys 默认配置\r\n" +
                "# 写法：事件 = 动作[; 动作...]\r\n" +
                "#   hpwmi:0xID[:0xDATA]   惠普 BIOS WMI 事件 (hpqBEvnt)\r\n" +
                "#   scan:0xNN             键盘扫描码（扩展键 0xE0NN）\r\n" +
                "# 动作：run=\"程序\" 参数 ; open=文件/网址 ; hotkey=ctrl+alt+t ; text=文字 ; none\r\n" +
                "# 用托盘菜单“识别按键（学习模式）”查出你机器上按键的事件号。\r\n";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { if (wmi != null) wmi.Dispose(); } catch { }
                try { if (kb != null) kb.Dispose(); } catch { }
                try { if (learn != null) learn.Dispose(); } catch { }
                try { if (tray != null) { tray.Visible = false; tray.Dispose(); } } catch { }
            }
            base.Dispose(disposing);
        }
    }

    // =====================================================================
    //  自检
    // =====================================================================
    static class SelfTest
    {
        public static bool Run(string cfgPath)
        {
            StringBuilder sb = new StringBuilder();
            bool pass = true;
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "bizkeys_selftest");
                Directory.CreateDirectory(dir);
                string ini = Path.Combine(dir, "test.ini");
                string content =
                    "# comment\r\n" +
                    "; comment2\r\n" +
                    "[section]\r\n" +
                    "hpwmi:0x1D:0x21A5 = run=\"notepad.exe\"\r\n" +
                    "hpwmi:0x21 = open=https://example.com ; hotkey=ctrl+alt+t\r\n" +
                    "scan:0x29 = run=notepad.exe\r\n" +
                    "scan:0xe02f = text=hello\r\n" +
                    "bogus:1 = none\r\n";
                File.WriteAllText(ini, content, new UTF8Encoding(false));
                Config c = Config.Load(ini);
                sb.AppendLine("rules=" + c.RuleCount + " warnings=" + c.Warnings.Count + " wmiPair=" + c.WmiByPair.Count + " wmiId=" + c.WmiById.Count + " scan=" + c.Scan.Count);
                if (c.RuleCount != 4 || c.Warnings.Count != 1 || c.WmiByPair.Count != 1 || c.WmiById.Count != 1 || c.Scan.Count != 2) pass = false;

                WmiRule r;
                if (!c.TryMatchWmi(0x1D, 0x21A5, out r) || r.Action != "run=\"notepad.exe\"") { pass = false; sb.AppendLine("FAIL exact match"); }
                if (c.TryMatchWmi(0x1D, 0x9999, out r)) { pass = false; sb.AppendLine("FAIL: pair rule must not match other data"); }
                if (!c.TryMatchWmi(0x21, 0x0, out r) || !r.Action.Contains("hotkey=ctrl+alt+t")) { pass = false; sb.AppendLine("FAIL id match"); }
                ScanRule sr;
                if (!c.Scan.TryGetValue(0x29, out sr)) { pass = false; sb.AppendLine("FAIL scan 0x29"); }
                if (!c.Scan.TryGetValue(0xE02F, out sr)) { pass = false; sb.AppendLine("FAIL scan 0xE02F"); }

                string exe, args;
                Actions.ParseCommandLine("\"C:\\Program Files\\X y\\a.exe\" --flag 1", out exe, out args);
                if (exe != "C:\\Program Files\\X y\\a.exe" || args != "--flag 1") { pass = false; sb.AppendLine("FAIL parse quoted cmd: [" + exe + "][" + args + "]"); }
                Actions.ParseCommandLine("notepad.exe hello.txt", out exe, out args);
                if (exe != "notepad.exe" || args != "hello.txt") { pass = false; sb.AppendLine("FAIL parse simple cmd"); }

                // TestMatch 逻辑：上面 TryMatchWmi(0x1D, 0x9999) 应该返回 false；这里用另一种写法校验
                Config c2 = new Config();
                WmiRule r2 = new WmiRule(); r2.Id = 0x1D; r2.HasData = true; r2.Data = 0x21A5; r2.Action = "x";
                c2.WmiByPair["1D:21A5"] = r2;
                WmiRule rr;
                bool m1 = c2.TryMatchWmi(0x1D, 0x21A5, out rr);
                bool m2 = c2.TryMatchWmi(0x1D, 0x1111, out rr);
                if (!m1 || m2) { pass = false; sb.AppendLine("FAIL pair-only match logic"); }

                sb.AppendLine(pass ? "SELFTEST PASS" : "SELFTEST FAIL");
            }
            catch (Exception ex)
            {
                pass = false;
                sb.AppendLine("SELFTEST EXCEPTION: " + ex);
            }
            try
            {
                Directory.CreateDirectory(Log.Dir);
                File.WriteAllText(Path.Combine(Log.Dir, "selftest.log"), sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
            return pass;
        }
    }

    // =====================================================================
    //  入口
    // =====================================================================
    static class Program
    {
        public const string Version = "0.1.1";
        public const string RunKeyName = "BizKeys";

        [STAThread]
        static void Main(string[] args)
        {
            string configPath = Path.Combine(
                Path.GetDirectoryName(Application.ExecutablePath), "BizKeys.ini");
            bool learnMode = false;
            bool quiet = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--config" && i + 1 < args.Length) { configPath = args[++i]; }
                else if (a == "--learn") { learnMode = true; }
                else if (a == "--quiet") { quiet = true; }
                else if (a == "--install")
                {
                    SetAutostart(true);
                    if (!quiet) MessageBox.Show("已设置开机自启动。\r\n下次登录 Windows 后 BizKeys 会自动在托盘运行。", "BizKeys");
                    return;
                }
                else if (a == "--uninstall")
                {
                    SetAutostart(false);
                    if (!quiet) MessageBox.Show("已取消开机自启动。", "BizKeys");
                    return;
                }
                else if (a == "--selftest") { Environment.ExitCode = SelfTest.Run(configPath) ? 0 : 1; return; }
                else if (a == "--run-action" && i + 1 < args.Length)
                {
                    Actions.Execute(args[++i], Path.GetDirectoryName(Path.GetFullPath(configPath)));
                    Thread.Sleep(800);
                    return;
                }
                else if (a == "--help" || a == "-h" || a == "/?")
                {
                    MessageBox.Show(
                        "BizKeys " + Version + "\r\n\r\n" +
                        "BizKeys.exe                  后台运行（托盘图标），按 BizKeys.ini 执行映射\r\n" +
                        "BizKeys.exe --learn          直接打开“识别按键（学习模式）”窗口\r\n" +
                        "BizKeys.exe --config <文件>  指定配置文件路径\r\n" +
                        "BizKeys.exe --install        设置开机自启动\r\n" +
                        "BizKeys.exe --uninstall      取消开机自启动\r\n" +
                        "BizKeys.exe --run-action \"动作\"   测试执行动作（如 open=notepad.exe）\r\n" +
                        "BizKeys.exe --selftest       自检（结果写到 %LOCALAPPDATA%\\BizKeys\\selftest.log）\r\n",
                        "BizKeys " + Version, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "BizKeys_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("BizKeys 已经在运行了。\r\n请在屏幕右下角（系统托盘）找到它的图标，右键即可操作。", "BizKeys");
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (TrayApp ctx = new TrayApp(configPath, learnMode))
                {
                    Application.Run(ctx);
                }
            }
        }

        public static void SetAutostart(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) return;
                    if (on) k.SetValue(RunKeyName, "\"" + Application.ExecutablePath + "\"");
                    else
                    {
                        if (k.GetValue(RunKeyName) != null) k.DeleteValue(RunKeyName, false);
                    }
                }
                Log.W("开机自启: " + (on ? "开启" : "关闭"));
            }
            catch (Exception ex) { Log.W("设置开机自启失败: " + ex.Message); }
        }

        public static bool IsAutostart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    return k != null && k.GetValue(RunKeyName) != null;
                }
            }
            catch { return false; }
        }
    }
}
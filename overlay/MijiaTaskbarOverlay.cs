using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MijiaTaskbarOverlay
{
    internal static class AppPaths
    {
        public static readonly string InstallDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MijiaTaskbarHub");

        public static readonly string ConfigPath = Path.Combine(DataDir, "config.json");
        public static readonly string StatePath = Path.Combine(DataDir, "state.json");
        public static readonly string DevicesPath = Path.Combine(DataDir, "devices.json");
        public static readonly string CmdPath = Path.Combine(DataDir, "cmd.json");
        public static readonly string QrPath = Path.Combine(DataDir, "qr_login.png");

        public static readonly string BackendMetaPath = Path.Combine(InstallDir, "backend_path.txt");

        public static void EnsureDataDir()
        {
            if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
        }

        public static bool ResolveBackend(out string pywPath, out string scriptPath, out string workDir)
        {
            pywPath = null;
            scriptPath = null;
            workDir = InstallDir;

            // 1. 优先读取 install.ps1 写入的后端路径配置
            if (File.Exists(BackendMetaPath))
            {
                try
                {
                    string[] lines = File.ReadAllLines(BackendMetaPath, Encoding.UTF8);
                    if (lines.Length >= 2 && File.Exists(lines[0].Trim()) && File.Exists(lines[1].Trim()))
                    {
                        pywPath = lines[0].Trim();
                        scriptPath = lines[1].Trim();
                        workDir = Path.GetDirectoryName(scriptPath);
                        return true;
                    }
                }
                catch { }
            }

            // 2. 同级目录结构（如直接从项目目录运行）
            string candPyw = Path.Combine(InstallDir, @".venv\Scripts\pythonw.exe");
            string candScript = Path.Combine(InstallDir, @"backend\mijia_hub_backend.py");
            if (File.Exists(candPyw) && File.Exists(candScript))
            {
                pywPath = candPyw;
                scriptPath = candScript;
                workDir = InstallDir;
                return true;
            }

            string parentDir = Directory.GetParent(InstallDir) != null ? Directory.GetParent(InstallDir).FullName : InstallDir;
            candPyw = Path.Combine(parentDir, @".venv\Scripts\pythonw.exe");
            candScript = Path.Combine(parentDir, @"backend\mijia_hub_backend.py");
            if (File.Exists(candPyw) && File.Exists(candScript))
            {
                pywPath = candPyw;
                scriptPath = candScript;
                workDir = parentDir;
                return true;
            }

            return false;
        }
    }

    internal static class SlotCatalog
    {
        public sealed class SlotOption
        {
            public string Key { get; set; }
            public string Label { get; set; }
            public int BaseWidth { get; set; }
            public override string ToString() { return Label; }
        }

        public static readonly SlotOption[] Options = new[]
        {
            new SlotOption { Key = "plug_power_gpu", Label = "插座功率 + GPU 温度", BaseWidth = 84 },
            new SlotOption { Key = "plug_power",     Label = "仅插座实时功率",     BaseWidth = 76 },
            new SlotOption { Key = "gpu_temp",       Label = "仅 NVIDIA GPU 温度", BaseWidth = 78 },
            new SlotOption { Key = "today_kwh",      Label = "智能插座今日电量",   BaseWidth = 86 },
            new SlotOption { Key = "air_purifier",   Label = "净化器档位 + PM2.5", BaseWidth = 88 },
            new SlotOption { Key = "air_env",        Label = "净化器温湿度",       BaseWidth = 84 },
            new SlotOption { Key = "air_filter",     Label = "净化器滤芯剩余寿命", BaseWidth = 78 },
            new SlotOption { Key = "none",           Label = "（隐藏此栏）",       BaseWidth = 0  },
        };

        public static SlotOption Find(string key)
        {
            foreach (var o in Options)
            {
                if (string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase)) return o;
            }
            return Options[Options.Length - 1];
        }
    }

    internal sealed class LinkedGameRule
    {
        public string name { get; set; }
        public string path { get; set; }
        public bool enabled { get; set; }
    }

    internal sealed class HubConfig
    {
        public bool setup_completed { get; set; }
        public int offset_x { get; set; }
        public string position_preset { get; set; }
        public string plug_did { get; set; }
        public string air_did { get; set; }
        public List<string> slots { get; set; }
        public bool game_link_enabled { get; set; }
        public int game_active_fan_level { get; set; }
        public List<LinkedGameRule> linked_games { get; set; }

        public static HubConfig CreateDefault()
        {
            return new HubConfig
            {
                setup_completed = false,
                offset_x = 12,
                position_preset = "left",
                plug_did = "",
                air_did = "",
                slots = new List<string> { "plug_power_gpu", "today_kwh", "air_purifier" },
                game_link_enabled = true,
                game_active_fan_level = 6,
                linked_games = new List<LinkedGameRule>(),
            };
        }

        public void Normalize()
        {
            if (slots == null || slots.Count != 3)
                slots = new List<string> { "plug_power_gpu", "today_kwh", "air_purifier" };
            if (linked_games == null)
                linked_games = new List<LinkedGameRule>();
            if (game_active_fan_level < 1 || game_active_fan_level > 10)
                game_active_fan_level = 6;
            if (string.IsNullOrEmpty(position_preset))
                position_preset = "left";
            if (plug_did == null) plug_did = "";
            if (air_did == null) air_did = "";
        }
    }

    internal sealed class MijiaDeviceItem
    {
        public string did { get; set; }
        public string name { get; set; }
        public string model { get; set; }
        public bool isOnline { get; set; }

        public override string ToString()
        {
            if (string.IsNullOrEmpty(did)) return name;
            return string.Format("{0} ({1}){2}", name, model, isOnline ? "" : " [离线]");
        }
    }

    internal sealed class HubState
    {
        public bool logged_in { get; set; }
        public string login_status { get; set; }
        public string login_message { get; set; }
        public string qr_path { get; set; }
        public double? power { get; set; }
        public int? gpu_temp { get; set; }
        public double? today_kwh { get; set; }
        public bool? air_on { get; set; }
        public int? air_mode { get; set; }
        public int? air_fan { get; set; }
        public int? air_pm25 { get; set; }
        public double? air_temp { get; set; }
        public int? air_humidity { get; set; }
        public int? air_filter { get; set; }
        public List<string> active_games { get; set; }
        public bool game_link_enabled { get; set; }
        public string last_update { get; set; }
    }

    internal static class Native
    {
        public const int WS_POPUP = unchecked((int)0x80000000);
        public const int WS_VISIBLE = 0x10000000;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        public const int GWL_EXSTYLE = -20;
        public const uint GW_HWNDPREV = 3;
        public const int DWMWA_CLOAKED = 14;

        public const int SW_HIDE = 0;
        public const int SW_SHOWNOACTIVATE = 4;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;

        public const int ULW_ALPHA = 0x00000002;
        public const byte AC_SRC_OVER = 0x00;
        public const byte AC_SRC_ALPHA = 0x01;

        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_RBUTTONUP = 0x0205;
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int MA_NOACTIVATE = 3;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr SetCapture(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        public static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);
    }

    internal sealed class OverlayForm : Form
    {
        private static readonly HashSet<string> ShellIgnoreClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
            "Progman",
            "WorkerW",
            "Windows.UI.Core.CoreWindow",
            "XamlExplorerHostIslandWindow",
            "TopLevelWindowForOverflowXamlIsland",
            "NotifyIconOverflowWindow",
            "MultitaskingViewFrame",
        };

        private static readonly HashSet<string> ScreenshotProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ScreenClippingHost", "SnippingTool", "Snipaste", "PixPin",
            "ShareX", "FSCapture", "WeChat", "Weixin", "QQ",
            "WXWork", "DingTalk", "Feishu", "Lark",
        };

        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly PrivateFontCollection _pfc = new PrivateFontCollection();
        private FontFamily _fontFamily;
        private readonly Dictionary<float, Font> _fontCache = new Dictionary<float, Font>();

        internal HubConfig Config { get; private set; }
        internal HubState State { get; private set; }

        private readonly System.Windows.Forms.Timer _zTimer;
        private readonly System.Windows.Forms.Timer _stateTimer;

        private IntPtr _tbHwnd = IntPtr.Zero;
        internal int TbLeft { get; private set; }
        internal int TbTop { get; private set; }
        internal int TbWidth { get; private set; }
        internal int TbHeight { get; private set; }
        internal float ScaleFactor { get; private set; }

        private int _widgetWidth = 256;
        private bool _hiddenForFullscreen;
        private bool _dragging;
        private int _dragStartCursorX;
        private int _dragStartOffsetX;
        private bool _dialogOpen;

        private DateTime _lastStateWriteUtc = DateTime.MinValue;
        private DateTime _lastGeomCheckUtc = DateTime.MinValue;
        private DateTime _lastThemeCheckUtc = DateTime.MinValue;
        private bool _cachedLightTheme;
        private string _lastRenderKey = "";
        private int _trimCounter;

        public OverlayForm()
        {
            AppPaths.EnsureDataDir();
            TbHeight = 48;
            ScaleFactor = 1.0f;
            State = new HubState { last_update = "--:--:--", active_games = new List<string>() };

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;

            LoadMiSansFont();
            RefreshTaskbarGeometry();
            LoadConfig();
            _widgetWidth = CalcWidth();
            Bounds = new Rectangle(TbLeft + Config.offset_x, TbTop, _widgetWidth, TbHeight);

            EnsureBackendRunning();
            ReadStateIfChanged();

            _zTimer = new System.Windows.Forms.Timer { Interval = 60 };
            _zTimer.Tick += (s, e) => KeepOnTaskbar();
            _zTimer.Start();

            _stateTimer = new System.Windows.Forms.Timer { Interval = 450 };
            _stateTimer.Tick += (s, e) =>
            {
                if (ReadStateIfChanged())
                {
                    PaintLayered(false);
                }
                _trimCounter++;
                if (_trimCounter == 6 || _trimCounter % 120 == 0)
                {
                    TrimMemory();
                }
            };
            _stateTimer.Start();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style = Native.WS_POPUP | Native.WS_VISIBLE;
                cp.ExStyle = Native.WS_EX_LAYERED | Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            PaintLayered(true);
            TrimMemory();

            // 首次打开时按顺序弹出引导向导（扫码登录 -> 显示数据选择 -> 位置选择）
            if (!Config.setup_completed)
            {
                BeginInvoke(new Action(() => OpenSetupWizard()));
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = new IntPtr(Native.MA_NOACTIVATE);
                return;
            }
            if (m.Msg == Native.WM_LBUTTONDOWN)
            {
                Native.POINT pt;
                Native.GetCursorPos(out pt);
                _dragging = true;
                _dragStartCursorX = pt.X;
                _dragStartOffsetX = Config.offset_x;
                Native.SetCapture(Handle);
                return;
            }
            if (m.Msg == Native.WM_MOUSEMOVE && _dragging)
            {
                Native.POINT pt;
                Native.GetCursorPos(out pt);
                int newX = _dragStartOffsetX + (pt.X - _dragStartCursorX);
                newX = Math.Max(0, Math.Min(TbWidth - _widgetWidth, newX));
                if (newX != Config.offset_x)
                {
                    Config.offset_x = newX;
                    Config.position_preset = "custom";
                    Native.SetWindowPos(Handle, Native.HWND_TOPMOST, TbLeft + Config.offset_x, TbTop, _widgetWidth, TbHeight, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
                }
                return;
            }
            if (m.Msg == Native.WM_LBUTTONUP && _dragging)
            {
                _dragging = false;
                Native.ReleaseCapture();
                SaveConfigAndReloadBackend(false);
                return;
            }
            if (m.Msg == Native.WM_RBUTTONUP)
            {
                ShowContextMenu();
                return;
            }
            base.WndProc(ref m);
        }

        private void LoadMiSansFont()
        {
            string localFonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Fonts");
            string[] candidates =
            {
                @"C:\Windows\Fonts\MiSans-Medium.otf",
                @"C:\Windows\Fonts\MiSans-Medium.ttf",
                @"C:\Windows\Fonts\MiSans-Regular.otf",
                @"C:\Windows\Fonts\MiSans-Regular.ttf",
                Path.Combine(localFonts, "MiSans-Regular.otf"),
                Path.Combine(localFonts, "MiSans-Regular.ttf"),
            };
            foreach (string p in candidates)
            {
                if (File.Exists(p))
                {
                    try
                    {
                        _pfc.AddFontFile(p);
                        if (_pfc.Families.Length > 0)
                        {
                            _fontFamily = _pfc.Families[0];
                            return;
                        }
                    }
                    catch { }
                }
            }
            _fontFamily = new FontFamily("Segoe UI");
        }

        private Font GetFont(float pxSize)
        {
            float key = (float)Math.Round(pxSize, 1);
            Font f;
            if (_fontCache.TryGetValue(key, out f)) return f;
            f = new Font(_fontFamily, key, FontStyle.Regular, GraphicsUnit.Pixel);
            _fontCache[key] = f;
            return f;
        }

        internal int CalcWidth()
        {
            int totalBase = 0;
            foreach (string s in Config.slots)
            {
                totalBase += SlotCatalog.Find(s).BaseWidth;
            }
            if (totalBase <= 0) totalBase = 84;
            return (int)Math.Round(totalBase * ScaleFactor);
        }

        internal void ApplyOffsetPreview(int offsetX, string preset)
        {
            _widgetWidth = CalcWidth();
            Config.offset_x = Math.Max(0, Math.Min(Math.Max(0, TbWidth - _widgetWidth), offsetX));
            if (!string.IsNullOrEmpty(preset)) Config.position_preset = preset;
            PaintLayered(true);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, TbLeft + Config.offset_x, TbTop, _widgetWidth, TbHeight, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
        }

        private void LoadConfig()
        {
            Config = HubConfig.CreateDefault();
            if (File.Exists(AppPaths.ConfigPath))
            {
                try
                {
                    string txt = File.ReadAllText(AppPaths.ConfigPath, Encoding.UTF8);
                    var loaded = _json.Deserialize<HubConfig>(txt);
                    if (loaded != null) Config = loaded;
                }
                catch { }
            }
            Config.Normalize();
        }

        internal void SaveConfigAndReloadBackend(bool notifyBackend)
        {
            try
            {
                Config.Normalize();
                string txt = _json.Serialize(Config);
                File.WriteAllText(AppPaths.ConfigPath, txt, new UTF8Encoding(false));
            }
            catch { }

            _widgetWidth = CalcWidth();
            Config.offset_x = Math.Max(0, Math.Min(Math.Max(0, TbWidth - _widgetWidth), Config.offset_x));
            PaintLayered(true);
            if (notifyBackend) SendCommand("{\"action\":\"reload_config\"}");
        }

        internal void SendCommand(string jsonBody)
        {
            try
            {
                string tmp = AppPaths.CmdPath + ".tmp";
                File.WriteAllText(tmp, jsonBody, new UTF8Encoding(false));
                if (File.Exists(AppPaths.CmdPath)) File.Delete(AppPaths.CmdPath);
                File.Move(tmp, AppPaths.CmdPath);
            }
            catch { }
        }

        internal List<MijiaDeviceItem> LoadDevicesList()
        {
            var list = new List<MijiaDeviceItem>();
            if (!File.Exists(AppPaths.DevicesPath)) return list;
            try
            {
                string txt = File.ReadAllText(AppPaths.DevicesPath, Encoding.UTF8);
                var parsed = _json.Deserialize<List<MijiaDeviceItem>>(txt);
                if (parsed != null) list.AddRange(parsed);
            }
            catch { }
            return list;
        }

        private void EnsureBackendRunning()
        {
            try
            {
                string pyw, script, workDir;
                if (!AppPaths.ResolveBackend(out pyw, out script, out workDir)) return;
                var psi = new ProcessStartInfo
                {
                    FileName = pyw,
                    Arguments = "\"" + script + "\"",
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                Process.Start(psi);
            }
            catch { }
        }

        private bool IsLightTaskbar()
        {
            if ((DateTime.UtcNow - _lastThemeCheckUtc).TotalSeconds < 10.0)
                return _cachedLightTheme;
            _lastThemeCheckUtc = DateTime.UtcNow;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("SystemUsesLightTheme");
                        if (v is int)
                        {
                            _cachedLightTheme = ((int)v) == 1;
                            return _cachedLightTheme;
                        }
                    }
                }
            }
            catch { }
            return _cachedLightTheme;
        }

        private void RefreshTaskbarGeometry()
        {
            IntPtr tb = Native.FindWindow("Shell_TrayWnd", null);
            if (tb != IntPtr.Zero)
            {
                Native.RECT r;
                if (Native.GetWindowRect(tb, out r))
                {
                    uint dpi = Native.GetDpiForWindow(tb);
                    if (dpi == 0) dpi = 96;
                    int w = r.Right - r.Left;
                    int h = r.Bottom - r.Top;
                    if (w > 0 && h > 0)
                    {
                        _tbHwnd = tb;
                        TbLeft = r.Left;
                        TbTop = r.Top;
                        TbWidth = w;
                        TbHeight = h;
                        ScaleFactor = dpi / 96.0f;
                        return;
                    }
                }
            }
            int sw = Native.GetSystemMetrics(0);
            int sh = Native.GetSystemMetrics(1);
            if (sw <= 0) sw = 1920;
            if (sh <= 0) sh = 1080;
            TbLeft = 0;
            TbTop = sh - 48;
            TbWidth = sw;
            TbHeight = 48;
            ScaleFactor = 1.0f;
        }

        private bool IsScreenshotOverlayActive(int sw, int sh)
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Handle || fg == _tbHwnd || !Native.IsWindowVisible(fg))
                return false;

            Native.RECT r;
            if (!Native.GetWindowRect(fg, out r)) return false;
            if (r.Left > 2 || r.Top > 2 || r.Right < sw - 2 || r.Bottom < sh - 2) return false;

            var clsBuf = new StringBuilder(64);
            Native.GetClassName(fg, clsBuf, 64);
            if (ShellIgnoreClasses.Contains(clsBuf.ToString())) return false;

            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            if (pid != 0)
            {
                try
                {
                    using (var p = Process.GetProcessById((int)pid))
                    {
                        if (ScreenshotProcessNames.Contains(p.ProcessName)) return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private bool IsTaskbarOccludedOrHidden()
        {
            if (_tbHwnd == IntPtr.Zero || !Native.IsWindowVisible(_tbHwnd)) return true;

            Native.RECT tbRect;
            if (!Native.GetWindowRect(_tbHwnd, out tbRect)) return true;

            int sw = Native.GetSystemMetrics(0);
            int sh = Native.GetSystemMetrics(1);
            if (tbRect.Top >= sh - 4 || tbRect.Bottom <= tbRect.Top) return true;

            if (IsScreenshotOverlayActive(sw, sh)) return true;

            IntPtr cur = Native.GetWindow(_tbHwnd, Native.GW_HWNDPREV);
            int steps = 0;
            var clsBuf = new StringBuilder(64);
            while (cur != IntPtr.Zero && steps < 256)
            {
                steps++;
                if (cur != Handle && Native.IsWindowVisible(cur))
                {
                    int ex = Native.GetWindowLong(cur, Native.GWL_EXSTYLE);
                    if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT)) == 0)
                    {
                        Native.RECT wr;
                        if (Native.GetWindowRect(cur, out wr))
                        {
                            if (wr.Left <= 0 && wr.Top <= 0 && wr.Right >= sw && wr.Bottom >= sh)
                            {
                                clsBuf.Clear();
                                Native.GetClassName(cur, clsBuf, 64);
                                if (!ShellIgnoreClasses.Contains(clsBuf.ToString()))
                                {
                                    int cloaked;
                                    if (Native.DwmGetWindowAttribute(cur, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) != 0 || cloaked == 0)
                                        return true;
                                }
                            }
                        }
                    }
                }
                cur = Native.GetWindow(cur, Native.GW_HWNDPREV);
            }
            return false;
        }

        private bool IsBelowTaskbar()
        {
            if (Handle == IntPtr.Zero || _tbHwnd == IntPtr.Zero) return false;
            IntPtr cur = Native.GetWindow(Handle, Native.GW_HWNDPREV);
            int steps = 0;
            while (cur != IntPtr.Zero && steps < 256)
            {
                if (cur == _tbHwnd) return true;
                cur = Native.GetWindow(cur, Native.GW_HWNDPREV);
                steps++;
            }
            return false;
        }

        private void KeepOnTaskbar()
        {
            // 打开设置/向导弹窗或正在拖动时，不执行周期性 SetWindowPos，避免导致下拉框(ComboBox)展开后立即收回
            if (_dragging || _dialogOpen || Handle == IntPtr.Zero) return;

            if (_tbHwnd == IntPtr.Zero || !Native.IsWindow(_tbHwnd) || (DateTime.UtcNow - _lastGeomCheckUtc).TotalSeconds >= 1.0)
            {
                _lastGeomCheckUtc = DateTime.UtcNow;
                int oldL = TbLeft, oldT = TbTop, oldH = TbHeight;
                float oldS = ScaleFactor;
                RefreshTaskbarGeometry();
                if (oldL != TbLeft || oldT != TbTop || oldH != TbHeight || Math.Abs(oldS - ScaleFactor) > 0.01f)
                {
                    _widgetWidth = CalcWidth();
                    PaintLayered(true);
                }
            }

            if (IsTaskbarOccludedOrHidden())
            {
                if (!_hiddenForFullscreen)
                {
                    Native.ShowWindow(Handle, Native.SW_HIDE);
                    _hiddenForFullscreen = true;
                }
            }
            else
            {
                if (_hiddenForFullscreen)
                {
                    Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                    _hiddenForFullscreen = false;
                    Native.SetWindowPos(
                        Handle, Native.HWND_TOPMOST,
                        TbLeft + Config.offset_x, TbTop,
                        _widgetWidth, TbHeight,
                        Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
                }
                else if (IsBelowTaskbar())
                {
                    Native.SetWindowPos(
                        Handle, Native.HWND_TOPMOST,
                        TbLeft + Config.offset_x, TbTop,
                        _widgetWidth, TbHeight,
                        Native.SWP_NOACTIVATE | Native.SWP_NOSIZE | Native.SWP_NOMOVE);
                }
            }
        }

        internal bool ReadStateIfChanged()
        {
            if (!File.Exists(AppPaths.StatePath)) return false;
            try
            {
                DateTime wt = File.GetLastWriteTimeUtc(AppPaths.StatePath);
                if (wt == _lastStateWriteUtc) return false;
                string txt = File.ReadAllText(AppPaths.StatePath, Encoding.UTF8);
                var parsed = _json.Deserialize<HubState>(txt);
                if (parsed == null) return false;
                _lastStateWriteUtc = wt;
                if (parsed.active_games == null) parsed.active_games = new List<string>();
                if (string.IsNullOrEmpty(parsed.last_update)) parsed.last_update = "--:--:--";
                State = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void FormatAirStatus(out string iconKind, out string line1, out string line2)
        {
            if (State.air_on.HasValue && !State.air_on.Value)
            {
                iconKind = "off"; line1 = "已关机";
            }
            else if (State.air_mode == 0)
            {
                iconKind = "auto"; line1 = "自动";
            }
            else if (State.air_mode == 1)
            {
                iconKind = "moon"; line1 = "睡眠";
            }
            else if (State.air_mode == 2)
            {
                iconKind = "heart";
                line1 = State.air_fan.HasValue ? (State.air_fan.Value + "档") : "--";
            }
            else
            {
                iconKind = null; line1 = "净化 --";
            }
            line2 = State.air_pm25.HasValue ? ("PM " + State.air_pm25.Value) : "净化器";
        }

        private Tuple<string, string, Color, string, Color, int> BuildSlotVisual(string slotKey, bool light, float sc2)
        {
            Color baseMain = light ? Color.FromArgb(24, 24, 24) : Color.White;
            Color baseSub = light ? Color.FromArgb(65, 75, 88) : Color.FromArgb(218, 218, 224);
            Color muted = light ? Color.FromArgb(107, 114, 128) : Color.FromArgb(156, 163, 175);

            var opt = SlotCatalog.Find(slotKey);
            if (opt.BaseWidth <= 0) return null;
            int w = (int)Math.Round(opt.BaseWidth * sc2);

            Color powerColor = !State.power.HasValue ? muted
                : (State.power.Value >= 600 ? (light ? Color.FromArgb(220, 38, 38) : Color.FromArgb(248, 113, 113))
                : (State.power.Value >= 300 ? (light ? Color.FromArgb(194, 65, 12) : Color.FromArgb(251, 191, 36)) : baseMain));

            Color gpuColor = !State.gpu_temp.HasValue ? muted
                : (State.gpu_temp.Value >= 85 ? (light ? Color.FromArgb(220, 38, 38) : Color.FromArgb(248, 113, 113))
                : (State.gpu_temp.Value >= 75 ? (light ? Color.FromArgb(194, 65, 12) : Color.FromArgb(251, 191, 36)) : baseSub));

            string powerStr = State.power.HasValue ? ((int)Math.Round(State.power.Value) + " W") : "-- W";
            string gpuStr = State.gpu_temp.HasValue ? ("GPU " + State.gpu_temp.Value + "°C") : "GPU --°C";

            if (opt.Key == "plug_power_gpu")
                return Tuple.Create<string, string, Color, string, Color, int>(null, powerStr, powerColor, gpuStr, gpuColor, w);

            if (opt.Key == "plug_power")
                return Tuple.Create<string, string, Color, string, Color, int>(null, powerStr, powerColor, "实时功率", baseSub, w);

            if (opt.Key == "gpu_temp")
            {
                string gMain = State.gpu_temp.HasValue ? (State.gpu_temp.Value + "°C") : "--°C";
                Color gMainColor = !State.gpu_temp.HasValue ? muted
                    : (State.gpu_temp.Value >= 85 ? (light ? Color.FromArgb(220, 38, 38) : Color.FromArgb(248, 113, 113))
                    : (State.gpu_temp.Value >= 75 ? (light ? Color.FromArgb(194, 65, 12) : Color.FromArgb(251, 191, 36)) : baseMain));
                return Tuple.Create<string, string, Color, string, Color, int>(null, gMain, gMainColor, "GPU 温度", baseSub, w);
            }

            if (opt.Key == "today_kwh")
            {
                string kStr = State.today_kwh.HasValue ? (State.today_kwh.Value.ToString("F2") + " 度") : "-- 度";
                return Tuple.Create<string, string, Color, string, Color, int>(null, kStr, State.today_kwh.HasValue ? baseMain : muted, "今日电量", baseSub, w);
            }

            if (opt.Key == "air_purifier")
            {
                string icon, l1, l2;
                FormatAirStatus(out icon, out l1, out l2);
                Color c1 = (State.air_on.HasValue && !State.air_on.Value) ? muted : baseMain;
                return Tuple.Create(icon, l1, c1, l2, baseSub, w);
            }

            if (opt.Key == "air_env")
            {
                string tStr = State.air_temp.HasValue ? (State.air_temp.Value.ToString("F1") + "°C") : "--°C";
                string hStr = State.air_humidity.HasValue ? ("湿度 " + State.air_humidity.Value + "%") : "室内湿度";
                return Tuple.Create<string, string, Color, string, Color, int>(null, tStr, State.air_temp.HasValue ? baseMain : muted, hStr, baseSub, w);
            }

            if (opt.Key == "air_filter")
            {
                string fStr = State.air_filter.HasValue ? (State.air_filter.Value + "%") : "--%";
                Color fc = !State.air_filter.HasValue ? muted
                    : (State.air_filter.Value <= 15 ? (light ? Color.FromArgb(220, 38, 38) : Color.FromArgb(248, 113, 113)) : baseMain);
                return Tuple.Create<string, string, Color, string, Color, int>(null, fStr, fc, "滤芯剩余", baseSub, w);
            }

            return null;
        }

        private void DrawMijiaIcon(Graphics g, string kind, float x, float y, float size, Color color)
        {
            float stroke = Math.Max(1.3f, size * 0.095f);
            using (var pen = new Pen(color, stroke) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var brush = new SolidBrush(color))
            {
                if (kind == "heart")
                {
                    var pts = new PointF[65];
                    float cx = x + size / 2f;
                    float cy = y + size * 0.48f;
                    float sc = size / 38f;
                    for (int i = 0; i <= 64; i++)
                    {
                        double t = 2.0 * Math.PI * i / 64.0;
                        double hx = 16.0 * Math.Pow(Math.Sin(t), 3);
                        double hy = -(13.0 * Math.Cos(t) - 5.0 * Math.Cos(2 * t) - 2.0 * Math.Cos(3 * t) - Math.Cos(4 * t));
                        pts[i] = new PointF((float)(cx + hx * sc), (float)(cy + hy * sc));
                    }
                    g.DrawLines(pen, pts);
                }
                else if (kind == "moon")
                {
                    float cx1 = x + size * 0.50f;
                    float cy1 = y + size * 0.52f;
                    float r1 = size * 0.38f;
                    float cx2 = x + size * 0.68f;
                    float cy2 = y + size * 0.34f;
                    float r2 = size * 0.31f;

                    double dx = cx2 - cx1;
                    double dy = cy2 - cy1;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    double a = (r1 * r1 - r2 * r2 + d * d) / (2.0 * d);
                    double h = Math.Sqrt(Math.Max(0.0, r1 * r1 - a * a));
                    double xm = cx1 + a * dx / d;
                    double ym = cy1 + a * dy / d;
                    double ix1 = xm + h * dy / d;
                    double iy1 = ym - h * dx / d;
                    double ix2 = xm - h * dy / d;
                    double iy2 = ym + h * dx / d;

                    double ang1Start = Math.Atan2(iy2 - cy1, ix2 - cx1) * 180.0 / Math.PI;
                    double ang1End = Math.Atan2(iy1 - cy1, ix1 - cx1) * 180.0 / Math.PI;
                    double sweep1 = (ang1End - ang1Start + 360.0) % 360.0;
                    if (sweep1 < 180.0) sweep1 += 360.0;

                    double ang2Start = Math.Atan2(iy1 - cy2, ix1 - cx2) * 180.0 / Math.PI;
                    double ang2End = Math.Atan2(iy2 - cy2, ix2 - cx2) * 180.0 / Math.PI;
                    double sweep2 = (ang2End - ang2Start - 360.0) % 360.0;
                    if (sweep2 < -180.0) sweep2 += 360.0;
                    if (sweep2 > 0.0) sweep2 -= 360.0;

                    using (var path = new GraphicsPath())
                    {
                        path.AddArc(cx1 - r1, cy1 - r1, r1 * 2f, r1 * 2f, (float)ang1Start, (float)sweep1);
                        path.AddArc(cx2 - r2, cy2 - r2, r2 * 2f, r2 * 2f, (float)ang2Start, (float)sweep2);
                        path.CloseFigure();
                        g.DrawPath(pen, path);
                    }
                }
                else if (kind == "auto")
                {
                    float pad = size * 0.08f;
                    g.DrawEllipse(pen, x + pad, y + pad, size - 2 * pad, size - 2 * pad);
                    using (var gp = new GraphicsPath())
                    using (var sf = StringFormat.GenericTypographic)
                    {
                        gp.AddString("A", _fontFamily, (int)FontStyle.Regular, size * 0.56f, PointF.Empty, sf);
                        RectangleF bounds = gp.GetBounds();
                        float targetCx = x + size / 2f;
                        float targetCy = y + size / 2f;
                        float curCx = bounds.Left + bounds.Width / 2f;
                        float curCy = bounds.Top + bounds.Height / 2f;
                        using (var mat = new Matrix())
                        {
                            mat.Translate(targetCx - curCx, targetCy - curCy);
                            gp.Transform(mat);
                        }
                        g.FillPath(brush, gp);
                    }
                }
                else if (kind == "off")
                {
                    float pad = size * 0.14f;
                    g.DrawArc(pen, x + pad, y + pad + size * 0.04f, size - 2 * pad, size - 2 * pad, -50, 280);
                    float cx = x + size / 2f;
                    g.DrawLine(pen, cx, y + size * 0.08f, cx, y + size * 0.48f);
                }
            }
        }

        internal void PaintLayered(bool force)
        {
            if (Handle == IntPtr.Zero) return;

            bool light = IsLightTaskbar();
            string renderKey = string.Format("{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}|{8}|{9}|{10}|{11}|{12}|{13}",
                light, string.Join(",", Config.slots.ToArray()),
                State.power.HasValue ? ((int)Math.Round(State.power.Value)).ToString() : "-",
                State.gpu_temp.HasValue ? State.gpu_temp.Value.ToString() : "-",
                State.today_kwh.HasValue ? State.today_kwh.Value.ToString("F2") : "-",
                State.air_on, State.air_mode, State.air_fan, State.air_pm25,
                State.air_temp, State.air_humidity, State.air_filter,
                _widgetWidth, TbHeight);

            if (!force && renderKey == _lastRenderKey) return;
            _lastRenderKey = renderKey;

            const int ss = 2;
            int w2 = _widgetWidth * ss;
            int h2 = TbHeight * ss;
            float sc2 = ScaleFactor * ss;

            using (var hiBmp = new Bitmap(w2, h2, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(hiBmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.FromArgb(0, 0, 0, 0));

                Color sepColor = light ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(50, 255, 255, 255);
                var cols = new List<Tuple<string, string, Color, string, Color, int>>();
                foreach (string slotKey in Config.slots)
                {
                    var item = BuildSlotVisual(slotKey, light, sc2);
                    if (item != null) cols.Add(item);
                }
                if (cols.Count == 0)
                {
                    Color c = light ? Color.FromArgb(24, 24, 24) : Color.White;
                    cols.Add(Tuple.Create<string, string, Color, string, Color, int>(null, "米家", c, "右键设置", c, w2));
                }

                Font f1 = GetFont(Math.Max(24f, 15.5f * sc2));
                Font f2 = GetFont(Math.Max(20f, 12.2f * sc2));
                float iconSize = Math.Max(26f, 15.5f * sc2);
                float iconGap = Math.Max(6f, 4.5f * sc2);

                using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (var sfLeft = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                using (var sepPen = new Pen(sepColor, Math.Max(2f, sc2)))
                {
                    int curX = 0;
                    for (int i = 0; i < cols.Count; i++)
                    {
                        var col = cols[i];
                        int cw = (i == cols.Count - 1) ? (w2 - curX) : col.Item6;
                        float row1Y = h2 * 0.31f;
                        float row2Y = h2 * 0.72f;

                        using (var b1 = new SolidBrush(col.Item3))
                        using (var b2 = new SolidBrush(col.Item5))
                        {
                            if (!string.IsNullOrEmpty(col.Item1))
                            {
                                SizeF sz1 = g.MeasureString(col.Item2, f1, 400, StringFormat.GenericTypographic);
                                float totalW = iconSize + iconGap + sz1.Width;
                                float sx = curX + (cw - totalW) / 2f;
                                DrawMijiaIcon(g, col.Item1, sx, row1Y - iconSize / 2f, iconSize, col.Item3);
                                g.DrawString(col.Item2, f1, b1, new RectangleF(sx + iconSize + iconGap - 4f, row1Y - f1.Height / 2f, sz1.Width + 24f, f1.Height), sfLeft);
                            }
                            else
                            {
                                g.DrawString(col.Item2, f1, b1, new RectangleF(curX, row1Y - f1.Height / 2f, cw, f1.Height), sf);
                            }
                            g.DrawString(col.Item4, f2, b2, new RectangleF(curX, row2Y - f2.Height / 2f, cw, f2.Height), sf);
                        }

                        if (i < cols.Count - 1)
                        {
                            float sx = curX + cw;
                            float py = 11f * sc2;
                            g.DrawLine(sepPen, sx, py, sx, h2 - py);
                        }
                        curX += cw;
                    }
                }

                using (var bmp = new Bitmap(_widgetWidth, TbHeight, PixelFormat.Format32bppPArgb))
                using (var gOut = Graphics.FromImage(bmp))
                {
                    gOut.CompositingQuality = CompositingQuality.HighQuality;
                    gOut.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    gOut.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    gOut.Clear(Color.FromArgb(0, 0, 0, 0));
                    gOut.DrawImage(hiBmp, 0, 0, _widgetWidth, TbHeight);
                    EnsureMinimumHitAlpha(bmp);
                    ApplyBitmapToLayeredWindow(bmp);
                }
            }
        }

        private static void EnsureMinimumHitAlpha(Bitmap bmp)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                int totalBytes = Math.Abs(data.Stride) * bmp.Height;
                byte[] buf = new byte[totalBytes];
                Marshal.Copy(data.Scan0, buf, 0, totalBytes);
                for (int i = 3; i < totalBytes; i += 4)
                {
                    if (buf[i] == 0) buf[i] = 1;
                }
                Marshal.Copy(buf, 0, data.Scan0, totalBytes);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private void ApplyBitmapToLayeredWindow(Bitmap bmp)
        {
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;
            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                memDc = Native.CreateCompatibleDC(screenDc);
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = Native.SelectObject(memDc, hBitmap);

                var size = new Native.SIZE { cx = bmp.Width, cy = bmp.Height };
                var srcPt = new Native.POINT { X = 0, Y = 0 };
                var dstPt = new Native.POINT { X = TbLeft + Config.offset_x, Y = TbTop };
                var blend = new Native.BLENDFUNCTION
                {
                    BlendOp = Native.AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = Native.AC_SRC_ALPHA,
                };
                Native.UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, Native.ULW_ALPHA);
            }
            finally
            {
                if (memDc != IntPtr.Zero && oldBitmap != IntPtr.Zero) Native.SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) Native.DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private void OpenSlotSettings()
        {
            if (_dialogOpen) return;
            _dialogOpen = true;
            try
            {
                using (var dlg = new SlotSettingsForm(this))
                {
                    dlg.ShowDialog();
                }
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private void OpenGameLinkManager()
        {
            if (_dialogOpen) return;
            _dialogOpen = true;
            try
            {
                using (var dlg = new GameLinkManagerForm(this))
                {
                    dlg.ShowDialog();
                }
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private void OpenSetupWizard()
        {
            if (_dialogOpen) return;
            _dialogOpen = true;
            try
            {
                using (var wiz = new SetupWizardForm(this))
                {
                    wiz.ShowDialog();
                }
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        private void ShowContextMenu()
        {
            var menu = new ContextMenuStrip();
            string pStr = State.power.HasValue ? ((int)Math.Round(State.power.Value) + "W") : "--";
            string kStr = State.today_kwh.HasValue ? (State.today_kwh.Value.ToString("F2") + "度") : "--";
            string gStr = State.gpu_temp.HasValue ? (State.gpu_temp.Value + "°C") : "--";
            string icon, a1, a2;
            FormatAirStatus(out icon, out a1, out a2);
            string aDesc = (State.air_mode == 2 && State.air_on != false) ? ("最爱 " + a1) : a1;
            string gameDesc = (State.active_games != null && State.active_games.Count > 0)
                ? ("运行中: " + string.Join(", ", State.active_games.ToArray()))
                : string.Format("待机 ({0} 项已配置)", Config.linked_games.Count);

            menu.Items.Add(new ToolStripMenuItem(string.Format("功率 {0} | 今日 {1} | GPU {2}", pStr, kStr, gStr)) { Enabled = false });
            menu.Items.Add(new ToolStripMenuItem(string.Format("净化器: {0} | 联动: {1}", aDesc, gameDesc)) { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());

            var refreshItem = new ToolStripMenuItem("立即刷新全部数据");
            refreshItem.Click += (s, e) => SendCommand("{\"action\":\"refresh\"}");
            menu.Items.Add(refreshItem);

            var customSlotsItem = new ToolStripMenuItem("自定义三栏显示数据...");
            customSlotsItem.Click += (s, e) => OpenSlotSettings();
            menu.Items.Add(customSlotsItem);

            var gameManagerItem = new ToolStripMenuItem("联动游戏管理...");
            gameManagerItem.Click += (s, e) => OpenGameLinkManager();
            menu.Items.Add(gameManagerItem);

            var toggleGameLink = new ToolStripMenuItem(string.Format("启用游戏自动联动 ({0}档 / 关闭恢复原档)", Config.game_active_fan_level))
            {
                Checked = Config.game_link_enabled
            };
            toggleGameLink.Click += (s, e) =>
            {
                Config.game_link_enabled = !Config.game_link_enabled;
                SaveConfigAndReloadBackend(true);
            };
            menu.Items.Add(toggleGameLink);
            menu.Items.Add(new ToolStripSeparator());

            var air6 = new ToolStripMenuItem("净化器 -> 最爱 6档");
            air6.Click += (s, e) => SendCommand("{\"action\":\"set_air\",\"mode\":2,\"fan\":6}");
            menu.Items.Add(air6);

            var air1 = new ToolStripMenuItem("净化器 -> 最爱 1档");
            air1.Click += (s, e) => SendCommand("{\"action\":\"set_air\",\"mode\":2,\"fan\":1}");
            menu.Items.Add(air1);

            var airSleep = new ToolStripMenuItem("净化器 -> 睡眠模式");
            airSleep.Click += (s, e) => SendCommand("{\"action\":\"set_air\",\"mode\":1}");
            menu.Items.Add(airSleep);

            var airAuto = new ToolStripMenuItem("净化器 -> 自动模式");
            airAuto.Click += (s, e) => SendCommand("{\"action\":\"set_air\",\"mode\":0}");
            menu.Items.Add(airAuto);
            menu.Items.Add(new ToolStripSeparator());

            var wizardItem = new ToolStripMenuItem("重新运行初始向导 (扫码 / 数据 / 位置)...");
            wizardItem.Click += (s, e) => OpenSetupWizard();
            menu.Items.Add(wizardItem);

            var resetPos = new ToolStripMenuItem("重置位置到底栏左侧");
            resetPos.Click += (s, e) =>
            {
                ApplyOffsetPreview((int)Math.Round(12.0 * ScaleFactor), "left");
                SaveConfigAndReloadBackend(false);
            };
            menu.Items.Add(resetPos);

            var exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += (s, e) =>
            {
                SendCommand("{\"action\":\"exit\"}");
                Close();
            };
            menu.Items.Add(exitItem);

            Native.POINT pt;
            Native.GetCursorPos(out pt);
            Native.SetForegroundWindow(Handle);
            menu.Show(pt.X, pt.Y);
        }

        private static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            try { Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1)); } catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _zTimer.Dispose();
                _stateTimer.Dispose();
                foreach (var f in _fontCache.Values) f.Dispose();
                _fontCache.Clear();
                _pfc.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ================= 1. 自定义三栏显示数据窗口 =================
    internal sealed class SlotSettingsForm : Form
    {
        private readonly OverlayForm _owner;
        private readonly ComboBox _cbPlug = new ComboBox();
        private readonly ComboBox _cbAir = new ComboBox();
        private readonly ComboBox[] _cbSlots = new ComboBox[3];

        public SlotSettingsForm(OverlayForm owner)
        {
            _owner = owner;
            Text = "自定义底栏显示数据";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Size = new Size(460, 355);
            Font = new Font("Microsoft YaHei UI", 9.5f);

            int y = 18;
            Controls.Add(new Label { Text = "绑定智能插座：", Left = 22, Top = y + 4, Width = 115 });
            _cbPlug.SetBounds(142, y, 280, 28);
            _cbPlug.DropDownStyle = ComboBoxStyle.DropDownList;
            Controls.Add(_cbPlug);

            y += 38;
            Controls.Add(new Label { Text = "绑定空气净化器：", Left = 22, Top = y + 4, Width = 115 });
            _cbAir.SetBounds(142, y, 280, 28);
            _cbAir.DropDownStyle = ComboBoxStyle.DropDownList;
            Controls.Add(_cbAir);

            y += 46;
            for (int i = 0; i < 3; i++)
            {
                Controls.Add(new Label { Text = string.Format("第 {0} 栏显示：", i + 1), Left = 22, Top = y + 4, Width = 115 });
                var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                cb.SetBounds(142, y, 280, 28);
                foreach (var opt in SlotCatalog.Options) cb.Items.Add(opt);
                SelectSlot(cb, _owner.Config.slots[i]);
                _cbSlots[i] = cb;
                Controls.Add(cb);
                y += 38;
            }

            var btnRefreshDevs = new Button { Text = "刷新米家设备", Left = 22, Top = y + 14, Width = 115, Height = 32 };
            btnRefreshDevs.Click += (s, e) =>
            {
                _owner.SendCommand("{\"action\":\"refresh_devices\"}");
                Thread.Sleep(800);
                PopulateDevices();
            };
            Controls.Add(btnRefreshDevs);

            var btnSave = new Button { Text = "保存并生效", Left = 222, Top = y + 14, Width = 100, Height = 32 };
            btnSave.Click += (s, e) =>
            {
                var plugSel = _cbPlug.SelectedItem as MijiaDeviceItem;
                var airSel = _cbAir.SelectedItem as MijiaDeviceItem;
                _owner.Config.plug_did = plugSel != null ? plugSel.did : "";
                _owner.Config.air_did = airSel != null ? airSel.did : "";
                for (int i = 0; i < 3; i++)
                {
                    var opt = _cbSlots[i].SelectedItem as SlotCatalog.SlotOption;
                    _owner.Config.slots[i] = opt != null ? opt.Key : "none";
                }
                _owner.SaveConfigAndReloadBackend(true);
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnSave);

            var btnCancel = new Button { Text = "取消", Left = 332, Top = y + 14, Width = 90, Height = 32 };
            btnCancel.Click += (s, e) => Close();
            Controls.Add(btnCancel);

            PopulateDevices();
        }

        private void PopulateDevices()
        {
            var devs = _owner.LoadDevicesList();
            FillDeviceCombo(_cbPlug, devs, _owner.Config.plug_did, "plug");
            FillDeviceCombo(_cbAir, devs, _owner.Config.air_did, "airpurifier");
        }

        internal static void FillDeviceCombo(ComboBox cb, List<MijiaDeviceItem> devs, string currentDid, string hintModel)
        {
            cb.Items.Clear();
            cb.Items.Add(new MijiaDeviceItem { did = "", name = "（不绑定）", model = "", isOnline = true });
            int selIdx = 0;
            foreach (var d in devs)
            {
                int idx = cb.Items.Add(d);
                if (!string.IsNullOrEmpty(currentDid) && d.did == currentDid)
                {
                    selIdx = idx;
                }
                else if (string.IsNullOrEmpty(currentDid) && selIdx == 0 && d.model != null && d.model.ToLower().Contains(hintModel))
                {
                    selIdx = idx;
                }
            }
            cb.SelectedIndex = selIdx;
        }

        internal static void SelectSlot(ComboBox cb, string key)
        {
            for (int i = 0; i < cb.Items.Count; i++)
            {
                var opt = cb.Items[i] as SlotCatalog.SlotOption;
                if (opt != null && string.Equals(opt.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    cb.SelectedIndex = i;
                    return;
                }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }
    }

    // ================= 2. 自定义联动游戏管理窗口 =================
    internal sealed class GameLinkManagerForm : Form
    {
        private readonly OverlayForm _owner;
        private readonly ListView _lv = new ListView();
        private readonly TextBox _tbName = new TextBox();
        private readonly TextBox _tbPath = new TextBox();
        private readonly NumericUpDown _numFan = new NumericUpDown();
        private readonly List<LinkedGameRule> _rules = new List<LinkedGameRule>();

        public GameLinkManagerForm(OverlayForm owner)
        {
            _owner = owner;
            Text = "联动游戏管理（打开调高档位 · 关闭恢复打开前档位）";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Size = new Size(640, 440);
            Font = new Font("Microsoft YaHei UI", 9f);

            foreach (var r in _owner.Config.linked_games)
            {
                _rules.Add(new LinkedGameRule { name = r.name, path = r.path, enabled = r.enabled });
            }

            _lv.SetBounds(18, 16, 588, 195);
            _lv.View = View.Details;
            _lv.CheckBoxes = true;
            _lv.FullRowSelect = true;
            _lv.GridLines = true;
            _lv.Columns.Add("游戏/启动器名称", 170);
            _lv.Columns.Add("进程文件 (.exe) 或目录路径", 395);
            _lv.ItemChecked += (s, e) =>
            {
                if (e.Item.Index >= 0 && e.Item.Index < _rules.Count)
                    _rules[e.Item.Index].enabled = e.Item.Checked;
            };
            Controls.Add(_lv);
            ReloadListView();

            int y = 222;
            Controls.Add(new Label { Text = "名称：", Left = 18, Top = y + 4, Width = 48 });
            _tbName.SetBounds(68, y, 160, 26);
            Controls.Add(_tbName);

            Controls.Add(new Label { Text = "目标档位(最爱)：", Left = 248, Top = y + 4, Width = 112 });
            _numFan.SetBounds(362, y, 58, 26);
            _numFan.Minimum = 1;
            _numFan.Maximum = 10;
            _numFan.Value = _owner.Config.game_active_fan_level;
            Controls.Add(_numFan);

            Controls.Add(new Label { Text = "档（关闭自动回原档）", Left = 426, Top = y + 4, Width = 175, ForeColor = Color.DimGray });

            y += 36;
            Controls.Add(new Label { Text = "路径：", Left = 18, Top = y + 4, Width = 48 });
            _tbPath.SetBounds(68, y, 368, 26);
            Controls.Add(_tbPath);

            var btnBrowseExe = new Button { Text = "选 .exe...", Left = 444, Top = y - 1, Width = 78, Height = 28 };
            btnBrowseExe.Click += (s, e) =>
            {
                using (var ofd = new OpenFileDialog())
                {
                    ofd.Title = "选择游戏或启动器可执行文件 (.exe)";
                    ofd.Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*";
                    if (ofd.ShowDialog() == DialogResult.OK)
                    {
                        _tbPath.Text = ofd.FileName;
                        if (string.IsNullOrWhiteSpace(_tbName.Text))
                            _tbName.Text = Path.GetFileNameWithoutExtension(ofd.FileName);
                    }
                }
            };
            Controls.Add(btnBrowseExe);

            var btnBrowseDir = new Button { Text = "选目录...", Left = 528, Top = y - 1, Width = 78, Height = 28 };
            btnBrowseDir.Click += (s, e) =>
            {
                using (var fbd = new FolderBrowserDialog())
                {
                    fbd.Description = "选择游戏安装目录（将自动联动该目录下的主程序与启动器）";
                    if (fbd.ShowDialog() == DialogResult.OK)
                    {
                        _tbPath.Text = fbd.SelectedPath;
                        if (string.IsNullOrWhiteSpace(_tbName.Text))
                            _tbName.Text = Path.GetFileName(fbd.SelectedPath);
                    }
                }
            };
            Controls.Add(btnBrowseDir);

            y += 40;
            var btnAdd = new Button { Text = "添加到联动列表", Left = 68, Top = y, Width = 128, Height = 30 };
            btnAdd.Click += (s, e) =>
            {
                string p = _tbPath.Text.Trim().Trim('"');
                if (string.IsNullOrEmpty(p))
                {
                    MessageBox.Show("请先通过文件选择器或手动输入 .exe / 目录路径。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string n = _tbName.Text.Trim();
                if (string.IsNullOrEmpty(n)) n = Path.GetFileNameWithoutExtension(p);
                _rules.Add(new LinkedGameRule { name = n, path = p, enabled = true });
                _tbName.Text = "";
                _tbPath.Text = "";
                ReloadListView();
            };
            Controls.Add(btnAdd);

            var btnDel = new Button { Text = "删除选中项", Left = 206, Top = y, Width = 100, Height = 30 };
            btnDel.Click += (s, e) =>
            {
                if (_lv.SelectedIndices.Count == 0) return;
                int idx = _lv.SelectedIndices[0];
                if (idx >= 0 && idx < _rules.Count)
                {
                    _rules.RemoveAt(idx);
                    ReloadListView();
                }
            };
            Controls.Add(btnDel);

            y += 46;
            var btnSave = new Button { Text = "保存并生效", Left = 406, Top = y, Width = 100, Height = 32 };
            btnSave.Click += (s, e) =>
            {
                _owner.Config.linked_games = _rules;
                _owner.Config.game_active_fan_level = (int)_numFan.Value;
                _owner.SaveConfigAndReloadBackend(true);
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnSave);

            var btnCancel = new Button { Text = "取消", Left = 516, Top = y, Width = 90, Height = 32 };
            btnCancel.Click += (s, e) => Close();
            Controls.Add(btnCancel);
        }

        private void ReloadListView()
        {
            _lv.Items.Clear();
            foreach (var r in _rules)
            {
                var item = new ListViewItem(r.name ?? "") { Checked = r.enabled };
                item.SubItems.Add(r.path ?? "");
                _lv.Items.Add(item);
            }
        }
    }

    // ================= 3. 首次运行 3 步顺序引导向导 =================
    internal sealed class SetupWizardForm : Form
    {
        private readonly OverlayForm _owner;
        private int _step = 0; // 0=扫码登录, 1=显示数据选择, 2=位置选择

        private readonly Label _lblHeader = new Label();
        private readonly Panel _panelStep0 = new Panel();
        private readonly Panel _panelStep1 = new Panel();
        private readonly Panel _panelStep2 = new Panel();
        private readonly Button _btnPrev = new Button();
        private readonly Button _btnNext = new Button();

        // Step 0: QR Login
        private readonly PictureBox _pbQr = new PictureBox();
        private readonly Label _lblLoginStatus = new Label();
        private readonly System.Windows.Forms.Timer _qrPollTimer = new System.Windows.Forms.Timer();
        private DateTime _lastQrLoadUtc = DateTime.MinValue;

        // Step 1: Devices & Slots
        private readonly ComboBox _cbPlug = new ComboBox();
        private readonly ComboBox _cbAir = new ComboBox();
        private readonly ComboBox[] _cbSlots = new ComboBox[3];

        // Step 2: Position
        private readonly TrackBar _tbPos = new TrackBar();
        private readonly Label _lblPosVal = new Label();

        public SetupWizardForm(OverlayForm owner)
        {
            _owner = owner;
            Text = "米家底栏状态组件 - 初始配置向导";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Size = new Size(500, 440);
            Font = new Font("Microsoft YaHei UI", 9.5f);

            _lblHeader.SetBounds(22, 16, 440, 28);
            _lblHeader.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
            Controls.Add(_lblHeader);

            InitStep0();
            InitStep1();
            InitStep2();

            _btnPrev.SetBounds(252, 356, 95, 32);
            _btnPrev.Text = "上一步";
            _btnPrev.Click += (s, e) => { if (_step > 0) SwitchStep(_step - 1); };
            Controls.Add(_btnPrev);

            _btnNext.SetBounds(360, 356, 108, 32);
            _btnNext.Click += (s, e) => OnNextClicked();
            Controls.Add(_btnNext);

            _qrPollTimer.Interval = 600;
            _qrPollTimer.Tick += (s, e) => PollQrState();

            SwitchStep(0);
        }

        private void InitStep0()
        {
            _panelStep0.SetBounds(22, 54, 446, 290);
            _pbQr.SetBounds(128, 6, 190, 190);
            _pbQr.SizeMode = PictureBoxSizeMode.Zoom;
            _pbQr.BorderStyle = BorderStyle.FixedSingle;
            _panelStep0.Controls.Add(_pbQr);

            _lblLoginStatus.SetBounds(10, 206, 426, 36);
            _lblLoginStatus.TextAlign = ContentAlignment.MiddleCenter;
            _lblLoginStatus.Text = "正在检测米家登录状态...";
            _panelStep0.Controls.Add(_lblLoginStatus);

            var btnReQr = new Button { Text = "刷新/重新扫码", Left = 160, Top = 246, Width = 126, Height = 30 };
            btnReQr.Click += (s, e) =>
            {
                _lblLoginStatus.Text = "正在获取新的米家登录二维码...";
                _owner.SendCommand("{\"action\":\"start_qr_login\"}");
            };
            _panelStep0.Controls.Add(btnReQr);
            Controls.Add(_panelStep0);
        }

        private void InitStep1()
        {
            _panelStep1.SetBounds(22, 54, 446, 290);
            int y = 10;
            _panelStep1.Controls.Add(new Label { Text = "智能插座设备：", Left = 6, Top = y + 4, Width = 115 });
            _cbPlug.SetBounds(126, y, 305, 28);
            _cbPlug.DropDownStyle = ComboBoxStyle.DropDownList;
            _panelStep1.Controls.Add(_cbPlug);

            y += 40;
            _panelStep1.Controls.Add(new Label { Text = "空气净化器：", Left = 6, Top = y + 4, Width = 115 });
            _cbAir.SetBounds(126, y, 305, 28);
            _cbAir.DropDownStyle = ComboBoxStyle.DropDownList;
            _panelStep1.Controls.Add(_cbAir);

            y += 48;
            for (int i = 0; i < 3; i++)
            {
                _panelStep1.Controls.Add(new Label { Text = string.Format("第 {0} 栏显示：", i + 1), Left = 6, Top = y + 4, Width = 115 });
                var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                cb.SetBounds(126, y, 305, 28);
                foreach (var opt in SlotCatalog.Options) cb.Items.Add(opt);
                SlotSettingsForm.SelectSlot(cb, _owner.Config.slots[i]);
                _cbSlots[i] = cb;
                _panelStep1.Controls.Add(cb);
                y += 40;
            }

            var btnReload = new Button { Text = "刷新设备列表", Left = 126, Top = y + 6, Width = 120, Height = 28 };
            btnReload.Click += (s, e) =>
            {
                _owner.SendCommand("{\"action\":\"refresh_devices\"}");
                Thread.Sleep(700);
                LoadStep1Devices();
            };
            _panelStep1.Controls.Add(btnReload);
            Controls.Add(_panelStep1);
        }

        private void InitStep2()
        {
            _panelStep2.SetBounds(22, 54, 446, 290);
            _panelStep2.Controls.Add(new Label
            {
                Text = "选择底栏预设位置，或拖动下方滑块实时微调（也支持直接左键拖动底栏文字）：",
                Left = 6, Top = 10, Width = 430, Height = 40
            });

            var btnLeft = new Button { Text = "底栏左侧", Left = 10, Top = 62, Width = 125, Height = 36 };
            btnLeft.Click += (s, e) => SetPresetPosition("left");
            _panelStep2.Controls.Add(btnLeft);

            var btnMidLeft = new Button { Text = "底栏中左", Left = 155, Top = 62, Width = 125, Height = 36 };
            btnMidLeft.Click += (s, e) => SetPresetPosition("center_left");
            _panelStep2.Controls.Add(btnMidLeft);

            var btnRight = new Button { Text = "底栏右侧(时钟旁)", Left = 300, Top = 62, Width = 135, Height = 36 };
            btnRight.Click += (s, e) => SetPresetPosition("right");
            _panelStep2.Controls.Add(btnRight);

            _panelStep2.Controls.Add(new Label { Text = "水平位置微调：", Left = 10, Top = 128, Width = 110 });
            _lblPosVal.SetBounds(122, 128, 120, 22);
            _panelStep2.Controls.Add(_lblPosVal);

            _tbPos.SetBounds(10, 156, 424, 45);
            _tbPos.TickStyle = TickStyle.None;
            _tbPos.Scroll += (s, e) =>
            {
                _lblPosVal.Text = "X = " + _tbPos.Value + " px";
                _owner.ApplyOffsetPreview(_tbPos.Value, "custom");
            };
            _panelStep2.Controls.Add(_tbPos);

            _panelStep2.Controls.Add(new Label
            {
                Text = "提示：完成后可随时右键点击底栏文字自定义三栏数据、管理联动游戏或切换净化器档位。",
                Left = 10, Top = 222, Width = 424, Height = 44, ForeColor = Color.DimGray
            });
            Controls.Add(_panelStep2);
        }

        private void SwitchStep(int target)
        {
            _step = target;
            _panelStep0.Visible = (_step == 0);
            _panelStep1.Visible = (_step == 1);
            _panelStep2.Visible = (_step == 2);
            _btnPrev.Visible = (_step > 0);

            if (_step == 0)
            {
                _lblHeader.Text = "第 1 步 / 共 3 步：米家账号扫码登录";
                _btnNext.Text = "下一步";
                _qrPollTimer.Start();
                _owner.ReadStateIfChanged();
                if (_owner.State.logged_in)
                {
                    _lblLoginStatus.Text = "已检测到米家账号登录有效，可直接点击「下一步」。";
                    _btnNext.Enabled = true;
                }
                else
                {
                    _owner.SendCommand("{\"action\":\"start_qr_login\"}");
                }
            }
            else if (_step == 1)
            {
                _qrPollTimer.Stop();
                _lblHeader.Text = "第 2 步 / 共 3 步：选择绑定设备与显示数据";
                _btnNext.Text = "下一步";
                _btnNext.Enabled = true;
                LoadStep1Devices();
            }
            else
            {
                _qrPollTimer.Stop();
                _lblHeader.Text = "第 3 步 / 共 3 步：选择底栏显示位置";
                _btnNext.Text = "完成并启动";
                _btnNext.Enabled = true;

                int maxOff = Math.Max(0, _owner.TbWidth - _owner.CalcWidth());
                _tbPos.Minimum = 0;
                _tbPos.Maximum = maxOff;
                _tbPos.Value = Math.Max(0, Math.Min(maxOff, _owner.Config.offset_x));
                _lblPosVal.Text = "X = " + _tbPos.Value + " px";
            }
        }

        private void PollQrState()
        {
            _owner.ReadStateIfChanged();
            if (_owner.State.logged_in)
            {
                _lblLoginStatus.Text = "米家账号登录成功！请点击「下一步」选择显示数据。";
                _btnNext.Enabled = true;
            }
            else if (!string.IsNullOrEmpty(_owner.State.login_message))
            {
                _lblLoginStatus.Text = _owner.State.login_message;
            }

            if (File.Exists(AppPaths.QrPath))
            {
                try
                {
                    DateTime wt = File.GetLastWriteTimeUtc(AppPaths.QrPath);
                    if (wt != _lastQrLoadUtc)
                    {
                        _lastQrLoadUtc = wt;
                        byte[] bytes = File.ReadAllBytes(AppPaths.QrPath);
                        using (var ms = new MemoryStream(bytes))
                        {
                            var oldImg = _pbQr.Image;
                            _pbQr.Image = Image.FromStream(ms);
                            if (oldImg != null) oldImg.Dispose();
                        }
                    }
                }
                catch { }
            }
        }

        private void LoadStep1Devices()
        {
            var devs = _owner.LoadDevicesList();
            SlotSettingsForm.FillDeviceCombo(_cbPlug, devs, _owner.Config.plug_did, "plug");
            SlotSettingsForm.FillDeviceCombo(_cbAir, devs, _owner.Config.air_did, "airpurifier");
        }

        private void SetPresetPosition(string preset)
        {
            int w = _owner.CalcWidth();
            int maxOff = Math.Max(0, _owner.TbWidth - w);
            int targetX;
            if (preset == "left")
                targetX = (int)Math.Round(12.0 * _owner.ScaleFactor);
            else if (preset == "center_left")
                targetX = Math.Max(0, (int)Math.Round(_owner.TbWidth * 0.22));
            else
                targetX = Math.Max(0, _owner.TbWidth - w - (int)Math.Round(340.0 * _owner.ScaleFactor));

            targetX = Math.Max(0, Math.Min(maxOff, targetX));
            _tbPos.Value = targetX;
            _lblPosVal.Text = "X = " + targetX + " px";
            _owner.ApplyOffsetPreview(targetX, preset);
        }

        private void OnNextClicked()
        {
            if (_step == 0)
            {
                SwitchStep(1);
            }
            else if (_step == 1)
            {
                var plugSel = _cbPlug.SelectedItem as MijiaDeviceItem;
                var airSel = _cbAir.SelectedItem as MijiaDeviceItem;
                _owner.Config.plug_did = plugSel != null ? plugSel.did : "";
                _owner.Config.air_did = airSel != null ? airSel.did : "";
                for (int i = 0; i < 3; i++)
                {
                    var opt = _cbSlots[i].SelectedItem as SlotCatalog.SlotOption;
                    _owner.Config.slots[i] = opt != null ? opt.Key : "none";
                }
                _owner.SaveConfigAndReloadBackend(true);
                SwitchStep(2);
            }
            else
            {
                _owner.Config.setup_completed = true;
                _owner.SaveConfigAndReloadBackend(true);
                DialogResult = DialogResult.OK;
                Close();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _qrPollTimer.Stop();
                _qrPollTimer.Dispose();
                if (_pbQr.Image != null) _pbQr.Image.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\MijiaTaskbarOverlayUIAccessMutex", out createdNew))
            {
                if (!createdNew) return;
                try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new OverlayForm());
            }
        }
    }
}

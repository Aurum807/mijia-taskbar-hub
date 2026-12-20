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

        private static Icon _cachedAppIcon;
        public static Icon LoadAppIcon()
        {
            if (_cachedAppIcon != null) return _cachedAppIcon;
            try
            {
                _cachedAppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }
            return _cachedAppIcon;
        }

        public static bool ResolveBackend(out string pywPath, out string scriptPath, out string workDir)
        {
            pywPath = null;
            scriptPath = null;
            workDir = InstallDir;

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

    internal static class MetricCatalog
    {
        public sealed class MetricOption
        {
            public string Key { get; set; }
            public string Label { get; set; }
            public int BaseWidth { get; set; }
            public override string ToString() { return Label; }
        }

        public static readonly MetricOption[] Options = new[]
        {
            new MetricOption { Key = "mijia_plug_power",     Label = "[插座] 实时功率 (W)",         BaseWidth = 82 },
            new MetricOption { Key = "mijia_plug_today_kwh", Label = "[插座] 今日电量 (度)",        BaseWidth = 86 },
            new MetricOption { Key = "mijia_plug_temp",      Label = "[插座] 机身温度 (°C)",        BaseWidth = 84 },
            new MetricOption { Key = "mijia_plug_status",    Label = "[插座] 开关状态",             BaseWidth = 78 },
            new MetricOption { Key = "mijia_air_mode",       Label = "[净化器] 模式与档位 (含图标)", BaseWidth = 88 },
            new MetricOption { Key = "mijia_air_pm25",       Label = "[净化器] PM2.5 数值",         BaseWidth = 82 },
            new MetricOption { Key = "mijia_air_temp",       Label = "[净化器] 室内温度 (°C)",      BaseWidth = 84 },
            new MetricOption { Key = "mijia_air_humidity",   Label = "[净化器] 室内湿度 (%)",       BaseWidth = 82 },
            new MetricOption { Key = "mijia_air_filter",     Label = "[净化器] 滤芯剩余寿命 (%)",   BaseWidth = 82 },
            new MetricOption { Key = "local_gpu_temp",       Label = "[本机] NVIDIA GPU 温度",      BaseWidth = 84 },
            new MetricOption { Key = "local_cpu_load",       Label = "[本机] CPU 占用率 (%)",       BaseWidth = 82 },
            new MetricOption { Key = "local_mem_load",       Label = "[本机] 内存占用率 (%)",       BaseWidth = 82 },
            new MetricOption { Key = "custom_1",             Label = "[自定义源 1] 外部/扩展数据",  BaseWidth = 88 },
            new MetricOption { Key = "custom_2",             Label = "[自定义源 2] 外部/扩展数据",  BaseWidth = 88 },
            new MetricOption { Key = "custom_3",             Label = "[自定义源 3] 外部/扩展数据",  BaseWidth = 88 },
            new MetricOption { Key = "label_today_kwh",      Label = "[标签] 今日电量",             BaseWidth = 76 },
            new MetricOption { Key = "label_power",          Label = "[标签] 实时功率",             BaseWidth = 76 },
            new MetricOption { Key = "none",                 Label = "（留空 / 不显示）",           BaseWidth = 0  },
        };

        public static MetricOption Find(string key)
        {
            foreach (var o in Options)
            {
                if (string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase)) return o;
            }
            return Options[Options.Length - 1];
        }

        public static List<MetricOption> BuildOptionsWithCustomNames(List<CustomSourceConfig> sources)
        {
            var list = new List<MetricOption>();
            foreach (var o in Options)
            {
                string lbl = o.Label;
                if (sources != null && o.Key.StartsWith("custom_"))
                {
                    foreach (var cs in sources)
                    {
                        if (cs != null && string.Equals(cs.id, o.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            string n = string.IsNullOrWhiteSpace(cs.name) ? o.Key : cs.name.Trim();
                            string tag = (cs.type == null || cs.type == "none") ? "未配置" : cs.type;
                            lbl = string.Format("[自定义] {0} ({1})", n, tag);
                            break;
                        }
                    }
                }
                list.Add(new MetricOption { Key = o.Key, Label = lbl, BaseWidth = o.BaseWidth });
            }
            return list;
        }
    }

    internal sealed class SlotLayout
    {
        public bool? enabled { get; set; }
        public string top { get; set; }
        public string bottom { get; set; }

        public bool IsEnabled()
        {
            return !enabled.HasValue || enabled.Value;
        }

        public SlotLayout Clone()
        {
            return new SlotLayout
            {
                enabled = IsEnabled(),
                top = string.IsNullOrEmpty(top) ? "none" : top,
                bottom = string.IsNullOrEmpty(bottom) ? "none" : bottom,
            };
        }
    }

    internal sealed class CustomSourceConfig
    {
        public string id { get; set; }
        public string name { get; set; }
        public string type { get; set; }     // none | mijia_prop | local_file | http_json
        public string target { get; set; }   // did / file path / url
        public string field { get; set; }    // mijia prop name / json dot-path
        public string prefix { get; set; }
        public string suffix { get; set; }
        public int interval { get; set; }

        public CustomSourceConfig Clone()
        {
            return new CustomSourceConfig
            {
                id = id ?? "",
                name = name ?? "",
                type = string.IsNullOrEmpty(type) ? "none" : type,
                target = target ?? "",
                field = field ?? "",
                prefix = prefix ?? "",
                suffix = suffix ?? "",
                interval = interval < 3 ? 10 : interval,
            };
        }
    }

    internal static class QuickActionCatalog
    {
        public sealed class QuickActionOption
        {
            public string Key { get; set; }
            public string Label { get; set; }
            public string DefaultMenuText { get; set; }
            public string CommandJson { get; set; }
            public override string ToString() { return Label; }
        }

        public static readonly QuickActionOption[] Options = new[]
        {
            new QuickActionOption { Key = "air_fav_6",   Label = "[净化器] 最爱 6 档", DefaultMenuText = "净化器 -> 最爱 6档", CommandJson = "{\"action\":\"set_air\",\"mode\":2,\"fan\":6,\"power_on\":true}" },
            new QuickActionOption { Key = "air_fav_3",   Label = "[净化器] 最爱 3 档", DefaultMenuText = "净化器 -> 最爱 3档", CommandJson = "{\"action\":\"set_air\",\"mode\":2,\"fan\":3,\"power_on\":true}" },
            new QuickActionOption { Key = "air_fav_2",   Label = "[净化器] 最爱 2 档", DefaultMenuText = "净化器 -> 最爱 2档", CommandJson = "{\"action\":\"set_air\",\"mode\":2,\"fan\":2,\"power_on\":true}" },
            new QuickActionOption { Key = "air_fav_1",   Label = "[净化器] 最爱 1 档", DefaultMenuText = "净化器 -> 最爱 1档", CommandJson = "{\"action\":\"set_air\",\"mode\":2,\"fan\":1,\"power_on\":true}" },
            new QuickActionOption { Key = "air_sleep",   Label = "[净化器] 睡眠模式",  DefaultMenuText = "净化器 -> 睡眠模式", CommandJson = "{\"action\":\"set_air\",\"mode\":1,\"power_on\":true}" },
            new QuickActionOption { Key = "air_auto",    Label = "[净化器] 自动模式",  DefaultMenuText = "净化器 -> 自动模式", CommandJson = "{\"action\":\"set_air\",\"mode\":0,\"power_on\":true}" },
            new QuickActionOption { Key = "air_on",      Label = "[净化器] 开启电源",  DefaultMenuText = "净化器 -> 开机",     CommandJson = "{\"action\":\"set_air\",\"power_on\":true}" },
            new QuickActionOption { Key = "air_off",     Label = "[净化器] 关闭电源",  DefaultMenuText = "净化器 -> 关机",     CommandJson = "{\"action\":\"set_air\",\"power_on\":false}" },
            new QuickActionOption { Key = "plug_on",     Label = "[插座] 开启电源",    DefaultMenuText = "智能插座 -> 开启",   CommandJson = "{\"action\":\"set_plug\",\"power_on\":true}" },
            new QuickActionOption { Key = "plug_off",    Label = "[插座] 关闭电源",    DefaultMenuText = "智能插座 -> 关闭",   CommandJson = "{\"action\":\"set_plug\",\"power_on\":false}" },
            new QuickActionOption { Key = "plug_toggle", Label = "[插座] 切换开关",    DefaultMenuText = "智能插座 -> 切换开关", CommandJson = "{\"action\":\"set_plug\",\"toggle\":true}" },
        };

        public static QuickActionOption Find(string key)
        {
            foreach (var o in Options)
            {
                if (string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase)) return o;
            }
            return null;
        }
    }

    internal sealed class QuickActionItem
    {
        public bool? enabled { get; set; }
        public string action { get; set; }
        public string label { get; set; }

        public bool IsEnabled()
        {
            return !enabled.HasValue || enabled.Value;
        }

        public QuickActionItem Clone()
        {
            return new QuickActionItem
            {
                enabled = IsEnabled(),
                action = string.IsNullOrEmpty(action) ? "air_fav_6" : action,
                label = label ?? "",
            };
        }
    }

    internal static class GameStateCatalog
    {
        public sealed class StateOption
        {
            public string Key { get; set; }
            public string Label { get; set; }
            public string ShortLabel { get; set; }
            public override string ToString() { return Label; }
        }

        public static readonly StateOption[] StartOptions = new[]
        {
            new StateOption { Key = "fav_6",  Label = "最爱 6 档（推荐散热）", ShortLabel = "最爱6档" },
            new StateOption { Key = "fav_1",  Label = "最爱 1 档",             ShortLabel = "最爱1档" },
            new StateOption { Key = "fav_2",  Label = "最爱 2 档",             ShortLabel = "最爱2档" },
            new StateOption { Key = "fav_3",  Label = "最爱 3 档",             ShortLabel = "最爱3档" },
            new StateOption { Key = "fav_4",  Label = "最爱 4 档",             ShortLabel = "最爱4档" },
            new StateOption { Key = "fav_5",  Label = "最爱 5 档",             ShortLabel = "最爱5档" },
            new StateOption { Key = "fav_7",  Label = "最爱 7 档",             ShortLabel = "最爱7档" },
            new StateOption { Key = "fav_8",  Label = "最爱 8 档",             ShortLabel = "最爱8档" },
            new StateOption { Key = "fav_9",  Label = "最爱 9 档",             ShortLabel = "最爱9档" },
            new StateOption { Key = "fav_10", Label = "最爱 10 档（满速）",    ShortLabel = "最爱10档" },
            new StateOption { Key = "auto",   Label = "自动模式",              ShortLabel = "自动" },
            new StateOption { Key = "sleep",  Label = "睡眠模式",              ShortLabel = "睡眠" },
            new StateOption { Key = "off",    Label = "关机",                  ShortLabel = "关机" },
        };

        public static readonly StateOption[] EndOptions = new[]
        {
            new StateOption { Key = "restore", Label = "恢复联动前状态（自动记忆）", ShortLabel = "恢复原状态" },
            new StateOption { Key = "fav_1",   Label = "最爱 1 档",                 ShortLabel = "最爱1档" },
            new StateOption { Key = "fav_2",   Label = "最爱 2 档",                 ShortLabel = "最爱2档" },
            new StateOption { Key = "fav_3",   Label = "最爱 3 档",                 ShortLabel = "最爱3档" },
            new StateOption { Key = "fav_4",   Label = "最爱 4 档",                 ShortLabel = "最爱4档" },
            new StateOption { Key = "fav_5",   Label = "最爱 5 档",                 ShortLabel = "最爱5档" },
            new StateOption { Key = "fav_6",   Label = "最爱 6 档",                 ShortLabel = "最爱6档" },
            new StateOption { Key = "fav_7",   Label = "最爱 7 档",                 ShortLabel = "最爱7档" },
            new StateOption { Key = "fav_8",   Label = "最爱 8 档",                 ShortLabel = "最爱8档" },
            new StateOption { Key = "fav_9",   Label = "最爱 9 档",                 ShortLabel = "最爱9档" },
            new StateOption { Key = "fav_10",  Label = "最爱 10 档",                ShortLabel = "最爱10档" },
            new StateOption { Key = "sleep",   Label = "睡眠模式",                  ShortLabel = "睡眠" },
            new StateOption { Key = "auto",    Label = "自动模式",                  ShortLabel = "自动" },
            new StateOption { Key = "off",     Label = "关机",                      ShortLabel = "关机" },
            new StateOption { Key = "none",    Label = "保持不变（不自动切换）",    ShortLabel = "保持不变" },
        };

        public static string FormatShort(string key, bool isEnd)
        {
            var list = isEnd ? EndOptions : StartOptions;
            foreach (var o in list)
            {
                if (string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase)) return o.ShortLabel;
            }
            return isEnd ? "恢复原状态" : "最爱6档";
        }

        public static void Select(ComboBox cb, string key)
        {
            for (int i = 0; i < cb.Items.Count; i++)
            {
                var opt = cb.Items[i] as StateOption;
                if (opt != null && string.Equals(opt.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    cb.SelectedIndex = i;
                    return;
                }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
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
        public int offset_y { get; set; }
        public string position_preset { get; set; }
        public string plug_did { get; set; }
        public string air_did { get; set; }
        public List<SlotLayout> slot_layouts { get; set; }
        public List<CustomSourceConfig> custom_sources { get; set; }
        public List<QuickActionItem> quick_actions { get; set; }
        public bool game_link_enabled { get; set; }
        public int game_active_fan_level { get; set; }
        public string game_start_state { get; set; }
        public string game_end_state { get; set; }
        public List<LinkedGameRule> linked_games { get; set; }

        // 兼容旧版 v2.0 配置自动迁移
        public List<string> slots { get; set; }

        public static List<SlotLayout> CreateDefaultLayouts()
        {
            return new List<SlotLayout>
            {
                new SlotLayout { enabled = true, top = "mijia_plug_power",     bottom = "local_gpu_temp" },
                new SlotLayout { enabled = true, top = "mijia_plug_today_kwh", bottom = "label_today_kwh" },
            };
        }

        public static List<CustomSourceConfig> CreateDefaultCustomSources()
        {
            return new List<CustomSourceConfig>
            {
                new CustomSourceConfig { id = "custom_1", name = "自定义源 1", type = "none", target = "", field = "", prefix = "", suffix = "", interval = 10 },
                new CustomSourceConfig { id = "custom_2", name = "自定义源 2", type = "none", target = "", field = "", prefix = "", suffix = "", interval = 10 },
                new CustomSourceConfig { id = "custom_3", name = "自定义源 3", type = "none", target = "", field = "", prefix = "", suffix = "", interval = 10 },
            };
        }

        public static HubConfig CreateDefault()
        {
            return new HubConfig
            {
                setup_completed = false,
                offset_x = 12,
                offset_y = 12,
                position_preset = "left",
                plug_did = "",
                air_did = "",
                slot_layouts = CreateDefaultLayouts(),
                custom_sources = CreateDefaultCustomSources(),
                quick_actions = new List<QuickActionItem>(),
                game_link_enabled = true,
                game_active_fan_level = 6,
                game_start_state = "fav_6",
                game_end_state = "restore",
                linked_games = new List<LinkedGameRule>(),
            };
        }

        private static SlotLayout MigrateLegacySlot(string oldKey)
        {
            if (oldKey == "plug_power_gpu") return new SlotLayout { top = "mijia_plug_power", bottom = "local_gpu_temp" };
            if (oldKey == "plug_power") return new SlotLayout { top = "mijia_plug_power", bottom = "label_power" };
            if (oldKey == "gpu_temp") return new SlotLayout { top = "local_gpu_temp", bottom = "none" };
            if (oldKey == "today_kwh") return new SlotLayout { top = "mijia_plug_today_kwh", bottom = "label_today_kwh" };
            if (oldKey == "air_purifier") return new SlotLayout { top = "mijia_air_mode", bottom = "mijia_air_pm25" };
            if (oldKey == "air_env") return new SlotLayout { top = "mijia_air_temp", bottom = "mijia_air_humidity" };
            if (oldKey == "air_filter") return new SlotLayout { top = "mijia_air_filter", bottom = "none" };
            return new SlotLayout { top = "none", bottom = "none" };
        }

        public void Normalize()
        {
            if (slot_layouts == null || slot_layouts.Count < 1)
            {
                if (slots != null && slots.Count > 0)
                {
                    slot_layouts = new List<SlotLayout>();
                    foreach (var s in slots)
                    {
                        var ml = MigrateLegacySlot(s);
                        ml.enabled = true;
                        slot_layouts.Add(ml);
                    }
                }
                else
                {
                    slot_layouts = CreateDefaultLayouts();
                }
            }
            if (slot_layouts.Count > 6)
            {
                slot_layouts = slot_layouts.GetRange(0, 6);
            }
            for (int i = 0; i < slot_layouts.Count; i++)
            {
                if (slot_layouts[i] == null) slot_layouts[i] = new SlotLayout { enabled = true, top = "none", bottom = "none" };
                if (!slot_layouts[i].enabled.HasValue) slot_layouts[i].enabled = true;
                if (string.IsNullOrEmpty(slot_layouts[i].top)) slot_layouts[i].top = "none";
                if (string.IsNullOrEmpty(slot_layouts[i].bottom)) slot_layouts[i].bottom = "none";
            }
            slots = null;

            var defs = CreateDefaultCustomSources();
            if (custom_sources == null) custom_sources = new List<CustomSourceConfig>();
            var normalizedCs = new List<CustomSourceConfig>();
            for (int i = 0; i < 3; i++)
            {
                string id = "custom_" + (i + 1);
                CustomSourceConfig found = null;
                foreach (var c in custom_sources)
                {
                    if (c != null && string.Equals(c.id, id, StringComparison.OrdinalIgnoreCase))
                    {
                        found = c;
                        break;
                    }
                }
                if (found == null) found = defs[i];
                var cl = found.Clone();
                cl.id = id;
                if (string.IsNullOrWhiteSpace(cl.name)) cl.name = "自定义源 " + (i + 1);
                normalizedCs.Add(cl);
            }
            custom_sources = normalizedCs;

            if (quick_actions == null) quick_actions = new List<QuickActionItem>();
            var normQuick = new List<QuickActionItem>();
            for (int i = 0; i < quick_actions.Count && normQuick.Count < 10; i++)
            {
                var qa = quick_actions[i];
                if (qa == null || string.IsNullOrEmpty(qa.action)) continue;
                if (QuickActionCatalog.Find(qa.action) == null) continue;
                normQuick.Add(qa.Clone());
            }
            quick_actions = normQuick;

            if (linked_games == null) linked_games = new List<LinkedGameRule>();
            if (game_active_fan_level < 1 || game_active_fan_level > 10) game_active_fan_level = 6;
            if (string.IsNullOrEmpty(game_start_state)) game_start_state = "fav_" + game_active_fan_level;
            if (string.IsNullOrEmpty(game_end_state)) game_end_state = "restore";
            if (string.IsNullOrEmpty(position_preset)) position_preset = "left";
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
        public bool? plug_on { get; set; }
        public int? plug_temp { get; set; }
        public double? today_kwh { get; set; }
        public int? gpu_temp { get; set; }
        public int? cpu_load { get; set; }
        public int? mem_load { get; set; }
        public bool? air_on { get; set; }
        public int? air_mode { get; set; }
        public int? air_fan { get; set; }
        public int? air_pm25 { get; set; }
        public double? air_temp { get; set; }
        public int? air_humidity { get; set; }
        public int? air_filter { get; set; }
        public Dictionary<string, string> custom_values { get; set; }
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

        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const int WS_CAPTION = 0x00C00000;
        public const uint GW_HWNDPREV = 3;
        public const int DWMWA_CLOAKED = 14;
        public const uint MONITOR_DEFAULTTONEAREST = 2;

        public const int SW_HIDE = 0;
        public const int SW_SHOWNOACTIVATE = 4;

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;

        public const int ULW_ALPHA = 0x00000002;
        public const byte AC_SRC_OVER = 0x00;
        public const byte AC_SRC_ALPHA = 0x01;

        public const int WM_NULL = 0x0000;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_RBUTTONUP = 0x0205;
        public const int WM_MOUSEACTIVATE = 0x0021;
        public const int MA_NOACTIVATE = 3;

        // Win32 Native Popup Menu flags
        public const uint MF_STRING = 0x00000000;
        public const uint MF_GRAYED = 0x00000001;
        public const uint MF_CHECKED = 0x00000008;
        public const uint MF_SEPARATOR = 0x00000800;

        public const uint TPM_LEFTALIGN = 0x0000;
        public const uint TPM_RIGHTALIGN = 0x0008;
        public const uint TPM_TOPALIGN = 0x0000;
        public const uint TPM_VCENTERALIGN = 0x0010;
        public const uint TPM_RIGHTBUTTON = 0x0002;
        public const uint TPM_BOTTOMALIGN = 0x0020;
        public const uint TPM_RETURNCMD = 0x0100;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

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

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string lpNewItem);

        [DllImport("user32.dll")]
        public static extern uint TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll")]
        public static extern bool DestroyMenu(IntPtr hMenu);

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

    internal enum TaskbarEdge
    {
        Bottom,
        Top,
        Left,
        Right,
    }

    internal sealed class LineVisual
    {
        public string IconKind;
        public string Text;
        public Color TextColor;
    }

    internal sealed class SlotVisual
    {
        public LineVisual Top;
        public LineVisual Bottom;
        public int WidthPx;
        public int HeightPx;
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
        internal TaskbarEdge TbEdge { get; private set; }
        internal bool IsVerticalTaskbar { get { return TbEdge == TaskbarEdge.Left || TbEdge == TaskbarEdge.Right; } }
        internal float ScaleFactor { get; private set; }

        private int _widgetWidth = 256;
        private int _widgetHeight = 48;
        private bool _hiddenForFullscreen;
        private bool _dragging;
        private int _dragStartCursorX;
        private int _dragStartOffsetX;
        private int _dragStartCursorY;
        private int _dragStartOffsetY;
        private bool _dialogOpen;
        private bool _menuOpen;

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
            State = new HubState
            {
                last_update = "--:--:--",
                active_games = new List<string>(),
                custom_values = new Dictionary<string, string>(),
            };

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;

            LoadMiSansFont();
            RefreshTaskbarGeometry();
            LoadConfig();
            UpdateWidgetMetrics();
            int initX, initY;
            GetTargetWindowPos(out initX, out initY);
            Bounds = new Rectangle(initX, initY, _widgetWidth, _widgetHeight);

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
                _dragStartCursorY = pt.Y;
                _dragStartOffsetY = Config.offset_y;
                Native.SetCapture(Handle);
                return;
            }
            if (m.Msg == Native.WM_MOUSEMOVE && _dragging)
            {
                Native.POINT pt;
                Native.GetCursorPos(out pt);
                if (IsVerticalTaskbar)
                {
                    int newY = ClampOffsetY(_dragStartOffsetY + (pt.Y - _dragStartCursorY));
                    if (newY != Config.offset_y)
                    {
                        Config.offset_y = newY;
                        Config.position_preset = "custom";
                        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, TbLeft, TbTop + Config.offset_y, _widgetWidth, _widgetHeight, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
                    }
                }
                else
                {
                    int newX = ClampOffsetX(_dragStartOffsetX + (pt.X - _dragStartCursorX));
                    if (newX != Config.offset_x)
                    {
                        Config.offset_x = newX;
                        Config.position_preset = "custom";
                        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, TbLeft + Config.offset_x, TbTop, _widgetWidth, _widgetHeight, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
                    }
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

        private int CalcSlotBaseWidth(SlotLayout layout)
        {
            if (layout == null || !layout.IsEnabled()) return 0;
            int wTop = MetricCatalog.Find(layout.top).BaseWidth;
            int wBot = MetricCatalog.Find(layout.bottom).BaseWidth;
            return Math.Max(wTop, wBot);
        }

        private float GetHorizontalSizeFactor()
        {
            if (IsVerticalTaskbar || ScaleFactor <= 0.1f) return 1.0f;
            float logH = TbHeight / ScaleFactor;
            if (logH >= 45f) return 1.0f;
            return Math.Max(0.62f, Math.Min(0.95f, logH / 48.0f));
        }

        private float GetVerticalSizeFactor()
        {
            if (!IsVerticalTaskbar || ScaleFactor <= 0.1f) return 1.0f;
            float logW = TbWidth / ScaleFactor;
            if (logW >= 58f) return 1.0f;
            return Math.Max(0.66f, Math.Min(0.98f, logW / 58.0f));
        }

        private int CalcSlotBaseHeight(SlotLayout layout)
        {
            if (layout == null || !layout.IsEnabled()) return 0;
            bool hasTop = !string.IsNullOrEmpty(layout.top) && layout.top != "none";
            bool hasBot = !string.IsNullOrEmpty(layout.bottom) && layout.bottom != "none";
            if (!hasTop && !hasBot) return 0;
            return (hasTop && hasBot) ? 42 : 26;
        }

        internal int CalcWidth()
        {
            if (IsVerticalTaskbar) return Math.Max(36, TbWidth);
            int totalBase = 0;
            foreach (var layout in Config.slot_layouts)
            {
                totalBase += CalcSlotBaseWidth(layout);
            }
            if (totalBase <= 0) totalBase = 84;
            return (int)Math.Round(totalBase * ScaleFactor * GetHorizontalSizeFactor());
        }

        internal int CalcHeight()
        {
            if (!IsVerticalTaskbar) return Math.Max(26, TbHeight);
            int totalBase = 0;
            foreach (var layout in Config.slot_layouts)
            {
                totalBase += CalcSlotBaseHeight(layout);
            }
            if (totalBase <= 0) totalBase = 42;
            int h = (int)Math.Round(totalBase * ScaleFactor * GetVerticalSizeFactor());
            return Math.Max(28, Math.Min(Math.Max(28, TbHeight), h));
        }

        internal int ClampOffsetX(int val)
        {
            return Math.Max(0, Math.Min(Math.Max(0, TbWidth - _widgetWidth), val));
        }

        internal int ClampOffsetY(int val)
        {
            return Math.Max(0, Math.Min(Math.Max(0, TbHeight - _widgetHeight), val));
        }

        private void UpdateWidgetMetrics()
        {
            _widgetWidth = CalcWidth();
            _widgetHeight = CalcHeight();
            Config.offset_x = ClampOffsetX(Config.offset_x);
            Config.offset_y = ClampOffsetY(Config.offset_y);
        }

        private void GetTargetWindowPos(out int x, out int y)
        {
            if (IsVerticalTaskbar)
            {
                x = TbLeft;
                y = TbTop + ClampOffsetY(Config.offset_y);
            }
            else
            {
                x = TbLeft + ClampOffsetX(Config.offset_x);
                y = TbTop;
            }
        }

        internal void ApplyOffsetPreview(int offset, string preset)
        {
            UpdateWidgetMetrics();
            if (IsVerticalTaskbar)
                Config.offset_y = ClampOffsetY(offset);
            else
                Config.offset_x = ClampOffsetX(offset);
            if (!string.IsNullOrEmpty(preset)) Config.position_preset = preset;
            PaintLayered(true);
            int dstX, dstY;
            GetTargetWindowPos(out dstX, out dstY);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, dstX, dstY, _widgetWidth, _widgetHeight, Native.SWP_NOACTIVATE);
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

            UpdateWidgetMetrics();
            PaintLayered(true);
            int dstX, dstY;
            GetTargetWindowPos(out dstX, out dstY);
            if (Handle != IntPtr.Zero)
            {
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, dstX, dstY, _widgetWidth, _widgetHeight, Native.SWP_NOACTIVATE);
            }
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

                        Native.RECT mon = GetTaskbarMonitorRect();
                        if (h > w)
                        {
                            int tbCx = (r.Left + r.Right) / 2;
                            int monCx = (mon.Left + mon.Right) / 2;
                            TbEdge = (tbCx < monCx) ? TaskbarEdge.Left : TaskbarEdge.Right;
                        }
                        else
                        {
                            int tbCy = (r.Top + r.Bottom) / 2;
                            int monCy = (mon.Top + mon.Bottom) / 2;
                            TbEdge = (tbCy < monCy) ? TaskbarEdge.Top : TaskbarEdge.Bottom;
                        }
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
            TbEdge = TaskbarEdge.Bottom;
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

        private Native.RECT GetTaskbarMonitorRect()
        {
            IntPtr hMon = Native.MonitorFromWindow(_tbHwnd, Native.MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero)
            {
                var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
                if (Native.GetMonitorInfo(hMon, ref mi))
                {
                    return mi.rcMonitor;
                }
            }
            int sw = Native.GetSystemMetrics(0);
            int sh = Native.GetSystemMetrics(1);
            return new Native.RECT { Left = 0, Top = 0, Right = sw > 0 ? sw : 1920, Bottom = sh > 0 ? sh : 1080 };
        }

        private static bool CoversMonitor(Native.RECT wr, Native.RECT mon)
        {
            return wr.Left <= mon.Left + 2
                && wr.Top <= mon.Top + 2
                && wr.Right >= mon.Right - 2
                && wr.Bottom >= mon.Bottom - 2;
        }

        private bool IsTaskbarOccludedOrHidden()
        {
            if (_tbHwnd == IntPtr.Zero || !Native.IsWindowVisible(_tbHwnd)) return true;

            int tbCloaked;
            if (Native.DwmGetWindowAttribute(_tbHwnd, Native.DWMWA_CLOAKED, out tbCloaked, sizeof(int)) == 0 && tbCloaked != 0)
                return true;

            Native.RECT tbRect;
            if (!Native.GetWindowRect(_tbHwnd, out tbRect)) return true;

            Native.RECT mon = GetTaskbarMonitorRect();
            int sw = mon.Right - mon.Left;
            int sh = mon.Bottom - mon.Top;
            if (tbRect.Right <= tbRect.Left || tbRect.Bottom <= tbRect.Top) return true;
            if (TbEdge == TaskbarEdge.Bottom && tbRect.Top >= mon.Bottom - 4) return true;
            if (TbEdge == TaskbarEdge.Top && tbRect.Bottom <= mon.Top + 4) return true;
            if (TbEdge == TaskbarEdge.Left && tbRect.Right <= mon.Left + 4) return true;
            if (TbEdge == TaskbarEdge.Right && tbRect.Left >= mon.Right - 4) return true;

            if (IsScreenshotOverlayActive(sw, sh)) return true;

            var clsBuf = new StringBuilder(64);

            // 1. 直接检测当前前台窗口是否为全屏窗口（涵盖无边框全屏游戏、DX11/DX12/Vulkan 全屏、F11 全屏等）
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != Handle && fg != _tbHwnd && Native.IsWindowVisible(fg))
            {
                clsBuf.Clear();
                Native.GetClassName(fg, clsBuf, 64);
                if (!ShellIgnoreClasses.Contains(clsBuf.ToString()))
                {
                    Native.RECT fgRect;
                    if (Native.GetWindowRect(fg, out fgRect) && CoversMonitor(fgRect, mon))
                    {
                        int cloaked;
                        if (Native.DwmGetWindowAttribute(fg, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) != 0 || cloaked == 0)
                        {
                            return true;
                        }
                    }
                }
            }

            // 2. Z-order 检测是否有其他置顶全屏窗口盖在任务栏上方
            IntPtr cur = Native.GetWindow(_tbHwnd, Native.GW_HWNDPREV);
            int steps = 0;
            while (cur != IntPtr.Zero && steps < 1024)
            {
                steps++;
                if (cur != Handle && Native.IsWindowVisible(cur))
                {
                    int ex = Native.GetWindowLong(cur, Native.GWL_EXSTYLE);
                    if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT)) == 0)
                    {
                        Native.RECT wr;
                        if (Native.GetWindowRect(cur, out wr) && CoversMonitor(wr, mon))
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
            if (_dragging || _dialogOpen || _menuOpen || Handle == IntPtr.Zero) return;

            if (_tbHwnd == IntPtr.Zero || !Native.IsWindow(_tbHwnd) || (DateTime.UtcNow - _lastGeomCheckUtc).TotalSeconds >= 1.0)
            {
                _lastGeomCheckUtc = DateTime.UtcNow;
                int oldL = TbLeft, oldT = TbTop, oldW = TbWidth, oldH = TbHeight;
                TaskbarEdge oldEdge = TbEdge;
                float oldS = ScaleFactor;
                RefreshTaskbarGeometry();
                if (oldL != TbLeft || oldT != TbTop || oldW != TbWidth || oldH != TbHeight || oldEdge != TbEdge || Math.Abs(oldS - ScaleFactor) > 0.01f)
                {
                    UpdateWidgetMetrics();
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
                int dstX, dstY;
                GetTargetWindowPos(out dstX, out dstY);
                if (_hiddenForFullscreen)
                {
                    Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
                    _hiddenForFullscreen = false;
                    Native.SetWindowPos(
                        Handle, Native.HWND_TOPMOST,
                        dstX, dstY,
                        _widgetWidth, _widgetHeight,
                        Native.SWP_NOACTIVATE);
                }
                else if (IsBelowTaskbar())
                {
                    Native.SetWindowPos(
                        Handle, Native.HWND_TOPMOST,
                        dstX, dstY,
                        _widgetWidth, _widgetHeight,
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
                if (parsed.custom_values == null) parsed.custom_values = new Dictionary<string, string>();
                if (string.IsNullOrEmpty(parsed.last_update)) parsed.last_update = "--:--:--";
                State = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void FormatAirMode(out string iconKind, out string text)
        {
            if (State.air_on.HasValue && !State.air_on.Value)
            {
                iconKind = "off"; text = "已关机";
            }
            else if (State.air_mode == 0)
            {
                iconKind = "auto"; text = "自动";
            }
            else if (State.air_mode == 1)
            {
                iconKind = "moon"; text = "睡眠";
            }
            else if (State.air_mode == 2)
            {
                iconKind = "heart";
                text = State.air_fan.HasValue ? (State.air_fan.Value + "档") : "--";
            }
            else
            {
                iconKind = null; text = "净化 --";
            }
        }

        private LineVisual BuildMetricLine(string key, bool isTop, bool light)
        {
            if (string.IsNullOrEmpty(key) || key == "none") return null;

            Color baseColor = isTop
                ? (light ? Color.FromArgb(24, 24, 24) : Color.White)
                : (light ? Color.FromArgb(65, 75, 88) : Color.FromArgb(218, 218, 224));
            Color muted = light ? Color.FromArgb(107, 114, 128) : Color.FromArgb(156, 163, 175);
            Color warn = light ? Color.FromArgb(194, 65, 12) : Color.FromArgb(251, 191, 36);
            Color danger = light ? Color.FromArgb(220, 38, 38) : Color.FromArgb(248, 113, 113);

            if (key == "mijia_plug_power")
            {
                string txt = State.power.HasValue ? ((int)Math.Round(State.power.Value) + " W") : "-- W";
                Color c = !State.power.HasValue ? muted : (State.power.Value >= 600 ? danger : (State.power.Value >= 300 ? warn : baseColor));
                return new LineVisual { Text = txt, TextColor = c };
            }
            if (key == "mijia_plug_today_kwh")
            {
                string txt = State.today_kwh.HasValue ? (State.today_kwh.Value.ToString("F2") + " 度") : "-- 度";
                return new LineVisual { Text = txt, TextColor = State.today_kwh.HasValue ? baseColor : muted };
            }
            if (key == "mijia_plug_temp")
            {
                string txt = State.plug_temp.HasValue
                    ? (isTop ? (State.plug_temp.Value + "°C") : ("插座 " + State.plug_temp.Value + "°C"))
                    : (isTop ? "--°C" : "插座 --°C");
                Color c = !State.plug_temp.HasValue ? muted : (State.plug_temp.Value >= 60 ? danger : (State.plug_temp.Value >= 50 ? warn : baseColor));
                return new LineVisual { Text = txt, TextColor = c };
            }
            if (key == "mijia_plug_status")
            {
                string txt = !State.plug_on.HasValue ? "插座 --" : (State.plug_on.Value ? "插座 开" : "插座 关");
                Color c = !State.plug_on.HasValue ? muted : (State.plug_on.Value ? baseColor : warn);
                return new LineVisual { Text = txt, TextColor = c };
            }
            if (key == "mijia_air_mode")
            {
                string icon, txt;
                FormatAirMode(out icon, out txt);
                Color c = (State.air_on.HasValue && !State.air_on.Value) ? muted : baseColor;
                return new LineVisual { IconKind = icon, Text = txt, TextColor = c };
            }
            if (key == "mijia_air_pm25")
            {
                string txt = State.air_pm25.HasValue ? ("PM " + State.air_pm25.Value) : "PM --";
                Color c = !State.air_pm25.HasValue ? muted : (State.air_pm25.Value >= 75 ? danger : (State.air_pm25.Value >= 35 ? warn : baseColor));
                return new LineVisual { Text = txt, TextColor = c };
            }
            if (key == "mijia_air_temp")
            {
                string txt = State.air_temp.HasValue
                    ? (isTop ? (State.air_temp.Value.ToString("F1") + "°C") : ("室温 " + State.air_temp.Value.ToString("F1") + "°C"))
                    : (isTop ? "--°C" : "室温 --°C");
                return new LineVisual { Text = txt, TextColor = State.air_temp.HasValue ? baseColor : muted };
            }
            if (key == "mijia_air_humidity")
            {
                string txt = State.air_humidity.HasValue
                    ? (isTop ? (State.air_humidity.Value + "%") : ("湿度 " + State.air_humidity.Value + "%"))
                    : (isTop ? "--%" : "湿度 --%");
                return new LineVisual { Text = txt, TextColor = State.air_humidity.HasValue ? baseColor : muted };
            }
            if (key == "mijia_air_filter")
            {
                string txt = State.air_filter.HasValue
                    ? (isTop ? (State.air_filter.Value + "%") : ("滤芯 " + State.air_filter.Value + "%"))
                    : (isTop ? "--%" : "滤芯 --%");
                Color c = !State.air_filter.HasValue ? muted : (State.air_filter.Value <= 15 ? danger : baseColor);
                return new LineVisual { Text = txt, TextColor = c };
            }
            if (key == "local_gpu_temp")
            {
                string txt = State.gpu_temp.HasValue
                    ? (isTop ? (State.gpu_temp.Value + "°C") : ("GPU " + State.gpu_temp.Value + "°C"))
                    : (isTop ? "--°C" : "GPU --°C");
                Color c = !State.gpu_temp.HasValue ? muted : (State.gpu_temp.Value >= 85 ? danger : (State.gpu_temp.Value >= 75 ? warn : baseColor));
                return new LineVisual { Text = txt, TextColor = c };
            }
            if (key == "local_cpu_load")
            {
                string txt = State.cpu_load.HasValue
                    ? (isTop ? ("CPU " + State.cpu_load.Value + "%") : ("CPU " + State.cpu_load.Value + "%"))
                    : "CPU --%";
                Color c = !State.cpu_load.HasValue ? muted : (State.cpu_load.Value >= 90 ? danger : (State.cpu_load.Value >= 75 ? warn : baseColor));
                return new LineVisual { Text = txt, TextColor = c };
            }
            if (key == "local_mem_load")
            {
                string txt = State.mem_load.HasValue
                    ? (isTop ? ("内存 " + State.mem_load.Value + "%") : ("内存 " + State.mem_load.Value + "%"))
                    : "内存 --%";
                Color c = !State.mem_load.HasValue ? muted : (State.mem_load.Value >= 90 ? danger : (State.mem_load.Value >= 80 ? warn : baseColor));
                return new LineVisual { Text = txt, TextColor = c };
            }
            if (key == "label_today_kwh")
                return new LineVisual { Text = "今日电量", TextColor = baseColor };
            if (key == "label_power")
                return new LineVisual { Text = "实时功率", TextColor = baseColor };

            if (key.StartsWith("custom_"))
            {
                string val = null;
                if (State.custom_values != null) State.custom_values.TryGetValue(key, out val);
                if (string.IsNullOrEmpty(val))
                {
                    string fallback = "--";
                    foreach (var cs in Config.custom_sources)
                    {
                        if (cs.id == key && !string.IsNullOrWhiteSpace(cs.name))
                        {
                            fallback = cs.name.Trim();
                            break;
                        }
                    }
                    return new LineVisual { Text = fallback, TextColor = muted };
                }
                return new LineVisual { Text = val, TextColor = baseColor };
            }

            return null;
        }

        private SlotVisual BuildSlotVisual(SlotLayout layout, bool light, float sc2)
        {
            int bw = CalcSlotBaseWidth(layout);
            int bh = CalcSlotBaseHeight(layout);
            if (bw <= 0 || bh <= 0) return null;
            var top = BuildMetricLine(layout.top, true, light);
            var bot = BuildMetricLine(layout.bottom, false, light);
            if (top == null && bot == null) return null;
            return new SlotVisual
            {
                Top = top,
                Bottom = bot,
                WidthPx = (int)Math.Round(bw * sc2),
                HeightPx = (int)Math.Round(bh * sc2),
            };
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

        private void DrawLineVisual(Graphics g, LineVisual lv, Font font, float iconSize, float iconGap, int curX, int cw, float centerY, StringFormat sfCenter, StringFormat sfLeft)
        {
            if (lv == null) return;
            using (var brush = new SolidBrush(lv.TextColor))
            {
                if (!string.IsNullOrEmpty(lv.IconKind))
                {
                    SizeF sz = g.MeasureString(lv.Text, font, 400, StringFormat.GenericTypographic);
                    float totalW = iconSize + iconGap + sz.Width;
                    float sx = curX + (cw - totalW) / 2f;
                    DrawMijiaIcon(g, lv.IconKind, sx, centerY - iconSize / 2f, iconSize, lv.TextColor);
                    g.DrawString(lv.Text, font, brush, new RectangleF(sx + iconSize + iconGap - 4f, centerY - font.Height / 2f, sz.Width + 24f, font.Height), sfLeft);
                }
                else
                {
                    g.DrawString(lv.Text, font, brush, new RectangleF(curX, centerY - font.Height / 2f, cw, font.Height), sfCenter);
                }
            }
        }

        private void DrawFittedLineVisual(Graphics g, LineVisual lv, float baseFontPx, float baseIconPx, float baseIconGap, int curX, int cw, float centerY, StringFormat sfCenter, StringFormat sfLeft, float sc2)
        {
            if (lv == null) return;
            float maxTextW = Math.Max(16f, cw - 10f * sc2);
            float fontPx = baseFontPx;
            float iconPx = baseIconPx;
            float iconGap = baseIconGap;

            Font font = GetFont(fontPx);
            SizeF sz = g.MeasureString(lv.Text, font, 400, StringFormat.GenericTypographic);
            float neededW = string.IsNullOrEmpty(lv.IconKind) ? sz.Width : (iconPx + iconGap + sz.Width);
            if (neededW > maxTextW && neededW > 1f)
            {
                float ratio = maxTextW / neededW;
                fontPx = Math.Max(10f, fontPx * ratio);
                iconPx = Math.Max(10f, iconPx * ratio);
                iconGap = Math.Max(2f, iconGap * ratio);
                font = GetFont(fontPx);
            }
            DrawLineVisual(g, lv, font, iconPx, iconGap, curX, cw, centerY, sfCenter, sfLeft);
        }

        internal void PaintLayered(bool force)
        {
            if (Handle == IntPtr.Zero) return;

            bool light = IsLightTaskbar();
            bool vertical = IsVerticalTaskbar;
            var sbKey = new StringBuilder();
            sbKey.Append(light).Append('|').Append(TbEdge).Append('|');
            foreach (var sl in Config.slot_layouts) sbKey.Append(sl.IsEnabled() ? "1:" : "0:").Append(sl.top).Append('+').Append(sl.bottom).Append(',');
            sbKey.Append('|').Append(State.power.HasValue ? ((int)Math.Round(State.power.Value)).ToString() : "-");
            sbKey.Append('|').Append(State.plug_on).Append('|').Append(State.plug_temp);
            sbKey.Append('|').Append(State.today_kwh.HasValue ? State.today_kwh.Value.ToString("F2") : "-");
            sbKey.Append('|').Append(State.gpu_temp).Append('|').Append(State.cpu_load).Append('|').Append(State.mem_load);
            sbKey.Append('|').Append(State.air_on).Append('|').Append(State.air_mode).Append('|').Append(State.air_fan);
            sbKey.Append('|').Append(State.air_pm25).Append('|').Append(State.air_temp).Append('|').Append(State.air_humidity).Append('|').Append(State.air_filter);
            if (State.custom_values != null)
            {
                string v;
                State.custom_values.TryGetValue("custom_1", out v); sbKey.Append('|').Append(v ?? "");
                State.custom_values.TryGetValue("custom_2", out v); sbKey.Append('|').Append(v ?? "");
                State.custom_values.TryGetValue("custom_3", out v); sbKey.Append('|').Append(v ?? "");
            }
            sbKey.Append('|').Append(_widgetWidth).Append('|').Append(_widgetHeight);

            string renderKey = sbKey.ToString();
            if (!force && renderKey == _lastRenderKey) return;
            _lastRenderKey = renderKey;

            const int ss = 2;
            int w2 = Math.Max(2, _widgetWidth * ss);
            int h2 = Math.Max(2, _widgetHeight * ss);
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
                var cols = new List<SlotVisual>();
                foreach (var layout in Config.slot_layouts)
                {
                    var item = BuildSlotVisual(layout, light, sc2);
                    if (item != null) cols.Add(item);
                }
                if (cols.Count == 0)
                {
                    Color c = light ? Color.FromArgb(24, 24, 24) : Color.White;
                    cols.Add(new SlotVisual
                    {
                        Top = new LineVisual { Text = "米家", TextColor = c },
                        Bottom = new LineVisual { Text = "右键设置", TextColor = c },
                        WidthPx = w2,
                        HeightPx = h2,
                    });
                }

                using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                using (var sfLeft = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                using (var sepPen = new Pen(sepColor, Math.Max(2f, sc2)))
                {
                    if (!vertical)
                    {
                        float hSizeFactor = GetHorizontalSizeFactor();
                        float baseF1 = Math.Max(14f, 15.5f * sc2 * hSizeFactor);
                        float baseF2 = Math.Max(12f, 12.2f * sc2 * hSizeFactor);
                        float baseI1 = Math.Max(14f, 15.5f * sc2 * hSizeFactor);
                        float baseI2 = Math.Max(12f, 12.2f * sc2 * hSizeFactor);
                        float iconGap = Math.Max(3f, 4.5f * sc2 * hSizeFactor);

                        int curX = 0;
                        for (int i = 0; i < cols.Count; i++)
                        {
                            var col = cols[i];
                            int cw = (i == cols.Count - 1) ? (w2 - curX) : (int)Math.Round(col.WidthPx * hSizeFactor);

                            if (col.Top != null && col.Bottom != null)
                            {
                                DrawFittedLineVisual(g, col.Top, baseF1, baseI1, iconGap, curX, cw, h2 * 0.31f, sf, sfLeft, sc2 * hSizeFactor);
                                DrawFittedLineVisual(g, col.Bottom, baseF2, baseI2, iconGap, curX, cw, h2 * 0.72f, sf, sfLeft, sc2 * hSizeFactor);
                            }
                            else if (col.Top != null)
                            {
                                DrawFittedLineVisual(g, col.Top, baseF1, baseI1, iconGap, curX, cw, h2 * 0.50f, sf, sfLeft, sc2 * hSizeFactor);
                            }
                            else if (col.Bottom != null)
                            {
                                DrawFittedLineVisual(g, col.Bottom, baseF1, baseI1, iconGap, curX, cw, h2 * 0.50f, sf, sfLeft, sc2 * hSizeFactor);
                            }

                            if (i < cols.Count - 1)
                            {
                                float sx = curX + cw;
                                float py = Math.Max(4f, 11f * sc2 * hSizeFactor);
                                g.DrawLine(sepPen, sx, py, sx, h2 - py);
                            }
                            curX += cw;
                        }
                    }
                    else
                    {
                        // 左侧 / 右侧垂直任务栏：整体下调一号字号并留足左右边距，小号/窄任务栏进一步自适应缩放
                        float vSizeFactor = GetVerticalSizeFactor();
                        float baseF1 = Math.Max(14f, 13.5f * sc2 * vSizeFactor);
                        float baseF2 = Math.Max(12f, 10.5f * sc2 * vSizeFactor);
                        float baseI1 = Math.Max(14f, 13.5f * sc2 * vSizeFactor);
                        float baseI2 = Math.Max(12f, 10.5f * sc2 * vSizeFactor);
                        float iconGap = Math.Max(3f, 3.2f * sc2 * vSizeFactor);

                        int sumH = 0;
                        foreach (var col in cols) sumH += Math.Max(1, col.HeightPx);
                        float hScale = (sumH > h2 && sumH > 0) ? ((float)h2 / sumH) : 1.0f;

                        int curY = 0;
                        for (int i = 0; i < cols.Count; i++)
                        {
                            var col = cols[i];
                            int rh = (i == cols.Count - 1) ? (h2 - curY) : Math.Max(1, (int)Math.Round(col.HeightPx * hScale));

                            if (col.Top != null && col.Bottom != null)
                            {
                                DrawFittedLineVisual(g, col.Top, baseF1, baseI1, iconGap, 0, w2, curY + rh * 0.33f, sf, sfLeft, sc2 * vSizeFactor);
                                DrawFittedLineVisual(g, col.Bottom, baseF2, baseI2, iconGap, 0, w2, curY + rh * 0.72f, sf, sfLeft, sc2 * vSizeFactor);
                            }
                            else if (col.Top != null)
                            {
                                DrawFittedLineVisual(g, col.Top, baseF1, baseI1, iconGap, 0, w2, curY + rh * 0.50f, sf, sfLeft, sc2 * vSizeFactor);
                            }
                            else if (col.Bottom != null)
                            {
                                DrawFittedLineVisual(g, col.Bottom, baseF1, baseI1, iconGap, 0, w2, curY + rh * 0.50f, sf, sfLeft, sc2 * vSizeFactor);
                            }

                            if (i < cols.Count - 1)
                            {
                                float sy = curY + rh;
                                float px = Math.Min(w2 * 0.16f, 10f * sc2);
                                g.DrawLine(sepPen, px, sy, w2 - px, sy);
                            }
                            curY += rh;
                        }
                    }
                }

                using (var bmp = new Bitmap(_widgetWidth, _widgetHeight, PixelFormat.Format32bppPArgb))
                using (var gOut = Graphics.FromImage(bmp))
                {
                    gOut.CompositingQuality = CompositingQuality.HighQuality;
                    gOut.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    gOut.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    gOut.Clear(Color.FromArgb(0, 0, 0, 0));
                    gOut.DrawImage(hiBmp, 0, 0, _widgetWidth, _widgetHeight);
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

                int dstX, dstY;
                GetTargetWindowPos(out dstX, out dstY);
                var size = new Native.SIZE { cx = bmp.Width, cy = bmp.Height };
                var srcPt = new Native.POINT { X = 0, Y = 0 };
                var dstPt = new Native.POINT { X = dstX, Y = dstY };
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

        private void OpenSlotSettings(int initialTab)
        {
            if (_dialogOpen) return;
            _dialogOpen = true;
            try
            {
                using (var dlg = new SlotSettingsForm(this, initialTab))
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

        // 原生 Win32 PopupMenu：单击一次立即触发，彻底解决 WS_EX_NOACTIVATE 下 WinForms 菜单需点击两次的 bug
        private void ShowContextMenu()
        {
            if (_menuOpen) return;
            _menuOpen = true;

            const uint CMD_REFRESH = 101;
            const uint CMD_CUSTOM_SLOTS = 102;
            const uint CMD_GAME_MANAGER = 103;
            const uint CMD_TOGGLE_GAME_LINK = 104;
            const uint CMD_CUSTOM_QUICK = 105;
            const uint CMD_WIZARD = 301;
            const uint CMD_RESET_POS = 302;
            const uint CMD_EXIT = 399;
            const uint CMD_QUICK_BASE = 500;

            uint cmd = 0;
            var quickCmdMap = new Dictionary<uint, string>();
            IntPtr hMenu = Native.CreatePopupMenu();
            try
            {
                string pStr = State.power.HasValue ? ((int)Math.Round(State.power.Value) + "W") : "--";
                string kStr = State.today_kwh.HasValue ? (State.today_kwh.Value.ToString("F2") + "度") : "--";
                string gStr = State.gpu_temp.HasValue ? (State.gpu_temp.Value + "°C") : "--";
                string icon, a1;
                FormatAirMode(out icon, out a1);
                string aDesc = (State.air_mode == 2 && State.air_on != false) ? ("最爱 " + a1) : a1;
                string gameDesc = (State.active_games != null && State.active_games.Count > 0)
                    ? ("运行中: " + string.Join(", ", State.active_games.ToArray()))
                    : string.Format("待机 ({0} 项已配置)", Config.linked_games.Count);

                if (!State.logged_in)
                {
                    Native.AppendMenu(hMenu, Native.MF_STRING | Native.MF_GRAYED, UIntPtr.Zero,
                        "⚠ 米家登录已失效，请点「立即刷新」或重新扫码");
                }
                Native.AppendMenu(hMenu, Native.MF_STRING | Native.MF_GRAYED, UIntPtr.Zero,
                    string.Format("功率 {0} | 今日 {1} | GPU {2}", pStr, kStr, gStr));
                Native.AppendMenu(hMenu, Native.MF_STRING | Native.MF_GRAYED, UIntPtr.Zero,
                    string.Format("净化器: {0} | 联动: {1}", aDesc, gameDesc));
                Native.AppendMenu(hMenu, Native.MF_SEPARATOR, UIntPtr.Zero, null);

                Native.AppendMenu(hMenu, Native.MF_STRING, (UIntPtr)CMD_REFRESH, "立即刷新全部数据");
                Native.AppendMenu(hMenu, Native.MF_STRING, (UIntPtr)CMD_CUSTOM_SLOTS, "自定义显示数据与数据源...");
                Native.AppendMenu(hMenu, Native.MF_STRING, (UIntPtr)CMD_CUSTOM_QUICK, "自定义右键快捷操作...");
                Native.AppendMenu(hMenu, Native.MF_STRING, (UIntPtr)CMD_GAME_MANAGER, "联动游戏管理...");
                uint gameFlag = Native.MF_STRING | (Config.game_link_enabled ? Native.MF_CHECKED : 0u);
                Native.AppendMenu(hMenu, gameFlag, (UIntPtr)CMD_TOGGLE_GAME_LINK,
                    string.Format("启用游戏自动联动 (启动:{0} / 关闭:{1})",
                        GameStateCatalog.FormatShort(Config.game_start_state, false),
                        GameStateCatalog.FormatShort(Config.game_end_state, true)));
                Native.AppendMenu(hMenu, Native.MF_SEPARATOR, UIntPtr.Zero, null);

                if (Config.quick_actions != null && Config.quick_actions.Count > 0)
                {
                    uint qid = CMD_QUICK_BASE;
                    int addedQuick = 0;
                    foreach (var qa in Config.quick_actions)
                    {
                        if (qa == null || !qa.IsEnabled()) continue;
                        var opt = QuickActionCatalog.Find(qa.action);
                        if (opt == null) continue;
                        string text = string.IsNullOrWhiteSpace(qa.label) ? opt.DefaultMenuText : qa.label.Trim();
                        Native.AppendMenu(hMenu, Native.MF_STRING, (UIntPtr)qid, text);
                        quickCmdMap[qid] = opt.CommandJson;
                        qid++;
                        addedQuick++;
                    }
                    if (addedQuick > 0)
                    {
                        Native.AppendMenu(hMenu, Native.MF_SEPARATOR, UIntPtr.Zero, null);
                    }
                }

                Native.AppendMenu(hMenu, Native.MF_STRING, (UIntPtr)CMD_WIZARD, "重新运行初始向导 (扫码 / 数据 / 位置 / 菜单)...");
                Native.AppendMenu(hMenu, Native.MF_STRING, (UIntPtr)CMD_RESET_POS, IsVerticalTaskbar ? "重置位置到侧边栏顶部" : "重置位置到任务栏左侧");
                Native.AppendMenu(hMenu, Native.MF_STRING, (UIntPtr)CMD_EXIT, "退出");

                Native.POINT pt;
                Native.GetCursorPos(out pt);
                Native.SetForegroundWindow(Handle);
                uint alignFlags = Native.TPM_LEFTALIGN | Native.TPM_BOTTOMALIGN;
                if (TbEdge == TaskbarEdge.Top) alignFlags = Native.TPM_LEFTALIGN | Native.TPM_TOPALIGN;
                else if (TbEdge == TaskbarEdge.Left) alignFlags = Native.TPM_LEFTALIGN | Native.TPM_VCENTERALIGN;
                else if (TbEdge == TaskbarEdge.Right) alignFlags = Native.TPM_RIGHTALIGN | Native.TPM_VCENTERALIGN;
                cmd = Native.TrackPopupMenuEx(
                    hMenu,
                    Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON | alignFlags,
                    pt.X, pt.Y, Handle, IntPtr.Zero);
                Native.PostMessage(Handle, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                if (hMenu != IntPtr.Zero) Native.DestroyMenu(hMenu);
                _menuOpen = false;
            }

            string quickCmdJson;
            if (cmd == CMD_REFRESH) SendCommand("{\"action\":\"refresh\"}");
            else if (cmd == CMD_CUSTOM_SLOTS) OpenSlotSettings(0);
            else if (cmd == CMD_CUSTOM_QUICK) OpenSlotSettings(2);
            else if (cmd == CMD_GAME_MANAGER) OpenGameLinkManager();
            else if (cmd == CMD_TOGGLE_GAME_LINK)
            {
                Config.game_link_enabled = !Config.game_link_enabled;
                SaveConfigAndReloadBackend(true);
            }
            else if (quickCmdMap.TryGetValue(cmd, out quickCmdJson))
            {
                SendCommand(quickCmdJson);
            }
            else if (cmd == CMD_WIZARD) OpenSetupWizard();
            else if (cmd == CMD_RESET_POS)
            {
                ApplyOffsetPreview((int)Math.Round(12.0 * ScaleFactor), "left");
                SaveConfigAndReloadBackend(false);
            }
            else if (cmd == CMD_EXIT)
            {
                SendCommand("{\"action\":\"exit\"}");
                Close();
            }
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

    // ================= 1. 自定义显示数据（上+下方案）与自定义数据源渠道窗口 =================
    internal sealed class SlotSettingsForm : Form
    {
        private sealed class SourceTypeItem
        {
            public string Key;
            public string Label;
            public override string ToString() { return Label; }
        }

        private static readonly SourceTypeItem[] SourceTypes = new[]
        {
            new SourceTypeItem { Key = "none",       Label = "禁用（不使用此渠道）" },
            new SourceTypeItem { Key = "mijia_prop", Label = "米家设备任意属性 (设备 DID + 属性名)" },
            new SourceTypeItem { Key = "local_file", Label = "本地文本或 JSON 文件 (.txt / .json)" },
            new SourceTypeItem { Key = "http_json",  Label = "HTTP / JSON 接口 (GET URL)" },
        };

        private sealed class SlotRowControls
        {
            public CheckBox Check;
            public ComboBox Top;
            public ComboBox Bottom;
            public Button RemoveBtn;
        }

        private sealed class QuickActionRowControls
        {
            public CheckBox Check;
            public ComboBox Action;
            public TextBox LabelBox;
            public Button RemoveBtn;
        }

        private readonly OverlayForm _owner;
        private readonly TabControl _tabs = new TabControl();

        // Tab 1: 动态栏位上下行方案
        private readonly ComboBox _cbPlug = new ComboBox();
        private readonly ComboBox _cbAir = new ComboBox();
        private readonly Panel _slotsPanel = new Panel();
        private readonly Button _btnAddSlot = new Button();
        private readonly List<SlotLayout> _editLayouts = new List<SlotLayout>();
        private readonly List<SlotRowControls> _slotRows = new List<SlotRowControls>();

        // Tab 2: 自定义数据来源渠道 (custom_1..3)
        private readonly List<CustomSourceConfig> _editSources = new List<CustomSourceConfig>();
        private readonly ComboBox _cbSourcePick = new ComboBox();
        private readonly TextBox _tbCsName = new TextBox();
        private readonly ComboBox _cbCsType = new ComboBox();
        private readonly ComboBox _cbCsDeviceHint = new ComboBox();
        private readonly TextBox _tbCsTarget = new TextBox();
        private readonly Button _btnCsBrowse = new Button();
        private readonly TextBox _tbCsField = new TextBox();
        private readonly TextBox _tbCsPrefix = new TextBox();
        private readonly TextBox _tbCsSuffix = new TextBox();
        private readonly NumericUpDown _numCsInterval = new NumericUpDown();
        private readonly Label _lblCsTargetCaption = new Label();
        private readonly Label _lblCsFieldCaption = new Label();
        private readonly Label _lblCsPreview = new Label();
        private int _currentCsIndex = 0;
        private bool _loadingCsUi = false;

        // Tab 3: 右键菜单快捷操作自定义
        private readonly Panel _quickPanel = new Panel();
        private readonly Button _btnAddQuick = new Button();
        private readonly List<QuickActionItem> _editQuickActions = new List<QuickActionItem>();
        private readonly List<QuickActionRowControls> _quickRows = new List<QuickActionRowControls>();

        public SlotSettingsForm(OverlayForm owner, int initialTab)
        {
            _owner = owner;
            Text = "设置 - 栏位数据、数据源与右键快捷操作";
            var appIcon = AppPaths.LoadAppIcon();
            if (appIcon != null) Icon = appIcon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Size = new Size(620, 505);
            Font = new Font("Microsoft YaHei UI", 9f);

            foreach (var sl in _owner.Config.slot_layouts)
            {
                _editLayouts.Add(sl.Clone());
            }
            if (_editLayouts.Count == 0)
            {
                _editLayouts.AddRange(HubConfig.CreateDefaultLayouts());
            }

            foreach (var cs in _owner.Config.custom_sources)
            {
                _editSources.Add(cs.Clone());
            }

            if (_owner.Config.quick_actions != null)
            {
                foreach (var qa in _owner.Config.quick_actions)
                {
                    if (qa != null) _editQuickActions.Add(qa.Clone());
                }
            }

            _tabs.SetBounds(14, 12, 578, 404);
            var tabLayout = new TabPage("栏位上下行显示方案");
            var tabSources = new TabPage("自定义数据来源渠道 (1-3)");
            var tabQuick = new TabPage("右键菜单快捷操作");
            _tabs.TabPages.Add(tabLayout);
            _tabs.TabPages.Add(tabSources);
            _tabs.TabPages.Add(tabQuick);
            _tabs.SelectedIndexChanged += (s, e) =>
            {
                if (_tabs.SelectedIndex == 0)
                {
                    SaveCurrentCsUi();
                    SyncLayoutsFromUi();
                    RebuildSlotRows();
                }
                else if (_tabs.SelectedIndex == 2)
                {
                    SyncQuickActionsFromUi();
                    RebuildQuickRows();
                }
            };
            Controls.Add(_tabs);

            BuildLayoutTab(tabLayout);
            BuildSourcesTab(tabSources);
            BuildQuickActionsTab(tabQuick);

            if (initialTab >= 0 && initialTab < _tabs.TabPages.Count)
            {
                _tabs.SelectedIndex = initialTab;
            }

            var btnRefreshDevs = new Button { Text = "刷新米家设备", Left = 16, Top = 426, Width = 112, Height = 32 };
            btnRefreshDevs.Click += (s, e) =>
            {
                _owner.SendCommand("{\"action\":\"refresh_devices\"}");
                Thread.Sleep(800);
                PopulateDevices();
            };
            Controls.Add(btnRefreshDevs);

            var btnSave = new Button { Text = "保存并生效", Left = 388, Top = 426, Width = 100, Height = 32 };
            btnSave.Click += (s, e) =>
            {
                SaveCurrentCsUi();
                SyncLayoutsFromUi();
                SyncQuickActionsFromUi();
                var plugSel = _cbPlug.SelectedItem as MijiaDeviceItem;
                var airSel = _cbAir.SelectedItem as MijiaDeviceItem;
                _owner.Config.plug_did = plugSel != null ? plugSel.did : "";
                _owner.Config.air_did = airSel != null ? airSel.did : "";
                _owner.Config.slot_layouts = new List<SlotLayout>();
                foreach (var sl in _editLayouts) _owner.Config.slot_layouts.Add(sl.Clone());
                _owner.Config.custom_sources = _editSources;
                _owner.Config.quick_actions = new List<QuickActionItem>();
                foreach (var qa in _editQuickActions) _owner.Config.quick_actions.Add(qa.Clone());
                _owner.SaveConfigAndReloadBackend(true);
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnSave);

            var btnCancel = new Button { Text = "取消", Left = 498, Top = 426, Width = 92, Height = 32 };
            btnCancel.Click += (s, e) => Close();
            Controls.Add(btnCancel);

            PopulateDevices();
            LoadCsToUi(0);
        }

        private void BuildLayoutTab(TabPage page)
        {
            int y = 12;
            page.Controls.Add(new Label { Text = "绑定智能插座：", Left = 14, Top = y + 4, AutoSize = true });
            _cbPlug.SetBounds(132, y, 422, 26);
            _cbPlug.DropDownStyle = ComboBoxStyle.DropDownList;
            page.Controls.Add(_cbPlug);

            y += 32;
            page.Controls.Add(new Label { Text = "绑定空气净化器：", Left = 14, Top = y + 4, AutoSize = true });
            _cbAir.SetBounds(132, y, 422, 26);
            _cbAir.DropDownStyle = ComboBoxStyle.DropDownList;
            page.Controls.Add(_cbAir);

            y += 38;
            page.Controls.Add(new Label { Text = "快捷方案：", Left = 14, Top = y + 5, Width = 74 });
            var btnP1 = new Button { Text = "默认两栏", Left = 92, Top = y, Width = 92, Height = 27 };
            btnP1.Click += (s, e) => ApplyPresetLayouts(new List<SlotLayout>
            {
                new SlotLayout { enabled = true, top = "mijia_plug_power", bottom = "local_gpu_temp" },
                new SlotLayout { enabled = true, top = "mijia_plug_today_kwh", bottom = "label_today_kwh" },
            });
            page.Controls.Add(btnP1);

            var btnP2 = new Button { Text = "经典三栏 (+净化器)", Left = 192, Top = y, Width = 142, Height = 27 };
            btnP2.Click += (s, e) => ApplyPresetLayouts(new List<SlotLayout>
            {
                new SlotLayout { enabled = true, top = "mijia_plug_power", bottom = "local_gpu_temp" },
                new SlotLayout { enabled = true, top = "mijia_plug_today_kwh", bottom = "label_today_kwh" },
                new SlotLayout { enabled = true, top = "mijia_air_mode", bottom = "mijia_air_pm25" },
            });
            page.Controls.Add(btnP2);

            var btnP3 = new Button { Text = "功耗 + 本机硬件", Left = 342, Top = y, Width = 114, Height = 27 };
            btnP3.Click += (s, e) => ApplyPresetLayouts(new List<SlotLayout>
            {
                new SlotLayout { enabled = true, top = "mijia_plug_power", bottom = "local_gpu_temp" },
                new SlotLayout { enabled = true, top = "local_cpu_load", bottom = "local_mem_load" },
                new SlotLayout { enabled = true, top = "mijia_plug_today_kwh", bottom = "label_today_kwh" },
            });
            page.Controls.Add(btnP3);

            _btnAddSlot.Text = "+ 增加栏位";
            _btnAddSlot.SetBounds(454, y, 102, 27);
            _btnAddSlot.Click += (s, e) =>
            {
                SyncLayoutsFromUi();
                if (_editLayouts.Count >= 6) return;
                if (_editLayouts.Count == 2)
                {
                    _editLayouts.Add(new SlotLayout { enabled = true, top = "mijia_air_mode", bottom = "mijia_air_pm25" });
                }
                else
                {
                    _editLayouts.Add(new SlotLayout { enabled = true, top = "none", bottom = "none" });
                }
                RebuildSlotRows();
            };
            page.Controls.Add(_btnAddSlot);

            y += 38;
            page.Controls.Add(new Label { Text = "启用 / 栏位", Left = 14, Top = y, AutoSize = true, ForeColor = Color.DimGray });
            page.Controls.Add(new Label { Text = "上行显示数据（主数值）", Left = 104, Top = y, AutoSize = true, ForeColor = Color.DimGray });
            page.Controls.Add(new Label { Text = "下行显示数据（副数值）", Left = 312, Top = y, AutoSize = true, ForeColor = Color.DimGray });

            y += 22;
            _slotsPanel.SetBounds(10, y, 550, 174);
            _slotsPanel.AutoScroll = true;
            _slotsPanel.BorderStyle = BorderStyle.FixedSingle;
            page.Controls.Add(_slotsPanel);

            page.Controls.Add(new Label
            {
                Text = "提示：勾选左侧复选框即可快速显示/隐藏对应栏位；最多可添加 6 个栏位，单行非空时自动垂直居中。",
                Left = 14, Top = y + 180, Width = 544, Height = 26, ForeColor = Color.DimGray
            });

            RebuildSlotRows();
        }

        private void SyncLayoutsFromUi()
        {
            if (_slotRows.Count == 0) return;
            var updated = new List<SlotLayout>();
            for (int i = 0; i < _slotRows.Count; i++)
            {
                var r = _slotRows[i];
                var topOpt = r.Top.SelectedItem as MetricCatalog.MetricOption;
                var botOpt = r.Bottom.SelectedItem as MetricCatalog.MetricOption;
                updated.Add(new SlotLayout
                {
                    enabled = r.Check.Checked,
                    top = topOpt != null ? topOpt.Key : "none",
                    bottom = botOpt != null ? botOpt.Key : "none",
                });
            }
            _editLayouts.Clear();
            _editLayouts.AddRange(updated);
        }

        internal static void ClearAndDisposePanel(Panel panel)
        {
            panel.AutoScrollPosition = new Point(0, 0);
            while (panel.Controls.Count > 0)
            {
                Control c = panel.Controls[0];
                panel.Controls.RemoveAt(0);
                c.Dispose();
            }
        }

        private void RebuildSlotRows()
        {
            _slotsPanel.SuspendLayout();
            ClearAndDisposePanel(_slotsPanel);
            _slotRows.Clear();

            var opts = MetricCatalog.BuildOptionsWithCustomNames(_editSources);
            int y = 8;
            for (int i = 0; i < _editLayouts.Count; i++)
            {
                int idx = i;
                var sl = _editLayouts[i];

                var chk = new CheckBox
                {
                    Text = string.Format("第 {0} 栏", i + 1),
                    Checked = sl.IsEnabled(),
                    Left = 6,
                    Top = y + 3,
                    AutoSize = true,
                };

                var cbT = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = chk.Checked };
                cbT.SetBounds(86, y, 192, 26);
                foreach (var o in opts) cbT.Items.Add(o);
                SelectMetric(cbT, sl.top);

                var cbB = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = chk.Checked };
                cbB.SetBounds(284, y, 192, 26);
                foreach (var o in opts) cbB.Items.Add(o);
                SelectMetric(cbB, sl.bottom);

                chk.CheckedChanged += (s, e) =>
                {
                    cbT.Enabled = chk.Checked;
                    cbB.Enabled = chk.Checked;
                };

                var btnDel = new Button
                {
                    Text = "×",
                    Left = 482,
                    Top = y - 1,
                    Width = 30,
                    Height = 26,
                    Enabled = _editLayouts.Count > 1,
                };
                btnDel.Click += (s, e) =>
                {
                    int removeIdx = idx;
                    BeginInvoke(new Action(() =>
                    {
                        SyncLayoutsFromUi();
                        if (_editLayouts.Count > 1 && removeIdx >= 0 && removeIdx < _editLayouts.Count)
                        {
                            _editLayouts.RemoveAt(removeIdx);
                            RebuildSlotRows();
                        }
                    }));
                };

                _slotsPanel.Controls.Add(chk);
                _slotsPanel.Controls.Add(cbT);
                _slotsPanel.Controls.Add(cbB);
                _slotsPanel.Controls.Add(btnDel);

                _slotRows.Add(new SlotRowControls { Check = chk, Top = cbT, Bottom = cbB, RemoveBtn = btnDel });
                y += 38;
            }

            _btnAddSlot.Enabled = (_editLayouts.Count < 6);
            _slotsPanel.ResumeLayout(true);
            _slotsPanel.PerformLayout();
            _slotsPanel.Invalidate(true);
        }

        private void ApplyPresetLayouts(List<SlotLayout> preset)
        {
            _editLayouts.Clear();
            foreach (var sl in preset) _editLayouts.Add(sl.Clone());
            RebuildSlotRows();
        }

        private void BuildSourcesTab(TabPage page)
        {
            int y = 14;
            page.Controls.Add(new Label { Text = "选择渠道：", Left = 14, Top = y + 4, Width = 80 });
            _cbSourcePick.SetBounds(98, y, 185, 26);
            _cbSourcePick.DropDownStyle = ComboBoxStyle.DropDownList;
            _cbSourcePick.Items.Add("自定义源 1 (custom_1)");
            _cbSourcePick.Items.Add("自定义源 2 (custom_2)");
            _cbSourcePick.Items.Add("自定义源 3 (custom_3)");
            _cbSourcePick.SelectedIndex = 0;
            _cbSourcePick.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingCsUi) return;
                SaveCurrentCsUi();
                LoadCsToUi(_cbSourcePick.SelectedIndex);
            };
            page.Controls.Add(_cbSourcePick);

            _lblCsPreview.SetBounds(295, y + 4, 240, 22);
            _lblCsPreview.ForeColor = Color.FromArgb(16, 110, 190);
            page.Controls.Add(_lblCsPreview);

            y += 38;
            page.Controls.Add(new Label { Text = "渠道名称：", Left = 14, Top = y + 4, Width = 80 });
            _tbCsName.SetBounds(98, y, 185, 25);
            page.Controls.Add(_tbCsName);

            page.Controls.Add(new Label { Text = "刷新间隔(秒)：", Left = 298, Top = y + 4, Width = 96 });
            _numCsInterval.SetBounds(398, y, 68, 25);
            _numCsInterval.Minimum = 3;
            _numCsInterval.Maximum = 3600;
            _numCsInterval.Value = 10;
            page.Controls.Add(_numCsInterval);

            y += 36;
            page.Controls.Add(new Label { Text = "来源类型：", Left = 14, Top = y + 4, Width = 80 });
            _cbCsType.SetBounds(98, y, 436, 26);
            _cbCsType.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (var st in SourceTypes) _cbCsType.Items.Add(st);
            _cbCsType.SelectedIndexChanged += (s, e) => UpdateCsFieldHints();
            page.Controls.Add(_cbCsType);

            y += 36;
            page.Controls.Add(new Label { Text = "快速选设备：", Left = 14, Top = y + 4, Width = 80 });
            _cbCsDeviceHint.SetBounds(98, y, 436, 26);
            _cbCsDeviceHint.DropDownStyle = ComboBoxStyle.DropDownList;
            _cbCsDeviceHint.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingCsUi) return;
                var dev = _cbCsDeviceHint.SelectedItem as MijiaDeviceItem;
                if (dev != null && !string.IsNullOrEmpty(dev.did))
                {
                    _tbCsTarget.Text = dev.did;
                }
            };
            page.Controls.Add(_cbCsDeviceHint);

            y += 36;
            _lblCsTargetCaption.SetBounds(14, y + 4, 80, 22);
            _lblCsTargetCaption.Text = "来源目标：";
            page.Controls.Add(_lblCsTargetCaption);

            _tbCsTarget.SetBounds(98, y, 350, 25);
            page.Controls.Add(_tbCsTarget);

            _btnCsBrowse.SetBounds(454, y - 1, 80, 27);
            _btnCsBrowse.Text = "浏览文件...";
            _btnCsBrowse.Click += (s, e) =>
            {
                using (var ofd = new OpenFileDialog())
                {
                    ofd.Title = "选择本地文本或 JSON 数据文件";
                    ofd.Filter = "文本与 JSON (*.txt;*.json)|*.txt;*.json|所有文件 (*.*)|*.*";
                    if (ofd.ShowDialog() == DialogResult.OK)
                    {
                        _tbCsTarget.Text = ofd.FileName;
                    }
                }
            };
            page.Controls.Add(_btnCsBrowse);

            y += 36;
            _lblCsFieldCaption.SetBounds(14, y + 4, 80, 22);
            _lblCsFieldCaption.Text = "字段/属性：";
            page.Controls.Add(_lblCsFieldCaption);

            _tbCsField.SetBounds(98, y, 436, 25);
            page.Controls.Add(_tbCsField);

            y += 36;
            page.Controls.Add(new Label { Text = "显示前缀：", Left = 14, Top = y + 4, Width = 80 });
            _tbCsPrefix.SetBounds(98, y, 165, 25);
            page.Controls.Add(_tbCsPrefix);

            page.Controls.Add(new Label { Text = "显示后缀：", Left = 285, Top = y + 4, Width = 78 });
            _tbCsSuffix.SetBounds(368, y, 166, 25);
            page.Controls.Add(_tbCsSuffix);

            y += 38;
            page.Controls.Add(new Label
            {
                Text = "示例：\r\n• 米家属性：目标填设备 DID（可从上方快速选设备），字段填属性名（如 temperature / relative-humidity）\r\n• 本地文件 / HTTP：目标填文件路径或 URL，JSON 字段填点路径（如 data.temp），纯文本则字段留空。",
                Left = 14, Top = y, Width = 524, Height = 56, ForeColor = Color.DimGray
            });
        }

        private void LoadCsToUi(int idx)
        {
            if (idx < 0 || idx >= _editSources.Count) return;
            _loadingCsUi = true;
            _currentCsIndex = idx;
            var cs = _editSources[idx];

            _tbCsName.Text = cs.name ?? "";
            _tbCsTarget.Text = cs.target ?? "";
            _tbCsField.Text = cs.field ?? "";
            _tbCsPrefix.Text = cs.prefix ?? "";
            _tbCsSuffix.Text = cs.suffix ?? "";
            int iv = cs.interval;
            if (iv < 3) iv = 10;
            if (iv > 3600) iv = 3600;
            _numCsInterval.Value = iv;

            int typeIdx = 0;
            for (int i = 0; i < SourceTypes.Length; i++)
            {
                if (string.Equals(SourceTypes[i].Key, cs.type, StringComparison.OrdinalIgnoreCase))
                {
                    typeIdx = i;
                    break;
                }
            }
            _cbCsType.SelectedIndex = typeIdx;

            string curVal = null;
            if (_owner.State != null && _owner.State.custom_values != null)
                _owner.State.custom_values.TryGetValue(cs.id, out curVal);
            _lblCsPreview.Text = "当前实时值：" + (string.IsNullOrEmpty(curVal) ? "（暂无）" : curVal);

            _loadingCsUi = false;
            UpdateCsFieldHints();
        }

        private void SaveCurrentCsUi()
        {
            if (_currentCsIndex < 0 || _currentCsIndex >= _editSources.Count) return;
            var cs = _editSources[_currentCsIndex];
            var st = _cbCsType.SelectedItem as SourceTypeItem;
            cs.name = string.IsNullOrWhiteSpace(_tbCsName.Text) ? ("自定义源 " + (_currentCsIndex + 1)) : _tbCsName.Text.Trim();
            cs.type = st != null ? st.Key : "none";
            cs.target = _tbCsTarget.Text.Trim();
            cs.field = _tbCsField.Text.Trim();
            cs.prefix = _tbCsPrefix.Text;
            cs.suffix = _tbCsSuffix.Text;
            cs.interval = (int)_numCsInterval.Value;
        }

        private void UpdateCsFieldHints()
        {
            var st = _cbCsType.SelectedItem as SourceTypeItem;
            string k = st != null ? st.Key : "none";
            bool enabled = (k != "none");
            _tbCsTarget.Enabled = enabled;
            _tbCsField.Enabled = enabled;
            _tbCsPrefix.Enabled = enabled;
            _tbCsSuffix.Enabled = enabled;
            _numCsInterval.Enabled = enabled;
            _btnCsBrowse.Enabled = (k == "local_file");
            _cbCsDeviceHint.Enabled = (k == "mijia_prop");

            if (k == "mijia_prop")
            {
                _lblCsTargetCaption.Text = "设备 DID：";
                _lblCsFieldCaption.Text = "米家属性名：";
            }
            else if (k == "local_file")
            {
                _lblCsTargetCaption.Text = "文件路径：";
                _lblCsFieldCaption.Text = "JSON路径：";
            }
            else if (k == "http_json")
            {
                _lblCsTargetCaption.Text = "接口 URL：";
                _lblCsFieldCaption.Text = "JSON路径：";
            }
            else
            {
                _lblCsTargetCaption.Text = "来源目标：";
                _lblCsFieldCaption.Text = "字段/属性：";
            }
        }

        private void PopulateDevices()
        {
            var devs = _owner.LoadDevicesList();
            FillDeviceCombo(_cbPlug, devs, _owner.Config.plug_did, "plug");
            FillDeviceCombo(_cbAir, devs, _owner.Config.air_did, "airpurifier");

            _loadingCsUi = true;
            _cbCsDeviceHint.Items.Clear();
            _cbCsDeviceHint.Items.Add(new MijiaDeviceItem { did = "", name = "（选择米家设备自动填入 DID）", model = "", isOnline = true });
            foreach (var d in devs) _cbCsDeviceHint.Items.Add(d);
            _cbCsDeviceHint.SelectedIndex = 0;
            _loadingCsUi = false;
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

        private void BuildQuickActionsTab(TabPage page)
        {
            int y = 14;
            page.Controls.Add(new Label { Text = "快捷方案：", Left = 14, Top = y + 5, AutoSize = true });

            var btnClear = new Button { Text = "清空全部", Left = 102, Top = y, Width = 84, Height = 27 };
            btnClear.Click += (s, e) =>
            {
                _editQuickActions.Clear();
                RebuildQuickRows();
            };
            page.Controls.Add(btnClear);

            var btnAirPreset = new Button { Text = "净化器常用 (4项)", Left = 192, Top = y, Width = 128, Height = 27 };
            btnAirPreset.Click += (s, e) =>
            {
                _editQuickActions.Clear();
                _editQuickActions.Add(new QuickActionItem { enabled = true, action = "air_fav_6", label = "" });
                _editQuickActions.Add(new QuickActionItem { enabled = true, action = "air_fav_1", label = "" });
                _editQuickActions.Add(new QuickActionItem { enabled = true, action = "air_sleep", label = "" });
                _editQuickActions.Add(new QuickActionItem { enabled = true, action = "air_auto",  label = "" });
                RebuildQuickRows();
            };
            page.Controls.Add(btnAirPreset);

            var btnPlugPreset = new Button { Text = "插座开关 (2项)", Left = 326, Top = y, Width = 116, Height = 27 };
            btnPlugPreset.Click += (s, e) =>
            {
                _editQuickActions.Clear();
                _editQuickActions.Add(new QuickActionItem { enabled = true, action = "plug_on",  label = "" });
                _editQuickActions.Add(new QuickActionItem { enabled = true, action = "plug_off", label = "" });
                RebuildQuickRows();
            };
            page.Controls.Add(btnPlugPreset);

            _btnAddQuick.Text = "+ 增加操作";
            _btnAddQuick.SetBounds(454, y, 102, 27);
            _btnAddQuick.Click += (s, e) =>
            {
                SyncQuickActionsFromUi();
                if (_editQuickActions.Count >= 10) return;
                _editQuickActions.Add(new QuickActionItem { enabled = true, action = "air_fav_6", label = "" });
                RebuildQuickRows();
            };
            page.Controls.Add(_btnAddQuick);

            y += 38;
            page.Controls.Add(new Label { Text = "启用 / 项", Left = 14, Top = y, AutoSize = true, ForeColor = Color.DimGray });
            page.Controls.Add(new Label { Text = "快捷操作内容", Left = 104, Top = y, AutoSize = true, ForeColor = Color.DimGray });
            page.Controls.Add(new Label { Text = "自定义菜单名称（留空用默认）", Left = 312, Top = y, AutoSize = true, ForeColor = Color.DimGray });

            y += 22;
            _quickPanel.SetBounds(10, y, 550, 240);
            _quickPanel.AutoScroll = true;
            _quickPanel.BorderStyle = BorderStyle.FixedSingle;
            page.Controls.Add(_quickPanel);

            page.Controls.Add(new Label
            {
                Text = "提示：默认留空无快捷项，保持右键菜单简洁；可按需勾选启用或增删（最多 10 项）。",
                Left = 14, Top = y + 246, Width = 544, Height = 34, ForeColor = Color.DimGray
            });

            RebuildQuickRows();
        }

        private void SyncQuickActionsFromUi()
        {
            if (_quickRows.Count == 0) return;
            var updated = new List<QuickActionItem>();
            for (int i = 0; i < _quickRows.Count; i++)
            {
                var r = _quickRows[i];
                var opt = r.Action.SelectedItem as QuickActionCatalog.QuickActionOption;
                updated.Add(new QuickActionItem
                {
                    enabled = r.Check.Checked,
                    action = opt != null ? opt.Key : "air_fav_6",
                    label = r.LabelBox.Text != null ? r.LabelBox.Text.Trim() : "",
                });
            }
            _editQuickActions.Clear();
            _editQuickActions.AddRange(updated);
        }

        private void RebuildQuickRows()
        {
            _quickPanel.SuspendLayout();
            ClearAndDisposePanel(_quickPanel);
            _quickRows.Clear();

            if (_editQuickActions.Count == 0)
            {
                _quickPanel.Controls.Add(new Label
                {
                    Text = "当前未配置右键菜单快捷操作（默认留空）。\r\n点击上方「+ 增加操作」或快捷方案即可添加。",
                    Left = 16, Top = 82, Width = 510, Height = 56,
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = Color.Gray,
                });
            }
            else
            {
                int y = 8;
                for (int i = 0; i < _editQuickActions.Count; i++)
                {
                    int idx = i;
                    var qa = _editQuickActions[i];

                    var chk = new CheckBox
                    {
                        Text = string.Format("第 {0} 项", i + 1),
                        Checked = qa.IsEnabled(),
                        Left = 6, Top = y + 3, AutoSize = true,
                    };

                    var cbAct = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = chk.Checked };
                    cbAct.SetBounds(86, y, 192, 26);
                    foreach (var o in QuickActionCatalog.Options) cbAct.Items.Add(o);
                    SelectQuickAction(cbAct, qa.action);

                    var tbLbl = new TextBox { Text = qa.label ?? "", Enabled = chk.Checked };
                    tbLbl.SetBounds(284, y, 192, 25);

                    chk.CheckedChanged += (s, e) =>
                    {
                        cbAct.Enabled = chk.Checked;
                        tbLbl.Enabled = chk.Checked;
                    };

                    var btnDel = new Button
                    {
                        Text = "×", Left = 482, Top = y - 1, Width = 30, Height = 26
                    };
                    btnDel.Click += (s, e) =>
                    {
                        int removeIdx = idx;
                        BeginInvoke(new Action(() =>
                        {
                            SyncQuickActionsFromUi();
                            if (removeIdx >= 0 && removeIdx < _editQuickActions.Count)
                            {
                                _editQuickActions.RemoveAt(removeIdx);
                                RebuildQuickRows();
                            }
                        }));
                    };

                    _quickPanel.Controls.Add(chk);
                    _quickPanel.Controls.Add(cbAct);
                    _quickPanel.Controls.Add(tbLbl);
                    _quickPanel.Controls.Add(btnDel);

                    _quickRows.Add(new QuickActionRowControls { Check = chk, Action = cbAct, LabelBox = tbLbl, RemoveBtn = btnDel });
                    y += 38;
                }
            }

            _btnAddQuick.Enabled = (_editQuickActions.Count < 10);
            _quickPanel.ResumeLayout(true);
            _quickPanel.PerformLayout();
            _quickPanel.Invalidate(true);
        }

        internal static void SelectQuickAction(ComboBox cb, string key)
        {
            for (int i = 0; i < cb.Items.Count; i++)
            {
                var opt = cb.Items[i] as QuickActionCatalog.QuickActionOption;
                if (opt != null && string.Equals(opt.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    cb.SelectedIndex = i;
                    return;
                }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        internal static void SelectMetric(ComboBox cb, string key)
        {
            for (int i = 0; i < cb.Items.Count; i++)
            {
                var opt = cb.Items[i] as MetricCatalog.MetricOption;
                if (opt != null && string.Equals(opt.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    cb.SelectedIndex = i;
                    return;
                }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = cb.Items.Count - 1;
        }
    }

    // ================= 2. 自定义联动游戏管理窗口 =================
    internal sealed class GameLinkManagerForm : Form
    {
        private readonly OverlayForm _owner;
        private readonly ListView _lv = new ListView();
        private readonly TextBox _tbName = new TextBox();
        private readonly TextBox _tbPath = new TextBox();
        private readonly ComboBox _cbStartState = new ComboBox();
        private readonly ComboBox _cbEndState = new ComboBox();
        private readonly List<LinkedGameRule> _rules = new List<LinkedGameRule>();

        public GameLinkManagerForm(OverlayForm owner)
        {
            _owner = owner;
            Text = "联动游戏管理（自定义联动前/后净化器状态）";
            var appIcon = AppPaths.LoadAppIcon();
            if (appIcon != null) Icon = appIcon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Size = new Size(640, 480);
            Font = new Font("Microsoft YaHei UI", 9f);

            foreach (var r in _owner.Config.linked_games)
            {
                _rules.Add(new LinkedGameRule { name = r.name, path = r.path, enabled = r.enabled });
            }

            _lv.SetBounds(18, 16, 588, 175);
            _lv.View = View.Details;
            _lv.CheckBoxes = true;
            _lv.FullRowSelect = true;
            _lv.GridLines = true;
            _lv.Columns.Add("游戏名称", 170);
            _lv.Columns.Add("进程文件 (.exe) 或目录路径", 395);
            _lv.ItemChecked += (s, e) =>
            {
                if (e.Item.Index >= 0 && e.Item.Index < _rules.Count)
                    _rules[e.Item.Index].enabled = e.Item.Checked;
            };
            Controls.Add(_lv);
            ReloadListView();

            int y = 204;
            Controls.Add(new Label { Text = "联动前状态（游戏启动切至）：", Left = 18, Top = y + 4, AutoSize = true });
            _cbStartState.SetBounds(210, y, 396, 26);
            _cbStartState.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (var o in GameStateCatalog.StartOptions) _cbStartState.Items.Add(o);
            GameStateCatalog.Select(_cbStartState, _owner.Config.game_start_state);
            Controls.Add(_cbStartState);

            y += 34;
            Controls.Add(new Label { Text = "联动后状态（游戏关闭切至）：", Left = 18, Top = y + 4, AutoSize = true });
            _cbEndState.SetBounds(210, y, 396, 26);
            _cbEndState.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (var o in GameStateCatalog.EndOptions) _cbEndState.Items.Add(o);
            GameStateCatalog.Select(_cbEndState, _owner.Config.game_end_state);
            Controls.Add(_cbEndState);

            y += 38;
            Controls.Add(new Label { Text = "名称：", Left = 18, Top = y + 4, AutoSize = true });
            _tbName.SetBounds(68, y, 220, 26);
            Controls.Add(_tbName);

            y += 34;
            Controls.Add(new Label { Text = "路径：", Left = 18, Top = y + 4, AutoSize = true });
            _tbPath.SetBounds(68, y, 368, 26);
            Controls.Add(_tbPath);

            var btnBrowseExe = new Button { Text = "选 .exe...", Left = 444, Top = y - 1, Width = 78, Height = 28 };
            btnBrowseExe.Click += (s, e) =>
            {
                using (var ofd = new OpenFileDialog())
                {
                    ofd.Title = "选择游戏可执行文件 (.exe)";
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
                    fbd.Description = "选择游戏安装目录（将自动联动该目录下的游戏本体，自动忽略启动器）";
                    if (fbd.ShowDialog() == DialogResult.OK)
                    {
                        _tbPath.Text = fbd.SelectedPath;
                        if (string.IsNullOrWhiteSpace(_tbName.Text))
                            _tbName.Text = Path.GetFileName(fbd.SelectedPath);
                    }
                }
            };
            Controls.Add(btnBrowseDir);

            y += 38;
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

            y += 42;
            var btnSave = new Button { Text = "保存并生效", Left = 406, Top = y, Width = 100, Height = 32 };
            btnSave.Click += (s, e) =>
            {
                _owner.Config.linked_games = _rules;
                var startOpt = _cbStartState.SelectedItem as GameStateCatalog.StateOption;
                var endOpt = _cbEndState.SelectedItem as GameStateCatalog.StateOption;
                _owner.Config.game_start_state = startOpt != null ? startOpt.Key : "fav_6";
                _owner.Config.game_end_state = endOpt != null ? endOpt.Key : "restore";
                if (_owner.Config.game_start_state.StartsWith("fav_"))
                {
                    int lv;
                    if (int.TryParse(_owner.Config.game_start_state.Substring(4), out lv))
                        _owner.Config.game_active_fan_level = lv;
                }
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

    // ================= 3. 首次运行 4 步顺序引导向导 =================
    internal sealed class SetupWizardForm : Form
    {
        private readonly OverlayForm _owner;
        private int _step = 0;

        private readonly Label _lblHeader = new Label();
        private readonly Panel _panelStep0 = new Panel();
        private readonly Panel _panelStep1 = new Panel();
        private readonly Panel _panelStep2 = new Panel();
        private readonly Panel _panelStep3 = new Panel();
        private readonly Button _btnPrev = new Button();
        private readonly Button _btnNext = new Button();

        private readonly PictureBox _pbQr = new PictureBox();
        private readonly Label _lblLoginStatus = new Label();
        private readonly System.Windows.Forms.Timer _qrPollTimer = new System.Windows.Forms.Timer();
        private DateTime _lastQrLoadUtc = DateTime.MinValue;

        private sealed class WizSlotRow
        {
            public CheckBox Check;
            public ComboBox Top;
            public ComboBox Bottom;
        }

        private sealed class WizQuickRow
        {
            public CheckBox Check;
            public ComboBox Action;
            public TextBox LabelBox;
        }

        private readonly ComboBox _cbPlug = new ComboBox();
        private readonly ComboBox _cbAir = new ComboBox();
        private readonly Panel _wizSlotsPanel = new Panel();
        private readonly Button _btnWizAddSlot = new Button();
        private readonly List<SlotLayout> _wizLayouts = new List<SlotLayout>();
        private readonly List<WizSlotRow> _wizRows = new List<WizSlotRow>();

        private readonly TrackBar _tbPos = new TrackBar();
        private readonly Label _lblPosVal = new Label();

        private readonly Panel _wizQuickPanel = new Panel();
        private readonly Button _btnWizAddQuick = new Button();
        private readonly List<QuickActionItem> _wizQuickActions = new List<QuickActionItem>();
        private readonly List<WizQuickRow> _wizQuickRows = new List<WizQuickRow>();

        public SetupWizardForm(OverlayForm owner)
        {
            _owner = owner;
            Text = "米家底栏状态组件 - 初始配置向导";
            var appIcon = AppPaths.LoadAppIcon();
            if (appIcon != null) Icon = appIcon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            Size = new Size(560, 455);
            Font = new Font("Microsoft YaHei UI", 9f);

            _lblHeader.SetBounds(22, 16, 510, 28);
            _lblHeader.Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold);
            Controls.Add(_lblHeader);

            InitStep0();
            InitStep1();
            InitStep2();
            InitStep3();

            _btnPrev.SetBounds(316, 372, 95, 32);
            _btnPrev.Text = "上一步";
            _btnPrev.Click += (s, e) => { if (_step > 0) SwitchStep(_step - 1); };
            Controls.Add(_btnPrev);

            _btnNext.SetBounds(424, 372, 108, 32);
            _btnNext.Click += (s, e) => OnNextClicked();
            Controls.Add(_btnNext);

            _qrPollTimer.Interval = 600;
            _qrPollTimer.Tick += (s, e) => PollQrState();

            SwitchStep(0);
        }

        private void InitStep0()
        {
            _panelStep0.SetBounds(22, 54, 510, 306);
            _pbQr.SetBounds(160, 8, 190, 190);
            _pbQr.SizeMode = PictureBoxSizeMode.Zoom;
            _pbQr.BorderStyle = BorderStyle.FixedSingle;
            _panelStep0.Controls.Add(_pbQr);

            _lblLoginStatus.SetBounds(10, 208, 490, 36);
            _lblLoginStatus.TextAlign = ContentAlignment.MiddleCenter;
            _lblLoginStatus.Text = "正在检测米家登录状态...";
            _panelStep0.Controls.Add(_lblLoginStatus);

            var btnReQr = new Button { Text = "刷新/重新扫码", Left = 192, Top = 250, Width = 126, Height = 30 };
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
            _panelStep1.SetBounds(22, 54, 510, 306);
            int y = 4;
            _panelStep1.Controls.Add(new Label { Text = "智能插座：", Left = 4, Top = y + 4, AutoSize = true });
            _cbPlug.SetBounds(106, y, 396, 26);
            _cbPlug.DropDownStyle = ComboBoxStyle.DropDownList;
            _panelStep1.Controls.Add(_cbPlug);

            y += 32;
            _panelStep1.Controls.Add(new Label { Text = "空气净化器：", Left = 4, Top = y + 4, AutoSize = true });
            _cbAir.SetBounds(106, y, 396, 26);
            _cbAir.DropDownStyle = ComboBoxStyle.DropDownList;
            _panelStep1.Controls.Add(_cbAir);

            y += 34;
            _panelStep1.Controls.Add(new Label { Text = "启用/栏位", Left = 4, Top = y + 4, AutoSize = true, ForeColor = Color.DimGray });
            _panelStep1.Controls.Add(new Label { Text = "上行（主数值）", Left = 92, Top = y + 4, AutoSize = true, ForeColor = Color.DimGray });
            _panelStep1.Controls.Add(new Label { Text = "下行（副数值）", Left = 276, Top = y + 4, AutoSize = true, ForeColor = Color.DimGray });

            _btnWizAddSlot.Text = "+ 增加栏位";
            _btnWizAddSlot.SetBounds(400, y, 102, 26);
            _btnWizAddSlot.Click += (s, e) =>
            {
                SyncWizLayoutsFromUi();
                if (_wizLayouts.Count >= 6) return;
                if (_wizLayouts.Count == 2)
                    _wizLayouts.Add(new SlotLayout { enabled = true, top = "mijia_air_mode", bottom = "mijia_air_pm25" });
                else
                    _wizLayouts.Add(new SlotLayout { enabled = true, top = "none", bottom = "none" });
                RebuildWizSlotRows();
            };
            _panelStep1.Controls.Add(_btnWizAddSlot);

            y += 28;
            _wizSlotsPanel.SetBounds(2, y, 502, 162);
            _wizSlotsPanel.AutoScroll = true;
            _wizSlotsPanel.BorderStyle = BorderStyle.FixedSingle;
            _panelStep1.Controls.Add(_wizSlotsPanel);

            foreach (var sl in _owner.Config.slot_layouts) _wizLayouts.Add(sl.Clone());
            if (_wizLayouts.Count == 0) _wizLayouts.AddRange(HubConfig.CreateDefaultLayouts());
            RebuildWizSlotRows();

            var btnReload = new Button { Text = "刷新米家设备", Left = 4, Top = y + 170, Width = 120, Height = 28 };
            btnReload.Click += (s, e) =>
            {
                _owner.SendCommand("{\"action\":\"refresh_devices\"}");
                Thread.Sleep(700);
                LoadStep1Devices();
            };
            _panelStep1.Controls.Add(btnReload);
            Controls.Add(_panelStep1);
        }

        private void SyncWizLayoutsFromUi()
        {
            if (_wizRows.Count == 0) return;
            var list = new List<SlotLayout>();
            foreach (var r in _wizRows)
            {
                var topOpt = r.Top.SelectedItem as MetricCatalog.MetricOption;
                var botOpt = r.Bottom.SelectedItem as MetricCatalog.MetricOption;
                list.Add(new SlotLayout
                {
                    enabled = r.Check.Checked,
                    top = topOpt != null ? topOpt.Key : "none",
                    bottom = botOpt != null ? botOpt.Key : "none",
                });
            }
            _wizLayouts.Clear();
            _wizLayouts.AddRange(list);
        }

        private void RebuildWizSlotRows()
        {
            _wizSlotsPanel.SuspendLayout();
            SlotSettingsForm.ClearAndDisposePanel(_wizSlotsPanel);
            _wizRows.Clear();

            var opts = MetricCatalog.BuildOptionsWithCustomNames(_owner.Config.custom_sources);
            int y = 8;
            for (int i = 0; i < _wizLayouts.Count; i++)
            {
                int idx = i;
                var sl = _wizLayouts[i];

                var chk = new CheckBox
                {
                    Text = string.Format("第 {0} 栏", i + 1),
                    Checked = sl.IsEnabled(),
                    Left = 6, Top = y + 3, AutoSize = true
                };

                var cbT = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = chk.Checked };
                cbT.SetBounds(86, y, 172, 26);
                foreach (var o in opts) cbT.Items.Add(o);
                SlotSettingsForm.SelectMetric(cbT, sl.top);

                var cbB = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = chk.Checked };
                cbB.SetBounds(264, y, 174, 26);
                foreach (var o in opts) cbB.Items.Add(o);
                SlotSettingsForm.SelectMetric(cbB, sl.bottom);

                chk.CheckedChanged += (s, e) => { cbT.Enabled = chk.Checked; cbB.Enabled = chk.Checked; };

                var btnDel = new Button
                {
                    Text = "×", Left = 444, Top = y - 1, Width = 28, Height = 26,
                    Enabled = _wizLayouts.Count > 1
                };
                btnDel.Click += (s, e) =>
                {
                    int removeIdx = idx;
                    BeginInvoke(new Action(() =>
                    {
                        SyncWizLayoutsFromUi();
                        if (_wizLayouts.Count > 1 && removeIdx >= 0 && removeIdx < _wizLayouts.Count)
                        {
                            _wizLayouts.RemoveAt(removeIdx);
                            RebuildWizSlotRows();
                        }
                    }));
                };

                _wizSlotsPanel.Controls.Add(chk);
                _wizSlotsPanel.Controls.Add(cbT);
                _wizSlotsPanel.Controls.Add(cbB);
                _wizSlotsPanel.Controls.Add(btnDel);
                _wizRows.Add(new WizSlotRow { Check = chk, Top = cbT, Bottom = cbB });
                y += 36;
            }
            _btnWizAddSlot.Enabled = (_wizLayouts.Count < 6);
            _wizSlotsPanel.ResumeLayout(true);
            _wizSlotsPanel.PerformLayout();
            _wizSlotsPanel.Invalidate(true);
        }

        private void InitStep2()
        {
            bool vert = _owner.IsVerticalTaskbar;
            _panelStep2.SetBounds(22, 54, 510, 306);
            _panelStep2.Controls.Add(new Label
            {
                Text = vert
                    ? "当前检测到侧边任务栏，请选择预设位置或拖动下方滑块微调（也支持直接左键上下拖动）："
                    : "选择任务栏预设位置，或拖动下方滑块实时微调（也支持直接左键拖动任务栏文字）：",
                Left = 6, Top = 10, Width = 490, Height = 40
            });

            var btnLeft = new Button { Text = vert ? "侧边栏顶部" : "任务栏左侧", Left = 10, Top = 62, Width = 148, Height = 36 };
            btnLeft.Click += (s, e) => SetPresetPosition("left");
            _panelStep2.Controls.Add(btnLeft);

            var btnMidLeft = new Button { Text = vert ? "侧边栏中部" : "任务栏中左", Left = 178, Top = 62, Width = 148, Height = 36 };
            btnMidLeft.Click += (s, e) => SetPresetPosition("center_left");
            _panelStep2.Controls.Add(btnMidLeft);

            var btnRight = new Button { Text = vert ? "侧边栏底部(时钟旁)" : "任务栏右侧(时钟旁)", Left = 346, Top = 62, Width = 152, Height = 36 };
            btnRight.Click += (s, e) => SetPresetPosition("right");
            _panelStep2.Controls.Add(btnRight);

            _panelStep2.Controls.Add(new Label { Text = vert ? "垂直位置微调：" : "水平位置微调：", Left = 10, Top = 128, AutoSize = true });
            _lblPosVal.SetBounds(140, 128, 120, 22);
            _panelStep2.Controls.Add(_lblPosVal);

            _tbPos.SetBounds(10, 156, 488, 45);
            _tbPos.TickStyle = TickStyle.None;
            _tbPos.Scroll += (s, e) =>
            {
                _lblPosVal.Text = (_owner.IsVerticalTaskbar ? "Y = " : "X = ") + _tbPos.Value + " px";
                _owner.ApplyOffsetPreview(_tbPos.Value, "custom");
            };
            _panelStep2.Controls.Add(_tbPos);

            _panelStep2.Controls.Add(new Label
            {
                Text = "提示：位置可随时通过左键拖动任务栏文字调整，点击「下一步」进入右键快捷操作自定义。",
                Left = 10, Top = 222, Width = 488, Height = 44, ForeColor = Color.DimGray
            });
            Controls.Add(_panelStep2);
        }

        private void InitStep3()
        {
            _panelStep3.SetBounds(22, 54, 510, 306);
            int y = 4;
            _panelStep3.Controls.Add(new Label
            {
                Text = "自定义右键菜单中的快捷操作（默认留空，随时可在设置中修改）：",
                Left = 4, Top = y + 2, AutoSize = true
            });

            y += 28;
            _panelStep3.Controls.Add(new Label { Text = "快捷方案：", Left = 4, Top = y + 5, AutoSize = true });

            var btnClear = new Button { Text = "清空", Left = 92, Top = y, Width = 58, Height = 26 };
            btnClear.Click += (s, e) =>
            {
                _wizQuickActions.Clear();
                RebuildWizQuickRows();
            };
            _panelStep3.Controls.Add(btnClear);

            var btnAir = new Button { Text = "净化器常用", Left = 156, Top = y, Width = 96, Height = 26 };
            btnAir.Click += (s, e) =>
            {
                _wizQuickActions.Clear();
                _wizQuickActions.Add(new QuickActionItem { enabled = true, action = "air_fav_6", label = "" });
                _wizQuickActions.Add(new QuickActionItem { enabled = true, action = "air_fav_1", label = "" });
                _wizQuickActions.Add(new QuickActionItem { enabled = true, action = "air_sleep", label = "" });
                _wizQuickActions.Add(new QuickActionItem { enabled = true, action = "air_auto",  label = "" });
                RebuildWizQuickRows();
            };
            _panelStep3.Controls.Add(btnAir);

            var btnPlug = new Button { Text = "插座开关", Left = 258, Top = y, Width = 84, Height = 26 };
            btnPlug.Click += (s, e) =>
            {
                _wizQuickActions.Clear();
                _wizQuickActions.Add(new QuickActionItem { enabled = true, action = "plug_on",  label = "" });
                _wizQuickActions.Add(new QuickActionItem { enabled = true, action = "plug_off", label = "" });
                RebuildWizQuickRows();
            };
            _panelStep3.Controls.Add(btnPlug);

            _btnWizAddQuick.Text = "+ 增加操作";
            _btnWizAddQuick.SetBounds(400, y, 102, 26);
            _btnWizAddQuick.Click += (s, e) =>
            {
                SyncWizQuickActionsFromUi();
                if (_wizQuickActions.Count >= 10) return;
                _wizQuickActions.Add(new QuickActionItem { enabled = true, action = "air_fav_6", label = "" });
                RebuildWizQuickRows();
            };
            _panelStep3.Controls.Add(_btnWizAddQuick);

            y += 34;
            _panelStep3.Controls.Add(new Label { Text = "启用/项", Left = 4, Top = y + 2, AutoSize = true, ForeColor = Color.DimGray });
            _panelStep3.Controls.Add(new Label { Text = "快捷操作", Left = 92, Top = y + 2, AutoSize = true, ForeColor = Color.DimGray });
            _panelStep3.Controls.Add(new Label { Text = "自定义名称（留空默认）", Left = 276, Top = y + 2, AutoSize = true, ForeColor = Color.DimGray });

            y += 24;
            _wizQuickPanel.SetBounds(2, y, 502, 166);
            _wizQuickPanel.AutoScroll = true;
            _wizQuickPanel.BorderStyle = BorderStyle.FixedSingle;
            _panelStep3.Controls.Add(_wizQuickPanel);

            if (_owner.Config.quick_actions != null)
            {
                foreach (var qa in _owner.Config.quick_actions)
                {
                    if (qa != null) _wizQuickActions.Add(qa.Clone());
                }
            }
            RebuildWizQuickRows();

            _panelStep3.Controls.Add(new Label
            {
                Text = "提示：默认留空；无需快捷操作可直接点击「完成并启动」跳过。",
                Left = 4, Top = y + 174, AutoSize = true, ForeColor = Color.DimGray
            });
            Controls.Add(_panelStep3);
        }

        private void SyncWizQuickActionsFromUi()
        {
            if (_wizQuickRows.Count == 0) return;
            var list = new List<QuickActionItem>();
            foreach (var r in _wizQuickRows)
            {
                var opt = r.Action.SelectedItem as QuickActionCatalog.QuickActionOption;
                list.Add(new QuickActionItem
                {
                    enabled = r.Check.Checked,
                    action = opt != null ? opt.Key : "air_fav_6",
                    label = r.LabelBox.Text != null ? r.LabelBox.Text.Trim() : "",
                });
            }
            _wizQuickActions.Clear();
            _wizQuickActions.AddRange(list);
        }

        private void RebuildWizQuickRows()
        {
            _wizQuickPanel.SuspendLayout();
            SlotSettingsForm.ClearAndDisposePanel(_wizQuickPanel);
            _wizQuickRows.Clear();

            if (_wizQuickActions.Count == 0)
            {
                _wizQuickPanel.Controls.Add(new Label
                {
                    Text = "当前未配置右键快捷操作（默认留空）。\r\n可点击上方「+ 增加操作」或快捷方案添加，也可直接跳过。",
                    Left = 14, Top = 54, Width = 470, Height = 52,
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = Color.Gray,
                });
            }
            else
            {
                int y = 8;
                for (int i = 0; i < _wizQuickActions.Count; i++)
                {
                    int idx = i;
                    var qa = _wizQuickActions[i];

                    var chk = new CheckBox
                    {
                        Text = string.Format("第 {0} 项", i + 1),
                        Checked = qa.IsEnabled(),
                        Left = 6, Top = y + 3, AutoSize = true
                    };

                    var cbAct = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = chk.Checked };
                    cbAct.SetBounds(86, y, 172, 26);
                    foreach (var o in QuickActionCatalog.Options) cbAct.Items.Add(o);
                    SlotSettingsForm.SelectQuickAction(cbAct, qa.action);

                    var tbLbl = new TextBox { Text = qa.label ?? "", Enabled = chk.Checked };
                    tbLbl.SetBounds(264, y, 174, 25);

                    chk.CheckedChanged += (s, e) => { cbAct.Enabled = chk.Checked; tbLbl.Enabled = chk.Checked; };

                    var btnDel = new Button
                    {
                        Text = "×", Left = 444, Top = y - 1, Width = 28, Height = 26
                    };
                    btnDel.Click += (s, e) =>
                    {
                        int removeIdx = idx;
                        BeginInvoke(new Action(() =>
                        {
                            SyncWizQuickActionsFromUi();
                            if (removeIdx >= 0 && removeIdx < _wizQuickActions.Count)
                            {
                                _wizQuickActions.RemoveAt(removeIdx);
                                RebuildWizQuickRows();
                            }
                        }));
                    };

                    _wizQuickPanel.Controls.Add(chk);
                    _wizQuickPanel.Controls.Add(cbAct);
                    _wizQuickPanel.Controls.Add(tbLbl);
                    _wizQuickPanel.Controls.Add(btnDel);
                    _wizQuickRows.Add(new WizQuickRow { Check = chk, Action = cbAct, LabelBox = tbLbl });
                    y += 36;
                }
            }
            _btnWizAddQuick.Enabled = (_wizQuickActions.Count < 10);
            _wizQuickPanel.ResumeLayout(true);
            _wizQuickPanel.PerformLayout();
            _wizQuickPanel.Invalidate(true);
        }

        private void SwitchStep(int target)
        {
            _step = target;
            _panelStep0.Visible = (_step == 0);
            _panelStep1.Visible = (_step == 1);
            _panelStep2.Visible = (_step == 2);
            _panelStep3.Visible = (_step == 3);
            _btnPrev.Visible = (_step > 0);

            if (_step == 0)
            {
                _lblHeader.Text = "第 1 步 / 共 4 步：米家账号扫码登录";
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
                _lblHeader.Text = "第 2 步 / 共 4 步：选择绑定设备与栏位上下行数据";
                _btnNext.Text = "下一步";
                _btnNext.Enabled = true;
                LoadStep1Devices();
            }
            else if (_step == 2)
            {
                _qrPollTimer.Stop();
                _lblHeader.Text = "第 3 步 / 共 4 步：选择任务栏显示位置";
                _btnNext.Text = "下一步";
                _btnNext.Enabled = true;

                bool vert = _owner.IsVerticalTaskbar;
                int maxOff = vert
                    ? Math.Max(0, _owner.TbHeight - _owner.CalcHeight())
                    : Math.Max(0, _owner.TbWidth - _owner.CalcWidth());
                int curOff = vert ? _owner.Config.offset_y : _owner.Config.offset_x;
                _tbPos.Minimum = 0;
                _tbPos.Maximum = maxOff;
                _tbPos.Value = Math.Max(0, Math.Min(maxOff, curOff));
                _lblPosVal.Text = (vert ? "Y = " : "X = ") + _tbPos.Value + " px";
            }
            else
            {
                _qrPollTimer.Stop();
                _lblHeader.Text = "第 4 步 / 共 4 步：自定义右键菜单快捷操作（可选）";
                _btnNext.Text = "完成并启动";
                _btnNext.Enabled = true;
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
            if (_owner.IsVerticalTaskbar)
            {
                int h = _owner.CalcHeight();
                int maxOff = Math.Max(0, _owner.TbHeight - h);
                int targetY;
                if (preset == "left")
                    targetY = (int)Math.Round(12.0 * _owner.ScaleFactor);
                else if (preset == "center_left")
                    targetY = Math.Max(0, (int)Math.Round((_owner.TbHeight - h) * 0.48));
                else
                    targetY = Math.Max(0, _owner.TbHeight - h - (int)Math.Round(120.0 * _owner.ScaleFactor));

                targetY = Math.Max(0, Math.Min(maxOff, targetY));
                _tbPos.Value = targetY;
                _lblPosVal.Text = "Y = " + targetY + " px";
                _owner.ApplyOffsetPreview(targetY, preset);
                return;
            }

            int w = _owner.CalcWidth();
            int maxOffX = Math.Max(0, _owner.TbWidth - w);
            int targetX;
            if (preset == "left")
                targetX = (int)Math.Round(12.0 * _owner.ScaleFactor);
            else if (preset == "center_left")
                targetX = Math.Max(0, (int)Math.Round(_owner.TbWidth * 0.22));
            else
                targetX = Math.Max(0, _owner.TbWidth - w - (int)Math.Round(340.0 * _owner.ScaleFactor));

            targetX = Math.Max(0, Math.Min(maxOffX, targetX));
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
                SyncWizLayoutsFromUi();
                var plugSel = _cbPlug.SelectedItem as MijiaDeviceItem;
                var airSel = _cbAir.SelectedItem as MijiaDeviceItem;
                _owner.Config.plug_did = plugSel != null ? plugSel.did : "";
                _owner.Config.air_did = airSel != null ? airSel.did : "";
                _owner.Config.slot_layouts = new List<SlotLayout>();
                foreach (var sl in _wizLayouts) _owner.Config.slot_layouts.Add(sl.Clone());
                _owner.SaveConfigAndReloadBackend(true);
                SwitchStep(2);
            }
            else if (_step == 2)
            {
                _owner.SaveConfigAndReloadBackend(false);
                SwitchStep(3);
            }
            else
            {
                SyncWizQuickActionsFromUi();
                _owner.Config.quick_actions = new List<QuickActionItem>();
                foreach (var qa in _wizQuickActions) _owner.Config.quick_actions.Add(qa.Clone());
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

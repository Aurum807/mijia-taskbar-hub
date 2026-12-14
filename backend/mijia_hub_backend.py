import ctypes
import ctypes.wintypes as wt
import gc
import json
import logging
from logging.handlers import RotatingFileHandler
import os
import sys
import threading
import time
from datetime import datetime
from pathlib import Path

if sys.stdout is None:
    sys.stdout = open(os.devnull, "w", encoding="utf-8")
if sys.stderr is None:
    sys.stderr = open(os.devnull, "w", encoding="utf-8")

from mijiaAPI import mijiaAPI, mijiaDevice
from qrcode import QRCode

# ================= 路径与默认配置 =================
LOCAL_APP_DATA = Path(os.environ.get("LOCALAPPDATA", str(Path.home())))
DATA_DIR = LOCAL_APP_DATA / "MijiaTaskbarHub"
DATA_DIR.mkdir(parents=True, exist_ok=True)

LOG_PATH = DATA_DIR / "mijia_hub.log"
CONFIG_PATH = DATA_DIR / "config.json"
STATE_PATH = DATA_DIR / "state.json"
DEVICES_PATH = DATA_DIR / "devices.json"
CMD_PATH = DATA_DIR / "cmd.json"
QR_PATH = DATA_DIR / "qr_login.png"

PLUG_INTERVAL_SECONDS = 3
AIR_INTERVAL_SECONDS = 6
DAILY_STATS_INTERVAL_SECONDS = 900
GAME_POLL_SECONDS = 3
GAME_CLOSE_DEBOUNCE_SECONDS = 6

DEFAULT_CONFIG = {
    "setup_completed": False,
    "offset_x": 12,
    "position_preset": "left",
    "plug_did": "",
    "air_did": "",
    "slots": ["plug_power_gpu", "today_kwh", "air_purifier"],
    "game_link_enabled": True,
    "game_active_fan_level": 6,
    "linked_games": [],
}

IGNORED_DIR_EXES = {
    "uninstall.exe",
    "unins000.exe",
    "unitycrashhandler64.exe",
    "unitycrashhandler32.exe",
    "7za.exe",
    "7zg.exe",
    "qtwebengineprocess.exe",
    "crashreport.exe",
}

logging.basicConfig(
    level=logging.INFO,
    format="%(asctime)s [%(levelname)s] %(message)s",
    handlers=[
        RotatingFileHandler(LOG_PATH, maxBytes=512 * 1024, backupCount=1, encoding="utf-8")
    ],
)
log = logging.getLogger("mijia-backend")

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
TH32CS_SNAPPROCESS = 0x00000002
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
ERROR_ALREADY_EXISTS = 183

kernel32.GetCurrentProcess.argtypes = []
kernel32.GetCurrentProcess.restype = wt.HANDLE
kernel32.SetProcessWorkingSetSize.argtypes = [wt.HANDLE, ctypes.c_size_t, ctypes.c_size_t]
kernel32.SetProcessWorkingSetSize.restype = wt.BOOL


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wt.DWORD),
        ("cntUsage", wt.DWORD),
        ("th32ProcessID", wt.DWORD),
        ("th32DefaultHeapID", ctypes.POINTER(ctypes.c_ulong)),
        ("th32ModuleID", wt.DWORD),
        ("cntThreads", wt.DWORD),
        ("th32ParentProcessID", wt.DWORD),
        ("pcPriClassBase", ctypes.c_long),
        ("dwFlags", wt.DWORD),
        ("szExeFile", wt.WCHAR * 260),
    ]


def trim_memory():
    gc.collect()
    try:
        kernel32.SetProcessWorkingSetSize(kernel32.GetCurrentProcess(), ctypes.c_size_t(-1), ctypes.c_size_t(-1))
    except Exception:
        pass


def acquire_single_instance_mutex():
    mutex = kernel32.CreateMutexW(None, False, "Local\\MijiaTaskbarHubBackendV2Mutex")
    if ctypes.get_last_error() == ERROR_ALREADY_EXISTS:
        log.warning("已有另一个米家数据后台实例在运行，本次启动自动退出。")
        sys.exit(0)
    return mutex


def get_process_path(pid: int) -> str:
    h_proc = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not h_proc:
        return ""
    try:
        buf_size = wt.DWORD(1024)
        buf = ctypes.create_unicode_buffer(1024)
        if kernel32.QueryFullProcessImageNameW(h_proc, 0, buf, ctypes.byref(buf_size)):
            return buf.value
        return ""
    finally:
        kernel32.CloseHandle(h_proc)


def detect_linked_games(rules: list[dict]) -> list[str]:
    """根据用户配置的 linked_games 规则列表检测当前运行中的游戏/启动器名称。"""
    active_rules = [r for r in rules if r.get("enabled", True) and str(r.get("path", "")).strip()]
    if not active_rules:
        return []

    parsed_rules = []
    for r in active_rules:
        raw_path = str(r.get("path", "")).strip().strip('"')
        norm = os.path.normpath(raw_path).lower()
        name = str(r.get("name", "")).strip() or os.path.basename(norm)
        is_exe = norm.endswith(".exe")
        has_sep = ("\\" in norm) or ("/" in norm)
        base_exe = os.path.basename(norm) if is_exe else ""
        parsed_rules.append((name, norm, is_exe, has_sep, base_exe))

    matched_names: list[str] = []
    snap = kernel32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if snap == wt.HANDLE(-1).value:
        return matched_names

    try:
        entry = PROCESSENTRY32W()
        entry.dwSize = ctypes.sizeof(PROCESSENTRY32W)
        if not kernel32.Process32FirstW(snap, ctypes.byref(entry)):
            return matched_names

        while True:
            exe_name = entry.szExeFile.lower()
            pid = entry.th32ProcessID
            proc_path_cache: str | None = None

            for name, norm, is_exe, has_sep, base_exe in parsed_rules:
                if name in matched_names:
                    continue
                if is_exe:
                    if exe_name != base_exe:
                        continue
                    if not has_sep:
                        matched_names.append(name)
                        continue
                    if proc_path_cache is None:
                        proc_path_cache = os.path.normpath(get_process_path(pid)).lower() if pid else ""
                    if proc_path_cache == norm:
                        matched_names.append(name)
                    elif (not proc_path_cache) and base_exe not in ("launcher.exe", "games.exe", "game.exe"):
                        # 提权进程无法读取完整路径时，若进程名具唯一性仍可兜底匹配
                        matched_names.append(name)
                else:
                    # 目录模式：匹配该目录下的非辅助程序
                    if exe_name in IGNORED_DIR_EXES:
                        continue
                    if proc_path_cache is None:
                        proc_path_cache = os.path.normpath(get_process_path(pid)).lower() if pid else ""
                    if proc_path_cache and (proc_path_cache.startswith(norm + "\\") or proc_path_cache == norm):
                        matched_names.append(name)

            if not kernel32.Process32NextW(snap, ctypes.byref(entry)):
                break
    finally:
        kernel32.CloseHandle(snap)

    return matched_names


class NvmlGpuMonitor:
    def __init__(self):
        self.nvml = None
        self.handle = ctypes.c_void_p()
        self.ready = False

    def _init(self) -> bool:
        try:
            if self.nvml is None:
                self.nvml = ctypes.CDLL("nvml.dll")
                self.nvml.nvmlInit_v2.restype = ctypes.c_int
                self.nvml.nvmlShutdown.restype = ctypes.c_int
                self.nvml.nvmlDeviceGetHandleByIndex_v2.argtypes = [ctypes.c_uint, ctypes.POINTER(ctypes.c_void_p)]
                self.nvml.nvmlDeviceGetHandleByIndex_v2.restype = ctypes.c_int
                self.nvml.nvmlDeviceGetTemperature.argtypes = [ctypes.c_void_p, ctypes.c_uint, ctypes.POINTER(ctypes.c_uint)]
                self.nvml.nvmlDeviceGetTemperature.restype = ctypes.c_int
            if self.nvml.nvmlInit_v2() != 0:
                return False
            if self.nvml.nvmlDeviceGetHandleByIndex_v2(0, ctypes.byref(self.handle)) != 0:
                return False
            self.ready = True
            return True
        except Exception:
            self.ready = False
            return False

    def get_temperature(self) -> int | None:
        if not self.ready and not self._init():
            return None
        try:
            temp = ctypes.c_uint()
            if self.nvml.nvmlDeviceGetTemperature(self.handle, 0, ctypes.byref(temp)) == 0:
                return int(temp.value)
            self.ready = False
            return None
        except Exception:
            self.ready = False
            return None

    def shutdown(self):
        if self.ready and self.nvml is not None:
            try:
                self.nvml.nvmlShutdown()
            except Exception:
                pass
            self.ready = False


class MijiaBackendService:
    def __init__(self):
        self.stop_event = threading.Event()
        self.wake_event = threading.Event()
        self.api_lock = threading.Lock()
        self.login_lock = threading.Lock()

        self.config: dict = dict(DEFAULT_CONFIG)
        self._load_config()

        # 登录与扫码向导状态
        self.logged_in = False
        self.login_status = "idle"   # idle | waiting | success | error
        self.login_message = ""
        self.login_thread: threading.Thread | None = None

        # 实时状态数据
        self.power: float | None = None
        self.plug_on: bool | None = None
        self.low_power_glitch_count = 0
        self.today_kwh: float | None = None
        self.gpu_temp: int | None = None

        self.air_on: bool | None = None
        self.air_mode: int | None = None
        self.air_fan: int | None = None
        self.air_pm25: float | None = None
        self.air_temp: float | None = None
        self.air_humidity: int | None = None
        self.air_filter: int | None = None

        # 游戏联动状态与“打开前档位”快照
        self.active_games: list[str] = []
        self.saved_air_state: dict | None = None
        self.last_update = "--:--:--"

        self.last_air_ts = 0.0
        self.last_stats_ts = 0.0

        self.api: mijiaAPI | None = None
        self.bound_plug_did = ""
        self.bound_air_did = ""
        self.plug_req: list[dict] = []
        self.air_req: list[dict] = []
        self.prop_key_map: dict[tuple[str, int, int], str] = {}
        self.air_set_map: dict[str, dict] = {}
        self.plug_stat_key = "11.1"
        self.gpu_monitor = NvmlGpuMonitor()

    def _load_config(self):
        cfg = dict(DEFAULT_CONFIG)
        if CONFIG_PATH.exists():
            try:
                raw = json.loads(CONFIG_PATH.read_text(encoding="utf-8-sig"))
                if isinstance(raw, dict):
                    cfg.update(raw)
            except Exception as e:
                log.warning("读取 config.json 失败: %s", e)
        slots = cfg.get("slots")
        if not isinstance(slots, list) or len(slots) != 3:
            cfg["slots"] = list(DEFAULT_CONFIG["slots"])
        if not isinstance(cfg.get("linked_games"), list):
            cfg["linked_games"] = []
        self.config = cfg

    def _write_state(self):
        payload = {
            "logged_in": self.logged_in,
            "login_status": self.login_status,
            "login_message": self.login_message,
            "qr_path": str(QR_PATH) if QR_PATH.exists() else "",
            "power": None if self.power is None else round(self.power, 1),
            "gpu_temp": self.gpu_temp,
            "today_kwh": None if self.today_kwh is None else round(self.today_kwh, 2),
            "air_on": self.air_on,
            "air_mode": self.air_mode,
            "air_fan": self.air_fan,
            "air_pm25": None if self.air_pm25 is None else int(round(self.air_pm25)),
            "air_temp": None if self.air_temp is None else round(self.air_temp, 1),
            "air_humidity": self.air_humidity,
            "air_filter": self.air_filter,
            "active_games": self.active_games,
            "game_link_enabled": bool(self.config.get("game_link_enabled", True)),
            "last_update": self.last_update,
            "ts": time.time(),
        }
        tmp = STATE_PATH.with_suffix(".tmp")
        try:
            tmp.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
            os.replace(tmp, STATE_PATH)
        except Exception:
            pass

    def _check_login_and_devices(self):
        with self.api_lock:
            try:
                if self.api is None:
                    self.api = mijiaAPI()
                self.logged_in = bool(self.api.available)
                if self.logged_in:
                    self.login_status = "success"
                    self.login_message = "已登录米家账号"
                    self._refresh_devices_locked()
            except Exception as e:
                log.warning("检查登录状态异常: %s", e)
                self.logged_in = False
        self._write_state()

    def _refresh_devices_locked(self):
        if self.api is None or not self.api.available:
            return
        try:
            devs = self.api.get_devices_list()
            simplified = []
            for d in devs:
                simplified.append({
                    "did": str(d.get("did", "")),
                    "name": str(d.get("name", "未知设备")),
                    "model": str(d.get("model", "")),
                    "isOnline": bool(d.get("isOnline", False)),
                })
            tmp = DEVICES_PATH.with_suffix(".tmp")
            tmp.write_text(json.dumps(simplified, ensure_ascii=False, indent=2), encoding="utf-8")
            os.replace(tmp, DEVICES_PATH)
            log.info("已同步米家设备列表: %d 台设备", len(simplified))
        except Exception as e:
            log.warning("刷新设备列表失败: %s", e)

    def _start_qr_login(self):
        with self.login_lock:
            if self.login_thread and self.login_thread.is_alive():
                return

            def worker():
                try:
                    self.login_status = "waiting"
                    self.login_message = "正在生成米家登录二维码..."
                    self._write_state()

                    api = mijiaAPI()
                    login_data = api._get_qr_login_data()
                    if login_data.get("refreshed"):
                        with self.api_lock:
                            self.api = api
                            self.logged_in = True
                            self._refresh_devices_locked()
                        self.login_status = "success"
                        self.login_message = "米家账号已自动登录"
                        self._write_state()
                        self.wake_event.set()
                        return

                    qr = QRCode(border=2, box_size=8)
                    qr.add_data(login_data["loginUrl"])
                    qr.make(fit=True)
                    img = qr.make_image(fill_color="black", back_color="white")
                    img.save(QR_PATH)

                    self.login_status = "waiting"
                    self.login_message = "请打开手机「米家 App」扫码确认登录"
                    self._write_state()

                    api._complete_qr_login(login_data)
                    with self.api_lock:
                        self.api = api
                        self.logged_in = True
                        self._refresh_devices_locked()
                    self.login_status = "success"
                    self.login_message = "登录成功！"
                    self._write_state()
                    self.wake_event.set()
                except Exception as e:
                    log.warning("米家扫码登录失败或超时: %s", e)
                    self.login_status = "error"
                    self.login_message = f"扫码登录超时或失败: {e}"
                    self._write_state()

            self.login_thread = threading.Thread(target=worker, daemon=True)
            self.login_thread.start()

    def _ensure_api_locked(self):
        if self.api is None:
            self.api = mijiaAPI()
        if not self.api.available:
            self.logged_in = False
            return False
        self.logged_in = True

        plug_did = str(self.config.get("plug_did", "")).strip()
        air_did = str(self.config.get("air_did", "")).strip()

        need_rebuild = (plug_did != self.bound_plug_did) or (air_did != self.bound_air_did)
        if not need_rebuild and (self.plug_req or not plug_did) and (self.air_req or not air_did):
            return True

        self.plug_req = []
        self.air_req = []
        self.prop_key_map = {}
        self.air_set_map = {}

        if plug_did:
            try:
                plug_dev = mijiaDevice(self.api, did=plug_did, sleep_time=0.05)
                plug_candidates = [
                    ("plug_power", ["electric-power", "power"]),
                    ("plug_on", ["on-2", "on"]),
                ]
                for key_name, prop_names in plug_candidates:
                    for pn in prop_names:
                        if pn in plug_dev.prop_list:
                            m = {"did": plug_did, **plug_dev.prop_list[pn].method}
                            self.plug_req.append(m)
                            self.prop_key_map[(plug_did, int(m["siid"]), int(m["piid"]))] = key_name
                            break
                if "power-consumption" in plug_dev.prop_list:
                    pc = plug_dev.prop_list["power-consumption"].method
                    self.plug_stat_key = f"{pc['siid']}.{pc['piid']}"
                del plug_dev
            except Exception as e:
                log.warning("加载插座设备规格失败 (DID=%s): %s", plug_did, e)

        if air_did:
            try:
                air_dev = mijiaDevice(self.api, did=air_did, sleep_time=0.05)
                air_candidates = [
                    ("air_on", ["on-2", "on"]),
                    ("air_mode", ["mode"]),
                    ("air_fan", ["favorite-fan-level", "fan-level"]),
                    ("air_pm25", ["pm2.5-density"]),
                    ("air_temp", ["temperature"]),
                    ("air_humidity", ["relative-humidity"]),
                    ("air_filter", ["filter-life-level"]),
                ]
                for key_name, prop_names in air_candidates:
                    for pn in prop_names:
                        if pn in air_dev.prop_list:
                            m = {"did": air_did, **air_dev.prop_list[pn].method}
                            self.air_req.append(m)
                            self.prop_key_map[(air_did, int(m["siid"]), int(m["piid"]))] = key_name
                            if key_name in ("air_on", "air_mode", "air_fan"):
                                self.air_set_map[key_name] = m
                            break
                del air_dev
            except Exception as e:
                log.warning("加载净化器设备规格失败 (DID=%s): %s", air_did, e)

        self.bound_plug_did = plug_did
        self.bound_air_did = air_did
        trim_memory()
        return True

    def _apply_prop_results(self, res_list) -> tuple[bool, bool]:
        if not isinstance(res_list, list):
            return False, False
        changed = False
        got_valid = False
        for item in res_list:
            if not isinstance(item, dict) or item.get("code", -1) != 0:
                continue
            val = item.get("value")
            if val is None:
                continue
            did = str(item.get("did", ""))
            try:
                siid = int(item.get("siid"))
                piid = int(item.get("piid"))
            except (TypeError, ValueError):
                continue
            key = self.prop_key_map.get((did, siid, piid))
            if not key:
                continue
            got_valid = True

            if key == "plug_power":
                if isinstance(val, bool) or not isinstance(val, (int, float)):
                    continue
                fval = float(val)
                if fval < 0 or fval > 10000:
                    continue
                if self.plug_on is not False and self.power is not None and self.power >= 15.0 and fval <= 1.0:
                    self.low_power_glitch_count += 1
                    if self.low_power_glitch_count < 2:
                        continue
                else:
                    self.low_power_glitch_count = 0
                if self.power is None or abs(fval - self.power) >= 0.5:
                    self.power = fval
                    changed = True
            elif key == "plug_on":
                if isinstance(val, bool):
                    self.plug_on = val
            elif key == "air_on":
                bval = bool(val)
                if bval != self.air_on:
                    self.air_on = bval
                    changed = True
            elif key == "air_mode":
                if not isinstance(val, bool):
                    ival = int(val)
                    if ival != self.air_mode:
                        self.air_mode = ival
                        changed = True
            elif key == "air_fan":
                if not isinstance(val, bool):
                    ival = int(val)
                    if 0 <= ival <= 16 and ival != self.air_fan:
                        self.air_fan = ival
                        changed = True
            elif key == "air_pm25":
                if not isinstance(val, bool) and isinstance(val, (int, float)):
                    fval = float(val)
                    if 0 <= fval <= 1000 and (self.air_pm25 is None or abs(fval - self.air_pm25) >= 0.5):
                        self.air_pm25 = fval
                        changed = True
            elif key == "air_temp":
                if not isinstance(val, bool) and isinstance(val, (int, float)):
                    fval = round(float(val), 1)
                    if -40 <= fval <= 100 and fval != self.air_temp:
                        self.air_temp = fval
                        changed = True
            elif key == "air_humidity":
                if not isinstance(val, bool):
                    ival = int(round(float(val)))
                    if 0 <= ival <= 100 and ival != self.air_humidity:
                        self.air_humidity = ival
                        changed = True
            elif key == "air_filter":
                if not isinstance(val, bool):
                    ival = int(round(float(val)))
                    if 0 <= ival <= 100 and ival != self.air_filter:
                        self.air_filter = ival
                        changed = True
        return changed, got_valid

    def _fetch_today_kwh_locked(self) -> bool:
        plug_did = str(self.config.get("plug_did", "")).strip()
        if not plug_did:
            return False
        try:
            now = int(time.time())
            today_dt = datetime.now().replace(hour=0, minute=0, second=0, microsecond=0)
            today_start = int(today_dt.timestamp())
            stats = self.api.get_statistics({
                "did": plug_did,
                "key": self.plug_stat_key,
                "data_type": "stat_day_v3",
                "limit": 3,
                "time_start": today_start - 86400,
                "time_end": now,
            })
            if isinstance(stats, list):
                matched = None
                for item in stats:
                    if int(item.get("time", 0)) >= today_start:
                        matched = item
                        break
                self.last_stats_ts = time.monotonic()
                if matched is not None:
                    vals = json.loads(matched["value"])
                    new_kwh = float(vals[0]) / 100.0
                    if self.today_kwh is None or abs(new_kwh - self.today_kwh) >= 0.005:
                        self.today_kwh = new_kwh
                        return True
                elif self.today_kwh is None:
                    self.today_kwh = 0.0
                    return True
        except Exception as e:
            log.warning("读取今日电量统计失败（保留上次数据）: %s", e)
        return False

    def _fetch_cycle(self) -> bool:
        updated = False
        slots = set(self.config.get("slots", []))

        # 1. GPU 温度（仅当栏位需要时读取）
        if slots.intersection({"plug_power_gpu", "gpu_temp"}):
            new_gpu = self.gpu_monitor.get_temperature()
            if new_gpu is not None and new_gpu != self.gpu_temp:
                self.gpu_temp = new_gpu
                updated = True

        need_plug = bool(slots.intersection({"plug_power_gpu", "plug_power"}))
        need_air_slot = bool(slots.intersection({"air_purifier", "air_env", "air_filter"}))
        need_stats_slot = "today_kwh" in slots

        now_mono = time.monotonic()
        need_air = need_air_slot and ((self.air_mode is None) or (now_mono - self.last_air_ts >= AIR_INTERVAL_SECONDS))
        need_stats = need_stats_slot and ((self.today_kwh is None) or (now_mono - self.last_stats_ts >= DAILY_STATS_INTERVAL_SECONDS))

        if not (need_plug or need_air or need_stats):
            return updated

        with self.api_lock:
            try:
                if not self._ensure_api_locked():
                    return updated
            except Exception as e:
                log.warning("初始化米家客户端失败（保留上次数据）: %s", e)
                self.api = None
                return updated

            if need_plug and self.plug_req:
                try:
                    plug_res = self.api.get_devices_prop([dict(m) for m in self.plug_req])
                    c, ok = self._apply_prop_results(plug_res)
                    if c:
                        updated = True
                    if ok:
                        self.last_update = datetime.now().strftime("%H:%M:%S")
                except Exception as e:
                    log.warning("拉取插座功率失败（保留上次数据）: %s", e)
                    self.api = None
                    return updated

            if need_air and self.air_req and self.api is not None:
                try:
                    air_res = self.api.get_devices_prop([dict(m) for m in self.air_req])
                    c, ok = self._apply_prop_results(air_res)
                    if c:
                        updated = True
                    if ok:
                        self.last_air_ts = now_mono
                        self.last_update = datetime.now().strftime("%H:%M:%S")
                except Exception as e:
                    log.warning("拉取空气净化器状态失败（保留上次数据）: %s", e)

            if need_stats and self.api is not None:
                if self._fetch_today_kwh_locked():
                    updated = True

        return updated

    def _snapshot_air_state_locked(self) -> dict | None:
        if not self.air_req or self.api is None:
            return None
        try:
            res = self.api.get_devices_prop([dict(m) for m in self.air_req])
            self._apply_prop_results(res)
        except Exception as e:
            log.warning("联动前读取净化器当前档位失败，使用缓存值: %s", e)
        return {
            "on": self.air_on,
            "mode": self.air_mode,
            "fan": self.air_fan,
        }

    def set_airpurifier(self, mode: int | None = None, fan_level: int | None = None, power_on: bool | None = None):
        with self.api_lock:
            if not self._ensure_api_locked() or not self.air_set_map:
                return
            props_to_set = []
            if power_on is False:
                if "air_on" in self.air_set_map:
                    props_to_set.append({**self.air_set_map["air_on"], "value": False})
            else:
                if power_on is True and self.air_on is not True and "air_on" in self.air_set_map:
                    props_to_set.append({**self.air_set_map["air_on"], "value": True})
                if mode is not None and "air_mode" in self.air_set_map:
                    props_to_set.append({**self.air_set_map["air_mode"], "value": int(mode)})
                if fan_level is not None and "air_fan" in self.air_set_map:
                    props_to_set.append({**self.air_set_map["air_fan"], "value": int(fan_level)})

            if not props_to_set:
                return
            self.api.set_devices_prop(props_to_set)
            if power_on is not None:
                self.air_on = power_on
            if mode is not None:
                self.air_mode = int(mode)
            if fan_level is not None:
                self.air_fan = int(fan_level)
            self.last_air_ts = time.monotonic()
            log.info("空气净化器已设置: on=%s, mode=%s, fan=%s", power_on, mode, fan_level)
        self._write_state()

    def _restore_saved_air_state(self):
        snap = self.saved_air_state
        self.saved_air_state = None
        if not snap:
            log.info("无打开前档位快照，保持当前状态")
            return
        prev_on = snap.get("on")
        prev_mode = snap.get("mode")
        prev_fan = snap.get("fan")
        log.info("游戏已全部关闭，恢复打开前档位: on=%s, mode=%s, fan=%s", prev_on, prev_mode, prev_fan)
        if prev_on is False:
            self.set_airpurifier(power_on=False)
        else:
            fan_to_set = prev_fan if prev_mode == 2 else None
            self.set_airpurifier(mode=prev_mode, fan_level=fan_to_set, power_on=True)

    def _cmd_watcher_loop(self):
        while not self.stop_event.is_set():
            if CMD_PATH.exists():
                try:
                    raw = CMD_PATH.read_text(encoding="utf-8-sig")
                    CMD_PATH.unlink(missing_ok=True)
                    cmd = json.loads(raw)
                    action = cmd.get("action")
                    if action == "refresh":
                        self.last_air_ts = 0.0
                        self.last_stats_ts = 0.0
                        self.wake_event.set()
                    elif action == "reload_config":
                        self._load_config()
                        self.last_air_ts = 0.0
                        self.last_stats_ts = 0.0
                        self.wake_event.set()
                        self._write_state()
                    elif action == "start_qr_login":
                        self._start_qr_login()
                    elif action == "refresh_devices":
                        with self.api_lock:
                            self._refresh_devices_locked()
                        self._write_state()
                    elif action == "set_air":
                        mode = cmd.get("mode")
                        fan = cmd.get("fan")
                        self.set_airpurifier(
                            mode=None if mode is None else int(mode),
                            fan_level=None if fan is None else int(fan),
                            power_on=True,
                        )
                    elif action == "exit":
                        log.info("收到退出指令，米家数据后台正常退出")
                        self.stop_event.set()
                        self.wake_event.set()
                        break
                except Exception as e:
                    log.warning("处理控制指令失败: %s", e)
            self.stop_event.wait(timeout=0.25)

    def _game_watcher_loop(self):
        log.info("自定义游戏联动监控线程已启动（打开 -> 目标档位，关闭 -> 恢复打开前档位）")
        was_active = False
        inactive_since = None

        while not self.stop_event.is_set():
            try:
                rules = self.config.get("linked_games", [])
                matches = detect_linked_games(rules)
                is_running = len(matches) > 0

                if matches != self.active_games:
                    self.active_games = matches
                    self._write_state()

                if self.config.get("game_link_enabled", True) and str(self.config.get("air_did", "")).strip():
                    if is_running:
                        inactive_since = None
                        if not was_active:
                            target_fan = int(self.config.get("game_active_fan_level", 6))
                            with self.api_lock:
                                if self._ensure_api_locked():
                                    self.saved_air_state = self._snapshot_air_state_locked()
                            log.info("检测到联动游戏启动 (%s)，记录打开前状态 %s -> 切至最爱 %d 档",
                                     ", ".join(matches), self.saved_air_state, target_fan)
                            self.set_airpurifier(mode=2, fan_level=target_fan, power_on=True)
                            was_active = True
                    else:
                        if was_active:
                            now = time.monotonic()
                            if inactive_since is None:
                                inactive_since = now
                            elif now - inactive_since >= GAME_CLOSE_DEBOUNCE_SECONDS:
                                self._restore_saved_air_state()
                                was_active = False
                                inactive_since = None
                else:
                    inactive_since = None
            except Exception as e:
                log.error("游戏联动执行异常: %s", e)
            self.stop_event.wait(timeout=GAME_POLL_SECONDS)

    def run(self):
        log.info("米家纯数据后台 v2 启动 (数据目录=%s)", DATA_DIR)
        self._check_login_and_devices()
        threading.Thread(target=self._cmd_watcher_loop, daemon=True).start()
        threading.Thread(target=self._game_watcher_loop, daemon=True).start()

        cycle_count = 0
        while not self.stop_event.is_set():
            if self._fetch_cycle() or cycle_count == 0:
                self._write_state()
            cycle_count += 1
            if cycle_count == 2 or cycle_count % 60 == 0:
                trim_memory()
            self.wake_event.wait(timeout=PLUG_INTERVAL_SECONDS)
            self.wake_event.clear()

        self.gpu_monitor.shutdown()


def main():
    _mutex = acquire_single_instance_mutex()
    MijiaBackendService().run()


if __name__ == "__main__":
    main()

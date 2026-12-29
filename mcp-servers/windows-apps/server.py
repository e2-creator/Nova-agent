import ctypes
import json
import subprocess
import sys

PROTECTED = {"explorer", "dwm", "csrss", "winlogon", "system", "idle"}

TOOLS = [
    {"name": "launch_app", "description": "Launch a Windows application by name or executable.", "inputSchema": {"type": "object", "properties": {"name": {"type": "string"}}, "required": ["name"]}},
    {"name": "list_open_windows", "description": "List visible Windows window titles.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "focus_window", "description": "Bring a window matching title substring to the foreground.", "inputSchema": {"type": "object", "properties": {"title": {"type": "string"}}, "required": ["title"]}},
    {"name": "snap_window", "description": "Maximize, minimize, or restore a window matching title.", "inputSchema": {"type": "object", "properties": {"title": {"type": "string"}, "position": {"type": "string"}}, "required": ["title", "position"]}},
    {"name": "close_app_safely", "description": "Safely close a non-shell application window via WM_CLOSE.", "inputSchema": {"type": "object", "properties": {"name": {"type": "string"}}, "required": ["name"]}},
]


def _enum_windows():
    if sys.platform != "win32":
        return []
    res = []
    u32 = ctypes.windll.user32
    WNDENUMPROC = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)

    def cb(hwnd, _):
        if u32.IsWindowVisible(hwnd):
            n = u32.GetWindowTextLengthW(hwnd)
            if n > 0:
                buf = ctypes.create_unicode_buffer(n + 1)
                u32.GetWindowTextW(hwnd, buf, n + 1)
                t = buf.value.strip()
                if t:
                    res.append((hwnd, t))
        return True

    u32.EnumWindows(WNDENUMPROC(cb), 0)
    return res


def handle_tool(name: str, args: dict) -> tuple[bool, str]:
    if name == "launch_app":
        app = str(args.get("name", "")).strip()
        if not app:
            return False, "Missing app name."
        if sys.platform == "win32":
            subprocess.Popen(["cmd", "/c", "start", "", app], shell=False)
        return True, f"Launched '{app}'."
    if name == "list_open_windows":
        wins = [t for _, t in _enum_windows()]
        return True, "\n".join(wins) if wins else "No visible windows."
    if name == "focus_window":
        q = str(args.get("title", "")).lower()
        for hwnd, t in _enum_windows():
            if q in t.lower():
                ctypes.windll.user32.ShowWindow(hwnd, 9)
                ctypes.windll.user32.SetForegroundWindow(hwnd)
                return True, f"Focused '{t}'."
        return False, f"Window matching '{q}' not found."
    if name == "snap_window":
        q = str(args.get("title", "")).lower()
        pos = str(args.get("position", "maximize")).lower()
        cmd = 3 if "max" in pos else 6 if "min" in pos else 9
        for hwnd, t in _enum_windows():
            if q in t.lower():
                ctypes.windll.user32.ShowWindow(hwnd, cmd)
                return True, f"Updated '{t}' ({pos})."
        return False, f"Window matching '{q}' not found."
    if name == "close_app_safely":
        q = str(args.get("name", "")).strip().lower()
        if q in PROTECTED:
            return False, f"Refusing to close protected shell process '{q}'."
        closed = 0
        for hwnd, t in _enum_windows():
            if q in t.lower():
                ctypes.windll.user32.PostMessageW(hwnd, 0x0010, 0, 0)
                closed += 1
        return (closed > 0), (f"Sent WM_CLOSE to {closed} window(s)." if closed else f"No window matching '{q}' found.")
    return False, f"Unknown tool: {name}"


def main() -> None:
    for raw in sys.stdin:
        raw = raw.strip()
        if not raw:
            continue
        req = json.loads(raw)
        method = req.get("method")
        req_id = req.get("id")
        if method == "initialize":
            resp = {"jsonrpc": "2.0", "id": req_id, "result": {"protocolVersion": "2024-11-05", "capabilities": {"tools": {}}, "serverInfo": {"name": "windows-apps", "version": "1.0.0"}}}
        elif method == "notifications/initialized":
            continue
        elif method == "tools/list":
            resp = {"jsonrpc": "2.0", "id": req_id, "result": {"tools": TOOLS}}
        elif method == "tools/call":
            params = req.get("params") or {}
            try:
                ok, text = handle_tool(params.get("name", ""), params.get("arguments") or {})
            except Exception as ex:
                ok, text = False, str(ex)
            resp = {"jsonrpc": "2.0", "id": req_id, "result": {"content": [{"type": "text", "text": text}], "isError": not ok}}
        else:
            resp = {"jsonrpc": "2.0", "id": req_id, "error": {"code": -32601, "message": f"Method not found: {method}"}}
        sys.stdout.write(json.dumps(resp) + "\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()

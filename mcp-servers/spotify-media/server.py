import ctypes
import json
import os
import sys
import urllib.parse

VK_MEDIA_NEXT_TRACK = 0xB0
VK_MEDIA_PREV_TRACK = 0xB1
VK_MEDIA_PLAY_PAUSE = 0xB3
KEYEVENTF_KEYUP = 0x0002

TOOLS = [
    {
        "name": "play_pause",
        "description": "Toggle play/pause for Spotify and Windows media playback.",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "next_track",
        "description": "Skip to the next media track.",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "previous_track",
        "description": "Go back to the previous media track.",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "search_and_open",
        "description": "Open Spotify search for a song, artist, or playlist URI.",
        "inputSchema": {
            "type": "object",
            "properties": {"query": {"type": "string", "description": "Song, artist, or playlist to search in Spotify."}},
            "required": ["query"],
        },
    },
    {
        "name": "get_media_status",
        "description": "Check running Spotify/media window titles to see what is currently open or playing.",
        "inputSchema": {"type": "object", "properties": {}},
    },
]


def _press_vk(vk: int) -> None:
    if sys.platform != "win32":
        raise RuntimeError("Media key control requires Windows.")
    user32 = ctypes.windll.user32
    user32.keybd_event(vk, 0, 0, 0)
    user32.keybd_event(vk, 0, KEYEVENTF_KEYUP, 0)


def _list_window_titles() -> list[str]:
    if sys.platform != "win32":
        return []
    titles: list[str] = []
    user32 = ctypes.windll.user32
    WNDENUMPROC = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)

    def cb(hwnd, _):
        if user32.IsWindowVisible(hwnd):
            length = user32.GetWindowTextLengthW(hwnd)
            if length > 0:
                buf = ctypes.create_unicode_buffer(length + 1)
                user32.GetWindowTextW(hwnd, buf, length + 1)
                t = buf.value.strip()
                if t:
                    titles.append(t)
        return True

    user32.EnumWindows(WNDENUMPROC(cb), 0)
    return titles


def handle_tool(name: str, args: dict) -> tuple[bool, str]:
    if name == "play_pause":
        _press_vk(VK_MEDIA_PLAY_PAUSE)
        return True, "Sent media Play/Pause command."
    if name == "next_track":
        _press_vk(VK_MEDIA_NEXT_TRACK)
        return True, "Skipped to next track."
    if name == "previous_track":
        _press_vk(VK_MEDIA_PREV_TRACK)
        return True, "Returned to previous track."
    if name == "search_and_open":
        query = str(args.get("query", "")).strip()
        if not query:
            return False, "Missing query."
        uri = "spotify:search:" + urllib.parse.quote(query)
        if sys.platform == "win32":
            os.startfile(uri)
        return True, f"Opened Spotify search for '{query}'."
    if name == "get_media_status":
        titles = [t for t in _list_window_titles() if any(k in t.lower() for k in ("spotify", "vlc", "music", "youtube"))]
        if not titles:
            return True, "No active Spotify or media player window detected."
        return True, "Media windows: " + "; ".join(titles)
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
            resp = {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "protocolVersion": "2024-11-05",
                    "capabilities": {"tools": {}},
                    "serverInfo": {"name": "spotify-media", "version": "1.0.0"},
                },
            }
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
            resp = {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {"content": [{"type": "text", "text": text}], "isError": not ok},
            }
        else:
            resp = {"jsonrpc": "2.0", "id": req_id, "error": {"code": -32601, "message": f"Method not found: {method}"}}
        sys.stdout.write(json.dumps(resp) + "\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()

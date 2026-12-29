import base64
import ctypes
import hashlib
import json
import os
import socket
import struct
import subprocess
import sys
import urllib.parse
import urllib.request
import webbrowser

CDP_BASE = "http://127.0.0.1:9222"

PROGID_MAP = {
    "msedgehtm": ("Microsoft Edge", "msedge.exe", True),
    "chromehtml": ("Google Chrome", "chrome.exe", True),
    "bravehtml": ("Brave", "brave.exe", True),
    "operastable": ("Opera", "opera.exe", True),
    "vivaldihtm": ("Vivaldi", "vivaldi.exe", True),
    "firefoxurl": ("Mozilla Firefox", "firefox.exe", False),
}

TOOLS = [
    {"name": "detect_default_browser", "description": "Detect the active Windows default browser from Registry UserChoice.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "list_tabs", "description": "List open browser tabs via CDP.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "new_tab", "description": "Open a new browser tab at a URL.", "inputSchema": {"type": "object", "properties": {"url": {"type": "string"}}, "required": ["url"]}},
    {"name": "switch_tab", "description": "Activate a specific browser tab by tab_id.", "inputSchema": {"type": "object", "properties": {"tab_id": {"type": "string"}}, "required": ["tab_id"]}},
    {"name": "close_tab", "description": "Close a browser tab by tab_id.", "inputSchema": {"type": "object", "properties": {"tab_id": {"type": "string"}}, "required": ["tab_id"]}},
    {"name": "navigate", "description": "Navigate the active tab to a URL.", "inputSchema": {"type": "object", "properties": {"url": {"type": "string"}}, "required": ["url"]}},
    {"name": "go_back", "description": "Navigate back in the active tab.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "go_forward", "description": "Navigate forward in the active tab.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "reload", "description": "Reload the active tab.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "get_page_text", "description": "Extract readable text from the active browser tab.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "get_interactive_elements", "description": "List interactive links, buttons, and inputs on the active page with CSS selectors.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "click_element", "description": "Click a DOM element by CSS selector or visible text.", "inputSchema": {"type": "object", "properties": {"selector_or_text": {"type": "string"}}, "required": ["selector_or_text"]}},
    {"name": "type_into_element", "description": "Type text into an input element by CSS selector.", "inputSchema": {"type": "object", "properties": {"selector": {"type": "string"}, "text": {"type": "string"}, "press_enter": {"type": "boolean"}}, "required": ["selector", "text"]}},
    {"name": "scroll_page", "description": "Scroll the active page up or down by pixels.", "inputSchema": {"type": "object", "properties": {"direction": {"type": "string"}, "pixels": {"type": "integer"}}, "required": ["direction"]}},
    {"name": "evaluate_js", "description": "Evaluate JavaScript in the active tab and return JSON result.", "inputSchema": {"type": "object", "properties": {"script": {"type": "string"}}, "required": ["script"]}},
    {"name": "capture_tab_screenshot", "description": "Capture a PNG screenshot of the active tab via CDP.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "open_url", "description": "Open a URL using the Windows default browser (works even without CDP).", "inputSchema": {"type": "object", "properties": {"url": {"type": "string"}}, "required": ["url"]}},
    {"name": "web_search", "description": "Search the web in the Windows default browser.", "inputSchema": {"type": "object", "properties": {"query": {"type": "string"}}, "required": ["query"]}},
]


def map_progid_to_browser(prog_id: str) -> tuple[str, str, bool]:
    key = prog_id.strip().lower()
    for prefix, info in PROGID_MAP.items():
        if key.startswith(prefix):
            return info
    return (prog_id or "System Default Browser", "", False)


def detect_default_browser_info() -> tuple[str, str, bool]:
    if sys.platform != "win32":
        return ("System Default Browser", "", False)
    try:
        import winreg
        with winreg.OpenKey(
            winreg.HKEY_CURRENT_USER,
            r"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice",
        ) as k:
            prog_id, _ = winreg.QueryValueEx(k, "ProgId")
        return map_progid_to_browser(str(prog_id))
    except Exception:
        return ("System Default Browser", "", False)


def _cdp_get(path: str):
    with urllib.request.urlopen(CDP_BASE + path, timeout=2.5) as resp:
        return json.loads(resp.read().decode("utf-8"))


def _cdp_tabs() -> list[dict]:
    tabs = _cdp_get("/json/list")
    return [t for t in tabs if t.get("type") == "page"]


def _ws_cdp_call(ws_url: str, method: str, params: dict | None = None) -> dict:
    parsed = urllib.parse.urlparse(ws_url)
    host = parsed.hostname or "127.0.0.1"
    port = parsed.port or 9222
    path = parsed.path or "/"
    sock = socket.create_connection((host, port), timeout=5.0)
    try:
        key = base64.b64encode(os.urandom(16)).decode("ascii")
        handshake = (
            f"GET {path} HTTP/1.1\r\n"
            f"Host: {host}:{port}\r\n"
            "Upgrade: websocket\r\n"
            "Connection: Upgrade\r\n"
            f"Sec-WebSocket-Key: {key}\r\n"
            "Sec-WebSocket-Version: 13\r\n\r\n"
        )
        sock.sendall(handshake.encode("ascii"))
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = sock.recv(4096)
            if not chunk:
                raise RuntimeError("WebSocket handshake closed.")
            buf += chunk

        payload = json.dumps({"id": 1, "method": method, "params": params or {}}).encode("utf-8")
        mask = os.urandom(4)
        header = bytearray([0x81])
        length = len(payload)
        if length < 126:
            header.append(0x80 | length)
        elif length < 65536:
            header.append(0x80 | 126)
            header.extend(struct.pack("!H", length))
        else:
            header.append(0x80 | 127)
            header.extend(struct.pack("!Q", length))
        header.extend(mask)
        masked = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
        sock.sendall(bytes(header) + masked)

        def recv_exact(n: int) -> bytes:
            out = bytearray()
            while len(out) < n:
                c = sock.recv(n - len(out))
                if not c:
                    raise RuntimeError("WebSocket closed.")
                out.extend(c)
            return bytes(out)

        while True:
            b1, b2 = recv_exact(2)
            plen = b2 & 0x7F
            if plen == 126:
                plen = struct.unpack("!H", recv_exact(2))[0]
            elif plen == 127:
                plen = struct.unpack("!Q", recv_exact(8))[0]
            if b2 & 0x80:
                rmask = recv_exact(4)
                raw = bytes(b ^ rmask[i % 4] for i, b in enumerate(recv_exact(plen)))
            else:
                raw = recv_exact(plen)
            if (b1 & 0x0F) == 0x8:
                raise RuntimeError("WebSocket closed by browser.")
            msg = json.loads(raw.decode("utf-8"))
            if msg.get("id") == 1:
                if "error" in msg:
                    raise RuntimeError(msg["error"].get("message", "CDP error"))
                return msg.get("result", {})
    finally:
        sock.close()


def _eval_active(expr: str):
    tabs = _cdp_tabs()
    if not tabs:
        raise RuntimeError("No open CDP page tabs found.")
    ws = tabs[0]["webSocketDebuggerUrl"]
    res = _ws_cdp_call(ws, "Runtime.evaluate", {"expression": expr, "returnByValue": True})
    return res.get("result", {}).get("value")


def handle_tool(name: str, args: dict) -> tuple[bool, str]:
    if name == "detect_default_browser":
        bname, exe, cdp = detect_default_browser_info()
        return True, f"Default browser: {bname} (exe={exe or 'unknown'}, cdp_supported={cdp})"

    if name == "open_url":
        url = str(args.get("url", "")).strip()
        if not url:
            return False, "Missing url."
        if sys.platform == "win32":
            os.startfile(url)
        else:
            webbrowser.open(url)
        return True, f"Opened '{url}' in your default browser."

    if name == "web_search":
        q = str(args.get("query", "")).strip()
        if not q:
            return False, "Missing query."
        url = "https://www.google.com/search?q=" + urllib.parse.quote_plus(q)
        if sys.platform == "win32":
            os.startfile(url)
        else:
            webbrowser.open(url)
        return True, f"Opened web search for '{q}' in your default browser."

    try:
        if name == "list_tabs":
            tabs = _cdp_tabs()
            lines = [f"{i+1}. [{t['id']}] {t.get('title','')} — {t.get('url','')}" for i, t in enumerate(tabs)]
            return True, "\n".join(lines) if lines else "No open tabs."
        if name == "new_tab":
            url = str(args.get("url", "about:blank"))
            t = _cdp_get("/json/new?" + urllib.parse.quote(url, safe=":/?&="))
            return True, f"Opened tab {t.get('id')} at {url}."
        if name == "switch_tab":
            tid = str(args.get("tab_id", ""))
            _cdp_get(f"/json/activate/{tid}")
            return True, f"Switched to tab {tid}."
        if name == "close_tab":
            tid = str(args.get("tab_id", ""))
            _cdp_get(f"/json/close/{tid}")
            return True, f"Closed tab {tid}."
        if name == "navigate":
            url = str(args.get("url", ""))
            tabs = _cdp_tabs()
            _ws_cdp_call(tabs[0]["webSocketDebuggerUrl"], "Page.navigate", {"url": url})
            return True, f"Navigated active tab to {url}."
        if name == "go_back":
            _eval_active("window.history.back(); true")
            return True, "Navigated back."
        if name == "go_forward":
            _eval_active("window.history.forward(); true")
            return True, "Navigated forward."
        if name == "reload":
            tabs = _cdp_tabs()
            _ws_cdp_call(tabs[0]["webSocketDebuggerUrl"], "Page.reload", {})
            return True, "Reloaded active tab."
        if name == "get_page_text":
            txt = _eval_active("document.body ? document.body.innerText.slice(0, 6000) : ''")
            return True, str(txt or "")
        if name == "get_interactive_elements":
            js = r"""(() => Array.from(document.querySelectorAll('a,button,input,select,textarea,[role="button"]')).slice(0,40).map((el,i)=>({i,tag:el.tagName,text:(el.innerText||el.value||el.placeholder||el.getAttribute('aria-label')||'').trim().slice(0,60),id:el.id||null})).filter(x=>x.text||x.id))()"""
            val = _eval_active(js)
            return True, json.dumps(val, ensure_ascii=False)
        if name == "click_element":
            target = json.dumps(str(args.get("selector_or_text", "")))
            js = f"""(() => {{ const q={target}; let el = null; try {{ el = document.querySelector(q); }} catch {{}} if(!el) {{ el = Array.from(document.querySelectorAll('a,button,[role="button"],input')).find(e => ((e.innerText||e.getAttribute('aria-label')||e.value||'').toLowerCase().includes(q.toLowerCase()))); }} if(!el) return 'NOT_FOUND'; el.click(); return 'CLICKED'; }})()"""
            res = _eval_active(js)
            return (res == "CLICKED"), ("Clicked element." if res == "CLICKED" else f"Element '{args.get('selector_or_text')}' not found.")
        if name == "type_into_element":
            sel = json.dumps(str(args.get("selector", "")))
            txt = json.dumps(str(args.get("text", "")))
            enter = bool(args.get("press_enter", False))
            js = f"""(() => {{ const el = document.querySelector({sel}); if(!el) return 'NOT_FOUND'; el.focus(); el.value = {txt}; el.dispatchEvent(new Event('input', {{bubbles:true}})); if({str(enter).lower()} && el.form) el.form.submit(); return 'TYPED'; }})()"""
            res = _eval_active(js)
            return (res == "TYPED"), ("Typed into element." if res == "TYPED" else f"Selector '{args.get('selector')}' not found.")
        if name == "scroll_page":
            direction = str(args.get("direction", "down")).lower()
            px = int(args.get("pixels", 500))
            delta = -abs(px) if direction == "up" else abs(px)
            _eval_active(f"window.scrollBy(0, {delta}); true")
            return True, f"Scrolled {direction} by {abs(px)}px."
        if name == "evaluate_js":
            res = _eval_active(str(args.get("script", "")))
            return True, json.dumps(res, ensure_ascii=False)
        if name == "capture_tab_screenshot":
            tabs = _cdp_tabs()
            res = _ws_cdp_call(tabs[0]["webSocketDebuggerUrl"], "Page.captureScreenshot", {"format": "png"})
            out = os.path.join(os.path.expanduser("~"), "Pictures", "Nova", "cdp_tab.png")
            os.makedirs(os.path.dirname(out), exist_ok=True)
            with open(out, "wb") as f:
                f.write(base64.b64decode(res["data"]))
            return True, f"Saved active tab screenshot to {out}."
    except Exception as ex:
        bname, exe, _ = detect_default_browser_info()
        return False, f"CDP unavailable on 127.0.0.1:9222 ({ex}). Start {bname} ({exe or 'browser'}) with --remote-debugging-port=9222 for full DOM/tab control, or use open_url/web_search."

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
                    "serverInfo": {"name": "default-browser", "version": "1.0.0"},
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

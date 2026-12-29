import json
import os
import platform
import shutil
import subprocess
import sys
from pathlib import Path

NOTES_FILE = Path.home() / "Documents" / "Nova" / "quick_notes.json"

TOOLS = [
    {"name": "get_clipboard", "description": "Read current text from the Windows clipboard.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "set_clipboard", "description": "Copy text to the Windows clipboard.", "inputSchema": {"type": "object", "properties": {"text": {"type": "string"}}, "required": ["text"]}},
    {"name": "save_note", "description": "Save a quick note with title and content.", "inputSchema": {"type": "object", "properties": {"title": {"type": "string"}, "content": {"type": "string"}}, "required": ["title", "content"]}},
    {"name": "read_notes", "description": "Read all saved quick notes.", "inputSchema": {"type": "object", "properties": {}}},
    {"name": "get_system_info", "description": "Get OS, CPU, and disk space info.", "inputSchema": {"type": "object", "properties": {}}},
]


def handle_tool(name: str, args: dict) -> tuple[bool, str]:
    if name == "get_clipboard":
        if sys.platform != "win32":
            return False, "Clipboard tool requires Windows."
        out = subprocess.check_output(["powershell", "-NoProfile", "-Command", "Get-Clipboard"], text=True)
        return True, out.strip()
    if name == "set_clipboard":
        if sys.platform != "win32":
            return False, "Clipboard tool requires Windows."
        txt = str(args.get("text", ""))
        subprocess.run(["powershell", "-NoProfile", "-Command", "Set-Clipboard -Value $input"], input=txt, text=True, check=True)
        return True, f"Copied {len(txt)} character(s) to clipboard."
    if name == "save_note":
        NOTES_FILE.parent.mkdir(parents=True, exist_ok=True)
        notes = json.loads(NOTES_FILE.read_text(encoding="utf-8")) if NOTES_FILE.exists() else {}
        title = str(args.get("title", "Note")).strip()
        notes[title] = str(args.get("content", ""))
        NOTES_FILE.write_text(json.dumps(notes, indent=2), encoding="utf-8")
        return True, f"Saved note '{title}'."
    if name == "read_notes":
        if not NOTES_FILE.exists():
            return True, "No saved notes yet."
        return True, NOTES_FILE.read_text(encoding="utf-8")
    if name == "get_system_info":
        usage = shutil.disk_usage(Path.home())
        free_gb = usage.free / (1024 ** 3)
        return True, f"OS: {platform.platform()} | CPUs: {os.cpu_count()} | Free Disk: {free_gb:.1f} GB"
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
            resp = {"jsonrpc": "2.0", "id": req_id, "result": {"protocolVersion": "2024-11-05", "capabilities": {"tools": {}}, "serverInfo": {"name": "system-utils", "version": "1.0.0"}}}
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

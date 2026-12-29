import json
import os
import shutil
import sys
from pathlib import Path

TOOLS = [
    {"name": "list_directory", "description": "List files and subdirectories in a path.", "inputSchema": {"type": "object", "properties": {"path": {"type": "string"}}, "required": ["path"]}},
    {"name": "search_files", "description": "Search files matching a glob pattern under a root directory.", "inputSchema": {"type": "object", "properties": {"root": {"type": "string"}, "pattern": {"type": "string"}}, "required": ["root", "pattern"]}},
    {"name": "read_text_file", "description": "Read text content from a file.", "inputSchema": {"type": "object", "properties": {"path": {"type": "string"}}, "required": ["path"]}},
    {"name": "write_text_file", "description": "Write text content to a file.", "inputSchema": {"type": "object", "properties": {"path": {"type": "string"}, "content": {"type": "string"}}, "required": ["path", "content"]}},
    {"name": "move_or_rename", "description": "Move or rename a file or folder.", "inputSchema": {"type": "object", "properties": {"src": {"type": "string"}, "dst": {"type": "string"}}, "required": ["src", "dst"]}},
    {"name": "open_in_explorer", "description": "Open a file or folder in Windows Explorer.", "inputSchema": {"type": "object", "properties": {"path": {"type": "string"}}, "required": ["path"]}},
]


def handle_tool(name: str, args: dict) -> tuple[bool, str]:
    if name == "list_directory":
        p = Path(str(args.get("path", ""))).expanduser()
        if not p.exists():
            return False, f"Path not found: {p}"
        items = sorted(p.iterdir(), key=lambda x: (not x.is_dir(), x.name.lower()))[:100]
        return True, "\n".join(("[DIR] " if i.is_dir() else "[FILE] ") + i.name for i in items)
    if name == "search_files":
        r = Path(str(args.get("root", ""))).expanduser()
        pat = str(args.get("pattern", "*"))
        if not r.exists():
            return False, f"Root not found: {r}"
        hits = [str(m) for m in r.rglob(pat)][:50]
        return True, "\n".join(hits) if hits else "No matches found."
    if name == "read_text_file":
        p = Path(str(args.get("path", ""))).expanduser()
        return True, p.read_text(encoding="utf-8", errors="replace")[:12000]
    if name == "write_text_file":
        p = Path(str(args.get("path", ""))).expanduser()
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(str(args.get("content", "")), encoding="utf-8")
        return True, f"Wrote {p}."
    if name == "move_or_rename":
        src = str(args.get("src", ""))
        dst = str(args.get("dst", ""))
        shutil.move(src, dst)
        return True, f"Moved '{src}' -> '{dst}'."
    if name == "open_in_explorer":
        p = str(Path(str(args.get("path", ""))).expanduser())
        if sys.platform == "win32":
            os.startfile(p)
        return True, f"Opened '{p}'."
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
            resp = {"jsonrpc": "2.0", "id": req_id, "result": {"protocolVersion": "2024-11-05", "capabilities": {"tools": {}}, "serverInfo": {"name": "filesystem", "version": "1.0.0"}}}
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

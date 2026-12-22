import json
import os
from pathlib import Path
import subprocess
import sys
import time
from urllib.request import build_opener, ProxyHandler
import webbrowser

base = Path(__file__).resolve().parent
data = Path(os.getenv("SHIJIN_DATA", str(base / "data")))
data.mkdir(exist_ok=True, parents=True)
local_http = build_opener(ProxyHandler({}))


def ensure(url, key, command, logfile):
    def ready():
        try:
            with local_http.open(url, timeout=3) as response:
                return key in response.read() if isinstance(key,bytes) else key in json.load(response)
        except (OSError, ValueError):
            return False
    if ready():
        return
    with (data / logfile).open("ab") as log:
        proc = subprocess.Popen(command, cwd=base, creationflags=subprocess.CREATE_NO_WINDOW,
            stdout=log, stderr=log, stdin=subprocess.DEVNULL)
    for _ in range(80):
        if ready():
            return
        if proc.poll() is not None:
            break
        time.sleep(.2)
    raise SystemExit(f"启动失败，请查看 {data / logfile}")


if __name__ == "__main__":
    python = base.parent / ".venv/Scripts/python.exe"
    if not python.is_file():
        python = Path(sys.executable)
    ensure("http://127.0.0.1:8766/api", "tools", [str(python), str(base/"wechat_mcp.py"), "--serve"], "materials-service.log")
    if "--no-browser" not in sys.argv:
        webbrowser.open("http://127.0.0.1:8766/")
    port = os.getenv("SHIJIN_PORT", "8765")
    ensure(f"http://127.0.0.1:{port}/static/app.js", b"function refresh(", [sys.executable, str(base/"app.py")], "service.log")

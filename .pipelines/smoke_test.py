import json
import queue
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request
from pathlib import Path


MCP_CHECK = """
import asyncio
import json
import sys
from mcp import Client, StdioServerParameters

entry = json.load(open(sys.argv[1], encoding="utf-8"))["mcpServers"]["depgraph"]

async def main():
    async with Client(StdioServerParameters(command=entry["command"], args=entry["args"])) as client:
        names = {tool.name for tool in (await client.list_tools()).tools}
        assert {"get_dependency_paths", "lookup_osv_advisories"} <= names, names
        result = await client.call_tool(
            "lookup_osv_advisories", {"package_id": "Example.Package", "version": "1.0"}
        )
        assert result.is_error, result
        assert "No local OSV NuGet dataset" in str(result), result

asyncio.run(main())
"""


def check_dashboard(tool: Path, repository: Path) -> None:
    process = subprocess.Popen(
        [str(tool), "serve", "--no-open", "--port", "0"],
        cwd=repository,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        bufsize=1,
    )
    lines: queue.Queue[str | None] = queue.Queue()
    captured: list[str] = []

    def read_output() -> None:
        assert process.stdout is not None
        for line in process.stdout:
            captured.append(line)
            lines.put(line)
        lines.put(None)

    reader = threading.Thread(target=read_output, daemon=True)
    reader.start()
    try:
        deadline = time.monotonic() + 30
        while True:
            line = lines.get(timeout=max(0, deadline - time.monotonic()))
            if line is None:
                raise RuntimeError("Dashboard exited before reporting its address.")
            if line.startswith("Local dashboard: "):
                address = line.removeprefix("Local dashboard: ").strip()
                break
        with urllib.request.urlopen(address, timeout=10) as response:
            html = response.read().decode("utf-8")
        if '<div id="root"></div>' not in html or "<style>" not in html or len(html) < 10000:
            raise RuntimeError("Dashboard did not serve its embedded web assets.")
        print("Installed tool serves the embedded dashboard.")
    except Exception:
        print("Dashboard output:\n" + "".join(captured), file=sys.stderr)
        raise
    finally:
        process.terminate()
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
        reader.join(timeout=10)


def main() -> None:
    tool = Path(sys.argv[1]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="depgraph-package-smoke-") as directory:
        root = Path(directory)
        subprocess.run([str(tool), "init", "--with-mcp"], cwd=root, check=True)
        config_path = root / ".mcp.json"
        entry = json.loads(config_path.read_text(encoding="utf-8"))["mcpServers"]["depgraph"]
        subprocess.run(
            [entry["command"], "-I", "-c", MCP_CHECK, str(config_path)],
            cwd=root,
            check=True,
        )
        print("Installed tool configured a working MCP server.")
        check_dashboard(tool, root)


if __name__ == "__main__":
    main()

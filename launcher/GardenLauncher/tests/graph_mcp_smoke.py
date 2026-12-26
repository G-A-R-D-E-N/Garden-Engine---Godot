import json
import queue
import subprocess
import sys
import tempfile
import threading
import uuid
from pathlib import Path


def refuses_without_a_folder(executable):
    missing = Path(tempfile.gettempdir(), "garden-graph-missing-" + uuid.uuid4().hex)
    for args, expected in (
        ([executable, "--graph-mcp"], "needs a project folder"),
        ([executable, "--graph-mcp", str(missing)], "not an existing folder"),
    ):
        completed = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", timeout=60)
        assert completed.returncode == 2, (args, completed.returncode, completed.stdout, completed.stderr)
        assert expected in completed.stderr, (args, completed.stderr)


def main():
    with tempfile.TemporaryDirectory() as directory:
        Path(directory, "project.godot").write_text("[application]\n", encoding="utf-8")
        Path(directory, "example.gd").write_text('extends Node\nconst Other = preload("uid://other1")\nfunc example():\n    Other.target()\n', encoding="utf-8")
        Path(directory, "other.gd").write_text("extends Node\nstatic func target():\n    pass\n", encoding="utf-8")
        Path(directory, "other.gd.uid").write_text("uid://other1\n", encoding="utf-8")
        Path(directory, "caller.cs").write_text("class Caller { void Run() { Target.Do(); } }", encoding="utf-8")
        Path(directory, "target.cs").write_text("class Target { public static void Do() {} }", encoding="utf-8")
        process = subprocess.Popen([sys.argv[1], "--graph-mcp", directory], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8")
        lines = queue.Queue()
        threading.Thread(target=lambda: [lines.put(line) for line in process.stdout], daemon=True).start()

        def request(method, identifier, params):
            process.stdin.write(json.dumps({"jsonrpc": "2.0", "id": identifier, "method": method, "params": params}) + "\n")
            process.stdin.flush()
            while True:
                response = json.loads(lines.get(timeout=30))
                if response.get("id") == identifier:
                    if "error" in response:
                        raise AssertionError(response["error"])
                    return response["result"]

        try:
            request("initialize", 1, {"protocolVersion": "2025-03-26", "capabilities": {}, "clientInfo": {"name": "graph-smoke", "version": "1"}})
            process.stdin.write(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
            process.stdin.flush()
            tools = request("tools/list", 2, {})["tools"]
            names = {tool["name"] for tool in tools}
            assert {"graph_status", "graph_search", "graph_neighbors", "graph_overview"}.issubset(names), names
            result = request("tools/call", 3, {"name": "graph_search", "arguments": {"query": "example"}})
            assert "example.gd" in json.dumps(result), result
            neighbors = request("tools/call", 4, {"name": "graph_neighbors", "arguments": {"id": "f:example.gd"}})
            assert "other.gd" in json.dumps(neighbors) and "loads resource" in json.dumps(neighbors), neighbors
            assert "calls between files" in json.dumps(neighbors), neighbors
            calls = request("tools/call", 6, {"name": "graph_neighbors", "arguments": {"id": "f:caller.cs"}})
            assert "target.cs" in json.dumps(calls) and "calls between files" in json.dumps(calls), calls
            overview = request("tools/call", 5, {"name": "graph_overview", "arguments": {}})
            assert "other.gd" in json.dumps(overview) and "example.gd" in json.dumps(overview), overview
        finally:
            process.kill()
            process.wait(timeout=10)

    refuses_without_a_folder(sys.argv[1])


if __name__ == "__main__":
    main()

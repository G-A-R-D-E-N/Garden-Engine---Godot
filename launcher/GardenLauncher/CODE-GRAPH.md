# Code graph

Open the dev launcher and select **Open code graph**. It fetches and indexes a fresh snapshot of Garden Engine's GitHub `main` automatically. Drag the canvas to pan, scroll to zoom, and select a group or node to explore. Switch between the file and symbol maps in the sidebar; choose a node to see its connections in the inspector. **Fit graph** returns to the full project view. Refresh fetches the current `main` again without changing your checkout.

The graph includes project files and C# and GDScript methods. C# calls bound to source methods and GDScript static calls through a constant `preload` are marked **calls**; **possible call** is an unverified name match. Calls inside C# lambdas and local functions are omitted rather than attributed to the containing method. Literal `res://` and `uid://` paths in GDScript `load`, `preload`, and `extends` link to indexed files when the project contains `project.godot`. UID links use `.uid` and `.import` sidecars or scene and resource headers; unknown or duplicate UIDs remain unresolved. If the GDScript parser fails on a file with `$Node` expressions, it retries without those expressions and reports the recovery. Ambiguous and dynamic calls can be missing. Other languages currently appear as files only. Indexing notices are available in the inspector and through MCP. The graph excludes `.probe`, generated directories, symbolic links, and nested Git checkouts. It does not change existing CodeGraph indexes or send telemetry.

To connect an MCP client, configure it to start the launcher executable with `--graph-mcp <project folder>`; the folder is required. For example, in a Codex MCP configuration:

```toml
[mcp_servers.garden_graph]
command = 'E:\GardenEngine\GardenEngine\dev.exe'
args = ['--graph-mcp', 'E:\GardenEngine\GardenEngine']
startup_timeout_sec = 300
```

Replace the executable path with the actual launcher location. The server uses standard input/output and does not open a network port. It indexes the given folder at startup; `graph_status` reports indexing until ready. Restart it to refresh. A missing or non-existent folder, or extra arguments, exits with code 2 and a usage message. The `graph_status`, `graph_search`, `graph_neighbors`, and `graph_overview` tools expose coverage, paginated nodes, connections, and grouped project views.

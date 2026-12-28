# Goal

The goal is to create a MCP server for agents to read, request, search and update files not in the agents working directory. Version 1 only supports local file system.

The server will find files based on environment variable that contains one or more paths (local to the MCP server not the agent).

The server will support the following operations:
- Read file
- List Files available
- Send agents updates on file changes (File Change Notifications)

These features will be saved for a future version (note search is not implemented in V1.3):
- Search for files (searches for files based on name and content)

The MCP server will not expose direct file system access to agents. Instead, it will provide an API for agents to interact with files in a controlled manner.

The MCP server will be designed to be extensible, allowing for future support of additional file systems (e.g., cloud storage) and additional operations.

The MCP server will not leak any information about the underlying file system to agents. Agents will only be able to interact with files through the API provided by the MCP server.
Files are identified by stable GUIDs that persist across server restarts (stored in `registry.json`). The path for storing this information comes from the `BRIEFCASE_DATA_PATH` environment variable.

Transport: HTTP (stdio was removed in 1.3.2).

# Current Status — V1.3 (prototype)

All V1, V1.1, V1.2, and V1.3 features are implemented and the project builds cleanly.

## Implemented
- `list_files` MCP tool — returns file IDs, names, sizes, last-modified timestamps, project association, archive state, `mimeType`, and `kind`. No file system paths are exposed. Supports optional `limit`, `sort`, `project`, `unassigned`, `includeArchived`, and `archivedOnly` filters. Server-side default limit is controlled by `BRIEFCASE_LIST_DEFAULT_LIMIT`. Archived files are excluded by default.
- `read_file` MCP tool — returns file content plus metadata (incl. `mimeType`, `kind`) by GUID. Text files return text; PNG/JPEG/GIF/WebP images return an MCP image content block; audio returns an audio block; other binaries return metadata only (`contentOmitted: true`). Optional `startLine`/`lineCount` return part of a text file. Works regardless of archive state.
- `create_file` MCP tool — agents supply a filename and content; the file is written to `BRIEFCASE_NEW_PATH` and registered immediately. Optionally associates with a project via `projectId`. Optional `encoding` (`text`|`base64`); text content is refused for binary file types.
- `update_file` MCP tool — agents supply a GUID and new content; the entire file is replaced in-place. Optional `encoding` (`text`|`base64`); text content is refused for binary file types. Works regardless of archive state.
- `edit_file` MCP tool — agents supply a GUID and a list of `{oldText, newText, replaceAll}`; each `oldText` must occur exactly once unless `replaceAll` is set. All edits succeed or nothing is written. Keeps the file's encoding and line endings (`TextEditor`); refuses binary files and text that isn't UTF-8 or marked UTF-16/32. Optional `ifUnmodifiedSince` guards against changes since the file was read.
- `search_files` MCP tool — searches file names and/or content (`.md`/`.txt` only). Supports `query`, `searchIn`, `matchMode`, `limit`, `sort`, `project`, `unassigned`, `includeArchived`, `archivedOnly`. Archived files are excluded by default.
- `archive_file` MCP tool — marks a file as archived; excluded from listings and searches by default. File remains readable and project association is preserved.
- `unarchive_file` MCP tool — restores an archived file to active status.
- `reindex_files` MCP tool — rescans all configured paths, prunes stale entries, optionally rebuilds the search cache. Returns counts of added/pruned/rebuilt entries.
- `create_project` / `list_projects` / `get_project` / `update_project` / `delete_project` — full project CRUD.
- `add_file_to_project` / `remove_file_from_project` — manage project membership (one project per file).
- `FileRegistry` — persistent GUID↔path mapping stored as `registry.json` in `BRIEFCASE_DATA_PATH`. Scans all configured paths recursively on startup; prunes stale entries; survives restarts. Stores `IsArchived` state per entry.
- `ProjectRegistry` — persistent project store (`project-{guid}.json` per project) with reverse file→project index.
- `FileWatcher` — wraps `FileSystemWatcher` on each configured path (recursive). Detects create, change, delete, rename events and updates the registry. Rename preserves archive state.
- `NotificationDispatcher` — singleton that bridges watcher events to MCP protocol notifications. Since HTTP transport gives each session its own `McpServer`, tools pass their session's `McpServer` into its methods rather than it holding one injected instance:
  - Create / delete / rename / archive / unarchive → `notifications/resources/list_changed`
  - Content change → `notifications/resources/updated` with URI `briefcase://file/{path}`
  - Project mutations → `notifications/projects/list_changed`
- `SearchCache` — optional word-level cache for `.md`/`.txt` files; enabled via `BRIEFCASE_SEARCH_CACHE_ENABLED`.
- `IgnoreRules` — `.briefcase-ignore` file support (gitignore syntax) via `BRIEFCASE_IGNORE_FILE`.
- `FileTypeClassifier` — single source of truth for a file's MIME type and kind (markdown/text/image/pdf/audio/video/binary). Extension-based via `FileExtensionContentTypeProvider` plus overrides; unknown extensions are sniffed (NUL byte in first 8 KB = binary). Used by the web viewer and the MCP tools.
- Web viewer — renders by kind (Markdown, text, `<img>`, PDF iframe, `<audio>`/`<video>`, "can't preview" card). Raw bytes are served by GUID from `GET /files/{id}/content` (`nosniff`, CSP `sandbox` except PDFs, `?download=true` for attachment). Edit only for text-based files on the editable list. Markdown links/images that resolve to registered files are rewritten to the viewer/content endpoint; CSV/TSV render as a table (first 1,000 rows); code is syntax-highlighted client-side with vendored highlight.js (`wwwroot/lib/highlightjs`, files up to 1 MB). Text over `BRIEFCASE_VIEW_MAX_TEXT_KB` is shown truncated and not editable.
- `IShellService` (Windows/Mac/Linux/NoOp, like `ITrashService`) — web-only "Open in default app" and "Show in folder". Open is refused for `BRIEFCASE_OPEN_BLOCKED_EXTENSIONS` (executables/scripts). Never exposed as an MCP tool.

## Environment Variables
| Variable | Required | Description |
|---|---|---|
| `BRIEFCASE_PATHS` | Yes | Semicolon-separated list of directories to expose (recursive) |
| `BRIEFCASE_DATA_PATH` | Yes | Directory where `registry.json` and project files are stored |
| `BRIEFCASE_NEW_PATH` | No | Where agent-created files are stored. Defaults to `{first BRIEFCASE_PATHS entry}\new` |
| `BRIEFCASE_LIST_DEFAULT_LIMIT` | No | Default max files returned by `list_files`. Negative or unset = no limit. |
| `BRIEFCASE_SEARCH_DEFAULT_LIMIT` | No | Default max results for `search_files`. Default = 25. |
| `BRIEFCASE_SEARCH_MAX_FILE_SIZE_KB` | No | Files larger than this are skipped during content search. Default = 512. |
| `BRIEFCASE_SEARCH_CACHE_ENABLED` | No | Set to `true` to enable word-level search cache. Default = false. |
| `BRIEFCASE_VIEW_MAX_TEXT_KB` | No | Text files larger than this are shown truncated (and not editable) in the web UI. Default = 102400 (100 MB). Zero or negative = no limit. |
| `BRIEFCASE_READ_MAX_KB` | No | Files larger than this are returned by `read_file` as metadata only (`contentOmitted: true`). Default = 102400 (100 MB). Zero or negative = no limit. |
| `BRIEFCASE_IGNORE_FILE` | No | Path to `.briefcase-ignore` file. Defaults to `{BRIEFCASE_DATA_PATH}/.briefcase-ignore`. |
| `BRIEFCASE_WEB_PORT` | No | Port for the local web UI (127.0.0.1 only). Default = 5289. |
| `BRIEFCASE_EDITABLE_EXTENSIONS` | No | Extensions the web UI may create/edit (text-based files only). Default = `.md;.txt;.json`. |
| `BRIEFCASE_OPEN_BLOCKED_EXTENSIONS` | No | Extensions the web UI will never "Open in default app". Default = built-in executable/script list in `AppSettings`. |

Copy `src/Briefcase/.env.example` to `src/Briefcase/.env` to configure locally.

# Directories
- `src/Briefcase/`: C# MCP server source.
  - `Configuration/` — `AppSettings`, `StartupValidator`
  - `Exclusions/` — `IgnoreRules`
  - `Registry/` — `FileRegistry`, `RegistryEntry`, `ProjectRegistry`, `ProjectEntry`
  - `Watching/` — `FileWatcher`, `FileChangedEventArgs`
  - `Notifications/` — `NotificationDispatcher`
  - `Services/` — `FileQueryService`, `FileContentService`, `FileOperationsService`; `Content/` (`ContentRenderer`, `FileTypeClassifier`, `TextEditor`), `Shell/` (`IShellService` + per-OS), `Trash/` (`ITrashService` + per-OS)
  - `Web/` — Blazor components and `FileContentEndpoint`
  - `Search/` — `SearchCache`, `SearchCacheEntry`
  - `Reindex/` — `ReindexService`
  - `Tools/` — `ListFilesTool`, `ReadFileTool`, `CreateFileTool`, `UpdateFileTool`, `EditFileTool`, `SearchFilesTool`, `ReindexTool`, `ArchiveFileTool`, `UnarchiveFileTool`, `CreateProjectTool`, `ListProjectsTool`, `GetProjectTool`, `AddFileToProjectTool`, `RemoveFileFromProjectTool`, `UpdateProjectTool`, `DeleteProjectTool`
- `docs/`: Documentation for the project.

# Technology

- C# / .NET 10
- `ModelContextProtocol` 1.2.0 (Microsoft MCP C# SDK) — core SDK
- `ModelContextProtocol.AspNetCore` 1.2.0 — HTTP transport (`WithHttpTransport()`, `MapMcp("/mcp")`)
- `DotNetEnv` 3.1.1 — `.env` file loading
- `Microsoft.Extensions.Hosting` — DI and hosted services
- Project scaffolded with `Microsoft.McpServer.ProjectTemplates` (`dotnet new mcpserver`)

# Coding Conventions

- Do not use `_` as a prefix for class-level fields. Use plain camelCase (e.g., `registryFilePath`).
- When a constructor parameter name collides with a field name, disambiguate with `this.` (e.g., `this.registry = registry`).
- Constants should be ALL_CAPS_WITH_UNDERSCORES.

# Instructions for Claude
All changes must be approved before creating these changes. Please prepare a plan of proposed changes and get confirmation before proceeding.

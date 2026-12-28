# Tools Reference

## File Tools

### `list_files`

Returns all files currently known to The Briefcase. No file system paths are included — only the information the agent needs. Archived files are excluded by default.

**Parameters (all optional):**
- `limit` — max results; omit to use server default; `0` or negative = all
- `sort` — `modified_desc` (default), `modified_asc`, `name_asc`, `name_desc`, `default`
- `project` — filter by project ID (GUID) or project name
- `unassigned` — `true` to return only files not in any project (cannot combine with `project`)
- `includeArchived` — `true` to include archived files alongside active files
- `archivedOnly` — `true` to return only archived files (cannot combine with `includeArchived=false`)

**Returns:**
```json
[
  {
    "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "name": "notes.txt",
    "size": 1024,
    "lastModified": "2026-04-24T10:00:00Z",
    "projectId": "a1b2c3d4-...",
    "projectName": "My Project",
    "isArchived": false,
    "mimeType": "text/plain",
    "kind": "text"
  }
]
```

`projectId` and `projectName` are `null` when the file is not associated with any project. `isArchived` is always present.

`kind` is one of `markdown`, `text`, `image`, `pdf`, `audio`, `video`, `binary`. It is determined from the file extension; files with an unrecognised extension are sniffed (no NUL bytes in the first 8 KB = `text`, otherwise `binary`).

---

### `read_file`

Reads the content of a file by its ID. Works on any file regardless of archive state.

**Parameters:**
- `id` — the GUID returned by `list_files`
- `startLine` *(optional, text files)* — the first line to return, counting from 1. Default 1.
- `lineCount` *(optional, text files)* — how many lines to return at most. Default: to the end of the file.

**Returns** — depends on the file's type:

*Text-based files* (`kind` `markdown` or `text`, plus SVG images) — a single text block:
```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "name": "notes.txt",
  "size": 1024,
  "lastModified": "2026-04-24T10:00:00Z",
  "mimeType": "text/plain",
  "kind": "text",
  "content": "..."
}
```

*Part of a text file* — with `startLine` (the first line, counting from 1) and/or `lineCount` (at most that many lines), `content` holds only those lines, and the result also has `startLine`, `endLine` and `totalLines`. A `startLine` past the end gives empty content.

*PNG, JPEG, GIF, WebP images* — a text block with the metadata below, followed by an MCP `image` content block carrying the file's bytes. *Audio files* — the same, with an `audio` content block.
```json
{
  "id": "...",
  "name": "diagram.png",
  "size": 48213,
  "lastModified": "2026-04-24T10:00:00Z",
  "mimeType": "image/png",
  "kind": "image",
  "contentOmitted": false,
  "note": "File content is attached as image content."
}
```

*Other binary files* (PDFs, archives, other image formats, ...) — the metadata only, with `"contentOmitted": true`.

*Files over the size limit* (`BRIEFCASE_READ_MAX_KB`, default 100 MB) — whatever their type, the metadata only, with `"contentOmitted": true` and a `note` giving the limit.

---

### `create_file`

Creates a new file in the Briefcase. The file is written to `BRIEFCASE_NEW_PATH` and made immediately available to all agents. New files are always created in non-archived state.

**Parameters:**
- `name` — filename including extension (e.g. `notes.txt`). Path separators are stripped.
- `content` — full content of the new file: plain text, or base64-encoded bytes when `encoding` is `"base64"`.
- `projectId` *(optional)* — GUID of a project to associate the file with. The call fails if the ID does not exist.
- `encoding` *(optional)* — `"text"` (default) or `"base64"`. Binary file types (e.g. `.png`, `.pdf`) must be written with `"base64"`; text content for them is refused so the file isn't silently corrupted. Names with an unrecognised extension accept text.

**Returns:**
```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "name": "notes.txt",
  "size": 42,
  "lastModified": "2026-04-27T10:00:00Z",
  "projectId": null
}
```

---

### `update_file`

Replaces the full content of an existing file. Works on any file in the Briefcase regardless of which directory it lives in or whether it is archived.

**Parameters:**
- `id` — the GUID returned by `list_files` or `create_file`
- `content` — the new full content: plain text, or base64-encoded bytes when `encoding` is `"base64"`. The entire existing content is replaced.
- `encoding` *(optional)* — `"text"` (default) or `"base64"`. Text content is refused for binary files (`kind` other than `markdown`/`text`, except SVG).

**Returns:**
```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "name": "notes.txt",
  "size": 99,
  "lastModified": "2026-04-27T11:00:00Z"
}
```

---

### `edit_file`

Changes parts of an existing text file by replacing exact text, so a small change to a large file doesn't need the whole content. Works on archived files too.

**Parameters:**
- `id` — the GUID returned by `list_files` or `create_file`
- `edits` — the replacements, applied in order, each to the result of the one before:
  - `oldText` — the exact text to replace, including spaces and line breaks. It must occur exactly once, unless `replaceAll` is true.
  - `newText` — the text to put in its place. Empty deletes `oldText`.
  - `replaceAll` *(optional)* — replace every occurrence. Default `false`.
- `ifUnmodifiedSince` *(optional)* — the `lastModified` value from when the file was read. If the file has changed since, the edit is refused with `"conflict": true`.

If any edit can't be applied, nothing is written and the error names the edit.

The file keeps its encoding and line endings: an edit written with `\n` also matches a file that uses `\r\n` throughout. In a file that mixes the two, the text has to match exactly. Binary files are refused, and so is text that is neither UTF-8 nor marked as UTF-16/32, because rewriting it could damage other characters.

**Returns:**
```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "name": "notes.txt",
  "size": 104,
  "lastModified": "2026-04-27T11:30:00Z",
  "replacements": 1
}
```

---

### `search_files`

Searches for files by name, content, or both. Content search covers `.md` and `.txt` files only; other file types are matched by name only. Archived files are excluded by default.

**Parameters:**
- `query` — text to search for (case-insensitive, required)
- `searchIn` — `"both"` (default), `"name"`, or `"content"`
- `matchMode` — `"substring"` (default, matches anywhere within a word) or `"word"` (whole-word only)
- `limit` — max results; omit to use the server default (`BRIEFCASE_SEARCH_DEFAULT_LIMIT`)
- `sort` — same options as `list_files`: `modified_desc` (default), `modified_asc`, `name_asc`, `name_desc`, `default`
- `project` — filter by project ID (GUID) or project name
- `unassigned` — `true` to search only files not in any project (cannot combine with `project`)
- `includeArchived` — `true` to include archived files alongside active files
- `archivedOnly` — `true` to search only archived files (cannot combine with `includeArchived=false`)

**Returns:**
```json
[
  {
    "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "name": "quarterly-report.md",
    "size": 4096,
    "lastModified": "2026-04-15T10:30:00Z",
    "matchedIn": "name",
    "projectId": "a1b2c3d4-...",
    "projectName": "My Project",
    "isArchived": false,
    "mimeType": "text/markdown",
    "kind": "markdown"
  }
]
```

`matchedIn` is `"name"`, `"content"`, or `"both"`. `projectId` and `projectName` are `null` when the file has no project association.

---

### `archive_file`

Marks a file as archived. Archived files are excluded from `list_files` and `search_files` results by default. The file remains readable by ID at any time and its project association is preserved. Archiving an already-archived file succeeds without error.

**Parameters:**
- `id` — the GUID returned by `list_files`

**Returns:**
```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "name": "old-draft.md",
  "size": 2048,
  "lastModified": "2026-05-01T09:00:00Z",
  "isArchived": true
}
```

---

### `unarchive_file`

Restores an archived file to active status. The file will appear again in `list_files` and `search_files` results. Project association is preserved through archive and unarchive. Unarchiving an already-active file succeeds without error.

**Parameters:**
- `id` — the GUID of the archived file

**Returns:**
```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "name": "old-draft.md",
  "size": 2048,
  "lastModified": "2026-05-01T09:00:00Z",
  "isArchived": false
}
```

---

## Project Tools

Projects let you group related files together. A file can belong to at most one project. Files with no project are still fully accessible. Project metadata is stored in `BRIEFCASE_DATA_PATH` as `project-{guid}.json` files and never appears in `list_files` or `search_files` results.

### `create_project`

Creates a new project. Project names must be unique.

**Parameters:**
- `name` — project name (required, must be unique)
- `description` — short description of the project

**Returns:** project ID, name, description, createdDate

---

### `list_projects`

Lists all projects with their file counts.

**Parameters (all optional):**
- `limit` — max results; omit to return all
- `sort` — `name_asc` (default) or `name_desc`

---

### `get_project`

Returns a project's metadata and the list of files it contains. Accepts a project ID (GUID) or project name. Archived member files are excluded by default.

**Parameters:**
- `idOrName` — project ID (GUID) or project name
- `includeArchived` *(optional)* — `true` to include archived files in the member list

**Returns:**
```json
{
  "id": "a1b2c3d4-...",
  "name": "My Project",
  "description": "...",
  "createdDate": "2026-04-28T00:00:00Z",
  "files": [
    { "id": "3fa85f64-...", "name": "notes.txt", "isArchived": false }
  ]
}
```

---

### `add_file_to_project`

Associates a file with a project. If the file is already in another project it is moved to this one.

**Parameters:**
- `projectId` — project GUID
- `fileId` — file GUID (from `list_files`)

---

### `remove_file_from_project`

Removes a file from a project. The file remains in the Briefcase but loses its project association.

**Parameters:**
- `projectId` — project GUID
- `fileId` — file GUID

---

### `update_project`

Updates a project's name and/or description. Omit either parameter to leave it unchanged.

**Parameters:**
- `projectId` — project GUID
- `name` *(optional)* — new name
- `description` *(optional)* — new description

---

### `delete_project`

Deletes a project. All member files remain in the Briefcase but lose their project association.

**Parameters:**
- `projectId` — project GUID

---

### `reindex_files`

Rebuilds the file registry and, if the search cache is enabled, the search cache. Scans all configured directories to add newly discovered files and prune stale entries. Blocks until complete. Archive state is preserved for existing entries during reindex.

If a reindex is already in progress, returns immediately without waiting.

**Parameters:** none

**Returns:**
```json
{
  "status": "completed",
  "registryAdded": 3,
  "registryPruned": 1,
  "cacheEntriesBuilt": 42
}
```

If already running:
```json
{
  "status": "already_running"
}
```

`cacheEntriesBuilt` is `0` when `BRIEFCASE_SEARCH_CACHE_ENABLED` is `false` or unset.

---

## File Change Notifications

The Briefcase watches configured directories in real time using `FileSystemWatcher`. When files change, it sends standard MCP resource notifications to connected agents:

| Event | MCP Notification |
|---|---|
| File created, deleted, or renamed | `notifications/resources/list_changed` |
| File content modified | `notifications/resources/updated` |
| File archived or unarchived | `notifications/resources/list_changed` |

Agents that support MCP resource subscriptions can react immediately when a file they care about changes, without polling.

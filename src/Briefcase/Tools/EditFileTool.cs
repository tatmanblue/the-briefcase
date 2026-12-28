using System.ComponentModel;
using System.Text.Json;
using Briefcase.Services;
using Briefcase.Services.Content;
using ModelContextProtocol.Server;

namespace Briefcase.Tools;

internal class EditFileTool
{
    private readonly FileContentService fileContentService;

    public EditFileTool(FileContentService fileContentService)
    {
        this.fileContentService = fileContentService;
    }

    public record Edit(
        [property: Description("The exact text to replace, including spaces and line breaks. Must occur exactly once in the file, unless replaceAll is true.")] string OldText,
        [property: Description("The text to put in its place. Empty deletes oldText.")] string NewText,
        [property: Description("Replace every occurrence of oldText instead of requiring exactly one. Default false.")] bool ReplaceAll = false);

    [McpServerTool(Name = "edit_file")]
    [Description(
        "Changes parts of an existing text file by replacing exact text, without sending the whole content. Prefer it to update_file for small changes to a large file. " +
        "Edits are applied in order, each to the result of the one before. If any edit can't be applied, nothing is written and the error names it. " +
        "The file keeps its encoding and line endings. Binary files are refused.")]
    public string EditFile(
        [Description("The file ID (GUID) returned by list_files or create_file.")] Guid id,
        [Description("The replacements to make, in order.")] Edit[] edits,
        [Description("Optional: the 'lastModified' value from when the file was read. If the file has changed since, the edit is refused with conflict set to true.")] DateTimeOffset? ifUnmodifiedSince = null)
    {
        var textEdits = edits.Select(e => new TextEdit(e.OldText, e.NewText, e.ReplaceAll)).ToList();
        var result = fileContentService.EditFile(id, textEdits, ifUnmodifiedSince?.UtcDateTime);

        if (!result.Success)
        {
            return result.Conflict
                ? JsonSerializer.Serialize(new { error = result.Error, conflict = true })
                : JsonSerializer.Serialize(new { error = result.Error });
        }

        return JsonSerializer.Serialize(
            new
            {
                id = result.Id,
                name = result.Name,
                size = result.Size,
                lastModified = result.LastModifiedUtc,
                replacements = result.Replacements
            },
            new JsonSerializerOptions { WriteIndented = true });
    }
}

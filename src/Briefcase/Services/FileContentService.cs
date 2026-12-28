using Briefcase.Configuration;
using Briefcase.Registry;
using Briefcase.Services.Content;

namespace Briefcase.Services;

// How the caller-supplied content string is turned into bytes on disk. Base64 lets agents write
// binary files (images, PDFs, ...) that can't be expressed as a text string.
public enum ContentEncoding { Text, Base64 }

// Shared write path for file content mutation, used by both the MCP tools (update_file,
// create_file) and the web UI's edit/create pages, so agents and the browser always see the same
// validation and on-disk behavior.
public class FileContentService
{
    private readonly FileRegistry registry;
    private readonly ProjectRegistry projectRegistry;
    private readonly AppSettings settings;
    private readonly FileTypeClassifier classifier;
    private readonly long? maxReadBytes;

    // Held while an existing file is changed, so one agent's write can't land between another's read
    // and write in EditFile.
    private readonly Lock writeLock = new();

    public FileContentService(FileRegistry registry, ProjectRegistry projectRegistry, AppSettings settings, FileTypeClassifier classifier)
    {
        this.registry = registry;
        this.projectRegistry = projectRegistry;
        this.settings = settings;
        this.classifier = classifier;
        maxReadBytes = AppSettings.ToByteLimit(settings.ReadMaxKb);
    }

    // Parses the MCP 'encoding' argument. Null/empty means text, matching the pre-encoding behavior.
    public static bool TryParseEncoding(string? value, out ContentEncoding encoding)
    {
        switch ((value ?? "text").Trim().ToLowerInvariant())
        {
            case "" or "text":
                encoding = ContentEncoding.Text;
                return true;
            case "base64":
                encoding = ContentEncoding.Base64;
                return true;
            default:
                encoding = ContentEncoding.Text;
                return false;
        }
    }

    // ifUnmodifiedSinceUtc is an optional optimistic-concurrency guard: if supplied and the file's
    // on-disk last-write time no longer matches it, the write is refused as a conflict rather than
    // silently overwriting whatever changed it in the meantime (e.g. an agent's update_file call
    // made while a human had the file open for editing in the web UI). MCP's update_file passes
    // null here and keeps the existing always-overwrite behavior.
    public UpdateFileResult UpdateFile(Guid id, string content, DateTime? ifUnmodifiedSinceUtc = null, ContentEncoding encoding = ContentEncoding.Text)
    {
        var entry = registry.GetById(id);
        if (entry is null)
            return new UpdateFileResult(false, $"No file found with ID '{id}'.", false, null, null, null, null);

        if (!File.Exists(entry.AbsolutePath))
            return new UpdateFileResult(false, $"File '{entry.Name}' is registered but no longer exists on disk.", false, null, null, null, null);

        var (bytes, contentError) = PrepareContent(entry.Name, entry.AbsolutePath, content, encoding);
        if (contentError != null)
            return new UpdateFileResult(false, contentError, false, null, null, null, null);

        lock (writeLock)
        {
            if (ifUnmodifiedSinceUtc.HasValue && File.GetLastWriteTimeUtc(entry.AbsolutePath) != ifUnmodifiedSinceUtc.Value)
                return new UpdateFileResult(false, $"File '{entry.Name}' was changed since it was loaded and cannot be saved.", true, null, null, null, null);

            try
            {
                Write(entry.AbsolutePath, content, bytes);
            }
            catch (Exception ex)
            {
                return new UpdateFileResult(false, $"Failed to write file '{entry.Name}': {ex.Message}", false, null, null, null, null);
            }

            var info = new FileInfo(entry.AbsolutePath);
            return new UpdateFileResult(true, null, false, entry.Id, entry.Name, info.Length, info.LastWriteTimeUtc);
        }
    }

    // Replaces parts of a text file (edit_file). All edits succeed or nothing is written, and the
    // file keeps its encoding and line endings. ifUnmodifiedSinceUtc works as in UpdateFile.
    public EditFileResult EditFile(Guid id, IReadOnlyList<TextEdit> edits, DateTime? ifUnmodifiedSinceUtc = null)
    {
        static EditFileResult Fail(string error, bool conflict = false) => new(false, error, conflict, null, null, null, null, 0);

        var entry = registry.GetById(id);
        if (entry is null)
            return Fail($"No file found with ID '{id}'.");

        if (!File.Exists(entry.AbsolutePath))
            return Fail($"File '{entry.Name}' is registered but no longer exists on disk.");

        if (edits.Count == 0)
            return Fail("No edits were given.");

        var fileType = classifier.Classify(entry.Name, entry.AbsolutePath);
        if (!fileType.IsTextBased)
            return Fail($"'{entry.Name}' is a binary file ({fileType.MimeType}) and cannot be edited as text. Replace it with update_file.");

        lock (writeLock)
        {
            try
            {
                if (new FileInfo(entry.AbsolutePath).Length > maxReadBytes)
                    return Fail($"File '{entry.Name}' is larger than the server's read limit ({maxReadBytes} bytes) and cannot be edited.");

                if (ifUnmodifiedSinceUtc.HasValue && File.GetLastWriteTimeUtc(entry.AbsolutePath) != ifUnmodifiedSinceUtc.Value)
                    return Fail($"File '{entry.Name}' was changed since it was read. Read it again before editing.", conflict: true);

                if (TextEditor.Decode(File.ReadAllBytes(entry.AbsolutePath)) is not var (text, encoding))
                    return Fail($"File '{entry.Name}' is not UTF-8 or marked as UTF-16/32, so it cannot be edited safely. Replace it with update_file.");

                var (newText, replacements, error) = TextEditor.Apply(text, edits);
                if (newText is null)
                    return Fail($"{error} Nothing was changed.");

                File.WriteAllBytes(entry.AbsolutePath, TextEditor.Encode(newText, encoding));

                var info = new FileInfo(entry.AbsolutePath);
                return new EditFileResult(true, null, false, entry.Id, entry.Name, info.Length, info.LastWriteTimeUtc, replacements);
            }
            catch (Exception ex)
            {
                return Fail($"Failed to edit file '{entry.Name}': {ex.Message}");
            }
        }
    }

    public CreateFileResult CreateFile(string name, string content, Guid? projectId = null, ContentEncoding encoding = ContentEncoding.Text)
    {
        if (string.IsNullOrEmpty(settings.NewPath))
            return new CreateFileResult(false, "New-files directory is not configured (BRIEFCASE_NEW_PATH).", null, null, null, null, null);

        if (projectId.HasValue && projectRegistry.GetById(projectId.Value) == null)
            return new CreateFileResult(false, $"Project '{projectId.Value}' not found.", null, null, null, null, null);

        var safeName = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(safeName))
            return new CreateFileResult(false, "Invalid file name.", null, null, null, null, null);

        var (bytes, contentError) = PrepareContent(safeName, null, content, encoding);
        if (contentError != null)
            return new CreateFileResult(false, contentError, null, null, null, null, null);

        var absolutePath = Path.Combine(settings.NewPath, safeName);

        if (File.Exists(absolutePath))
            return new CreateFileResult(false, $"A file named '{safeName}' already exists.", null, null, null, null, null);

        try
        {
            Write(absolutePath, content, bytes);
        }
        catch (Exception ex)
        {
            return new CreateFileResult(false, $"Failed to write file '{safeName}': {ex.Message}", null, null, null, null, null);
        }

        var fileId = registry.AddOrUpdate(absolutePath);
        var info = new FileInfo(absolutePath);

        if (projectId.HasValue && fileId.HasValue)
            projectRegistry.AddFile(projectId.Value, fileId.Value);

        return new CreateFileResult(true, null, fileId, safeName, info.Length, info.LastWriteTimeUtc, projectId);
    }

    // Validates content against the target file type. Returns decoded bytes for base64 (null for
    // text, which is written as a string) or an error.
    private (byte[]? Bytes, string? Error) PrepareContent(string fileName, string? absolutePath, string content, ContentEncoding encoding)
    {
        if (encoding == ContentEncoding.Base64)
        {
            try
            {
                return (Convert.FromBase64String(content), null);
            }
            catch (FormatException)
            {
                return (null, "Content is not valid base64.");
            }
        }

        if (!classifier.AcceptsTextContent(fileName, absolutePath))
        {
            var fileType = classifier.Classify(fileName, absolutePath);
            return (null, $"'{fileName}' is a binary file ({fileType.MimeType}) and cannot be written with text content. Supply the bytes base64-encoded with encoding 'base64'.");
        }

        return (null, null);
    }

    private static void Write(string absolutePath, string content, byte[]? bytes)
    {
        if (bytes != null)
            File.WriteAllBytes(absolutePath, bytes);
        else
            File.WriteAllText(absolutePath, content);
    }
}

public record UpdateFileResult(bool Success, string? Error, bool Conflict, Guid? Id, string? Name, long? Size, DateTime? LastModifiedUtc);

public record EditFileResult(bool Success, string? Error, bool Conflict, Guid? Id, string? Name, long? Size, DateTime? LastModifiedUtc, int Replacements);

public record CreateFileResult(bool Success, string? Error, Guid? Id, string? Name, long? Size, DateTime? LastModifiedUtc, Guid? ProjectId);

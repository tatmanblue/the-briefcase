using Briefcase.Configuration;
using Briefcase.Exclusions;
using Briefcase.Notifications;
using Briefcase.Reindex;
using Briefcase.Registry;
using Briefcase.Search;
using Briefcase.Services;
using Briefcase.Services.Content;
using Briefcase.Services.Shell;
using Briefcase.Services.Trash;
using Briefcase.Tools;
using Briefcase.Watching;
using Briefcase.Web;
using Briefcase.Web.Components;
using DotNetEnv;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Load .env — try the working directory first, then the executable directory.
// Track which file was loaded so the validator can report it clearly.
string? envFileLoaded = null;
var cwdEnvFile = Path.Combine(Directory.GetCurrentDirectory(), ".env");
var baseEnvFile = Path.Combine(AppContext.BaseDirectory, ".env");

if (File.Exists(cwdEnvFile))
{
    Env.Load(cwdEnvFile);
    envFileLoaded = cwdEnvFile;
}
else if (File.Exists(baseEnvFile))
{
    Env.Load(baseEnvFile);
    envFileLoaded = baseEnvFile;
}

// Read environment variables — no throwing here; validation reports problems clearly.
// Paths are canonicalized (Path.GetFullPath) so downstream comparisons (FileRegistry, FileWatcher,
// IgnoreRules) are never fooled by differently-formatted strings pointing at the same directory
// (e.g. mixed slash styles), which previously caused duplicate registry entries.
var briefcasePaths = (Environment.GetEnvironmentVariable("BRIEFCASE_PATHS") ?? string.Empty)
    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Select(Path.GetFullPath)
    .ToArray();

var dataPath = Environment.GetEnvironmentVariable("BRIEFCASE_DATA_PATH") ?? string.Empty;

// Optional path settings: an empty value (e.g. "BRIEFCASE_NEW_PATH=" as shipped in .env.example)
// counts as unset, so the documented default applies instead of an empty path.
static string? OptionalEnv(string name) =>
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name))
        ? null
        : Environment.GetEnvironmentVariable(name);

var newPath = OptionalEnv("BRIEFCASE_NEW_PATH")
    ?? (briefcasePaths.Length > 0 ? Path.Combine(briefcasePaths[0], "new") : string.Empty);

if (!string.IsNullOrEmpty(newPath))
{
    newPath = Path.GetFullPath(newPath);
    Directory.CreateDirectory(newPath);
    if (!briefcasePaths.Contains(newPath, StringComparer.OrdinalIgnoreCase))
        briefcasePaths = [.. briefcasePaths, newPath];
}

var ignoreFilePath = OptionalEnv("BRIEFCASE_IGNORE_FILE")
    ?? (string.IsNullOrEmpty(dataPath) ? string.Empty : Path.Combine(dataPath, ".briefcase-ignore"));

var listFilesDefaultLimit = int.TryParse(
    Environment.GetEnvironmentVariable("BRIEFCASE_LIST_DEFAULT_LIMIT"), out var parsedLimit)
    ? parsedLimit
    : -1;

var searchDefaultLimit = int.TryParse(
    Environment.GetEnvironmentVariable("BRIEFCASE_SEARCH_DEFAULT_LIMIT"), out var parsedSearchLimit)
    ? parsedSearchLimit
    : 25;

var searchMaxFileSizeKb = int.TryParse(
    Environment.GetEnvironmentVariable("BRIEFCASE_SEARCH_MAX_FILE_SIZE_KB"), out var parsedSearchMaxSize)
    ? parsedSearchMaxSize
    : 512;

var viewMaxTextKb = int.TryParse(
    Environment.GetEnvironmentVariable("BRIEFCASE_VIEW_MAX_TEXT_KB"), out var parsedViewMaxText)
    ? parsedViewMaxText
    : AppSettings.DEFAULT_MAX_FILE_SIZE_KB;

var readMaxKb = int.TryParse(
    Environment.GetEnvironmentVariable("BRIEFCASE_READ_MAX_KB"), out var parsedReadMax)
    ? parsedReadMax
    : AppSettings.DEFAULT_MAX_FILE_SIZE_KB;

var searchCacheEnabled = string.Equals(
    Environment.GetEnvironmentVariable("BRIEFCASE_SEARCH_CACHE_ENABLED"), "true",
    StringComparison.OrdinalIgnoreCase);

var webPort = int.TryParse(Environment.GetEnvironmentVariable("BRIEFCASE_WEB_PORT"), out var parsedWebPort)
    && parsedWebPort is > 0 and <= 65535
    ? parsedWebPort
    : 5289;

var editableExtensionsRaw = Environment.GetEnvironmentVariable("BRIEFCASE_EDITABLE_EXTENSIONS");
var editableExtensions = string.IsNullOrWhiteSpace(editableExtensionsRaw)
    ? new[] { ".md", ".txt", ".json" }
    : editableExtensionsRaw
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(ext => (ext.StartsWith('.') ? ext : "." + ext).ToLowerInvariant())
        .ToArray();

var openBlockedExtensionsRaw = Environment.GetEnvironmentVariable("BRIEFCASE_OPEN_BLOCKED_EXTENSIONS");
var openBlockedExtensions = string.IsNullOrWhiteSpace(openBlockedExtensionsRaw)
    ? AppSettings.DEFAULT_OPEN_BLOCKED_EXTENSIONS
    : openBlockedExtensionsRaw
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(ext => (ext.StartsWith('.') ? ext : "." + ext).ToLowerInvariant())
        .ToArray();

var appSettings = new AppSettings
{
    BriefcasePaths = briefcasePaths,
    DataPath = dataPath,
    NewPath = newPath,
    IgnoreFilePath = ignoreFilePath,
    ListFilesDefaultLimit = listFilesDefaultLimit,
    SearchDefaultLimit = searchDefaultLimit,
    SearchMaxFileSizeKb = searchMaxFileSizeKb,
    SearchCacheEnabled = searchCacheEnabled,
    ViewMaxTextKb = viewMaxTextKb,
    ReadMaxKb = readMaxKb,
    WebPort = webPort,
    EditableExtensions = editableExtensions,
    OpenBlockedExtensions = openBlockedExtensions
};

// Validate configuration and exit with a clear message if anything is wrong.
if (!StartupValidator.Validate(appSettings, envFileLoaded))
    Environment.Exit(1);

// ContentRootPath (and the WebRootPath derived from it) defaults to the process's current working
// directory, which is unpredictable when an MCP client launches this exe directly — it's whatever
// CWD the client happens to use, not necessarily this exe's own folder. Pin it explicitly so static
// web assets (wwwroot) always resolve relative to where the exe/wwwroot actually live.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.WebHost.UseUrls($"http://127.0.0.1:{appSettings.WebPort}");

// Keep all logs on stderr — stdout is reserved for a human running this directly in a terminal.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddSingleton(appSettings);
builder.Services.AddSingleton<IgnoreRules>(sp =>
    new IgnoreRules(appSettings.IgnoreFilePath, sp.GetRequiredService<ILogger<IgnoreRules>>()));
builder.Services.AddSingleton<FileRegistry>();
builder.Services.AddSingleton<ProjectRegistry>();
builder.Services.AddSingleton<FileWatcher>();
// Tools call this directly (passing their own tool-bound McpServer through) after mutating state.
// See git history for the old FileWatcher-driven background push this replaced -- that required a
// single shared, process-lifetime McpServer, which doesn't exist under the HTTP transport (each
// session gets its own).
builder.Services.AddSingleton<NotificationDispatcher>();
builder.Services.AddSingleton<SearchCache>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SearchCache>());
builder.Services.AddSingleton<ReindexService>();
builder.Services.AddSingleton<FileQueryService>();
builder.Services.AddSingleton<FileOperationsService>();
builder.Services.AddSingleton<FileContentService>();
builder.Services.AddSingleton<ContentRenderer>();
builder.Services.AddSingleton<FileTypeClassifier>();

if (OperatingSystem.IsWindows())
    builder.Services.AddSingleton<ITrashService, WindowsTrashService>();
else if (OperatingSystem.IsMacOS())
    builder.Services.AddSingleton<ITrashService, MacTrashService>();
else if (OperatingSystem.IsLinux())
    builder.Services.AddSingleton<ITrashService, LinuxTrashService>();
else
    builder.Services.AddSingleton<ITrashService, NoOpTrashService>();

if (OperatingSystem.IsWindows())
    builder.Services.AddSingleton<IShellService, WindowsShellService>();
else if (OperatingSystem.IsMacOS())
    builder.Services.AddSingleton<IShellService, MacShellService>();
else if (OperatingSystem.IsLinux())
    builder.Services.AddSingleton<IShellService, LinuxShellService>();
else
    builder.Services.AddSingleton<IShellService, NoOpShellService>();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services
    .AddMcpServer()
    .WithHttpTransport()
    .WithTools<ListFilesTool>()
    .WithTools<ReadFileTool>()
    .WithTools<CreateFileTool>()
    .WithTools<UpdateFileTool>()
    .WithTools<EditFileTool>()
    .WithTools<SearchFilesTool>()
    .WithTools<ReindexTool>()
    .WithTools<CreateProjectTool>()
    .WithTools<ListProjectsTool>()
    .WithTools<GetProjectTool>()
    .WithTools<AddFileToProjectTool>()
    .WithTools<RemoveFileFromProjectTool>()
    .WithTools<UpdateProjectTool>()
    .WithTools<DeleteProjectTool>()
    .WithTools<ArchiveFileTool>()
    .WithTools<UnarchiveFileTool>();

var app = builder.Build();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

FileContentEndpoint.Map(app);

app.MapMcp("/mcp");

await app.RunAsync();

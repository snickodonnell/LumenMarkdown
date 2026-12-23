namespace LumenMarkdown.Core;

public enum LinkedFileAction { OpenInReader, OpenWithDefaultApp, RevealOnly }

/// <summary>Decides what a click on a link to a local file may do. Documents are untrusted, so links never start programs.</summary>
public static class MarkdownLinkPolicy
{
    private static readonly HashSet<string> ReaderTypes = new(StringComparer.OrdinalIgnoreCase) { ".md", ".markdown" };

    // Passive formats only: scripts, shortcuts, installers, HTML and macro-enabled Office files are left out on purpose.
    private static readonly HashSet<string> PassiveTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".toml", ".pdf",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff",
        ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".mp3", ".wav", ".mp4", ".mov"
    };

    public static LinkedFileAction ActionFor(string path)
    {
        var extension = Path.GetExtension(path);
        return ReaderTypes.Contains(extension) ? LinkedFileAction.OpenInReader
            : PassiveTypes.Contains(extension) ? LinkedFileAction.OpenWithDefaultApp
            : LinkedFileAction.RevealOnly;
    }

    /// <summary>
    /// True when following the link would contact a network share other than the document's own. Even checking that such
    /// a file exists sends the user's Windows sign-in to that server, so callers must ask first.
    /// </summary>
    public static bool NeedsNetworkConsent(string documentPath, string targetPath) =>
        IsNetworkPath(targetPath) &&
        !string.Equals(Path.GetPathRoot(documentPath), Path.GetPathRoot(targetPath), StringComparison.OrdinalIgnoreCase);

    private static bool IsNetworkPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);
}

using MatDrive.Localization;

namespace MatDrive.Services.Files;

/// <summary>
/// The names an app may give an item through the API for apps: a name that would change on a file system is refused, never changed (the browser's forms clean
/// a name instead, <see cref="NodeService.CleanName"/>): not empty, at most 255 characters, not "." or "..", none of / \ : * ? " &lt; &gt; | and no control character,
/// no space or dot at the end, none of the names Windows keeps for itself (CON, NUL, COM1 …). A name is kept as it came, without the spaces at its start.
/// </summary>
public static class NameRules
{
    public const int MaxLength = 255;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>The name as it is kept, or what is wrong with it (worded for the field <c>name</c>, in the language of the request).</summary>
    public static (string? Name, string? Problem) Check(string? name)
    {
        var text = (name ?? string.Empty).TrimStart();
        if (text.Length == 0)
        {
            return (null, Text.T("Files.Name.Empty"));
        }

        if (text.Length > MaxLength)
        {
            return (null, Text.T("Files.Name.TooLong", MaxLength));
        }

        if (text is "." or "..")
        {
            return (null, Text.T("Files.Name.Dots"));
        }

        if (text.Any(c => char.IsControl(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'))
        {
            return (null, Text.T("Files.Name.Characters"));
        }

        if (text.EndsWith(' ') || text.EndsWith('.'))
        {
            return (null, Text.T("Files.Name.End"));
        }

        var stem = text.Split('.')[0].TrimEnd();
        if (Reserved.Contains(stem))
        {
            return (null, Text.T("Files.Name.Reserved", stem));
        }

        return (text, null);
    }
}

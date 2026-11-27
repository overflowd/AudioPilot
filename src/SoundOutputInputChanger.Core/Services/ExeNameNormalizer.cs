namespace SoundOutputInputChanger.Core.Services;

public static class ExeNameNormalizer
{
    public static string Normalize(string? rawExeOrPath)
    {
        if (string.IsNullOrWhiteSpace(rawExeOrPath))
        {
            return string.Empty;
        }

        var trimmed = rawExeOrPath.Trim();
        var fileName = Path.GetFileName(trimmed).Trim();
        if (string.IsNullOrEmpty(fileName))
        {
            return string.Empty;
        }

        var normalized = fileName.ToLowerInvariant();
        if (string.IsNullOrEmpty(Path.GetExtension(normalized)))
        {
            normalized += ".exe";
        }

        return normalized;
    }
}

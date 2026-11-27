using Microsoft.Win32;

namespace SoundOutputInputChanger.App.Services;

public interface IStartupService
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}

public sealed class StartupRegistryService : IStartupService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DefaultValueName = "SoundOutputInputChanger";

    private readonly string _valueName;
    private readonly Func<string?> _executablePathProvider;

    public StartupRegistryService(
        string valueName = DefaultValueName,
        Func<string?>? executablePathProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);
        _valueName = valueName;
        _executablePathProvider = executablePathProvider ?? (() => Environment.ProcessPath);
    }

    public static string FormatRunValue(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        return $"\"{executablePath.Trim()}\" --minimized";
    }

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        var value = key?.GetValue(_valueName) as string;
        return !string.IsNullOrWhiteSpace(value);
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (key is null)
        {
            return;
        }

        if (enabled)
        {
            var executablePath = _executablePathProvider();
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                throw new InvalidOperationException("Unable to determine the current executable path for Windows startup registration.");
            }

            key.SetValue(_valueName, FormatRunValue(executablePath), RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(_valueName, throwOnMissingValue: false);
        }
    }
}

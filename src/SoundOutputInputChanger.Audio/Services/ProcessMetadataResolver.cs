using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SoundOutputInputChanger.Audio.Interop;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Audio.Services;

public sealed record ProcessMetadata(
    int ProcessId,
    string ExeName,
    string? FullPath,
    string DisplayName);

public sealed class ProcessMetadataResolver
{
    private const string UwpFrameHostExe = "applicationframehost.exe";
    private const int InitialPathBufferLength = 512;
    private const int MaxPathBufferLength = 4096;

    private readonly ConcurrentDictionary<string, string> _displayNameCache = new(StringComparer.OrdinalIgnoreCase);

    public ProcessMetadata? ResolveFromProcessId(int pid)
    {
        // PID 0 (System Idle Process), PID 4 (System), and negative PIDs are not normal user processes.
        if (pid <= 4)
        {
            return null;
        }

        IntPtr processHandle = Win32Native.OpenProcess(
            Win32Native.PROCESS_QUERY_LIMITED_INFORMATION,
            bInheritHandle: false,
            unchecked((uint)pid));

        if (processHandle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            string? fullPath = TryQueryProcessImagePath(processHandle);
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return null;
            }

            string exeName = ExeNameNormalizer.Normalize(fullPath);
            if (string.IsNullOrEmpty(exeName))
            {
                return null;
            }

            string displayName = ResolveDisplayName(fullPath, exeName);
            return new ProcessMetadata(pid, exeName, fullPath, displayName);
        }
        finally
        {
            _ = Win32Native.CloseHandle(processHandle);
        }
    }

    public ProcessMetadata? ResolveFromWindowHandle(nint hwnd)
    {
        if (hwnd == 0)
        {
            return null;
        }

        _ = Win32Native.GetWindowThreadProcessId(hwnd, out uint hostPid);
        if (hostPid == 0)
        {
            return null;
        }

        ProcessMetadata? hostMetadata = ResolveFromProcessId(unchecked((int)hostPid));
        if (hostMetadata is null)
        {
            return null;
        }

        if (!string.Equals(hostMetadata.ExeName, UwpFrameHostExe, StringComparison.Ordinal))
        {
            return hostMetadata;
        }

        ProcessMetadata? childMetadata = TryResolveUwpChildProcess(hwnd, hostPid);
        return childMetadata ?? hostMetadata;
    }

    public IReadOnlyList<ProcessMetadata> GetRunningVisibleApps()
    {
        var appsByExe = new Dictionary<string, ProcessMetadata>(StringComparer.Ordinal);

        try
        {
            _ = Win32Native.EnumWindows((hwnd, lParam) =>
            {
                try
                {
                    if (!Win32Native.IsWindowVisible(hwnd))
                    {
                        return true;
                    }

                    if (Win32Native.GetWindowTextLength(hwnd) <= 0)
                    {
                        return true;
                    }

                    int exStyle = Win32Native.GetWindowLong(hwnd, Win32Native.GWL_EXSTYLE);
                    if ((exStyle & Win32Native.WS_EX_TOOLWINDOW) != 0)
                    {
                        return true;
                    }

                    if (IsWindowCloaked(hwnd))
                    {
                        return true;
                    }

                    ProcessMetadata? metadata = ResolveFromWindowHandle(hwnd);
                    if (metadata is null ||
                        string.IsNullOrEmpty(metadata.ExeName) ||
                        string.Equals(metadata.ExeName, UwpFrameHostExe, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    appsByExe.TryAdd(metadata.ExeName, metadata);
                }
                catch
                {
                    // Skip windows belonging to transient or protected processes.
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Return whatever visible apps were collected before any enumeration fault.
        }

        return appsByExe.Values
            .OrderBy(app => app.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(app => app.ExeName, StringComparer.Ordinal)
            .ToArray();
    }

    private ProcessMetadata? TryResolveUwpChildProcess(nint hostHwnd, uint hostPid)
    {
        ProcessMetadata? resolvedChild = null;

        try
        {
            _ = Win32Native.EnumChildWindows(hostHwnd, (childHwnd, lParam) =>
            {
                try
                {
                    _ = Win32Native.GetWindowThreadProcessId(childHwnd, out uint childPid);
                    if (childPid == 0 || childPid == hostPid)
                    {
                        return true;
                    }

                    ProcessMetadata? candidate = ResolveFromProcessId(unchecked((int)childPid));
                    if (candidate is not null &&
                        !string.Equals(candidate.ExeName, UwpFrameHostExe, StringComparison.Ordinal))
                    {
                        resolvedChild = candidate;
                        return false;
                    }
                }
                catch
                {
                    // Ignore inaccessible child windows and keep scanning.
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            return null;
        }

        return resolvedChild;
    }

    private static string? TryQueryProcessImagePath(IntPtr processHandle)
    {
        int capacity = InitialPathBufferLength;
        while (capacity <= MaxPathBufferLength)
        {
            char[] buffer = new char[capacity];
            uint size = (uint)capacity;
            if (Win32Native.QueryFullProcessImageName(processHandle, 0, buffer, ref size))
            {
                return size > 0 ? new string(buffer, 0, (int)size) : null;
            }

            if (Marshal.GetLastWin32Error() != Win32Native.ERROR_INSUFFICIENT_BUFFER)
            {
                return null;
            }

            capacity *= 2;
        }

        return null;
    }

    private string ResolveDisplayName(string fullPath, string exeName)
    {
        return _displayNameCache.GetOrAdd(fullPath, path =>
        {
            try
            {
                FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(versionInfo.FileDescription))
                {
                    return versionInfo.FileDescription.Trim();
                }

                if (!string.IsNullOrWhiteSpace(versionInfo.ProductName))
                {
                    return versionInfo.ProductName.Trim();
                }
            }
            catch
            {
                // Fall back to executable stem if version metadata cannot be read.
            }

            string stem = Path.GetFileNameWithoutExtension(exeName);
            return string.IsNullOrWhiteSpace(stem) ? exeName : stem;
        });
    }

    private static bool IsWindowCloaked(IntPtr hwnd)
    {
        try
        {
            int hr = Win32Native.DwmGetWindowAttribute(
                hwnd,
                Win32Native.DWMWA_CLOAKED,
                out int cloaked,
                sizeof(int));

            return hr == 0 && cloaked != 0;
        }
        catch
        {
            return false;
        }
    }
}

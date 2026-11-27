using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using SoundOutputInputChanger.Core.Engine;
using SoundOutputInputChanger.Core.Services;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace SoundOutputInputChanger.App.Services;

public interface INotificationService
{
    void ShowProfileSwitched(ProfileSwitchedEventArgs args);
}

public sealed class ToastNotificationService : INotificationService
{
    private const string DefaultAppId = "SoundOutputInputChanger";
    private const string DisplayName = "SoundOutputInputChanger";
    private const string ToastTag = "profile-switch";
    private const string ToastGroup = "soic";

    private readonly string _appId;
    private readonly IActivityLog? _activityLog;
    private readonly bool _registerAumid;
    private bool _aumidRegistered;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

    public ToastNotificationService(
        string appId = DefaultAppId,
        IActivityLog? activityLog = null,
        bool registerAumid = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        _appId = appId;
        _activityLog = activityLog;
        _registerAumid = registerAumid;

        if (_registerAumid)
        {
            EnsureAppUserModelIdRegistered();
        }
    }

    public static string GetAumidRegistrySubKey(string appId) =>
        $@"Software\Classes\AppUserModelId\{appId}";

    public static (string Title, string Body) FormatToastText(ProfileSwitchedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var title = $"Profile Switched: {args.ProfileName}";
        var parts = new List<string>(2);

        if (!string.IsNullOrWhiteSpace(args.TriggerExeName))
        {
            parts.Add($"Trigger: {args.TriggerExeName.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(args.ActiveOutputFriendlyName))
        {
            parts.Add($"Output: {args.ActiveOutputFriendlyName.Trim()}");
        }

        string body;
        if (parts.Count > 0)
        {
            body = string.Join(" • ", parts);
        }
        else if (!string.IsNullOrWhiteSpace(args.Reason))
        {
            body = $"Reason: {args.Reason.Trim()}";
        }
        else
        {
            body = "Audio profile updated.";
        }

        return (title, body);
    }

    public void ShowProfileSwitched(ProfileSwitchedEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (_registerAumid && !_aumidRegistered)
        {
            EnsureAppUserModelIdRegistered();
        }

        var (title, body) = FormatToastText(args);
        var escapedTitle = SecurityElement.Escape(title) ?? string.Empty;
        var escapedBody = SecurityElement.Escape(body) ?? string.Empty;

        var xmlPayload =
            $"<toast><visual><binding template=\"ToastGeneric\">" +
            $"<text>{escapedTitle}</text>" +
            $"<text>{escapedBody}</text>" +
            $"</binding></visual></toast>";

        try
        {
            var document = new XmlDocument();
            document.LoadXml(xmlPayload);

            var notification = new ToastNotification(document)
            {
                Tag = ToastTag,
                Group = ToastGroup
            };

            ToastNotificationManager.CreateToastNotifier(_appId).Show(notification);
        }
        catch (Exception ex)
        {
            _activityLog?.Warn($"Failed to show Windows toast notification: {ex.Message}");
        }
    }

    private void EnsureAppUserModelIdRegistered()
    {
        if (_aumidRegistered)
        {
            return;
        }

        try
        {
            var hr = SetCurrentProcessExplicitAppUserModelID(_appId);
            if (hr < 0)
            {
                _activityLog?.Warn($"Failed to set process AppUserModelID '{_appId}' (HRESULT 0x{hr:X8}).");
            }

            using var key = Registry.CurrentUser.CreateSubKey(GetAumidRegistrySubKey(_appId));
            if (key is null)
            {
                _activityLog?.Warn($"Failed to open HKCU AppUserModelID registry key for '{_appId}'.");
                return;
            }

            key.SetValue("DisplayName", DisplayName, RegistryValueKind.String);
            _aumidRegistered = true;
        }
        catch (Exception ex)
        {
            _activityLog?.Warn($"Failed to register Windows toast AppUserModelID '{_appId}': {ex.Message}");
        }
    }
}

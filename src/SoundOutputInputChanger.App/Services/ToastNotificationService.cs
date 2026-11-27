using System.Security;
using SoundOutputInputChanger.Core.Engine;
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
    private const string ToastTag = "profile-switch";
    private const string ToastGroup = "soic";

    private readonly string _appId;

    public ToastNotificationService(string appId = DefaultAppId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);
        _appId = appId;
    }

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
        catch
        {
            // Swallow notification errors cleanly if Windows toast registration is unavailable or disabled.
        }
    }
}

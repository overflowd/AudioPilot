using System.Runtime.InteropServices;

namespace SoundOutputInputChanger.Audio.Interop;

public enum AudioSessionState
{
    Inactive = 0,
    Active = 1,
    Expired = 2
}

public enum AudioSessionDisconnectReason
{
    DisconnectReasonDeviceRemoval = 0,
    DisconnectReasonServerShutdown = 1,
    DisconnectReasonFormatChanged = 2,
    DisconnectReasonSessionLogoff = 3,
    DisconnectReasonSessionDisconnected = 4,
    DisconnectReasonExclusiveModeOverride = 5
}

[ComImport]
[Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ISimpleAudioVolume
{
    [PreserveSig]
    int SetMasterVolume(float fLevel, ref Guid eventContext);

    [PreserveSig]
    int GetMasterVolume(out float pfLevel);

    [PreserveSig]
    int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid eventContext);

    [PreserveSig]
    int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
}

[ComImport]
[Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionEvents
{
    [PreserveSig]
    int OnDisplayNameChanged(
        [MarshalAs(UnmanagedType.LPWStr)] string newDisplayName,
        ref Guid eventContext);

    [PreserveSig]
    int OnIconPathChanged(
        [MarshalAs(UnmanagedType.LPWStr)] string newIconPath,
        ref Guid eventContext);

    [PreserveSig]
    int OnSimpleVolumeChanged(
        float newVolume,
        [MarshalAs(UnmanagedType.Bool)] bool newMute,
        ref Guid eventContext);

    [PreserveSig]
    int OnChannelVolumeChanged(
        uint channelCount,
        IntPtr newChannelVolumeArray,
        uint changedChannel,
        ref Guid eventContext);

    [PreserveSig]
    int OnGroupingParamChanged(
        ref Guid newGroupingParam,
        ref Guid eventContext);

    [PreserveSig]
    int OnStateChanged(AudioSessionState newState);

    [PreserveSig]
    int OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason);
}

[ComImport]
[Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionControl
{
    [PreserveSig]
    int GetState(out AudioSessionState pRetVal);

    [PreserveSig]
    int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

    [PreserveSig]
    int SetDisplayName(
        [MarshalAs(UnmanagedType.LPWStr)] string value,
        ref Guid eventContext);

    [PreserveSig]
    int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

    [PreserveSig]
    int SetIconPath(
        [MarshalAs(UnmanagedType.LPWStr)] string value,
        ref Guid eventContext);

    [PreserveSig]
    int GetGroupingParam(out Guid pRetVal);

    [PreserveSig]
    int SetGroupingParam(ref Guid overrideValue, ref Guid eventContext);

    [PreserveSig]
    int RegisterAudioSessionNotification(IAudioSessionEvents newNotifications);

    [PreserveSig]
    int UnregisterAudioSessionNotification(IAudioSessionEvents newNotifications);
}

[ComImport]
[Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionControl2 : IAudioSessionControl
{
    [PreserveSig]
    new int GetState(out AudioSessionState pRetVal);

    [PreserveSig]
    new int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

    [PreserveSig]
    new int SetDisplayName(
        [MarshalAs(UnmanagedType.LPWStr)] string value,
        ref Guid eventContext);

    [PreserveSig]
    new int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

    [PreserveSig]
    new int SetIconPath(
        [MarshalAs(UnmanagedType.LPWStr)] string value,
        ref Guid eventContext);

    [PreserveSig]
    new int GetGroupingParam(out Guid pRetVal);

    [PreserveSig]
    new int SetGroupingParam(ref Guid overrideValue, ref Guid eventContext);

    [PreserveSig]
    new int RegisterAudioSessionNotification(IAudioSessionEvents newNotifications);

    [PreserveSig]
    new int UnregisterAudioSessionNotification(IAudioSessionEvents newNotifications);

    [PreserveSig]
    int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

    [PreserveSig]
    int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

    [PreserveSig]
    int GetProcessId(out uint pRetVal);

    [PreserveSig]
    int IsSystemSoundsSession();

    [PreserveSig]
    int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
}

[ComImport]
[Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionEnumerator
{
    [PreserveSig]
    int GetCount(out int sessionCount);

    [PreserveSig]
    int GetSession(int sessionCount, out IAudioSessionControl session);
}

[ComImport]
[Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionNotification
{
    [PreserveSig]
    int OnSessionCreated(IAudioSessionControl newSession);
}

[ComImport]
[Guid("BFA971F1-4D5E-40BB-935E-967039BFBEE4")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionManager
{
    [PreserveSig]
    int GetAudioSessionControl(
        IntPtr audioSessionGuid,
        uint streamFlags,
        out IAudioSessionControl sessionControl);

    [PreserveSig]
    int GetSimpleAudioVolume(
        IntPtr audioSessionGuid,
        uint streamFlags,
        out ISimpleAudioVolume audioVolume);
}

[ComImport]
[Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionManager2 : IAudioSessionManager
{
    [PreserveSig]
    new int GetAudioSessionControl(
        IntPtr audioSessionGuid,
        uint streamFlags,
        out IAudioSessionControl sessionControl);

    [PreserveSig]
    new int GetSimpleAudioVolume(
        IntPtr audioSessionGuid,
        uint streamFlags,
        out ISimpleAudioVolume audioVolume);

    [PreserveSig]
    int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);

    [PreserveSig]
    int RegisterSessionNotification(IAudioSessionNotification sessionNotification);

    [PreserveSig]
    int UnregisterSessionNotification(IAudioSessionNotification sessionNotification);

    [PreserveSig]
    int RegisterDuckNotification(
        [MarshalAs(UnmanagedType.LPWStr)] string? sessionId,
        IntPtr duckNotification);

    [PreserveSig]
    int UnregisterDuckNotification(IntPtr duckNotification);
}

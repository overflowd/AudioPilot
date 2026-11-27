using System.Runtime.InteropServices;
using SoundOutputInputChanger.Core.Models;

namespace SoundOutputInputChanger.Audio.Interop;

[ComImport]
[Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPolicyConfig
{
    // 10 undocumented placeholder vtable slots preceding SetDefaultEndpoint.
    [PreserveSig]
    int GetMixFormat(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        out IntPtr ppFormat);

    [PreserveSig]
    int GetDeviceFormat(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        [MarshalAs(UnmanagedType.Bool)] bool bDefault,
        out IntPtr ppFormat);

    [PreserveSig]
    int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);

    [PreserveSig]
    int SetDeviceFormat(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        IntPtr pEndpointFormat,
        IntPtr pMixFormat);

    [PreserveSig]
    int GetProcessingPeriod(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        [MarshalAs(UnmanagedType.Bool)] bool bDefault,
        out long pmftDefaultPeriod,
        out long pmftMinimumPeriod);

    [PreserveSig]
    int SetProcessingPeriod(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        ref long pmftPeriod);

    [PreserveSig]
    int GetShareMode(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        out IntPtr pMode);

    [PreserveSig]
    int SetShareMode(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        IntPtr pMode);

    [PreserveSig]
    int GetPropertyValue(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        [MarshalAs(UnmanagedType.Bool)] bool bFxStore,
        ref PropertyKey key,
        out PropVariant pv);

    [PreserveSig]
    int SetPropertyValue(
        [MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName,
        [MarshalAs(UnmanagedType.Bool)] bool bFxStore,
        ref PropertyKey key,
        ref PropVariant pv);

    [PreserveSig]
    int SetDefaultEndpoint(
        [MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId,
        ERole eRole);

    [PreserveSig]
    int SetEndpointVisibility(
        [MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId,
        [MarshalAs(UnmanagedType.Bool)] bool bVisible);
}

[ComImport]
[Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
public class CPolicyConfigClient
{
}

public sealed class PolicyConfigClient
{
    public void SetDefaultEndpoint(string deviceId, AudioRole role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        object? comObject = null;
        try
        {
            comObject = new CPolicyConfigClient();
            var policyConfig = (IPolicyConfig)comObject;
            int hr = policyConfig.SetDefaultEndpoint(deviceId, MapRole(role));
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
        }
        finally
        {
            if (comObject is not null && Marshal.IsComObject(comObject))
            {
                Marshal.ReleaseComObject(comObject);
            }
        }
    }

    private static ERole MapRole(AudioRole role) => role switch
    {
        AudioRole.Console => ERole.eConsole,
        AudioRole.Multimedia => ERole.eMultimedia,
        AudioRole.Communications => ERole.eCommunications,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported audio role.")
    };
}

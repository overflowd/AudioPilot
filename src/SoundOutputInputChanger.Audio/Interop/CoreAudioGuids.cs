namespace SoundOutputInputChanger.Audio.Interop;

public static class CoreAudioGuids
{
    /// <summary>
    /// Dedicated stable GUID stamped onto every volume and mute write performed by this application
    /// so callback handlers can distinguish self-originated changes from external user changes.
    /// </summary>
    public static readonly Guid EngineEventContext = new("7C6E4B2A-9F31-4D8E-A512-3B8F91C2E407");

    public const string DevInterfaceAudioRender = "{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    public const string DevInterfaceAudioCapture = "{2eef81be-33fa-4800-9670-1cd474972c3f}";

    public static readonly PropertyKey PKEY_Device_FriendlyName =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    public static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    public static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    public static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    public static readonly Guid IID_IAudioSessionManager = new("BFA971F1-4D5E-40BB-935E-967039BFBEE4");
    public static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    public static readonly Guid IID_ISimpleAudioVolume = new("87CE5498-68D6-44E5-9215-6DA47EF883D8");

    public static readonly Guid CLSID_PolicyConfigClient = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    public static readonly Guid IID_IPolicyConfig = new("F8679F50-850A-41CF-9C72-430F290290C8");

    public static readonly Guid IID_IInspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
    public static readonly Guid IID_IAudioPolicyConfigFactoryVariantFor21H2 = new("AB3D4648-E242-459F-B02F-541C70306324");
    public static readonly Guid IID_IAudioPolicyConfigFactoryVariantForDownlevel = new("2A59116D-6C4F-45E0-A74F-707E3FEF9258");
}

using System.Runtime.InteropServices;
using SoundOutputInputChanger.Audio.Interop;
using SoundOutputInputChanger.Core.Models;
using Xunit.Abstractions;

namespace SoundOutputInputChanger.Tests.Audio;

public class CoreAudioInteropTests
{
    private readonly ITestOutputHelper _output;

    public CoreAudioInteropTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void FormatAndExtractDeviceInterfacePath_RoundTripsRenderAndCapture()
    {
        const string renderEndpointId = "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}";
        const string expectedRenderPath =
            @"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}#{e6327cad-dcec-4949-ae8a-991e976a79d2}";

        string formattedRender = AudioPolicyConfigClient.FormatDeviceInterfacePath(renderEndpointId, AudioFlow.Render);
        Assert.Equal(expectedRenderPath, formattedRender);
        Assert.Equal(renderEndpointId, AudioPolicyConfigClient.ExtractEndpointIdFromDeviceInterfacePath(formattedRender));

        const string captureEndpointId = "{0.0.1.00000000}.{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";
        const string expectedCapturePath =
            @"\\?\SWD#MMDEVAPI#{0.0.1.00000000}.{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}#{2eef81be-33fa-4800-9670-1cd474972c3f}";

        string formattedCapture = AudioPolicyConfigClient.FormatDeviceInterfacePath(captureEndpointId, AudioFlow.Capture);
        Assert.Equal(expectedCapturePath, formattedCapture);
        Assert.Equal(captureEndpointId, AudioPolicyConfigClient.ExtractEndpointIdFromDeviceInterfacePath(formattedCapture));

        Assert.Null(AudioPolicyConfigClient.ExtractEndpointIdFromDeviceInterfacePath(null));
        Assert.Null(AudioPolicyConfigClient.ExtractEndpointIdFromDeviceInterfacePath(string.Empty));
        Assert.Null(AudioPolicyConfigClient.ExtractEndpointIdFromDeviceInterfacePath("   "));
    }

    [Fact]
    public void EngineEventContext_IsStableNonEmptyGuid()
    {
        Assert.NotEqual(Guid.Empty, CoreAudioGuids.EngineEventContext);
        Assert.Equal(CoreAudioGuids.EngineEventContext, CoreAudioGuids.EngineEventContext);
    }

    [Fact]
    public void MMDeviceEnumerator_ReadOnlySmoke_ActivatesAndEnumeratesWithoutThrowing()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            int hr = enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active, out collection);
            Assert.True(hr >= 0, $"EnumAudioEndpoints failed with HRESULT 0x{hr:X8}");
            Assert.NotNull(collection);

            hr = collection.GetCount(out uint count);
            Assert.True(hr >= 0, $"GetCount failed with HRESULT 0x{hr:X8}");
            _output.WriteLine($"Active render devices found: {count}");

            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                IPropertyStore? store = null;
                try
                {
                    hr = collection.Item(i, out device);
                    Assert.True(hr >= 0, $"Item({i}) failed with HRESULT 0x{hr:X8}");
                    Assert.NotNull(device);

                    hr = device.GetId(out string deviceId);
                    Assert.True(hr >= 0, $"GetId failed with HRESULT 0x{hr:X8}");
                    Assert.False(string.IsNullOrWhiteSpace(deviceId));

                    hr = device.OpenPropertyStore(Stgm.Read, out store);
                    Assert.True(hr >= 0, $"OpenPropertyStore failed with HRESULT 0x{hr:X8}");
                    Assert.NotNull(store);

                    PropertyKey key = CoreAudioGuids.PKEY_Device_FriendlyName;
                    hr = store.GetValue(ref key, out PropVariant pv);
                    try
                    {
                        Assert.True(hr >= 0, $"GetValue(PKEY_Device_FriendlyName) failed with HRESULT 0x{hr:X8}");
                        string? friendlyName = pv.GetString();
                        _output.WriteLine($"  [{i}] {friendlyName ?? "<null>"} ({deviceId})");
                    }
                    finally
                    {
                        pv.Clear();
                    }
                }
                finally
                {
                    if (store is not null && Marshal.IsComObject(store))
                    {
                        Marshal.ReleaseComObject(store);
                    }

                    if (device is not null && Marshal.IsComObject(device))
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }
            }
        }
        finally
        {
            if (collection is not null && Marshal.IsComObject(collection))
            {
                Marshal.ReleaseComObject(collection);
            }

            if (enumerator is not null && Marshal.IsComObject(enumerator))
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    [Fact]
    public void AudioPolicyConfigClient_ReadOnlySmoke_ProbesWin11FactoryWithoutCrashing()
    {
        using var client = new AudioPolicyConfigClient();
        _output.WriteLine($"AudioPolicyConfigClient IsAvailable={client.IsAvailable}, ActiveVariantName={client.ActiveVariantName ?? "<null>"}");

        Assert.True(client.IsAvailable, "Expected IAudioPolicyConfigFactory to be available on Windows 11 Build 26300.");
        Assert.False(string.IsNullOrWhiteSpace(client.ActiveVariantName));

        string? persistedEndpoint = client.GetPersistedDefaultEndpoint(
            Environment.ProcessId,
            AudioFlow.Render,
            AudioRole.Console);

        _output.WriteLine($"Current process ({Environment.ProcessId}) persisted Render/Console endpoint: {persistedEndpoint ?? "<System Default>"}");
    }

    [Fact]
    public void AudioPolicyConfigClient_Dispose_IsIdempotentAndRejectsSubsequentCalls()
    {
        var client = new AudioPolicyConfigClient();

        client.Dispose();
        client.Dispose();

        Assert.False(client.IsAvailable);
        Assert.Throws<ObjectDisposedException>(() =>
            client.GetPersistedDefaultEndpoint(Environment.ProcessId, AudioFlow.Render, AudioRole.Console));
        Assert.Throws<ObjectDisposedException>(() =>
            client.SetPersistedDefaultEndpoint(Environment.ProcessId, AudioFlow.Render, AudioRole.Console, null));
    }
}

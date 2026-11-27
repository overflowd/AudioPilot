using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SoundOutputInputChanger.Core.Models;

namespace SoundOutputInputChanger.Audio.Interop;

/// <summary>
/// Isolated WinRT COM client for the undocumented <c>Windows.Media.Internal.AudioPolicyConfig</c>
/// activation factory. Uses raw vtable invocation via <c>RoGetActivationFactory</c> and
/// <c>Marshal.QueryInterface</c> because .NET 9 does not support <c>ComInterfaceType.InterfaceIsIInspectable</c>.
/// Intentionally never exposes or invokes <c>ClearAllPersistedApplicationDefaultEndpoints</c>.
/// </summary>
public sealed class AudioPolicyConfigClient : IDisposable
{
    private const string ActivatableClassId = "Windows.Media.Internal.AudioPolicyConfig";
    private const string DeviceInterfacePrefix = @"\\?\SWD#MMDEVAPI#";

    private const int HRESULT_E_INVALIDARG = unchecked((int)0x80070057);
    private const int HRESULT_ERROR_NOT_FOUND = unchecked((int)0x80070490);
    private const int HRESULT_CO_E_NOTINITIALIZED = unchecked((int)0x800401F0);
    private const int RO_INIT_MULTITHREADED = 1;

    // Vtable layout for IInspectable-derived IAudioPolicyConfigFactory variants:
    // Slots 0..2:  IUnknown (QueryInterface, AddRef, Release)
    // Slots 3..5:  IInspectable (GetIids, GetRuntimeClassName, GetTrustLevel)
    // Slots 6..24: 19 preceding internal methods (same offset on both 21H2 and Downlevel IIDs)
    // Slot 25:     SetPersistedDefaultAudioEndpoint
    // Slot 26:     GetPersistedDefaultAudioEndpoint
    private const int SlotSetPersistedDefaultAudioEndpoint = 6 + 19;
    private const int SlotGetPersistedDefaultAudioEndpoint = 6 + 20;

    private static readonly VariantDescriptor[] ProbeOrder =
    [
        new(
            "IAudioPolicyConfigFactoryVariantFor21H2",
            CoreAudioGuids.IID_IAudioPolicyConfigFactoryVariantFor21H2,
            SlotSetPersistedDefaultAudioEndpoint,
            SlotGetPersistedDefaultAudioEndpoint),
        new(
            "IAudioPolicyConfigFactoryVariantForDownlevel",
            CoreAudioGuids.IID_IAudioPolicyConfigFactoryVariantForDownlevel,
            SlotSetPersistedDefaultAudioEndpoint,
            SlotGetPersistedDefaultAudioEndpoint)
    ];

    private readonly SafeComFactoryHandle? _factoryHandle;
    private readonly SetPersistedDefaultAudioEndpointDelegate? _setPersistedDefaultAudioEndpoint;
    private readonly GetPersistedDefaultAudioEndpointDelegate? _getPersistedDefaultAudioEndpoint;
    private int _disposed;

    public bool IsAvailable =>
        Volatile.Read(ref _disposed) == 0 &&
        _factoryHandle is { IsInvalid: false, IsClosed: false };

    public string? ActiveVariantName { get; }

    public AudioPolicyConfigClient()
    {
        if (TryProbeFactory(
                out IntPtr factoryPtr,
                out string? variantName,
                out SetPersistedDefaultAudioEndpointDelegate? setFn,
                out GetPersistedDefaultAudioEndpointDelegate? getFn))
        {
            _factoryHandle = new SafeComFactoryHandle(factoryPtr);
            ActiveVariantName = variantName;
            _setPersistedDefaultAudioEndpoint = setFn;
            _getPersistedDefaultAudioEndpoint = getFn;
        }
    }

    public string? GetPersistedDefaultEndpoint(int processId, AudioFlow flow, AudioRole role)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        SafeComFactoryHandle? factoryHandle = _factoryHandle;
        GetPersistedDefaultAudioEndpointDelegate? getFn = _getPersistedDefaultAudioEndpoint;
        if (factoryHandle is null || getFn is null)
        {
            return null;
        }

        bool addedRef = false;
        IntPtr hstring = IntPtr.Zero;
        try
        {
            factoryHandle.DangerousAddRef(ref addedRef);
            IntPtr factoryPtr = factoryHandle.DangerousGetHandle();

            int hr = getFn(
                factoryPtr,
                unchecked((uint)processId),
                MapFlow(flow),
                MapRole(role),
                out hstring);

            // Windows returns E_INVALIDARG (0x80070057) when a process has no audio policy entry
            // ("PROCESS_NO_AUDIO") and ERROR_NOT_FOUND (0x80070490) when no persisted endpoint exists.
            if (hr == HRESULT_E_INVALIDARG || hr == HRESULT_ERROR_NOT_FOUND)
            {
                return null;
            }

            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            if (hstring == IntPtr.Zero)
            {
                return null;
            }

            IntPtr rawBuffer = WindowsGetStringRawBuffer(hstring, out uint length);
            if (rawBuffer == IntPtr.Zero || length == 0)
            {
                return null;
            }

            string rawPath = Marshal.PtrToStringUni(rawBuffer, checked((int)length));
            return ExtractEndpointIdFromDeviceInterfacePath(rawPath);
        }
        catch (ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(AudioPolicyConfigClient));
        }
        finally
        {
            if (hstring != IntPtr.Zero)
            {
                _ = WindowsDeleteString(hstring);
            }

            if (addedRef)
            {
                factoryHandle.DangerousRelease();
            }
        }
    }

    public void SetPersistedDefaultEndpoint(int processId, AudioFlow flow, AudioRole role, string? endpointId)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        SafeComFactoryHandle? factoryHandle = _factoryHandle;
        SetPersistedDefaultAudioEndpointDelegate? setFn = _setPersistedDefaultAudioEndpoint;
        if (factoryHandle is null || setFn is null)
        {
            throw new InvalidOperationException("IAudioPolicyConfigFactory is not available on this Windows version.");
        }

        bool addedRef = false;
        IntPtr hstring = IntPtr.Zero;
        try
        {
            factoryHandle.DangerousAddRef(ref addedRef);
            IntPtr factoryPtr = factoryHandle.DangerousGetHandle();

            if (!string.IsNullOrWhiteSpace(endpointId))
            {
                string deviceInterfacePath = FormatDeviceInterfacePath(endpointId, flow);
                int createHr = WindowsCreateString(
                    deviceInterfacePath,
                    checked((uint)deviceInterfacePath.Length),
                    out hstring);

                if (createHr < 0)
                {
                    Marshal.ThrowExceptionForHR(createHr);
                }
            }

            int hr = setFn(
                factoryPtr,
                unchecked((uint)processId),
                MapFlow(flow),
                MapRole(role),
                hstring);

            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
        }
        catch (ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(AudioPolicyConfigClient));
        }
        finally
        {
            if (hstring != IntPtr.Zero)
            {
                _ = WindowsDeleteString(hstring);
            }

            if (addedRef)
            {
                factoryHandle.DangerousRelease();
            }
        }
    }

    public static string FormatDeviceInterfacePath(string endpointId, AudioFlow flow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointId);

        string trimmed = endpointId.Trim();
        if (trimmed.StartsWith(DeviceInterfacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        string interfaceGuid = flow switch
        {
            AudioFlow.Render => CoreAudioGuids.DevInterfaceAudioRender,
            AudioFlow.Capture => CoreAudioGuids.DevInterfaceAudioCapture,
            _ => throw new ArgumentOutOfRangeException(nameof(flow), flow, "Unsupported audio flow.")
        };

        return $"{DeviceInterfacePrefix}{trimmed}#{interfaceGuid}";
    }

    public static string? ExtractEndpointIdFromDeviceInterfacePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        string trimmed = rawPath.Trim();
        if (trimmed.StartsWith(DeviceInterfacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            string remainder = trimmed[DeviceInterfacePrefix.Length..];
            int trailingSeparator = remainder.IndexOf('#');
            string endpointId = trailingSeparator >= 0 ? remainder[..trailingSeparator] : remainder;
            return string.IsNullOrWhiteSpace(endpointId) ? null : endpointId;
        }

        return trimmed;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _factoryHandle?.Dispose();
    }

    private static bool TryProbeFactory(
        out IntPtr factoryPtr,
        out string? variantName,
        out SetPersistedDefaultAudioEndpointDelegate? setDelegate,
        out GetPersistedDefaultAudioEndpointDelegate? getDelegate)
    {
        factoryPtr = IntPtr.Zero;
        variantName = null;
        setDelegate = null;
        getDelegate = null;

        IntPtr classIdHString = IntPtr.Zero;
        IntPtr inspectablePtr = IntPtr.Zero;
        try
        {
            int createHr = WindowsCreateString(
                ActivatableClassId,
                checked((uint)ActivatableClassId.Length),
                out classIdHString);

            if (createHr < 0 || classIdHString == IntPtr.Zero)
            {
                return false;
            }

            Guid inspectableIid = CoreAudioGuids.IID_IInspectable;
            int activateHr = RoGetActivationFactory(classIdHString, ref inspectableIid, out inspectablePtr);
            if (activateHr == HRESULT_CO_E_NOTINITIALIZED)
            {
                // Ensure the process has an active WinRT/COM apartment before retrying activation.
                _ = RoInitialize(RO_INIT_MULTITHREADED);
                activateHr = RoGetActivationFactory(classIdHString, ref inspectableIid, out inspectablePtr);
            }

            if (activateHr < 0 || inspectablePtr == IntPtr.Zero)
            {
                return false;
            }

            foreach (VariantDescriptor variant in ProbeOrder)
            {
                Guid iid = variant.Iid;
                int qiHr = Marshal.QueryInterface(inspectablePtr, in iid, out IntPtr candidatePtr);
                if (qiHr >= 0 && candidatePtr != IntPtr.Zero)
                {
                    IntPtr vtablePtr = Marshal.ReadIntPtr(candidatePtr);
                    IntPtr setFnPtr = Marshal.ReadIntPtr(vtablePtr, variant.SetSlot * IntPtr.Size);
                    IntPtr getFnPtr = Marshal.ReadIntPtr(vtablePtr, variant.GetSlot * IntPtr.Size);

                    if (setFnPtr == IntPtr.Zero || getFnPtr == IntPtr.Zero)
                    {
                        Marshal.Release(candidatePtr);
                        continue;
                    }

                    factoryPtr = candidatePtr;
                    variantName = variant.Name;
                    setDelegate = Marshal.GetDelegateForFunctionPointer<SetPersistedDefaultAudioEndpointDelegate>(setFnPtr);
                    getDelegate = Marshal.GetDelegateForFunctionPointer<GetPersistedDefaultAudioEndpointDelegate>(getFnPtr);
                    return true;
                }
            }

            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            if (inspectablePtr != IntPtr.Zero)
            {
                Marshal.Release(inspectablePtr);
            }

            if (classIdHString != IntPtr.Zero)
            {
                _ = WindowsDeleteString(classIdHString);
            }
        }
    }

    private static EDataFlow MapFlow(AudioFlow flow) => flow switch
    {
        AudioFlow.Render => EDataFlow.eRender,
        AudioFlow.Capture => EDataFlow.eCapture,
        _ => throw new ArgumentOutOfRangeException(nameof(flow), flow, "Unsupported audio flow.")
    };

    private static ERole MapRole(AudioRole role) => role switch
    {
        AudioRole.Console => ERole.eConsole,
        AudioRole.Multimedia => ERole.eMultimedia,
        AudioRole.Communications => ERole.eCommunications,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported audio role.")
    };

    private sealed class SafeComFactoryHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeComFactoryHandle(IntPtr comPointer)
            : base(ownsHandle: true)
        {
            SetHandle(comPointer);
        }

        protected override bool ReleaseHandle()
        {
            if (handle != IntPtr.Zero)
            {
                Marshal.Release(handle);
            }

            return true;
        }
    }

    private readonly record struct VariantDescriptor(
        string Name,
        Guid Iid,
        int SetSlot,
        int GetSlot);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetPersistedDefaultAudioEndpointDelegate(
        IntPtr thisPtr,
        uint processId,
        EDataFlow flow,
        ERole role,
        IntPtr deviceIdHString);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPersistedDefaultAudioEndpointDelegate(
        IntPtr thisPtr,
        uint processId,
        EDataFlow flow,
        ERole role,
        out IntPtr deviceIdHString);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(
        IntPtr activatableClassId,
        ref Guid iid,
        out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
        uint length,
        out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}

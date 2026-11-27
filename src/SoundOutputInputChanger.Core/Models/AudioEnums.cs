namespace SoundOutputInputChanger.Core.Models;

public enum AudioFlow
{
    Render,
    Capture
}

public enum AudioRole
{
    Console,
    Multimedia,
    Communications
}

public enum RoleScope
{
    Both,
    MultimediaOnly,
    CommunicationsOnly,
    SeparatePerRole
}

public enum TriggerMode
{
    ProcessRunning,
    ForegroundWindow,
    ActiveAudioSession
}

public enum RevertMode
{
    DefaultProfile,
    PreviousSnapshot
}

public enum DeviceTargetMode
{
    Unchanged,
    SetDevice
}

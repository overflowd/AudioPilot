using System.Text.Json.Serialization;

namespace SoundOutputInputChanger.Core.Models;

public sealed class AutomationRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public int PriorityOrder { get; set; }
    public string TargetExeName { get; set; } = string.Empty;
    public TriggerMode TriggerMode { get; set; } = TriggerMode.ProcessRunning;
    public Guid ProfileId { get; set; }

    [JsonConstructor]
    public AutomationRule()
    {
    }

    public AutomationRule(
        Guid id,
        string name,
        bool enabled,
        int priorityOrder,
        string targetExeName,
        TriggerMode triggerMode,
        Guid profileId)
    {
        Id = id;
        Name = name;
        Enabled = enabled;
        PriorityOrder = priorityOrder;
        TargetExeName = targetExeName;
        TriggerMode = triggerMode;
        ProfileId = profileId;
    }
}

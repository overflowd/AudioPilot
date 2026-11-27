using SoundOutputInputChanger.Core.Models;
using SoundOutputInputChanger.Core.Services;

namespace SoundOutputInputChanger.Core.Engine;

public sealed class TriggerStateStore
{
    private readonly Lock _gate = new();
    private HashSet<string> _runningExes = new(StringComparer.Ordinal);
    private string _foregroundExe = string.Empty;
    private HashSet<string> _activeAudioSessions = new(StringComparer.Ordinal);

    public void UpdateRunningExes(IEnumerable<string> exeNames)
    {
        ArgumentNullException.ThrowIfNull(exeNames);
        var normalized = NormalizeSet(exeNames);
        lock (_gate)
        {
            _runningExes = normalized;
        }
    }

    public void UpdateForegroundExe(string? exeName)
    {
        var normalized = ExeNameNormalizer.Normalize(exeName);
        lock (_gate)
        {
            _foregroundExe = normalized;
        }
    }

    public void UpdateActiveAudioSessions(IEnumerable<string> activeRenderOrCaptureExes)
    {
        ArgumentNullException.ThrowIfNull(activeRenderOrCaptureExes);
        var normalized = NormalizeSet(activeRenderOrCaptureExes);
        lock (_gate)
        {
            _activeAudioSessions = normalized;
        }
    }

    public bool IsRuleMatched(AutomationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);

        var target = ExeNameNormalizer.Normalize(rule.TargetExeName);
        if (string.IsNullOrEmpty(target))
        {
            return false;
        }

        lock (_gate)
        {
            return rule.TriggerMode switch
            {
                TriggerMode.ProcessRunning => _runningExes.Contains(target),
                TriggerMode.ForegroundWindow => string.Equals(_foregroundExe, target, StringComparison.Ordinal),
                TriggerMode.ActiveAudioSession => _activeAudioSessions.Contains(target),
                _ => false
            };
        }
    }

    private static HashSet<string> NormalizeSet(IEnumerable<string> exeNames)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in exeNames)
        {
            var normalized = ExeNameNormalizer.Normalize(raw);
            if (!string.IsNullOrEmpty(normalized))
            {
                set.Add(normalized);
            }
        }

        return set;
    }
}

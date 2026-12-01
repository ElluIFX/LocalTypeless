using LocalTypeless.Core;

namespace LocalTypeless.InputHost;

internal sealed class RecordingGesture(TriggerMode mode, int holdThresholdMilliseconds, bool released)
{
    private bool _released = released;
    public bool ShouldFinish(bool down, TimeSpan elapsed)
    {
        if (mode == TriggerMode.Toggle) return down;
        if (down) return _released && mode == TriggerMode.Hybrid;
        if (_released) return false;
        _released = true;
        return mode == TriggerMode.Hold || mode == TriggerMode.Hybrid && elapsed >= TimeSpan.FromMilliseconds(holdThresholdMilliseconds);
    }
}

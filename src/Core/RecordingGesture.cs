namespace OpenTypeless.Core;

public sealed class RecordingGesture(TriggerMode mode, int holdThresholdMilliseconds = 350)
{
    private bool _released;
    public bool ShouldFinish(bool down, TimeSpan elapsed)
    {
        if (down) return _released && mode is TriggerMode.Toggle or TriggerMode.Hybrid;
        if (_released) return false;
        _released = true;
        return mode == TriggerMode.Hold || mode == TriggerMode.Hybrid && elapsed >= TimeSpan.FromMilliseconds(holdThresholdMilliseconds);
    }
}

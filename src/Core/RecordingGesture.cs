namespace LocalTypeless.Core;

public sealed class RecordingGesture(TriggerMode mode, int holdThresholdMilliseconds = AppSettings.DefaultHoldThresholdMilliseconds)
{
    private bool _released;
    public bool ShouldFinish(bool down, TimeSpan elapsed)
    {
        if (mode == TriggerMode.Toggle) return down;
        if (down) return _released && mode == TriggerMode.Hybrid;
        if (_released) return false;
        _released = true;
        return mode == TriggerMode.Hold || mode == TriggerMode.Hybrid && elapsed >= TimeSpan.FromMilliseconds(holdThresholdMilliseconds);
    }
}

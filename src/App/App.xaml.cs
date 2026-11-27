using Microsoft.UI.Xaml;

namespace OpenTypeless;

public partial class App : Application
{
    private MainWindow? _window;
    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _activationWait;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\OpenTypeless.Activate", out var first);
        if (!first)
        {
            _activate.Set();
            Exit();
            return;
        }
        _window = new MainWindow();
        _window.Closed += (_, _) =>
        {
            _activationWait?.Unregister(null);
            _activate.Dispose();
        };
        _activationWait = ThreadPool.RegisterWaitForSingleObject(_activate,
            (_, _) => _window.DispatcherQueue.TryEnqueue(_window.Reveal), null, Timeout.Infinite, false);
        _window.Activate();
    }
}

using Microsoft.UI.Xaml;

namespace OpenTypeless.DesktopChecks;

public sealed partial class App : Application
{
    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try { await Program.RunWinUiAsync(); }
        catch (Exception exception) { Console.Error.WriteLine(exception); }
        finally { Exit(); }
    }
}

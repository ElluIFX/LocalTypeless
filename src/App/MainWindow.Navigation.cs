using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using LocalTypeless.Core;
using Windows.UI.ViewManagement;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private enum Destination { Dictation, Speech, Roles, Services, Vocabulary, LiveTranscription, Subtitles, Settings, About }

    private sealed record DestinationPage(Destination Id, string TitleKey, string Icon, Func<UIElement> Render,
        bool InFooter = false, Func<UIElement>? CreateAction = null, Func<bool>? CanEdit = null, Action? Refresh = null,
        string? SubtitleKey = null);

    private readonly Dictionary<Destination, NavigationViewItem> _navigationItems = [];
    private readonly UISettings _navigationAppearance = new();
    private Storyboard? _pageTransition;
    private DestinationPage? _selectedPage;
    private Destination CurrentDestination => _selectedPage?.Id ?? Destination.Dictation;

    private void RegisterDestinations()
    {
        bool CanEditRoles() => _active is null && !_retrying;

        DestinationPage[] pages =
        [
            new(Destination.Dictation, "Settings.NavDictation", "\uE80F", () => _home,
                SubtitleKey: "Settings.PageSubtitleDictation"),
            new(Destination.Speech, "Settings.NavSpeech", "\uE720", () => _speechView, Refresh: RefreshSettings,
                SubtitleKey: "Settings.PageSubtitleSpeech"),
            new(Destination.Roles, "Settings.NavRoles", "\uE716", BuildRoles,
                CreateAction: () => EditorAction(L10n.Get("Editor.AddRole"), () => EditRoleAsync(null), accent: true),
                CanEdit: CanEditRoles, SubtitleKey: "Settings.PageSubtitleRoles"),
            new(Destination.Services, "Settings.NavProviders", "\uE909", BuildProviders,
                CreateAction: () => EditorAction(L10n.Get("Editor.AddService"), () => EditProviderAsync(null), accent: true),
                CanEdit: CanEditRoles, SubtitleKey: "Settings.PageSubtitleProviders"),
            new(Destination.Vocabulary, "Settings.NavVocabulary", "\uE8F1", BuildWords,
                SubtitleKey: "Settings.PageSubtitleVocabulary"),
            new(Destination.LiveTranscription, "Desktop.LiveNavigation", "\uED1F", () => _liveView,
                Refresh: RefreshLiveTranscription, SubtitleKey: "Desktop.LiveSubtitle"),
            new(Destination.Subtitles, "Settings.NavSubtitles", "\uE8B2", () => _files,
                SubtitleKey: "Settings.PageSubtitleSubtitles"),
            new(Destination.Settings, "Settings.NavSettings", "\uE713", () => _settingsView, InFooter: true, Refresh: RefreshSettings,
                SubtitleKey: "Settings.PageSubtitleSettings"),
            new(Destination.About, "Settings.NavAbout", "\uE946", BuildAbout, InFooter: true,
                SubtitleKey: "Settings.PageSubtitleAbout")
        ];
        foreach (var page in pages)
        {
            var item = new NavigationViewItem { Tag = page, Content = L10n.Get(page.TitleKey), Icon = new FontIcon { Glyph = page.Icon } };
            AutomationProperties.SetAutomationId(item, $"Nav.{page.Id}");
            _navigationItems.Add(page.Id, item);
            (page.InFooter ? Nav.FooterMenuItems : Nav.MenuItems).Add(item);
        }
    }

    private void ShowDestination(Destination destination) => Nav.SelectedItem = _navigationItems[destination];

    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not DestinationPage page) return;
        var animate = _selectedPage is not null && _selectedPage.Id != page.Id;
        _selectedPage = page;
        if (!_persistentGlobalWarning) Inform("");
        PageTitle.Text = L10n.Get(page.TitleKey);
        var subtitle = page.SubtitleKey is { } key ? L10n.Get(key) : "";
        PageSubtitle.Text = subtitle;
        PageSubtitle.Visibility = subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshPage();
        if (animate) AnimatePageEntrance();
    }

    private void AnimatePageEntrance()
    {
        _pageTransition?.Stop();
        if (!_navigationAppearance.AnimationsEnabled)
        {
            Surface.Opacity = 1;
            SurfaceTransform.Y = 0;
            return;
        }
        Surface.Opacity = 0;
        SurfaceTransform.Y = 8;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = ease
        };
        Storyboard.SetTarget(fade, Surface);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation
        {
            From = 8,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(260)),
            EasingFunction = ease
        };
        Storyboard.SetTarget(slide, SurfaceTransform);
        Storyboard.SetTargetProperty(slide, "Y");
        var storyboard = new Storyboard();
        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        _pageTransition = storyboard;
        storyboard.Begin();
    }

    private void RefreshPage()
    {
        if (_selectedPage is not { } page) return;
        PageAction.Content = page.CreateAction?.Invoke();
        PageAction.Visibility = PageAction.Content is null ? Visibility.Collapsed : Visibility.Visible;
        Surface.Content = page.Render();
        RefreshHome();
        page.Refresh?.Invoke();
    }

    private void UpdatePageActionState()
    {
        bool canEdit = _selectedPage?.CanEdit?.Invoke() ?? true;
        Surface.IsEnabled = canEdit;
        PageAction.IsEnabled = !_quitting && canEdit;
    }
}

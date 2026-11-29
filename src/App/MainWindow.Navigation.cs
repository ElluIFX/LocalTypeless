using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private enum Destination { Dictation, Speech, Roles, Services, Vocabulary, Subtitles, Settings, About }

    private sealed record DestinationPage(Destination Id, string TitleKey, string Icon, Func<UIElement> Render,
        bool InFooter = false, Func<UIElement>? CreateAction = null, Func<bool>? CanEdit = null, Action? Refresh = null);

    private readonly Dictionary<Destination, NavigationViewItem> _navigationItems = [];
    private DestinationPage? _selectedPage;
    private Destination CurrentDestination => _selectedPage?.Id ?? Destination.Dictation;

    private void RegisterDestinations()
    {
        bool CanEditRoles() => _active is null && !_retrying;

        DestinationPage[] pages =
        [
            new(Destination.Dictation, "Settings.NavDictation", "\uE720", () => _home),
            new(Destination.Speech, "Settings.NavSpeech", "\uE8D6", () => _speechView, Refresh: RefreshSettings),
            new(Destination.Roles, "Settings.NavRoles", "\uE716", BuildRoles,
                CreateAction: () => EditorAction(L10n.Get("Editor.AddRole"), () => EditRoleAsync(null), accent: true), CanEdit: CanEditRoles),
            new(Destination.Services, "Settings.NavProviders", "\uE909", BuildProviders,
                CreateAction: () => EditorAction(L10n.Get("Editor.AddService"), () => EditProviderAsync(null), accent: true), CanEdit: CanEditRoles),
            new(Destination.Vocabulary, "Settings.NavVocabulary", "\uE8F1", BuildWords),
            new(Destination.Subtitles, "Settings.NavSubtitles", "\uE8B2", () => _files),
            new(Destination.Settings, "Settings.NavSettings", "\uE713", () => _settingsView, InFooter: true, Refresh: RefreshSettings),
            new(Destination.About, "Settings.NavAbout", "\uE946", BuildAbout, InFooter: true)
        ];
        foreach (var page in pages)
        {
            var item = new NavigationViewItem { Tag = page, Content = L10n.Get(page.TitleKey), Icon = new FontIcon { Glyph = page.Icon } };
            _navigationItems.Add(page.Id, item);
            (page.InFooter ? Nav.FooterMenuItems : Nav.MenuItems).Add(item);
        }
    }

    private void ShowDestination(Destination destination) => Nav.SelectedItem = _navigationItems[destination];

    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not DestinationPage page) return;
        _selectedPage = page;
        Inform("");
        PageTitle.Text = L10n.Get(page.TitleKey);
        RefreshPage();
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

using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using LocalTypeless.Core;
using LocalTypeless.Desktop;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private const int HistoryPageSize = 12;
    private readonly DictationHistoryStore _history = new(DataDirectory);
    private DispatcherQueueTimer? _historyMaintenance;
    private Task _historyPolicyUpdate = Task.CompletedTask;
    private CancellationTokenSource? _historyQuery;
    private int _historyPage;
    private bool _updatingHistoryDates;

    private void SetupHistory()
    {
        _home.HistoryDate.Language = CultureInfo.CurrentUICulture.Name;
        _home.HistoryDate.Date = new DateTimeOffset(DateTime.Today);
        _home.HistoryDate.DateChanged += (_, _) =>
        {
            if (_updatingHistoryDates) return;
            UpdateHistoryDateButtons();
            _historyPage = 0;
            _ = LoadHistoryAsync();
        };
        _home.PreviousHistoryDate.Click += (_, _) => MoveHistoryDate(-1);
        _home.NextHistoryDate.Click += (_, _) => MoveHistoryDate(1);
        _home.AllHistoryDates.Click += (_, _) =>
        {
            if (_home.HistoryDate.Date is not null) _home.HistoryDate.Date = null;
            else _home.AllHistoryDates.IsChecked = true;
        };
        _home.TodayHistoryDate.Click += (_, _) =>
        {
            var today = DateTime.Today;
            if (_home.HistoryDate.Date?.Date != today) _home.HistoryDate.Date = new DateTimeOffset(today);
            else _home.TodayHistoryDate.IsChecked = true;
        };
        _home.HistoryClearSearch.Click += (_, _) => _home.HistorySearch.Text = "";
        _home.HistoryShowAllDates.Click += (_, _) => _home.HistoryDate.Date = null;
        _home.HistorySearch.TextChanged += (_, _) =>
        {
            _historyPage = 0;
            _ = LoadHistoryAsync(debounce: true);
        };
        _home.HistorySearch.QuerySubmitted += (_, _) => _ = LoadHistoryAsync();
        _home.PreviousHistoryPage.Click += (_, _) =>
        {
            _historyPage--;
            _ = LoadHistoryAsync();
        };
        _home.NextHistoryPage.Click += (_, _) =>
        {
            _historyPage++;
            _ = LoadHistoryAsync();
        };
        _home.HistoryCopyRequested += (button, text) => button.CopyText(text, _hwnd);
        _home.Loaded += (_, _) =>
        {
            UpdateHistoryDateBounds();
            _ = LoadHistoryAsync();
        };
        _home.Unloaded += (_, _) => _historyQuery?.Cancel();
        _historyMaintenance = DispatcherQueue.CreateTimer();
        _historyMaintenance.Interval = TimeSpan.FromMinutes(15);
        _historyMaintenance.Tick += (_, _) => _ = PruneHistoryAsync();
        ApplyHistoryRetention();
    }

    private void ApplyHistoryRetention()
    {
        _history.Retention = Settings.DictationHistoryRetention;
        var enabled = _history.Retention != HistoryRetention.Off;
        _home.HistorySection.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        _historyPage = 0;
        if (enabled)
        {
            _historyMaintenance?.Start();
            UpdateHistoryDateBounds();
        }
        else
        {
            _historyMaintenance?.Stop();
            _historyQuery?.Cancel();
            _home.HistoryItems.ItemsSource = null;
        }
        _historyPolicyUpdate = PruneHistoryAsync();
    }

    private async Task PruneHistoryAsync()
    {
        try { await Task.Run(_history.Prune); }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("history.prune", exception);
            if (!_quitting)
            {
                _historyMaintenance?.Start();
                Inform(L10n.Get("Settings.HistoryCleanupFailed"), InfoBarSeverity.Warning);
            }
            return;
        }
        if (_quitting) return;
        if (_history.Retention == HistoryRetention.Off)
        {
            _historyMaintenance?.Stop();
            return;
        }
        UpdateHistoryDateBounds();
        await LoadHistoryAsync();
    }

    private void UpdateHistoryDateBounds()
    {
        if (_history.Retention == HistoryRetention.Off) return;
        var picker = _home.HistoryDate;
        var minimum = DictationHistoryStore.Cutoff(_history.Retention, DateTimeOffset.UtcNow).LocalDateTime.Date;
        var maximum = DateTime.Today;
        _updatingHistoryDates = true;
        try
        {
            picker.MaxDate = new DateTimeOffset(maximum);
            picker.MinDate = new DateTimeOffset(minimum);
            if (picker.Date is { } selected && (selected.Date < minimum || selected.Date > maximum))
            {
                picker.Date = new DateTimeOffset(selected.Date < minimum ? minimum : maximum);
                _historyPage = 0;
            }
        }
        finally { _updatingHistoryDates = false; }
        UpdateHistoryDateButtons();
    }

    private void UpdateHistoryDateButtons()
    {
        var picker = _home.HistoryDate;
        _home.PreviousHistoryDate.IsEnabled = picker.Date is { } date && date.Date > picker.MinDate.Date;
        _home.NextHistoryDate.IsEnabled = picker.Date is { } selected && selected.Date < picker.MaxDate.Date;
        _home.AllHistoryDates.IsChecked = picker.Date is null;
        _home.TodayHistoryDate.IsChecked = picker.Date?.Date == DateTime.Today;
        _home.HistoryScopeLabel.Text = picker.Date is { } current
            ? L10n.Get("Settings.HistoryShowingDate", current.LocalDateTime.ToString("d", CultureInfo.CurrentCulture))
            : L10n.Get("Settings.HistoryShowingAll");
    }

    private void MoveHistoryDate(int days)
    {
        if (_home.HistoryDate.Date is { } current)
            _home.HistoryDate.Date = new DateTimeOffset(current.Date.AddDays(days));
    }

    private async Task LoadHistoryAsync(bool debounce = false)
    {
        _historyQuery?.Cancel();
        if (_quitting || !_home.IsLoaded || _history.Retention == HistoryRetention.Off) return;

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _historyQuery = operation;
        var token = operation.Token;
        DateOnly? date = _home.HistoryDate.Date is { } selected ? DateOnly.FromDateTime(selected.Date) : null;
        var search = _home.HistorySearch.Text.Trim();
        var page = _historyPage;
        _home.PreviousHistoryPage.IsEnabled = _home.NextHistoryPage.IsEnabled = false;
        try
        {
            if (debounce) await Task.Delay(200, token);
            var entries = await Task.Run(() => _history.Query(date, search, page * HistoryPageSize, HistoryPageSize + 1, token), token);
            token.ThrowIfCancellationRequested();
            var more = entries.Count > HistoryPageSize;
            _home.HistoryItems.ItemsSource = entries.Take(HistoryPageSize).Select((entry, index) =>
                new HistoryRow(entry.RecordedAt.LocalDateTime.ToString(date is null ? "g" : "t", CultureInfo.CurrentCulture),
                    entry.Text, ShowDivider: index > 0)).ToArray();
            _home.HistoryScroll.ChangeView(null, 0, null, disableAnimation: true);
            _home.HistoryPager.Visibility = page > 0 || more ? Visibility.Visible : Visibility.Collapsed;
            _home.PreviousHistoryPage.IsEnabled = page > 0;
            _home.NextHistoryPage.IsEnabled = more;
            SetHistoryStatus(entries.Count == 0
                ? L10n.Get(search.Length == 0 ? "Settings.EmptyHistory" : "Settings.NoHistoryMatches") : "",
                canClearSearch: search.Length > 0, canShowAllDates: date is not null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("history.query", exception);
            if (!token.IsCancellationRequested)
            {
                _home.HistoryItems.ItemsSource = null;
                _home.HistoryPager.Visibility = Visibility.Collapsed;
                SetHistoryStatus(L10n.Get("Settings.HistoryReadFailed"));
            }
        }
        finally
        {
            if (_historyQuery == operation) _historyQuery = null;
        }
    }

    private async Task SaveHistoryAsync(Guid id, string text, bool replace = false)
    {
        if (_history.Retention == HistoryRetention.Off || string.IsNullOrWhiteSpace(text)) return;
        var recordedAt = DateTimeOffset.UtcNow;
        try { await Task.Run(() => _history.Save(id, recordedAt, text, replace)); }
        catch (Exception exception)
        {
            DiagnosticLog.Failure("history.save", exception);
            if (!_quitting) Inform(L10n.Get("Settings.HistorySaveFailed"), InfoBarSeverity.Warning);
        }
        _ = LoadHistoryAsync();
    }

    private void SetHistoryStatus(string message, bool canClearSearch = false, bool canShowAllDates = false)
    {
        var empty = message.Length != 0;
        _home.HistoryStatus.Text = message;
        _home.HistoryEmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        _home.HistoryScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _home.HistoryClearSearch.Visibility = empty && canClearSearch ? Visibility.Visible : Visibility.Collapsed;
        _home.HistoryShowAllDates.Visibility = empty && canShowAllDates ? Visibility.Visible : Visibility.Collapsed;
    }
}

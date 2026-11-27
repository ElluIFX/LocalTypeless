using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenTypeless.Core;
using OpenTypeless.Desktop;
using OpenTypeless.Speech;

namespace OpenTypeless;

public sealed partial class MainWindow
{
    private sealed class Dictation(AppSettings settings, Guid? roleId, bool preview, int bindingId, TriggerMode mode, long timestamp)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public AppSettings Settings { get; } = settings;
        public Guid? RoleId { get; } = roleId;
        public bool Preview { get; } = preview;
        public int BindingId { get; } = bindingId;
        public long StartStamp { get; } = timestamp;
        public RecordingGesture Gesture { get; } = new(mode);
        public TargetSnapshot? Target { get; } = preview ? null : TargetSnapshot.Capture();
        public uint ClipboardSequence { get; } = DesktopClipboard.Sequence;
        public MicrophoneRecorder Recorder { get; } = new();
        public CancellationTokenSource Cancel { get; } = new();
        public Task<string?>? InitialSelection { get; set; }
    }

    private sealed record RecoverableRole(Guid RoleId, string Input, string Original, string? Selection, string? Clipboard);
    private Dictation? _active;
    private RecoverableRole? _retry;
    private string? _lastText;
    private string _resultStatus = "";
    private string _phase = "准备听写";
    private int _overlayVersion;
    private bool _listening;
    private bool _retrying;
    private bool? _modelReady;
    private readonly CancellationTokenSource _closing = new();

    private void SetupHome()
    {
        _home.Record.Click += (_, _) =>
        {
            if (_active is null) BeginRecording(null, preview: true);
            else if (_listening) _ = FinishRecordingAsync();
        };
        _home.Cancel.Click += (_, _) => CancelSession();
        _home.ChangeKey.Click += async (_, _) =>
        {
            var field = new ShortcutField(Settings.Shortcut);
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var body = new StackPanel { Spacing = 12, Children = { field, error } };
            var dialog = new ContentDialog { Title = "听写快捷键", XamlRoot = DialogRoot, Content = body,
                PrimaryButtonText = "保存", CloseButtonText = "取消" };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try { SaveSettings(Settings with { Shortcut = field.Value ?? throw new ArgumentException("请录入听写快捷键") }); }
                catch (Exception ex) { error.Text = ex.Message; args.Cancel = true; }
            };
            await dialog.ShowAsync();
        };
        _home.Copy.Click += (_, _) =>
        {
            if (_lastText is null) return;
            bool copied = DesktopClipboard.WriteText(_lastText, _hwnd);
            Inform(copied ? "已复制听写结果" : "剪贴板正被占用，请重试", copied ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        };
        _home.Retry.Click += async (_, _) => await RetryRoleAsync();
        _home.Install.Click += async (_, _) => await InstallModelAsync();
        _ = CheckModelAsync();
    }

    private async Task CheckModelAsync()
    {
        try { _modelReady = await _models.FindVerifiedModelAsync(_closing.Token) is not null; }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            _modelReady = false;
            Inform($"无法读取本地模型。{ex.Message}", InfoBarSeverity.Warning);
        }
        if (!_quitting) RefreshHome();
    }

    private void RefreshHome()
    {
        Surface.IsEnabled = _page != "roles" || _active is null;
        _home.State.Text = _phase;
        _home.GestureTip.Text = Settings.Shortcut.Mode switch
        {
            TriggerMode.Hold => $"按住 {Settings.Shortcut} 说话，松开转写",
            TriggerMode.Hybrid => $"{Settings.Shortcut} · 短按切换录音，长按说话",
            _ => $"按 {Settings.Shortcut} 开始，再按一次结束"
        };
        _home.Record.Content = _listening ? "结束录音" : "试录一段";
        _home.Record.IsEnabled = !_quitting && !_retrying && (_active is null || _listening);
        _home.Cancel.Visibility = _active is null ? Visibility.Collapsed : Visibility.Visible;
        _home.ChangeKey.IsEnabled = _active is null;
        _home.Result.Text = _lastText ?? "完成听写后，可在这里查看和复制结果";
        _home.ResultStatus.Text = _resultStatus;
        _home.ResultStatus.Visibility = _resultStatus.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _home.Copy.IsEnabled = !string.IsNullOrWhiteSpace(_lastText);
        _home.Retry.Visibility = _retry is null ? Visibility.Collapsed : Visibility.Visible;
        _home.Retry.IsEnabled = _active is null && !_retrying;
        _home.Sessions.Text = _totals.Sessions.ToString("N0");
        _home.Words.Text = _totals.Words.ToString("N0");
        var duration = _totals.AudioDuration;
        _home.Duration.Text = duration.TotalMinutes < 1 ? $"{(int)duration.TotalSeconds} 秒" :
            duration.TotalHours < 1 ? $"{(int)duration.TotalMinutes} 分" : $"{(int)duration.TotalHours} 小时 {duration.Minutes} 分";
        _home.Model.Text = _modelReady switch
        {
            true => $"Whisper Small · 多语言{(_recognizer.RuntimeName is { } runtime ? $" · {runtime}" : " · 已就绪")}",
            false => "Whisper Small · 多语言 · 下载约 190 MB",
            _ => "正在校验语音模型…"
        };
        _home.Install.Visibility = _modelReady == false ? Visibility.Visible : Visibility.Collapsed;
        _home.Install.Content = _download is null ? "下载模型" : "取消下载";
        _home.Download.Visibility = _download is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task InstallModelAsync()
    {
        if (_download is not null) { _download.Cancel(); return; }
        using var source = _download = new();
        _home.Download.Value = 0;
        RefreshHome();
        try
        {
            await _models.InstallAsync(new Progress<double>(value => _home.Download.Value = value), source.Token);
            _modelReady = true;
            Inform("本地模型已就绪", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { Inform("已取消下载"); }
        catch (Exception ex) { Inform($"模型下载失败。{ex.Message}", InfoBarSeverity.Error); }
        finally { _download = null; RefreshHome(); }
    }

    private void BeginRecording(Guid? roleId, bool preview, int bindingId = 0, TriggerMode mode = TriggerMode.Toggle, long timestamp = 0)
    {
        if (_active is not null || _quitting || _retrying) return;
        if (_modelReady == false || _models.FindInstalledModel() is null)
        {
            EndOverlay("请先下载语音模型");
            Inform("在听写页下载本地语音模型后即可开始录音", InfoBarSeverity.Warning);
            return;
        }
        var session = new Dictation(Settings, roleId, preview, bindingId, mode, timestamp == 0 ? Stopwatch.GetTimestamp() : timestamp);
        _active = session;
        try
        {
            session.Recorder.LevelChanged += level => DispatcherQueue.TryEnqueue(() =>
            {
                if (_active == session && _listening) _overlay.SetLevel(level);
            });
            session.Recorder.Start();
            _listening = true;
            if (roleId is not null && RoleRouter.GetPotentialContext(Settings, roleId).HasFlag(RoleContext.Selection))
                session.InitialSelection = session.Target?.ReadSelectionAsync(session.Cancel.Token);
            _hotkeys.SetCancelEnabled(CancelKey, true);
            _tray.CanCancel = true;
            var role = Settings.Roles.FirstOrDefault(r => r.Id == roleId);
            SetPhase(role is null ? "录音中" : $"录音中 · {role.Name}", true);
        }
        catch (Exception ex)
        {
            CompleteSession(session, "录音未开始");
            Inform($"无法开始录音。请检查默认麦克风与录音权限。{ex.Message}", InfoBarSeverity.Error);
        }
    }

    private void CancelSession()
    {
        if (_active is not { } session) return;
        session.Cancel.Cancel();
        if (_listening) _ = FinishRecordingAsync();
    }

    private async Task FinishRecordingAsync()
    {
        if (!_listening || _active is not { } session) return;
        _listening = false;
        var token = session.Cancel.Token;
        string terminal = "听写已结束";
        try
        {
            SetPhase(token.IsCancellationRequested ? "正在取消" : "正在转写");
            var samples = await session.Recorder.StopAsync();
            token.ThrowIfCancellationRequested();
            var options = new SpeechOptions(PreferredTerms: Vocabulary.PreferredTerms(session.Settings.Vocabulary));
            var spoken = new StringBuilder();
            await foreach (var segment in _recognizer.RecognizeAsync(samples, options, token))
            {
                if (spoken.Length > 0 && NeedsSpace(spoken[^1], segment.Text[0])) spoken.Append(' ');
                spoken.Append(segment.Text);
            }
            token.ThrowIfCancellationRequested();
            if (spoken.Length == 0) { terminal = "未检测到语音"; return; }
            var route = RoleRouter.Resolve(session.Settings, spoken.ToString(), session.RoleId);
            string? selection = null, clipboard = null;
            if (route.Role is { } role) SetPhase($"正在处理 · {role.Name}");
            if (route.Context.HasFlag(RoleContext.Selection) && session.Target is not null)
                selection = await (session.InitialSelection ?? session.Target.ReadSelectionAsync(token));
            if (route.Context.HasFlag(RoleContext.Clipboard))
                clipboard = DesktopClipboard.ReadText(session.ClipboardSequence);
            var result = await _roles.ProcessAsync(session.Settings, route, selection, clipboard, token);
            token.ThrowIfCancellationRequested();
            if (result.Outcome == RoleOutcome.Failed)
            {
                terminal = "角色处理失败";
                _resultStatus = $"{result.Error}。原文已保留";
            }
            else
            {
                TextDeliveryResult? delivery = null;
                if (!session.Preview && session.Target is not null)
                {
                    SetPhase("正在输入");
                    try
                    {
                        if (selection is null || selection == await session.Target.ReadSelectionAsync(token))
                            delivery = await session.Target.DeliverAsync(result.Text, token);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { Inform($"输入失败，可在听写页复制结果。{ex.Message}", InfoBarSeverity.Warning); }
                }
                if (delivery != TextDeliveryResult.Delivered) token.ThrowIfCancellationRequested();
                terminal = session.Preview ? "试录完成" : delivery == TextDeliveryResult.Delivered ? "已发送到输入位置" : "结果已保留";
                _resultStatus = (result.Outcome == RoleOutcome.Fallback ? $"{result.Error}，已使用原文。 " : "") +
                    (session.Preview || delivery == TextDeliveryResult.Delivered ? terminal : "未输入到原位置，可复制结果");
            }
            _lastText = result.Text;
            _retry = result.Outcome is RoleOutcome.Failed or RoleOutcome.Fallback && route.Role is not null
                ? new(route.Role.Id, route.Input, route.OriginalText, selection, clipboard) : null;
            try { _totals = _statistics.Record(session.Id, result.Text, TimeSpan.FromSeconds(samples.Length / 16000d)); }
            catch (Exception ex) { Inform($"结果已保留，统计保存失败。{ex.Message}", InfoBarSeverity.Warning); }
        }
        catch (OperationCanceledException) { terminal = "录音已取消"; }
        catch (SpeechRuntimeUnavailableException)
        {
            terminal = "识别引擎不可用";
            Inform("请从完整的程序目录启动，确认其中包含 runtimes 文件夹和 C++ 运行库", InfoBarSeverity.Error);
        }
        catch (Exception ex) { terminal = "听写失败"; Inform($"听写失败。{ex.Message}", InfoBarSeverity.Error); }
        finally { CompleteSession(session, terminal); }
    }

    private static bool NeedsSpace(char previous, char next) => previous < 0x3000 && next < 0x3000 &&
        !char.IsWhiteSpace(previous) && !char.IsPunctuation(next);

    private async Task RetryRoleAsync()
    {
        if (_retry is not { } retry || _active is not null || _retrying) return;
        _retrying = true;
        try
        {
            var role = Settings.Roles.Find(r => r.Id == retry.RoleId);
            if (role is null) { Inform("角色已删除，原文可供复制", InfoBarSeverity.Warning); return; }
            _phase = $"正在处理 · {role.Name}";
            RefreshHome();
            if (!role.Enabled || role.Kind == RoleKind.Default && !Settings.DefaultRoleEnabled ||
                role.Kind == RoleKind.Polish && !Settings.PolishEnabled)
            { Inform("请先启用这个角色", InfoBarSeverity.Warning); return; }
            var route = new RoleRoute(role, retry.Input, retry.Original);
            var result = await _roles.ProcessAsync(Settings, route, retry.Selection, retry.Clipboard, _closing.Token);
            _lastText = result.Text;
            _resultStatus = result.Error ?? "角色处理完成，可复制结果";
            if (result.Outcome == RoleOutcome.Processed) _retry = null;
        }
        catch (Exception ex) { Inform(ex.Message, InfoBarSeverity.Error); }
        finally { _retrying = false; _phase = "准备听写"; RefreshHome(); }
    }

    private void SetPhase(string phase, bool recording = false)
    {
        _overlayVersion++;
        _phase = phase;
        _overlay.Show(phase, recording);
        RefreshHome();
    }

    private void CompleteSession(Dictation session, string terminal)
    {
        _listening = false;
        _active = null;
        _hotkeys.SetCancelEnabled(CancelKey, false);
        _tray.CanCancel = false;
        session.Recorder.Dispose();
        session.Cancel.Dispose();
        _phase = "准备听写";
        EndOverlay(terminal);
        RefreshHome();
    }

    private async void EndOverlay(string terminal)
    {
        int version = ++_overlayVersion;
        _overlay.Show(terminal, false, false);
        await Task.Delay(1700);
        if (version == _overlayVersion && !_quitting) _overlay.Hide();
    }
}

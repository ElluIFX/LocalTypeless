using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using LocalTypeless.Core;
using LocalTypeless.Desktop;
using LocalTypeless.Speech;

namespace LocalTypeless;

public sealed partial class MainWindow
{
    private readonly DispatcherQueueTimer _modelProgressTimer;
    private readonly List<ModelPackage> _modelPackages = [];
    private readonly Dictionary<string, ModelTransfer> _modelTransfers = new(StringComparer.OrdinalIgnoreCase);

    private sealed record ModelPackage(ModelPackageCard Card, string Directory, string? ModelId, Func<bool> IsInstalled,
        Func<IProgress<double>, CancellationToken, Task>? Download,
        Func<string, IProgress<double>, CancellationToken, Task> Import);

    private sealed class ModelTransfer(string message) : IProgress<double>, IDisposable
    {
        private double _progress;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal string Message { get; } = message;
        internal double Progress => Volatile.Read(ref _progress);

        public void Report(double value)
        {
            var next = Math.Clamp(value, 0, 1);
            double previous;
            do
            {
                previous = Progress;
                if (!(next > previous)) return;
            } while (Interlocked.CompareExchange(ref _progress, next, previous) != previous);
        }

        public void Dispose() => Cancellation.Dispose();
    }

    private void SetupModelPackages()
    {
        foreach (var model in SpeechModelStore.Models)
        {
            RegisterModelPackage(new(_speechView.ModelCards[model.Id], ModelDirectory(model), model.Id,
                () => _models.IsModelReady(model.Id),
                model.CanDownload ? (progress, token) => _models.InstallAsync(model.Id, progress, token) : null,
                (folder, progress, token) => _models.ImportAsync(model.Id, folder, progress, token)));
        }
        RegisterModelPackage(new(_speechView.AlignerCard, Path.GetFullPath(_models.AlignerPath), null,
            _models.IsAlignerReady, _models.InstallAlignerAsync, _models.ImportAlignerAsync));
        RegisterModelPackage(new(_speechView.PunctuationCard, Path.GetFullPath(_models.PunctuationPath), null,
            _models.IsPunctuationReady, _models.InstallPunctuationAsync, _models.ImportPunctuationAsync));
    }

    private void RegisterModelPackage(ModelPackage package)
    {
        _modelPackages.Add(package);
        package.Card.SetPath(package.Directory);
        if (package.Download is { } download)
        {
            package.Card.Download.Click += async (_, _) => await TransferModelAsync(package,
                SettingsText("Downloading", package.Card.Title), download);
        }
        package.Card.Import.Click += async (_, _) => await ImportModelAsync(package);
        package.Card.Open.Click += (_, _) => OpenFolder(Directory.Exists(package.Directory) ? package.Directory : _models.RootPath);
        package.Card.Refresh.Click += (_, _) => RefreshModelStatus();
        package.Card.Cancel.Click += (_, _) =>
        {
            if (_modelTransfers.TryGetValue(package.Directory, out var transfer))
            {
                transfer.Cancellation.Cancel();
                RefreshModelPackageCards();
            }
        };
    }

    private string ModelDirectory(SpeechModelDefinition model) => Path.GetFullPath(Path.Combine(_models.RootPath, model.DirectoryName));

    private bool UsesModelPackage(string? modelId, SpeechTask task, string directory)
    {
        if (modelId is null) return false;
        var model = SpeechModelStore.Models.First(item => item.Id == modelId);
        return StringComparer.OrdinalIgnoreCase.Equals(directory, ModelDirectory(model))
            || model.Engine == "paraformer" && StringComparer.OrdinalIgnoreCase.Equals(directory, Path.GetFullPath(_models.PunctuationPath))
            || task == SpeechTask.File && model.Engine is ("qwen_asr" or "fun_asr_nano") &&
                StringComparer.OrdinalIgnoreCase.Equals(directory, Path.GetFullPath(_models.AlignerPath));
    }

    private bool IsModelTransferBlocking(string modelId, SpeechTask task) =>
        _modelTransfers.Keys.Any(directory => UsesModelPackage(modelId, task, directory));

    private bool IsModelPackageInUse(string directory) =>
        UsesModelPackage(_active?.Settings.Speech.ModelId, SpeechTask.Dictation, directory) ||
        UsesModelPackage(_liveSession?.Speech.ModelId, SpeechTask.Dictation, directory) ||
        UsesModelPackage(_fileSpeechModelId, SpeechTask.File, directory) ||
        UsesModelPackage(_startupSpeechModelId, SpeechTask.Dictation, directory);

    private bool CanTransferModel(string directory) =>
        !_quitting && !_modelTransfers.ContainsKey(directory) && !IsModelPackageInUse(directory);

    private void RefreshModelPackageCards()
    {
        var needsAligner = SpeechModelStore.RequiresAligner(Settings.Speech);
        var showAlignmentOptions = needsAligner || SelectedUsesAligner && _models.IsAlignerReady();
        _speechView.AlignmentOptions.Visibility = showAlignmentOptions ? Visibility.Visible : Visibility.Collapsed;
        foreach (var package in _modelPackages)
        {
            var currentModel = package.ModelId == Settings.Speech.ModelId;
            var isAligner = package.Card == _speechView.AlignerCard;
            var visible = currentModel || isAligner && needsAligner ||
                package.Card == _speechView.PunctuationCard && SelectedIsParaformer;
            package.Card.Element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) continue;

            var installed = package.IsInstalled();
            var inUse = IsModelPackageInUse(package.Directory);
            _modelTransfers.TryGetValue(package.Directory, out var transfer);
            string status;
            ModelCardTone tone;
            string badge;
            if (currentModel)
            {
                var readyBoth = installed && _models.IsReady(Settings.Speech, SpeechTask.File);
                var readyDictation = installed && _models.IsReady(Settings.Speech);
                status = !installed ? SettingsText("MissingModel")
                    : readyBoth ? SettingsText("ReadyForBoth")
                    : readyDictation ? SettingsText("MissingAligner") : SettingsText("MissingPunctuation");
                tone = !installed ? ModelCardTone.Missing
                    : readyBoth ? ModelCardTone.Installed : ModelCardTone.Incomplete;
                badge = SettingsText(!installed ? "ModelStatusMissing"
                    : readyBoth ? "ModelStatusInstalled" : "ModelStatusIncomplete");
            }
            else
            {
                status = SettingsText(installed ? "Installed" : isAligner ? "AlignerRequired" : "PunctuationRequired");
                tone = installed ? ModelCardTone.Installed : ModelCardTone.Missing;
                badge = SettingsText(installed ? "ModelStatusInstalled" : "ModelStatusMissing");
            }
            if (transfer is not null)
            {
                tone = ModelCardTone.Transferring;
                badge = SettingsText("ModelStatusTransferring");
            }
            else if (inUse)
            {
                status = $"{status} · {SettingsText("WaitForCurrentTask")}";
                tone = ModelCardTone.InUse;
                badge = SettingsText("ModelStatusInUse");
            }
            package.Card.SetState(status, tone, badge, installed, package.Download is not null,
                !_quitting && !inUse && transfer is null, transfer is not null,
                transfer?.Cancellation.IsCancellationRequested == true);
        }
        RefreshModelTransferProgress();
    }

    private void RefreshModelTransferProgress()
    {
        if (_quitting || CurrentDestination != Destination.Speech) return;
        foreach (var package in _modelPackages)
        {
            if (package.Card.Element.Visibility != Visibility.Visible ||
                !_modelTransfers.TryGetValue(package.Directory, out var transfer)) continue;
            var progress = transfer.Progress;
            var message = transfer.Cancellation.IsCancellationRequested ? SettingsText("Cancelling")
                : progress <= 0 ? transfer.Message : SettingsText("ModelTransferProgress", transfer.Message, progress);
            package.Card.SetProgress(message, progress);
        }
    }

    private async Task ImportModelAsync(ModelPackage package)
    {
        if (!CanTransferModel(package.Directory)) return;
        try
        {
            var folder = NativeDialogs.OpenFolder(_hwnd);
            if (folder is not null)
            {
                await TransferModelAsync(package, SettingsText("Importing", package.Card.Title),
                    (progress, token) => package.Import(folder, progress, token));
            }
        }
        catch (Exception exception) { package.Card.SetProgress(SettingsText("ImportFailed", exception.Message)); }
    }

    private async Task TransferModelAsync(ModelPackage package, string message,
        Func<IProgress<double>, CancellationToken, Task> transfer)
    {
        if (!CanTransferModel(package.Directory)) return;
        using var operation = new ModelTransfer(message);
        _modelTransfers.Add(package.Directory, operation);
        _modelProgressTimer.Start();
        RefreshModelStatus();
        var token = operation.Cancellation.Token;

        try
        {
            if (_recognizer.LastRuntime is { } runtime && UsesModelPackage(runtime.ModelId, SpeechTask.File, package.Directory))
            {
                await _recognizer.ReleaseAsync(
                    modelId => UsesModelPackage(modelId, SpeechTask.File, package.Directory), token);
            }
            await Task.Run(() => transfer(operation, token), token);
            if (!_quitting) package.Card.SetProgress(SettingsText("ModelInstalled"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!_quitting) package.Card.SetProgress(SettingsText("InstallationCancelled"));
        }
        catch (Exception exception)
        {
            if (!_quitting) package.Card.SetProgress(SettingsText("InstallationFailed", exception.Message));
        }
        finally
        {
            _modelTransfers.Remove(package.Directory);
            if (_modelTransfers.Count == 0) _modelProgressTimer.Stop();
            if (!_quitting) RefreshModelStatus();
        }
    }
}

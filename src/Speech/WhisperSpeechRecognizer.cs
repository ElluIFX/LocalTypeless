using System.Runtime.CompilerServices;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace OpenTypeless.Speech;

public sealed class WhisperSpeechRecognizer(SpeechModelStore models, bool preferGpu = true) : ISpeechRecognizer, IDisposable
{
    private const int SampleRate = 16000;
    private const int MaxSamples = 24 * SampleRate;
    private readonly SemaphoreSlim _decodeGate = new(1);
    private WhisperFactory? _factory;
    private volatile bool _disposed;

    public string? RuntimeName { get; private set; }

    public async IAsyncEnumerable<SpeechSegment> RecognizeAsync(
        ReadOnlyMemory<float> mono16Khz,
        SpeechOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var offset = 0;
        while (offset < mono16Khz.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = mono16Khz[offset..];
            var count = SpeechWindow.Split(remaining.Span, MaxSamples);
            var samples = remaining[..count];
            if (SpeechWindow.HasSignal(samples.Span))
            {
                var startOffset = TimeSpan.FromSeconds((double)offset / SampleRate);
                var duration = TimeSpan.FromSeconds((double)count / SampleRate);
                var segments = await DecodeWindowAsync(samples, options, cancellationToken).ConfigureAwait(false);
                foreach (var segment in segments)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var start = segment.Start < TimeSpan.Zero ? TimeSpan.Zero : segment.Start;
                    var end = segment.End > duration ? duration : segment.End;
                    if (end > start)
                    {
                        yield return new SpeechSegment(startOffset + start, startOffset + end, segment.Text);
                    }
                }
            }
            offset += count;
        }
    }

    private async Task<List<SpeechSegment>> DecodeWindowAsync(
        ReadOnlyMemory<float> samples, SpeechOptions options, CancellationToken cancellationToken)
    {
        await _decodeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_factory is null)
            {
                var model = await models.FindVerifiedModelAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("Install the local speech model before transcribing.");
                await Task.Run(() => CreateFactory(model), cancellationToken).ConfigureAwait(false);
            }

            var language = string.IsNullOrWhiteSpace(options.Language) ? "auto" : options.Language.Trim();
            var builder = _factory!.CreateBuilder().WithLanguage(language).WithNoContext();
            var preferredTerms = options.PreferredTerms ?? [];
            var prompt = string.Join(", ", preferredTerms.Where(term => !string.IsNullOrWhiteSpace(term))
                .Select(term => term.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(32));
            if (prompt.Length > 0)
            {
                builder.WithPrompt(prompt.Length > 240 ? prompt[..240] : prompt);
            }

            await using var processor = builder.Build();
            var segments = new List<SpeechSegment>();
            await foreach (var segment in processor.ProcessAsync(samples, cancellationToken).ConfigureAwait(false))
            {
                if (!string.IsNullOrWhiteSpace(segment.Text))
                {
                    segments.Add(new SpeechSegment(segment.Start, segment.End, segment.Text.Trim()));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return segments;
        }
        finally
        {
            _decodeGate.Release();
        }
    }

    private void CreateFactory(string path)
    {
        RuntimeOptions.RuntimeLibraryOrder = preferGpu
            ? [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx]
            : [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx, RuntimeLibrary.Vulkan];
        try
        {
            _factory = WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = preferGpu });
            RuntimeName = preferGpu ? RuntimeOptions.LoadedLibrary?.ToString() : "Cpu";
        }
        catch (WhisperModelLoadException) when (preferGpu && RuntimeOptions.LoadedLibrary == RuntimeLibrary.Vulkan)
        {
            _factory = WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = false });
            RuntimeName = "Cpu";
        }
        catch (Exception exception) when (RuntimeOptions.LoadedLibrary is null)
        {
            throw new SpeechRuntimeUnavailableException(exception);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _decodeGate.Wait();
        try
        {
            _factory?.Dispose();
            _factory = null;
        }
        finally
        {
            _decodeGate.Release();
        }
    }
}

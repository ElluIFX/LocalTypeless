using System.Security.Cryptography;
using System.Text.Json;
using OpenTypeless.Speech;

internal static class ModelImportChecks
{
    public static async Task RunAsync(string sourceRoot)
    {
        const string modelId = "paraformer";
        var source = new SpeechModelStore(sourceRoot);
        var directory = Directory.CreateTempSubdirectory("OpenTypeless-Import-");
        try
        {
            var store = new SpeechModelStore(directory.FullName);
            var model = SpeechModelStore.Models.Single(item => item.Id == modelId);
            var sourceModel = Path.Combine(source.RootPath, model.DirectoryName);
            var destination = await store.ImportAsync(modelId, sourceModel);
            if (!store.IsModelReady(modelId) || store.IsReady(modelId, SpeechTask.File))
                throw new InvalidDataException("Paraformer must report its missing punctuation dependency.");
            var expected = JsonSerializer.Deserialize<Dictionary<string, string>>(
                await File.ReadAllTextAsync(Path.Combine(sourceModel, ".opentypeless-sha256.json")))!;
            using var cancellation = new CancellationTokenSource();
            try
            {
                await store.ImportAsync(modelId, sourceModel, new CancelDuringCopy(cancellation), cancellation.Token);
                throw new InvalidOperationException("Model replacement ignored cancellation.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            foreach (var (name, digest) in expected)
            {
                await using var file = File.OpenRead(Path.Combine(destination, name));
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file)).Equals(digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Cancelled import changed the installed file {name}.");
            }
            if (Directory.GetDirectories(Path.GetDirectoryName(destination)!).Length != 1)
                throw new InvalidDataException("Cancelled import left a staging directory.");
            await store.ImportAsync(modelId, sourceModel);
            await store.ImportPunctuationAsync(source.PunctuationPath);
            if (!store.IsReady(modelId, SpeechTask.File) || !store.IsReady(modelId, SpeechTask.Dictation))
                throw new InvalidDataException("Paraformer did not become ready after retry and punctuation import.");
            Console.WriteLine($"Paraformer import, missing punctuation, cancellation during replacement, {expected.Count} preserved file hashes, retry and punctuation import passed.");
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private sealed class CancelDuringCopy(CancellationTokenSource cancellation) : IProgress<double>
    {
        public void Report(double value)
        {
            if (value > 0 && value < 1) cancellation.Cancel();
        }
    }
}

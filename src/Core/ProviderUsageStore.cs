namespace LocalTypeless.Core;

public sealed record ProviderUsage(Guid ServiceId, string Model, ProviderMeasurements Latest, long? TotalTokens, DateTimeOffset UpdatedAt);

public sealed class ProviderUsageStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "provider-usage.json");
    private readonly object _gate = new();

    public IReadOnlyList<ProviderUsage> Load()
    {
        lock (_gate) return Read();
    }

    public ProviderUsage Record(ProviderSettings provider, ProviderMeasurements measurements)
    {
        lock (_gate)
        {
            var entries = Read();
            var model = provider.Model.Trim();
            var index = entries.FindIndex(item => item.ServiceId == provider.Id && item.Model == model);
            var total = index >= 0 ? entries[index].TotalTokens : null;
            if (measurements.TotalTokens is long count) total = (total ?? 0) + count;
            var updated = new ProviderUsage(provider.Id, model, measurements, total, DateTimeOffset.UtcNow);
            if (index >= 0) entries[index] = updated;
            else entries.Add(updated);
            JsonFile.Write(_path, entries);
            return updated;
        }
    }

    private List<ProviderUsage> Read() => JsonFile.Read<List<ProviderUsage>>(_path) ?? [];
}

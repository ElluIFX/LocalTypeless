namespace LocalTypeless;

public static class PortableResources
{
    // A self-extracting WinUI bundle sets BaseDirectory to the runtime cache.
    private static readonly string ApplicationDirectory =
        Environment.ProcessPath is { } host && !string.Equals(Path.GetFileName(host), "dotnet.exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(host)!
            : AppContext.BaseDirectory;

    public static string DirectoryPath { get; } = Path.Combine(ApplicationDirectory, "Resources");
}

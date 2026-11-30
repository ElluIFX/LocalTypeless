namespace LocalTypeless;

public static class PortableResources
{
    public static string InstallDirectory { get; } = GetInstallDirectory();
    public static string DirectoryPath { get; } = Path.Combine(InstallDirectory, "Resources");
    public static string LauncherPath { get; } = Path.Combine(InstallDirectory, "LocalTypeless.exe");

    private static string GetInstallDirectory()
    {
        var executableDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        return string.Equals(Path.GetFileName(executableDirectory), "Bin", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(executableDirectory)!
            : executableDirectory;
    }
}

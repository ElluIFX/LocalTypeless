using System.Runtime.InteropServices;

namespace LocalTypeless.Speech.Native;

public static partial class NativeRuntimeLoader
{
    private const uint LoadLibrarySearchDefaultDirs = 0x00001000;
    private static readonly object Sync = new();
    private static bool _initialized;
    private static string[] _searchDirectories = [];

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetDefaultDllDirectories(uint directoryFlags);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint AddDllDirectory(string newDirectory);

    public static void Initialize(string? customRuntimeRoot = null)
    {
        lock (Sync)
        {
            if (_initialized) return;
            _initialized = true;

            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(customRuntimeRoot) && Directory.Exists(customRuntimeRoot))
            {
                var root = Path.GetFullPath(customRuntimeRoot);
                candidates.Add(root);
                foreach (var sub in new[]
                {
                    Path.Combine(root, "packages", "onnxruntime", "capi"),
                    Path.Combine(root, "core", "server", "engines", "llama", "bin"),
                    Path.Combine(root, "packages", "sherpa_onnx", "lib"),
                    Path.Combine(root, "packages", "sherpa_onnx")
                })
                {
                    if (Directory.Exists(sub)) candidates.Add(sub);
                }
            }

            var appDir = AppContext.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(appDir) && Directory.Exists(appDir))
                candidates.Add(Path.GetFullPath(appDir));

            var nativeRoot = Path.Combine(PortableResources.DirectoryPath, "NativeRuntime");
            if (Directory.Exists(nativeRoot))
                candidates.Add(nativeRoot);

            // Transition fallback: reuse native DLLs from existing SpeechRuntime layout
            var speechRuntime = Path.Combine(PortableResources.DirectoryPath, "SpeechRuntime");
            string[] fallbackSubdirs =
            [
                Path.Combine(speechRuntime, "packages", "onnxruntime", "capi"),
                Path.Combine(speechRuntime, "core", "server", "engines", "llama", "bin"),
                Path.Combine(speechRuntime, "packages", "sherpa_onnx", "lib"),
                Path.Combine(speechRuntime, "packages", "sherpa_onnx"),
                speechRuntime
            ];
            foreach (var dir in fallbackSubdirs)
            {
                if (Directory.Exists(dir))
                    candidates.Add(dir);
            }

            _searchDirectories = candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            var pathPrefix = string.Join(Path.PathSeparator, _searchDirectories);
            Environment.SetEnvironmentVariable("PATH", string.IsNullOrEmpty(currentPath) ? pathPrefix : pathPrefix + Path.PathSeparator + currentPath);

            foreach (var dir in _searchDirectories)
            {
                var dml = Path.Combine(dir, "DirectML.dll");
                if (File.Exists(dml))
                {
                    NativeLibrary.TryLoad(dml, out _);
                    break;
                }
            }

            NativeLibrary.SetDllImportResolver(typeof(NativeRuntimeLoader).Assembly, ResolveLibrary);
            NativeLibrary.SetDllImportResolver(typeof(Microsoft.ML.OnnxRuntime.InferenceSession).Assembly, ResolveLibrary);
        }
    }

    public static string? FindLibrary(string fileName)
    {
        Initialize();
        foreach (var dir in _searchDirectories)
        {
            var fullPath = Path.Combine(dir, fileName);
            if (File.Exists(fullPath))
                return fullPath;
        }
        return null;
    }

    private static nint ResolveLibrary(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        var fileName = libraryName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? libraryName
            : libraryName + ".dll";

        foreach (var dir in _searchDirectories)
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                return handle;
        }

        return nint.Zero;
    }
}

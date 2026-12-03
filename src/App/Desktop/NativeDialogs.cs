using System.Runtime.InteropServices;
using LocalTypeless.Core;
using LocalTypeless.Speech;

namespace LocalTypeless.Desktop;

public static class NativeDialogs
{
    private const uint NoChangeDirectory = 0x00000008;
    private const uint ForceFileSystem = 0x00000040;
    private const uint AllowMultiSelect = 0x00000200;
    private const uint PathMustExist = 0x00000800;
    private const uint FileMustExist = 0x00001000;
    private const uint OverwritePrompt = 0x00000002;
    private const int UserCancelled = unchecked((int)0x800704C7);
    private const string MediaPattern = "*.aac;*.aif;*.aiff;*.amr;*.avi;*.flac;*.flv;*.m4a;*.m4v;*.mka;*.mkv;*.mov;*.mp3;*.mp4;*.mpeg;*.mpg;*.ogg;*.opus;*.ts;*.wav;*.webm;*.wma;*.wmv";
    private static readonly HashSet<string> MediaExtensions = MediaPattern.Split(';')
        .Select(pattern => pattern[1..]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsMediaPath(string path) => Path.IsPathFullyQualified(path) && MediaExtensions.Contains(Path.GetExtension(path));

    public static IReadOnlyList<string> OpenMedia(nint owner)
    {
        var dialog = (IFileDialog)new FileOpenDialog();
        try
        {
            FileFilter[] filters =
            [
                new(L10n.Get("Desktop.AudioAndVideo"), MediaPattern),
                new(L10n.Get("Desktop.AllFiles"), "*.*")
            ];
            if (!Show(dialog, owner, filters, FileMustExist | AllowMultiSelect)) return [];
            var results = ((IFileOpenDialog)dialog).GetResults();
            try
            {
                var paths = new List<string>();
                uint count = results.GetCount();
                for (uint index = 0; index < count; index++)
                    if (ReadPath(results.GetItemAt(index)) is { } path) paths.Add(path);
                return paths;
            }
            finally { Marshal.ReleaseComObject(results); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    public static string? OpenSavedTranscript(nint owner) => ShowSingle((IFileDialog)new FileOpenDialog(), owner,
        [new(L10n.Get("Desktop.SavedTranscriptFiles"), "*.srt;*.txt;*.json")], FileMustExist);

    public static string? OpenVocabularyCsv(nint owner) => ShowSingle((IFileDialog)new FileOpenDialog(), owner,
        [new(L10n.Get("Editor.VocabularyCsvFiles"), "*.csv")], FileMustExist);

    public static string? SaveVocabularyCsv(nint owner, string suggestedName) =>
        ShowSingle((IFileDialog)new FileSaveDialog(), owner, [new(L10n.Get("Editor.VocabularyCsvFiles"), "*.csv")],
            OverwritePrompt, suggestedName, "csv");

    public static string? SaveSubtitles(nint owner, string suggestedName, SubtitleFormat format)
    {
        var extension = SubtitleFile.Extension(format);
        var filter = L10n.Get(format switch
        {
            SubtitleFormat.Timeline => "Desktop.TokenTimeline",
            SubtitleFormat.Text or SubtitleFormat.MergedText => "Desktop.PlainText",
            _ => "Desktop.SubRipSubtitles"
        });
        return ShowSingle((IFileDialog)new FileSaveDialog(), owner, [new(filter, "*" + extension)],
            OverwritePrompt, suggestedName, extension[1..]);
    }

    public static string? OpenFolder(nint owner) =>
        ShowSingle((IFileDialog)new FileOpenDialog(), owner, [], 0x00000020);

    private static string? ShowSingle(IFileDialog dialog, nint owner, FileFilter[] filters, uint options,
        string? fileName = null, string? extension = null)
    {
        try
        {
            if (fileName is not null)
            {
                dialog.SetFileName(fileName);
                dialog.SetDefaultExtension(extension!);
            }
            return Show(dialog, owner, filters, options) ? ReadPath(dialog.GetResult()) : null;
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    private static bool Show(IFileDialog dialog, nint owner, FileFilter[] filters, uint options)
    {
        dialog.SetOptions(dialog.GetOptions() | options | NoChangeDirectory | ForceFileSystem | PathMustExist);
        if (filters.Length != 0) dialog.SetFileTypes((uint)filters.Length, filters);
        var result = dialog.Show(owner);
        if (result == UserCancelled) return false;
        Marshal.ThrowExceptionForHR(result);
        return true;
    }

    private static string? ReadPath(IShellItem item)
    {
        try
        {
            const uint fileSystemPath = 0x80058000;
            var path = item.GetDisplayName(fileSystemPath);
            try { return Marshal.PtrToStringUni(path); }
            finally { Marshal.FreeCoTaskMem(path); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileFilter(string name, string pattern)
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name = name;
        [MarshalAs(UnmanagedType.LPWStr)] public string Pattern = pattern;
    }

    [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    private class FileOpenDialog;

    [ComImport, Guid("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B")]
    private class FileSaveDialog;

    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(nint owner);
        void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] FileFilter[] filters);
        void _VtblGap1_4();
        void SetOptions(uint options);
        uint GetOptions();
        void _VtblGap2_4();
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string value);
        void _VtblGap3_4();
        IShellItem GetResult();
        void AddPlace(nint item, uint alignment);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
    }

    [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        void _VtblGap1_24();
        IShellItemArray GetResults();
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void _VtblGap1_4();
        uint GetCount();
        IShellItem GetItemAt(uint index);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void _VtblGap1_2();
        nint GetDisplayName(uint kind);
    }
}

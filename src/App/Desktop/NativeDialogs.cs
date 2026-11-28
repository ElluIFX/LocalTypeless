using System.Runtime.InteropServices;
using OpenTypeless.Core;

namespace OpenTypeless.Desktop;

public static class NativeDialogs
{
    private const uint NoChangeDirectory = 0x00000008;
    private const uint ForceFileSystem = 0x00000040;
    private const uint PathMustExist = 0x00000800;
    private const uint FileMustExist = 0x00001000;
    private const uint OverwritePrompt = 0x00000002;
    private const int UserCancelled = unchecked((int)0x800704C7);

    public static string? OpenMedia(nint owner) => Show(
        (IFileDialog)new FileOpenDialog(), owner,
        [new(L10n.Get("Desktop.AudioAndVideo"), "*.aac;*.aif;*.aiff;*.amr;*.avi;*.flac;*.m4a;*.m4v;*.mka;*.mkv;*.mov;*.mp3;*.mp4;*.mpeg;*.mpg;*.ogg;*.opus;*.ts;*.wav;*.webm;*.wma;*.wmv"),
            new(L10n.Get("Desktop.AllFiles"), "*.*")],
        FileMustExist, null);

    public static string? SaveSubtitles(nint owner, string suggestedName) => Show(
        (IFileDialog)new FileSaveDialog(), owner, [new(L10n.Get("Desktop.SubRipSubtitles"), "*.srt")], OverwritePrompt, suggestedName);

    public static string? OpenFolder(nint owner) =>
        Show((IFileDialog)new FileOpenDialog(), owner, [], 0x00000020, null);

    private static string? Show(IFileDialog dialog, nint owner, FileFilter[] filters, uint options, string? fileName)
    {
        try
        {
            dialog.SetOptions(dialog.GetOptions() | options | NoChangeDirectory | ForceFileSystem | PathMustExist);
            if (filters.Length != 0) dialog.SetFileTypes((uint)filters.Length, filters);
            if (fileName is not null)
            {
                dialog.SetFileName(fileName);
                dialog.SetDefaultExtension("srt");
            }

            var result = dialog.Show(owner);
            if (result == UserCancelled) return null;
            Marshal.ThrowExceptionForHR(result);
            var item = dialog.GetResult();
            try
            {
                const uint fileSystemPath = 0x80058000;
                var path = item.GetDisplayName(fileSystemPath);
                try { return Marshal.PtrToStringUni(path); }
                finally { Marshal.FreeCoTaskMem(path); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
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

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void _VtblGap1_2();
        nint GetDisplayName(uint kind);
    }
}

using System.Runtime.InteropServices;

namespace MusicDeck;

/// <summary>The Windows window-look calls (dark title bar, rounded corners, border color), known folders and the clipboard listener, in one place.</summary>
internal static class Native
{
    private const int DarkMode = 20, CornerPreference = 33, BorderColor = 34;

    /// <summary>Windows' dark title bar for a window.</summary>
    public static void DarkTitleBar(IntPtr window) => Set(window, DarkMode, DeckUpdates.Theme.TitleBarDark);

    /// <summary>Small rounded corners (Windows 11) and a border color (0x00BBGGRR).</summary>
    public static void RoundSmall(IntPtr window, int border)
    {
        Set(window, CornerPreference, 3);   // DWMWCP_ROUNDSMALL
        Set(window, BorderColor, border);
    }

    private static void Set(IntPtr window, int attribute, int value)
    {
        try { DwmSetWindowAttribute(window, attribute, ref value, sizeof(int)); }
        catch { }
    }

    /// <summary>A known folder's path (Downloads, Pictures), wherever the user moved it.</summary>
    public static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var path) != 0) return null;
        try { return Marshal.PtrToStringUni(path); }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

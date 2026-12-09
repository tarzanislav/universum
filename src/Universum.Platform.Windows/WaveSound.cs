using System.Runtime.InteropServices;

namespace Universum.Platform.Windows;

/// <summary>
/// A WAV file played by Windows itself (owner, 9. 12. 2026: ▶ 15 s of the speech in Prehľad of Hromadné spracovanie) –
/// one at a time, without waiting for its end.
/// </summary>
public static partial class WaveSound
{
    private const uint Async = 0x0001;
    private const uint NoDefault = 0x0002;
    private const uint FileName = 0x00020000;

    /// <summary>Starts playing the file (what played before stops); false when Windows cannot play it.</summary>
    public static bool Play(string path) => PlaySound(path, IntPtr.Zero, FileName | Async | NoDefault);

    /// <summary>Stops what plays.</summary>
    public static void Stop() => PlaySound(null, IntPtr.Zero, 0);

    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySound(string? sound, IntPtr module, uint flags);
}

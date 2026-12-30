/*
    Copyright (c) 2026 BCU-agent contributors
    Apache License Version 2.0
*/

using System.Runtime.InteropServices;

namespace BCU_agent.Host;

/// <summary>
/// Rejects any NTFS alternate data stream other than the unnamed default data stream.
/// Path syntax checks alone cannot see streams such as ":hidden:$DATA"; this enumerates the
/// streams on the opened path via FindFirstStreamW/FindNextStreamW.
/// </summary>
internal static class AlternateStreamInspector
{
    private const int FindStreamInfoStandard = 0;
    private const int ErrorHandleEof = 38;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    public static void EnsureNoAlternateStreams(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new HostSecurityException("UNSUPPORTED_OS", "Alternate stream inspection is Windows-only.");
        var handle = FindFirstStreamW(path, FindStreamInfoStandard, out var data, 0);
        if (handle == InvalidHandleValue)
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorHandleEof)
                return; // no streams reported for this object
            throw new HostSecurityException("STREAM_ENUM_FAILED", "Could not enumerate alternate data streams; Win32 error " + error + ".");
        }
        try
        {
            while (true)
            {
                var name = data.StreamName ?? string.Empty;
                // The unnamed data stream is conventionally reported as "::$DATA".
                // Anything else (including named $DATA streams, other stream types, directory
                // stream syntax, etc.) is not preserved by the simple move and must be refused.
                if (!string.Equals(name, "::$DATA", StringComparison.OrdinalIgnoreCase))
                    throw new HostSecurityException("UNSUPPORTED_STREAM", "Alternate or named data stream is not supported for cleanup: " + name);
                if (!FindNextStreamW(handle, out data))
                {
                    var nextError = Marshal.GetLastWin32Error();
                    if (nextError == ErrorHandleEof)
                        break;
                    throw new HostSecurityException("STREAM_ENUM_FAILED", "Could not enumerate the next alternate data stream; Win32 error " + nextError + ".");
                }
            }
        }
        finally
        {
            FindClose(handle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstStreamW(string fileName, int infoLevel, out Win32FindStreamData findStreamData, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(IntPtr findStream, out Win32FindStreamData findStreamData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr findHandle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindStreamData
    {
        public long StreamSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        public string? StreamName;
    }
}

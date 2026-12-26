using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Windows ConPTY (CreatePseudoConsole) interop helper for interactive pseudo-terminal sessions.
    /// </summary>
    public static class ConPtyService
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct COORD
        {
            public short X;
            public short Y;
            public COORD(short x, short y) { X = x; Y = y; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern int CreatePseudoConsole(COORD size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern void ClosePseudoConsole(IntPtr hPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr lpPipeAttributes, int nSize);

        public static bool IsConPtySupported()
        {
            try
            {
                if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0)) return false;
                if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0))
                {
                    inRead.Dispose(); inWrite.Dispose();
                    return false;
                }
                int hr = CreatePseudoConsole(new COORD(100, 30), inRead, outWrite, 0, out IntPtr hPC);
                if (hr == 0 && hPC != IntPtr.Zero) ClosePseudoConsole(hPC);
                inRead.Dispose(); inWrite.Dispose(); outRead.Dispose(); outWrite.Dispose();
                return hr == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}

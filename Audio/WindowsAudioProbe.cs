using System;
using System.Runtime.InteropServices;

namespace MPVDialogueImprovement.Audio
{
    /// <summary>Reads the channel count of the Windows default playback endpoint (WASAPI mix format, winmm fallback).</summary>
    public static class WindowsAudioProbe
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom
        {
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int NotImpl1();
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate([MarshalAs(UnmanagedType.LPStruct)] Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            int NotImpl1();
            int GetBufferSize(out uint pNumBufferFrames);
            int GetStreamLatency(out long phnsLatency);
            int GetCurrentPadding(out uint pNumPaddingFrames);
            int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            int GetMixFormat(out IntPtr ppDeviceFormat);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WAVEOUTCAPS
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
            public uint dwSupport;
        }

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern uint waveOutGetDevCaps(IntPtr uDeviceId, out WAVEOUTCAPS pwoc, uint cbwoc);

        public static int GetDefaultOutputChannels()
        {
            int wasapiCh = TryGetWasapiChannels();
            if (wasapiCh > 0)
            {
                return wasapiCh;
            }
            try
            {
                WAVEOUTCAPS caps;
                uint rc = waveOutGetDevCaps(new IntPtr(-1), out caps, (uint)Marshal.SizeOf(typeof(WAVEOUTCAPS)));
                if (rc == 0 && caps.wChannels > 0)
                {
                    return caps.wChannels;
                }
            }
            catch
            {
            }
            return 2;
        }

        private static int TryGetWasapiChannels()
        {
            try
            {
                IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                IMMDevice dev;
                int hr = enumerator.GetDefaultAudioEndpoint(0, 1, out dev);
                if (hr != 0 || dev == null)
                {
                    return 0;
                }
                object obj;
                hr = dev.Activate(new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), 23, IntPtr.Zero, out obj);
                if (hr != 0 || obj == null)
                {
                    return 0;
                }
                IAudioClient client = (IAudioClient)obj;
                IntPtr fmtPtr;
                hr = client.GetMixFormat(out fmtPtr);
                if (hr != 0 || fmtPtr == IntPtr.Zero)
                {
                    return 0;
                }
                try
                {
                    ushort ch = unchecked((ushort)Marshal.ReadInt16(fmtPtr, 2));
                    return ch;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(fmtPtr);
                }
            }
            catch
            {
                return 0;
            }
        }
    }
}

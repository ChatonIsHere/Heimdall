using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Heimdall;

// Playback through Windows' own wave API (winmm). The game plays its sound through Wwise with Unity's audio switched
// off, so a Unity AudioSource never plays. Each Write queues one buffer with the driver; Reap frees the played ones.
internal sealed class WaveOut : IDisposable
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint Done = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint BufferLength, BytesRecorded;
        public IntPtr User;
        public uint Flags, Loops;
        public IntPtr Next, Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Caps
    {
        public ushort Mid, Pid;
        public uint DriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint Formats;
        public ushort Channels, Reserved;
        public uint Support;
    }

    [DllImport("winmm.dll")] private static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveOutGetDevCapsW(UIntPtr id, ref Caps caps, int size);
    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr handle);

    private static readonly int HeaderSize = Marshal.SizeOf(typeof(WaveHeader));
    private static readonly int FlagsAt = (int)Marshal.OffsetOf(typeof(WaveHeader), "Flags");

    private IntPtr _handle;
    private readonly Queue<IntPtr> _queued = new();

    public string Name { get; private set; }
    public int Queued => _queued.Count;

    public static List<string> Devices()
    {
        var names = new List<string>();
        uint n = waveOutGetNumDevs();
        for (uint i = 0; i < n; i++)
        {
            var caps = new Caps();
            if (waveOutGetDevCapsW((UIntPtr)i, ref caps, Marshal.SizeOf(typeof(Caps))) == 0) names.Add(caps.Name);
        }
        return names;
    }

    // The device whose name matches (Windows cuts names to 31 characters), else Windows' default playback device.
    public static WaveOut Open(int rate, string wanted)
    {
        uint device = WaveMapper;
        string name = "the Windows default playback device";
        if (!string.IsNullOrEmpty(wanted))
        {
            var devices = Devices();
            int i = devices.FindIndex(d => wanted.StartsWith(d, StringComparison.OrdinalIgnoreCase)
                || d.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)
                || wanted.IndexOf(d, StringComparison.OrdinalIgnoreCase) >= 0);
            if (i >= 0)
            {
                device = (uint)i;
                name = devices[i];
            }
        }
        var format = new WaveFormat
        {
            Tag = 1, Channels = 1, SamplesPerSec = (uint)rate, AvgBytesPerSec = (uint)rate * 2, BlockAlign = 2, BitsPerSample = 16,
        };
        int error = waveOutOpen(out var handle, device, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        if (error != 0) throw new InvalidOperationException($"waveOutOpen failed ({error}) for {name}");
        return new WaveOut { _handle = handle, Name = name };
    }

    public void Write(short[] samples, int offset, int count)
    {
        if (count <= 0) return;
        var header = new WaveHeader { Data = Marshal.AllocHGlobal(count * 2), BufferLength = (uint)count * 2 };
        Marshal.Copy(samples, offset, header.Data, count);
        var ptr = Marshal.AllocHGlobal(HeaderSize);
        Marshal.StructureToPtr(header, ptr, false);
        waveOutPrepareHeader(_handle, ptr, HeaderSize);
        waveOutWrite(_handle, ptr, HeaderSize);
        _queued.Enqueue(ptr);
    }

    // Frees the buffers that have played, in order.
    public void Reap()
    {
        while (_queued.Count > 0)
        {
            var ptr = _queued.Peek();
            if (((uint)Marshal.ReadInt32(ptr, FlagsAt) & Done) == 0) return;
            var header = (WaveHeader)Marshal.PtrToStructure(ptr, typeof(WaveHeader));
            _queued.Dequeue();
            Free(ptr, header);
        }
    }

    // Stops at once and drops everything queued.
    public void Reset()
    {
        waveOutReset(_handle);
        Reap();
    }

    private void Free(IntPtr ptr, WaveHeader header)
    {
        waveOutUnprepareHeader(_handle, ptr, HeaderSize);
        Marshal.FreeHGlobal(header.Data);
        Marshal.FreeHGlobal(ptr);
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        waveOutReset(_handle);
        while (_queued.Count > 0)
        {
            var ptr = _queued.Dequeue();
            Free(ptr, (WaveHeader)Marshal.PtrToStructure(ptr, typeof(WaveHeader)));
        }
        waveOutClose(_handle);
        _handle = IntPtr.Zero;
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Heimdall;

// Recording through Windows' own wave API (winmm), for when Unity's Microphone can't open a device. 16 kHz mono
// 16-bit, polled: buffers are queued with the driver, and Pull collects the full ones and queues them again.
internal sealed class WaveIn : IDisposable
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const int Buffers = 8, SamplesPerBuffer = Wire.MicRate / 10; // 100 ms each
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
    }

    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll")] private static extern int waveInMessage(IntPtr device, uint message, ref uint id, ref uint flags);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveInGetDevCapsW(UIntPtr id, ref Caps caps, int size);
    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr handle);

    private static readonly int HeaderSize = Marshal.SizeOf(typeof(WaveHeader));
    private static readonly int FlagsAt = (int)Marshal.OffsetOf(typeof(WaveHeader), "Flags");

    private IntPtr _handle;
    private readonly IntPtr[] _headers = new IntPtr[Buffers];
    private readonly short[] _scratch = new short[SamplesPerBuffer];
    private int _next;

    public string Name { get; private set; }

    // Windows' default recording device and its default communications one (DRVM_MAPPER_PREFERRED_GET,
    // DRVM_MAPPER_CONSOLEVOICECOM_GET), by name.
    public static string Default(bool communications)
    {
        uint id = 0, flags = 0;
        if (waveInMessage(new IntPtr(-1), communications ? 0x2017u : 0x2015u, ref id, ref flags) != 0) return null;
        var devices = Devices();
        return id < devices.Count ? devices[(int)id] : null;
    }

    public static List<string> Devices()
    {
        var names = new List<string>();
        uint n = waveInGetNumDevs();
        for (uint i = 0; i < n; i++)
        {
            var caps = new Caps();
            if (waveInGetDevCapsW((UIntPtr)i, ref caps, Marshal.SizeOf(typeof(Caps))) == 0) names.Add(caps.Name);
        }
        return names;
    }

    // Opens the device whose name matches one of the wanted names (Windows cuts names to 31 characters), else
    // Windows' default recording device.
    public static WaveIn Open(params string[] wanted)
    {
        var devices = Devices();
        uint device = WaveMapper;
        string name = "the Windows default recording device";
        foreach (var w in wanted)
        {
            if (string.IsNullOrEmpty(w)) continue;
            int i = devices.FindIndex(d => w.StartsWith(d, StringComparison.OrdinalIgnoreCase)
                || d.StartsWith(w, StringComparison.OrdinalIgnoreCase)
                || w.IndexOf(d, StringComparison.OrdinalIgnoreCase) >= 0);
            if (i < 0) continue;
            device = (uint)i;
            name = devices[i];
            break;
        }
        var format = new WaveFormat
        {
            Tag = 1, Channels = 1, SamplesPerSec = Wire.MicRate, AvgBytesPerSec = Wire.MicRate * 2, BlockAlign = 2, BitsPerSample = 16,
        };
        int error = waveInOpen(out var handle, device, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        if (error != 0) throw new InvalidOperationException($"waveInOpen failed ({error}) for {name}");
        var wave = new WaveIn { _handle = handle, Name = name };
        for (int i = 0; i < Buffers; i++)
        {
            var header = new WaveHeader { Data = Marshal.AllocHGlobal(SamplesPerBuffer * 2), BufferLength = SamplesPerBuffer * 2 };
            wave._headers[i] = Marshal.AllocHGlobal(HeaderSize);
            Marshal.StructureToPtr(header, wave._headers[i], false);
            waveInPrepareHeader(handle, wave._headers[i], HeaderSize);
            waveInAddBuffer(handle, wave._headers[i], HeaderSize);
        }
        waveInStart(handle);
        return wave;
    }

    // Moves every finished buffer into the list, in order, and gives the buffer back to the driver.
    public void Pull(List<short> into)
    {
        for (int k = 0; k < Buffers; k++)
        {
            var ptr = _headers[_next];
            if (((uint)Marshal.ReadInt32(ptr, FlagsAt) & Done) == 0) return;
            var header = (WaveHeader)Marshal.PtrToStructure(ptr, typeof(WaveHeader));
            int samples = (int)header.BytesRecorded / 2;
            Marshal.Copy(header.Data, _scratch, 0, samples);
            for (int i = 0; i < samples; i++) into.Add(_scratch[i]);
            waveInUnprepareHeader(_handle, ptr, HeaderSize);
            header.Flags = 0;
            header.BytesRecorded = 0;
            Marshal.StructureToPtr(header, ptr, false);
            waveInPrepareHeader(_handle, ptr, HeaderSize);
            waveInAddBuffer(_handle, ptr, HeaderSize);
            _next = (_next + 1) % Buffers;
        }
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        waveInReset(_handle);
        foreach (var ptr in _headers)
        {
            if (ptr == IntPtr.Zero) continue;
            waveInUnprepareHeader(_handle, ptr, HeaderSize);
            var header = (WaveHeader)Marshal.PtrToStructure(ptr, typeof(WaveHeader));
            Marshal.FreeHGlobal(header.Data);
            Marshal.FreeHGlobal(ptr);
        }
        waveInClose(_handle);
        _handle = IntPtr.Zero;
    }
}

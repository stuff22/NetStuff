using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Platforms.Windows;

/// <param name="Id">Kennung des Aufnahmegeräts in Windows (bleibt nach Ab- und Anstecken gleich)</param>
public sealed record Microphone(string Id, string Name)
{
    public override string ToString() => Name;   // Listeneintrag, auch für Bildschirmleser
}

/// <summary>
/// Laufender Ton als Stream: Die Aufnahme schreibt, die Spracherkennung liest. <see cref="Read"/> wartet, bis genug da ist –
/// SAPI hält einen zu kurzen Block sonst für das Ende. Format: 16 kHz, 16 Bit, mono.
/// </summary>
public sealed class LiveAudioStream : Stream
{
    public const int SampleRate = 16000;
    private readonly Queue<byte[]> _blocks = new();
    private int _offset;
    private bool _ended;
    private long _position;

    /// <summary>Lautester Wert bisher (0–32768). Ein stummes Gerät liefert 0 oder nur ein Bit Rauschen.</summary>
    public int Peak { get; private set; }
    public bool HasSignal => Peak > 20;
    /// <summary>Pegel jedes Blocks von 0 (−70 dB und leiser) bis 100 (Vollausschlag), auf dem Aufnahme-Thread.</summary>
    public event Action<int> Level;
    /// <summary>false = Ton nur messen und sofort verwerfen.</summary>
    public bool Keep { get; init; } = true;

    public void Feed(byte[] pcm)
    {
        int peak = 0;
        foreach (var s in MemoryMarshal.Cast<byte, short>(pcm)) peak = Math.Max(peak, Math.Abs((int)s));
        lock (_blocks)
        {
            if (_ended) return;
            Peak = Math.Max(Peak, peak);
            if (Keep && pcm.Length > 0) { _blocks.Enqueue(pcm); Monitor.PulseAll(_blocks); }
        }
        Level?.Invoke(peak == 0 ? 0 : (int)Math.Clamp((20 * Math.Log10(peak / 32768.0) + 70) / 70 * 100, 0, 100));
    }

    public void End() { lock (_blocks) { _ended = true; Monitor.PulseAll(_blocks); } }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read = 0;
        lock (_blocks)
            while (read < count)
            {
                while (_blocks.Count == 0 && !_ended) Monitor.Wait(_blocks);
                if (_blocks.Count == 0) break;
                var b = _blocks.Peek();
                int n = Math.Min(count - read, b.Length - _offset);
                Buffer.BlockCopy(b, _offset, buffer, offset + read, n);
                read += n;
                _offset += n;
                if (_offset == b.Length) { _blocks.Dequeue(); _offset = 0; }
            }
        _position += read;
        return read;
    }

    protected override void Dispose(bool disposing) { End(); base.Dispose(disposing); }

    // SAPI fragt Länge und Position ab, obwohl es ein laufender Strom ist
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => -1;
    public override long Position { get => _position; set { } }
    public override long Seek(long offset, SeekOrigin origin) => _position;
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Aufnahme von einem bestimmten Mikrofon (winmm). Die Windows-Spracherkennung selbst kennt nur das Standardmikrofon.
/// Der Ton bleibt im Arbeitsspeicher und wird nach dem Erkennen verworfen.
/// </summary>
public sealed class WindowsMicrophone : IDisposable
{
    private const int BlockBytes = LiveAudioStream.SampleRate * 2 / 20;   // 50 ms
    private const int Blocks = 8;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new();

    public LiveAudioStream Stream { get; }

    /* ------------------------------------------------------------------ Geräte */

    public static List<Microphone> List()
    {
        var result = new List<Microphone>();
        uint n = waveInGetNumDevs();
        for (uint i = 0; i < n; i++)
        {
            var id = EndpointId(i);
            if (id != "") result.Add(new Microphone(id, FullName(id) ?? CapsName(i)));
        }
        return result;
    }

    /// <summary>Das Mikrofon, das Windows als Standard verwendet, oder null.</summary>
    public static Microphone Default()
    {
        if (waveInMessage(Mapper, PreferredGet, out uint index, out uint _) != 0 || index == uint.MaxValue) return null;
        var id = EndpointId(index);
        return id == "" ? null : new Microphone(id, FullName(id) ?? CapsName(index));
    }

    private static string EndpointId(uint device)
    {
        if (waveInMessage((nint)device, QueryIdSize, out uint bytes, 0) != 0 || bytes is < 4 or > 2048) return "";
        var buffer = new char[bytes / 2];
        return waveInMessage((nint)device, QueryId, buffer, (nint)bytes) == 0 ? new string(buffer).TrimEnd('\0') : "";
    }

    /// <summary>Vollständiger Name wie in den Windows-Einstellungen (winmm kürzt auf 31 Zeichen).</summary>
    private static string FullName(string id)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{id[(id.LastIndexOf('.') + 1)..]}\Properties");
            var name = k?.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string;
            var device = k?.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string;
            return string.IsNullOrEmpty(name) ? null : string.IsNullOrEmpty(device) ? name : $"{name} ({device})";
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static string CapsName(uint device) =>
        waveInGetDevCapsW((nint)device, out var c, (uint)Marshal.SizeOf<WaveInCaps>()) == 0 ? c.Name : "Mikrofon " + (device + 1);

    /* ------------------------------------------------------------------ Aufnahme */

    /// <param name="id">Kennung aus <see cref="List"/>; leer = Windows-Standard</param>
    /// <param name="keep">false = nur den Pegel messen, Ton sofort verwerfen</param>
    /// <exception cref="SpeechException">nicht angeschlossen, belegt oder gesperrt</exception>
    public WindowsMicrophone(string id, string name, bool keep = true)
    {
        uint device = uint.MaxValue;   // WAVE_MAPPER
        if (!string.IsNullOrEmpty(id))
        {
            uint n = waveInGetNumDevs();
            for (uint i = 0; i < n && device == uint.MaxValue; i++) if (EndpointId(i) == id) device = i;
            if (device == uint.MaxValue)
                throw new SpeechException(L.F("Das gewählte Mikrofon „{0}“ ist nicht angeschlossen. Ein anderes wählen Sie unter Einstellungen → Sprachsteuerung.", name));
        }
        var format = new WaveFormat { Tag = 1, Channels = 1, Rate = LiveAudioStream.SampleRate, BytesPerSec = LiveAudioStream.SampleRate * 2, Align = 2, Bits = 16 };
        var ready = new AutoResetEvent(false);
        int error = waveInOpen(out var handle, device, ref format, ready.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent);
        if (error != 0)
        {
            ready.Dispose();
            throw new SpeechException(L.F("Das Mikrofon „{0}“ lässt sich nicht öffnen (Fehler {1}). Bitte prüfen, ob es angeschlossen ist und ob Windows unter Datenschutz und Sicherheit → Mikrofon den Zugriff für Desktop-Apps erlaubt.", name, error));
        }
        Stream = new LiveAudioStream { Keep = keep };
        _thread = new Thread(() => Record(handle, ready)) { IsBackground = true, Name = "Mikrofon" };
        _thread.Start();
    }

    private void Record(nint handle, AutoResetEvent ready)
    {
        int headerSize = Marshal.SizeOf<WaveHeader>();
        int flagsOffset = (int)Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Flags)), recordedOffset = (int)Marshal.OffsetOf<WaveHeader>(nameof(WaveHeader.Recorded));
        var memory = Marshal.AllocHGlobal(Blocks * (headerSize + BlockBytes));
        nint Header(int i) => memory + i * headerSize;
        try
        {
            for (int i = 0; i < Blocks; i++)
            {
                Marshal.StructureToPtr(new WaveHeader { Data = memory + Blocks * headerSize + i * BlockBytes, Length = BlockBytes }, Header(i), false);
                waveInPrepareHeader(handle, Header(i), (uint)headerSize);
                waveInAddBuffer(handle, Header(i), (uint)headerSize);
            }
            int next = 0;
            if (waveInStart(handle) != 0) return;
            while (!_stop.IsSet)
            {
                if (!ready.WaitOne(2000)) return;   // abgesteckt: es kommen keine Blöcke mehr
                while (!_stop.IsSet && (Marshal.ReadInt32(Header(next), flagsOffset) & Done) != 0)
                {
                    var pcm = new byte[Marshal.ReadInt32(Header(next), recordedOffset) & ~1];
                    Marshal.Copy(memory + Blocks * headerSize + next * BlockBytes, pcm, 0, pcm.Length);
                    Stream.Feed(pcm);
                    if (waveInAddBuffer(handle, Header(next), (uint)headerSize) != 0) return;
                    next = (next + 1) % Blocks;
                }
            }
        }
        finally
        {
            Stream.End();
            waveInReset(handle);
            for (int i = 0; i < Blocks; i++) waveInUnprepareHeader(handle, Header(i), (uint)headerSize);
            waveInClose(handle);
            Marshal.FreeHGlobal(memory);
            ready.Dispose();
        }
    }

    public void Dispose()
    {
        _stop.Set();
        Stream.End();
        if (Thread.CurrentThread != _thread) _thread.Join(3000);
    }

    /* ------------------------------------------------------------------ winmm */

    private const nint Mapper = -1;
    private const uint QueryId = 0x0811, QueryIdSize = 0x0812, PreferredGet = 0x2015, CallbackEvent = 0x00050000;
    private const int Done = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat { public ushort Tag, Channels; public int Rate, BytesPerSec; public ushort Align, Bits, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader { public nint Data; public int Length, Recorded; public nint User; public int Flags, Loops; public nint Next, Reserved; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct WaveInCaps
    {
        public ushort Manufacturer, Product; public uint DriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint Formats; public ushort Channels, Reserved;
    }

    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveInGetDevCapsW(nint device, out WaveInCaps caps, uint size);
    [DllImport("winmm.dll")] private static extern int waveInMessage(nint device, uint message, out uint a, nint b);
    [DllImport("winmm.dll")] private static extern int waveInMessage(nint device, uint message, out uint a, out uint b);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveInMessage(nint device, uint message, [Out] char[] a, nint b);
    [DllImport("winmm.dll")] private static extern int waveInOpen(out nint handle, uint device, ref WaveFormat format, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInStart(nint handle);
    [DllImport("winmm.dll")] private static extern int waveInReset(nint handle);
    [DllImport("winmm.dll")] private static extern int waveInClose(nint handle);
}

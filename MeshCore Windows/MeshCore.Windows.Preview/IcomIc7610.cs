using System.Diagnostics;
using System.IO.Ports;
using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed class HfCatReleaseException(string radio, Exception cause)
    : IOException($"{radio} did not confirm RX. Stop transmission at the radio before resuming HFLink.", cause);

internal sealed class IcomIc7610 : IDisposable
{
    private const byte Controller = 0xE0;
    private const int TimeoutMs = 450;
    private readonly SerialPort _port;
    private readonly byte _address;

    internal IcomIc7610(Js8StationSettings station)
    {
        _address = (byte)station.CiVAddress;
        _port = new SerialPort(station.CatPort, station.CatBaud, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None, RtsEnable = false, DtrEnable = false, WriteTimeout = TimeoutMs
        };
        try { _port.Open(); }
        catch { _port.Dispose(); throw; }
    }

    internal void Tune(int dialHz)
    {
        RequireReceive();
        byte[] frequency = EncodeFrequency(dialHz);
        Command([0x05, .. frequency]);
        Command([0x06, 0x01, 0x01]); // USB, FIL1
        Command([0x1A, 0x06, 0x01, 0x01]); // DATA1, FIL1
        if (!Query([0x03], 5).AsSpan().SequenceEqual(frequency))
            throw new IOException("IC-7610 frequency readback did not match the selected band.");
    }

    internal int ReadDialHz()
    {
        byte[] bcd = Query([0x03], 5);
        long value = 0;
        for (int index = bcd.Length - 1; index >= 0; index--)
        {
            int high = bcd[index] >> 4, low = bcd[index] & 15;
            if (high > 9 || low > 9) throw new IOException("The IC-7610 returned an invalid frequency.");
            value = value * 100 + high * 10 + low;
        }
        if (value > int.MaxValue) throw new IOException("The IC-7610 returned an invalid frequency.");
        return (int)value;
    }

    internal void CheckTransmitDial(int dialHz)
    {
        RequireReceive();
        if (Query([0x0F], 1)[0] != 0)
            throw new InvalidOperationException("Turn Split off on the IC-7610 before transmitting with HFLink.");
        if (!Query([0x03], 5).AsSpan().SequenceEqual(EncodeFrequency(dialHz)))
            throw new InvalidOperationException("The IC-7610 dial no longer matches HFLink. Re-select the band in HFLink Settings.");
    }

    internal void SetPtt(bool asserted)
    {
        if (asserted)
        {
            Command([0x1C, 0x00, 0x01]);
            return;
        }
        try { ReturnToReceive(); }
        catch (Exception first) when (first is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
        {
            try { ReturnToReceive(); }
            catch (Exception second) when (second is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
            {
                throw new HfCatReleaseException("The IC-7610", second);
            }
        }
    }

    private void ReturnToReceive()
    {
        // Read actual RX state even when the modem missed the acknowledgement.
        try { Command([0x1C, 0x00, 0x00]); }
        catch (TimeoutException) { }
        RequireReceive();
    }

    private void RequireReceive()
    {
        if (Query([0x1C, 0x00], 1)[0] != 0)
            throw new IOException("The IC-7610 is still in TX.");
    }

    private void Command(byte[] request) => Exchange(request, [0xFB], 0);
    private byte[] Query(byte[] request, int length) => Exchange(request, request, length);

    private byte[] Exchange(byte[] request, byte[] response, int length)
    {
        _port.DiscardInBuffer();
        byte[] frame = [0xFE, 0xFE, _address, Controller, .. request, 0xFD];
        _port.Write(frame, 0, frame.Length);
        var elapsed = Stopwatch.StartNew();
        try
        {
            return ReadResponse(() =>
            {
                int remaining = TimeoutMs - (int)elapsed.ElapsedMilliseconds;
                if (remaining <= 0) throw new TimeoutException();
                _port.ReadTimeout = remaining;
                return (byte)_port.ReadByte();
            }, _address, response, length);
        }
        catch (TimeoutException error)
        {
            throw new TimeoutException("IC-7610 CI-V did not respond. Check the USB COM port, baud rate and CI-V address.", error);
        }
    }

    internal static byte[] EncodeFrequency(int hz)
    {
        var bcd = new byte[5];
        for (int index = 0; index < bcd.Length; index++, hz /= 100)
            bcd[index] = (byte)((hz / 10 % 10 << 4) | (hz % 10));
        return bcd;
    }

    internal static byte[] ReadResponse(Func<byte> read, byte address, byte[] prefix, int length)
    {
        // CI-V may echo a request or send unsolicited frames. Match the radio, controller and payload.
        Span<byte> frame = stackalloc byte[16];
        int preamble = 0, count = 0;
        while (true)
        {
            byte value = read();
            if (value == 0xFE)
            {
                preamble = count > 0 ? 1 : Math.Min(2, preamble + 1);
                count = 0;
                continue;
            }
            if (preamble != 2) { preamble = 0; continue; }
            if (value == 0xFD)
            {
                if (count >= 3 && frame[0] == Controller && frame[1] == address)
                {
                    if (count == 3 && frame[2] == 0xFA) throw new IOException("The IC-7610 rejected the CI-V command.");
                    if (count == 2 + prefix.Length + length && frame.Slice(2, prefix.Length).SequenceEqual(prefix))
                        return frame.Slice(2 + prefix.Length, length).ToArray();
                }
                preamble = count = 0;
            }
            else if (count < frame.Length) frame[count++] = value;
            else preamble = count = 0;
        }
    }

    public void Dispose() => _port.Dispose();
}

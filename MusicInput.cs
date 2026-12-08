using System;
using System.Buffers.Binary;
using System.Threading;
using NAudio.Wave;

sealed class MusicInput : IDisposable
{
    readonly WasapiLoopbackCapture capture;
    readonly WaveFormat format;
    readonly bool floatingPoint;
    readonly double lowPass;
    readonly double[] bass;
    AudioReading reading;
    string error;

    public MusicInput()
    {
        capture = new WasapiLoopbackCapture();
        try
        {
            format = capture.WaveFormat;
            var extensible = format as WaveFormatExtensible;
            floatingPoint = format.Encoding == WaveFormatEncoding.IeeeFloat ||
                extensible?.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
            bool pcm = format.Encoding == WaveFormatEncoding.Pcm ||
                extensible?.SubFormat == new Guid("00000001-0000-0010-8000-00aa00389b71");
            if (!(floatingPoint && format.BitsPerSample == 32) &&
                !(pcm && format.BitsPerSample is 16 or 24 or 32))
                throw new NotSupportedException("Unsupported Windows playback format: " + format);

            lowPass = 1 - Math.Exp(-2 * Math.PI * 150 / format.SampleRate);
            bass = new double[format.Channels];
            capture.DataAvailable += Analyze;
            capture.RecordingStopped += (_, e) => Volatile.Write(ref error,
                e.Exception?.Message ?? "Windows stopped audio capture. Start it again to use the current output device.");
            capture.StartRecording();
        }
        catch
        {
            capture.Dispose();
            throw;
        }
    }

    public string Error => Volatile.Read(ref error);

    public (double Level, double Bass) GetLevels()
    {
        AudioReading current = Volatile.Read(ref reading);
        if (current == null) return (0, 0);
        double decay = Math.Exp(-Math.Max(0, Environment.TickCount64 - current.Time - 180) / 160.0);
        return (current.Level * decay, current.Bass * decay);
    }

    void Analyze(object sender, WaveInEventArgs e)
    {
        int bytesPerSample = format.BitsPerSample / 8;
        int samples = e.BytesRecorded / format.BlockAlign * format.Channels;
        if (samples == 0) return;

        double energy = 0, bassEnergy = 0;
        for (int index = 0; index < samples; index++)
        {
            ReadOnlySpan<byte> sample = e.Buffer.AsSpan(index * bytesPerSample, bytesPerSample);
            double value = bytesPerSample switch
            {
                2 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768.0,
                3 => ((sample[0] << 8) | (sample[1] << 16) | (sample[2] << 24)) / 2147483648.0,
                _ when floatingPoint => BinaryPrimitives.ReadSingleLittleEndian(sample),
                _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648.0
            };
            if (!double.IsFinite(value)) value = 0;
            int channel = index % format.Channels;
            bass[channel] += lowPass * (value - bass[channel]);
            energy += value * value;
            bassEnergy += bass[channel] * bass[channel];
        }

        Volatile.Write(ref reading, new AudioReading(
            Math.Sqrt(energy / samples), Math.Sqrt(bassEnergy / samples), Environment.TickCount64));
    }

    public void Dispose() => capture.Dispose();

    sealed record AudioReading(double Level, double Bass, long Time);
}

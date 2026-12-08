using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json.Serialization;

sealed record Fixture(Guid Id, string Name, int Red, int Green, int Blue, int Dimmer)
{
    [JsonIgnore]
    public IEnumerable<int> Channels => new[] { Red, Green, Blue, Dimmer }.Where(channel => channel != 0);

    public void Write(byte[] frame, Color color, double level)
    {
        double scale = Dimmer == 0 ? level : 1;
        frame[Red] = (byte)Math.Round(color.R * scale);
        frame[Green] = (byte)Math.Round(color.G * scale);
        frame[Blue] = (byte)Math.Round(color.B * scale);
        if (Dimmer != 0) frame[Dimmer] = (byte)Math.Round(255 * level);
    }

    public override string ToString() => $"{Name}  ·  R{Red} G{Green} B{Blue}" + (Dimmer == 0 ? "" : $" D{Dimmer}");
}

sealed record Cue(Guid[] Targets, int Rgb, int Level, int Fade, int Hold, int Cooldown)
{
    [JsonIgnore]
    public Color Color => Color.FromArgb(Rgb);
    [JsonIgnore]
    public long Duration => (long)Fade + Hold + Cooldown;
}

sealed record ShowDocument(List<Fixture> Fixtures, List<Cue> Cues, bool Loop);

sealed class ShowPlayback
{
    readonly Cue[] cues;
    readonly byte[][] looks;
    readonly bool loop;
    readonly long duration;

    public ShowPlayback(IEnumerable<Cue> sequence, IReadOnlyDictionary<Guid, Fixture> fixtures, bool loop)
    {
        cues = sequence.ToArray();
        this.loop = loop;
        duration = cues.Sum(cue => cue.Duration);
        looks = cues.Select(cue =>
        {
            var look = new byte[513];
            foreach (Guid id in cue.Targets)
                fixtures[id].Write(look, cue.Color, cue.Level / 100.0);
            return look;
        }).ToArray();
    }

    public bool Render(long elapsed, byte[] destination, out int index, out string phase)
    {
        index = 0;
        phase = "Complete";
        if (!loop && elapsed >= duration) return false;

        bool repeated = elapsed >= duration;
        long position = elapsed % duration;
        while (position >= cues[index].Duration)
            position -= cues[index++].Duration;

        Cue cue = cues[index];
        if (position >= cue.Fade + cue.Hold)
        {
            phase = "Cooldown";
            return true;
        }

        if (position >= cue.Fade)
        {
            phase = "Hold";
            Array.Copy(looks[index], destination, destination.Length);
            return true;
        }

        phase = "Fade";
        int previous = index == 0 ? (repeated ? cues.Length - 1 : -1) : index - 1;
        byte[] from = previous >= 0 && cues[previous].Cooldown == 0 ? looks[previous] : null;
        double mix = position / (double)cue.Fade;
        for (int channel = 1; channel < destination.Length; channel++)
        {
            int start = from == null ? 0 : from[channel];
            destination[channel] = (byte)Math.Round(start + (looks[index][channel] - start) * mix);
        }
        return true;
    }
}

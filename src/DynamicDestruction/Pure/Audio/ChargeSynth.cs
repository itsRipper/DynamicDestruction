using System;

namespace DynamicDestruction.Pure.Audio;

internal static class ChargeSynth
{
    public const int Rate = 44100;

    public static float[] Key(double pitch)
    {
        var samples = new float[Samples(0.085)];
        Click(samples, 0, 0.0025, 0.35, 11);
        Tone(samples, 0.006, 0.07, pitch, 0.5);
        return Normalize(samples);
    }

    public static float[] Armed()
    {
        var samples = new float[Samples(0.2)];
        Tone(samples, 0, 0.06, 1850, 0.5);
        Tone(samples, 0.09, 0.1, 2650, 0.5);
        return Normalize(samples);
    }

    public static float[] Beep(double seconds) => Normalize(Tone(new float[Samples(seconds + 0.01)], 0, seconds, 3150, 0.5));

    public static float[] Strap()
    {
        var samples = new float[Samples(0.55)];
        Thud(samples, 0, 75, 0.7);
        var random = new Random(23);
        for (var rip = 0; rip < 2; rip++)
        {
            var start = 0.08 + rip * 0.22;
            Crackle(samples, random, start, 0.17, 2600, density: 0.22, level: 0.4, sticky: 0);
        }
        return Normalize(samples);
    }

    public static float[] Tape()
    {
        var samples = new float[Samples(0.7)];
        Thud(samples, 0, 90, 0.6);
        var random = new Random(41);
        // The peel itself: a band of noise pulsing as the tape lets go in jerks.
        double low = 0;
        for (var i = Samples(0.07); i < Samples(0.62); i++)
        {
            var t = (i - Samples(0.07)) / (double)Samples(0.55);
            var white = random.NextDouble() * 2 - 1;
            low += (white - low) * 0.3;
            var jerk = 0.55 + 0.45 * Math.Sin(2 * Math.PI * 38 * i / Rate);
            samples[i] += (float)((white - low) * 0.22 * Math.Sin(Math.PI * t) * jerk);
        }
        Crackle(samples, random, 0.07, 0.55, 1700, density: 0.2, level: 0.35, sticky: 38);
        return Normalize(samples);
    }

    public static float[] Ignite()
    {
        var samples = new float[Samples(0.3)];
        Click(samples, 0, 0.004, 0.6, 5);
        Ring(samples, 0, 0.05, 4300, 0.25);
        Ring(samples, 0, 0.035, 6150, 0.15);
        var random = new Random(7);
        var start = Samples(0.085);
        for (var i = 0; i < Samples(0.03); i++)
        {
            var t = i / (double)Rate;
            var decay = Math.Exp(-t / 0.008);
            samples[start + i] += (float)((random.NextDouble() * 2 - 1) * 0.8 * decay + Math.Sin(2 * Math.PI * 160 * t) * 0.5 * decay);
        }
        return Normalize(samples);
    }

    public static float[] Fuse()
    {
        const double seconds = 1.2, fade = 0.15;
        var raw = new float[Samples(seconds) + Samples(fade)];
        var random = new Random(13);
        double low = 0, flutter = 0.6, target = 0.6;
        for (var i = 0; i < raw.Length; i++)
        {
            if (i % 441 == 0) target = 0.35 + random.NextDouble() * 0.65;
            flutter += (target - flutter) * 0.002;
            var white = random.NextDouble() * 2 - 1;
            low += (white - low) * 0.35;
            raw[i] = (float)((white - low * 0.6) * 0.28 * flutter);
        }
        Crackle(raw, random, 0, seconds + fade, 3800, density: 0.004, level: 0.6, sticky: 0);
        return Loop(raw, Samples(seconds));
    }

    public static float[] Burner()
    {
        const double seconds = 1.6, fade = 0.2;
        var raw = new float[Samples(seconds) + Samples(fade)];
        var random = new Random(29);
        double roar = 0, body = 0, hiss = 0, flutter = 1, target = 1;
        var low = 1 - Math.Exp(-2 * Math.PI * 900 / Rate);
        var floor = 1 - Math.Exp(-2 * Math.PI * 90 / Rate);
        for (var i = 0; i < raw.Length; i++)
        {
            if (i % 600 == 0) target = 0.7 + random.NextDouble() * 0.5;
            flutter += (target - flutter) * 0.004;
            var white = random.NextDouble() * 2 - 1;
            roar += (white - roar) * low;
            body += (roar - body) * floor;
            hiss += (white - hiss) * 0.6;
            raw[i] = (float)((roar - body) * 2.2 * flutter + (white - hiss) * 0.09);
        }
        return Loop(raw, Samples(seconds));
    }

    public static float[] Sizzle()
    {
        const double seconds = 1.4, fade = 0.2;
        var raw = new float[Samples(seconds) + Samples(fade)];
        var random = new Random(31);
        double previous = 0, swell = 1, target = 1;
        for (var i = 0; i < raw.Length; i++)
        {
            if (i % 2205 == 0) target = 0.6 + random.NextDouble() * 0.6;
            swell += (target - swell) * 0.0008;
            var white = random.NextDouble() * 2 - 1;
            raw[i] = (float)((white - previous * 0.85) * 0.2 * swell);
            previous = white;
        }
        Crackle(raw, random, 0, seconds + fade, 5200, density: 0.02, level: 0.9, sticky: 7);
        return Loop(raw, Samples(seconds));
    }

    // The tail fades into the head, so the end flows into the start.
    private static float[] Loop(float[] raw, int length)
    {
        var loop = new float[length];
        var overlap = raw.Length - length;
        for (var i = 0; i < length; i++)
        {
            loop[i] = raw[i];
            if (i < overlap)
            {
                var w = i / (double)overlap;
                loop[i] = (float)(raw[i] * w + raw[length + i] * (1 - w));
            }
        }
        return Normalize(loop);
    }

    private static int Samples(double seconds) => (int)(seconds * Rate);

    private static float[] Tone(float[] samples, double start, double seconds, double pitch, double level)
    {
        var first = Samples(start);
        var count = Math.Min(Samples(seconds), samples.Length - first);
        var edge = Samples(0.004);
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)Rate;
            var envelope = Math.Min(1, Math.Min(i, count - i) / (double)edge);
            var phase = 2 * Math.PI * pitch * t;
            // A piezo is closer to a square than a sine: odd harmonics.
            samples[first + i] += (float)(level * envelope * (Math.Sin(phase) + 0.3 * Math.Sin(3 * phase) + 0.12 * Math.Sin(5 * phase)));
        }
        return samples;
    }

    private static void Click(float[] samples, double start, double seconds, double level, int seed)
    {
        var random = new Random(seed);
        var first = Samples(start);
        double previous = 0;
        for (var i = 0; i < Samples(seconds); i++)
        {
            var white = random.NextDouble() * 2 - 1;
            samples[first + i] += (float)((white - previous) * level * Math.Exp(-i / (double)Samples(seconds / 3)));
            previous = white;
        }
    }

    private static void Ring(float[] samples, double start, double seconds, double pitch, double level)
    {
        var first = Samples(start);
        for (var i = 0; i < Samples(seconds); i++)
        {
            var t = i / (double)Rate;
            samples[first + i] += (float)(level * Math.Sin(2 * Math.PI * pitch * t) * Math.Exp(-t / (seconds / 4)));
        }
    }

    private static void Thud(float[] samples, double start, double pitch, double level)
    {
        var first = Samples(start);
        var random = new Random(3);
        double low = 0;
        for (var i = 0; i < Samples(0.14); i++)
        {
            var t = i / (double)Rate;
            low += ((random.NextDouble() * 2 - 1) - low) * 0.05;
            var body = Math.Sin(2 * Math.PI * pitch * t * (1 - 0.6 * t)) * Math.Exp(-t / 0.035);
            samples[first + i] += (float)(level * (body + low * 2.5 * Math.Exp(-t / 0.012)));
        }
    }

    // sticky pulses the grain density (Hz) like tape peeling in jerks.
    private static void Crackle(float[] samples, Random random, double start, double seconds, double brightness,
        double density, double level, double sticky)
    {
        var first = Samples(start);
        var count = Math.Min(Samples(seconds), samples.Length - first);
        var grain = Math.Max(8, (int)(Rate / brightness));
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)count;
            var envelope = Math.Sin(Math.PI * t);
            var pulse = sticky > 0 ? 0.5 + 0.5 * Math.Sin(2 * Math.PI * sticky * i / Rate) : 1;
            if (random.NextDouble() > density * envelope * pulse * 0.25) continue;
            var amplitude = level * (0.4 + random.NextDouble() * 0.6);
            var length = Math.Min(grain * (1 + random.Next(3)), count - i);
            double previous = 0;
            for (var k = 0; k < length; k++)
            {
                var white = random.NextDouble() * 2 - 1;
                samples[first + i + k] += (float)((white - previous * 0.7) * amplitude * (1 - k / (double)length));
                previous = white;
            }
        }
    }

    private static float[] Normalize(float[] samples)
    {
        var peak = 0f;
        foreach (var sample in samples) peak = Math.Max(peak, Math.Abs(sample));
        if (peak > 0)
            for (var i = 0; i < samples.Length; i++) samples[i] *= 0.9f / peak;
        return samples;
    }
}

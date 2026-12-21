using System;
using DynamicDestruction.Pure.Debris;

namespace DynamicDestruction.Pure.Audio;

// EFT's own impact sounds are bullet hits and read wrong for a falling slab.
internal static class DestructionSynth
{
    public const int Rate = 44100;

    public static float[] Impact(DebrisMaterial material, bool large, int seed)
    {
        var random = new Random(seed);
        var samples = new float[Samples(material == DebrisMaterial.Metal ? 1.4 : 0.4)];
        switch (material)
        {
            case DebrisMaterial.Metal:
                Body(samples, random, 0, large ? 250 : 500, 7000, 60, 0.03, large ? 0.16 : 0.1, 0.8);
                Noise(samples, random, 0, 0.012, 2500, 8000, 0.7);
                Bounces(samples, random, large, DebrisMaterial.Metal);
                break;
            case DebrisMaterial.Wood:
                Noise(samples, random, 0, large ? 0.03 : 0.018, 60, large ? 350 : 500, 0.9);
                Body(samples, random, 0, large ? 180 : 260, 3200, 48, 0.006, 0.022, 0.9);
                Noise(samples, random, 0, 0.008, 1200, 5000, 0.6);
                Bounces(samples, random, large, DebrisMaterial.Wood);
                break;
            default:
                var soft = material == DebrisMaterial.Plaster;
                Thump(samples, 0, (large ? 70 : 120) * (soft ? 1.2 : 1), large ? 0.06 : 0.035, soft ? 0.7 : 1);
                Noise(samples, random, 0, large ? 0.05 : 0.03, soft ? 600 : 900, soft ? 2200 : 3200, 0.8);
                Grains(samples, random, 0.015, large ? 0.25 : 0.12, large ? 18 : 7, 1200, soft ? 3500 : 6000, 0.35);
                break;
        }
        return Normalize(samples);
    }

    public static float[] Blow(DebrisMaterial material, int seed)
    {
        var random = new Random(seed);
        var samples = new float[Samples(material == DebrisMaterial.Metal ? 1.6 : 0.7)];
        switch (material)
        {
            case DebrisMaterial.Metal:
                Thump(samples, 0, 75, 0.05, 1);
                Noise(samples, random, 0, 0.006, 1500, 9000, 0.9);
                Body(samples, random, 0, 140, 5000, 80, 0.06, 0.4, 1);
                break;
            case DebrisMaterial.Wood:
                Thump(samples, 0, 95, 0.045, 1);
                Body(samples, random, 0, 110, 1400, 40, 0.01, 0.05, 0.9);
                Splinter(samples, random, 0.004, 0.12, 0.55);
                Body(samples, random, 0, 1800, 5200, 20, 0.004, 0.015, 0.25);
                Pieces(samples, random, 0.08, 0.5, 4, DebrisMaterial.Wood, 0.3);
                break;
            default:
                var soft = material == DebrisMaterial.Plaster;
                Thump(samples, 0, soft ? 80 : 62, soft ? 0.05 : 0.07, 1);
                Noise(samples, random, 0, 0.012, soft ? 500 : 800, soft ? 4000 : 7000, soft ? 0.7 : 1);
                Body(samples, random, 0, 1600, 5200, 24, 0.004, 0.02, 0.3);
                Grains(samples, random, 0.02, 0.5, soft ? 50 : 70, 900, soft ? 3500 : 6000, 0.3);
                Pieces(samples, random, 0.06, 0.55, soft ? 3 : 5, material, 0.35);
                break;
        }
        return Normalize(samples);
    }

    public static float[] Break(DebrisMaterial material, int seed)
    {
        var random = new Random(seed);
        var samples = new float[Samples(2.2)];
        switch (material)
        {
            case DebrisMaterial.Metal:
                Noise(samples, random, 0, 0.25, 1800, 5000, 0.5);
                Body(samples, random, 0, 120, 6000, 90, 0.08, 0.5, 0.9);
                Pieces(samples, random, 0.15, 1.4, 6, DebrisMaterial.Metal, 0.4);
                break;
            case DebrisMaterial.Wood:
                Splinter(samples, random, 0, 0.35, 0.9);
                Thump(samples, 0, 90, 0.08, 0.6);
                Pieces(samples, random, 0.1, 1.2, 10, DebrisMaterial.Wood, 0.45);
                break;
            default:
                var soft = material == DebrisMaterial.Plaster;
                Noise(samples, random, 0, 0.06, 500, 7000, 1);
                Thump(samples, 0, 55, 0.18, 1);
                Rumble(samples, random, 0, 1.2, 0.45);
                Grains(samples, random, 0.03, 1.9, soft ? 260 : 340, 900, soft ? 4000 : 6500, 0.35);
                Pieces(samples, random, 0.12, 1.6, soft ? 8 : 14, material, 0.55);
                break;
        }
        return Normalize(samples);
    }

    public static float[] Collapse(int seed)
    {
        var random = new Random(seed);
        var samples = new float[Samples(4.5)];
        Thump(samples, 0, 45, 0.3, 1);
        Rumble(samples, random, 0, 4.2, 0.9);
        Grains(samples, random, 0.1, 4.0, 900, 700, 5500, 0.3);
        Pieces(samples, random, 0.2, 3.8, 40, DebrisMaterial.Concrete, 0.6);
        return Normalize(samples);
    }

    // Noise through a resonant band rising from 180 to 700 Hz as the swing speeds up, peaking 0.19 s in where the blow lands.
    public static float[] Swing(int seed)
    {
        var random = new Random(seed);
        var samples = new float[Samples(0.45)];
        double low = 0, band = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var t = i / (double)samples.Length;
            var envelope = Math.Pow(Math.Sin(Math.PI * Math.Pow(t, 0.8)), 3);
            // Chamberlin state-variable filter, Q about 1.7.
            var f = 2 * Math.Sin(Math.PI * (180 + 520 * envelope) / Rate);
            low += f * band;
            band += f * (random.NextDouble() * 2 - 1 - low - 0.6 * band);
            samples[i] = (float)(band * envelope);
        }
        return Normalize(samples);
    }

    private static int Samples(double seconds) => (int)(seconds * Rate);

    private static void Thump(float[] samples, double start, double pitch, double decay, double level)
    {
        var first = Samples(start);
        var count = Math.Min(Samples(decay * 6), samples.Length - first);
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)Rate;
            samples[first + i] += (float)(level * Math.Sin(2 * Math.PI * pitch * t * (1 - 0.4 * t / (decay * 6))) * Math.Exp(-t / decay));
        }
    }

    private static void Noise(float[] samples, Random random, double start, double decay, double low, double high, double level)
    {
        var first = Samples(start);
        var count = Math.Min(Samples(decay * 6), samples.Length - first);
        var a = Coefficient(high);
        var b = Coefficient(low);
        double lowPassed = 0, floor = 0;
        for (var i = 0; i < count; i++)
        {
            var white = random.NextDouble() * 2 - 1;
            lowPassed += (white - lowPassed) * a;
            floor += (lowPassed - floor) * b;
            samples[first + i] += (float)(level * 2.5 * (lowPassed - floor) * Math.Exp(-i / (double)Rate / decay));
        }
    }

    // A dense, damped, randomised resonator bank reads as a material without a pitch; few clean modes ring as a note.
    private static void Body(float[] samples, Random random, double start, double low, double high, int count, double minDecay, double maxDecay, double level)
    {
        var first = Samples(start);
        var burst = Samples(0.004);
        var excitation = new double[burst];
        for (var i = 0; i < burst; i++) excitation[i] = (random.NextDouble() * 2 - 1) * (1 - i / (double)burst);
        for (var m = 0; m < count; m++)
        {
            // Spread evenly on a log scale so no band dominates.
            var frequency = low * Math.Pow(high / low, random.NextDouble());
            var decay = minDecay + (maxDecay - minDecay) * random.NextDouble() * random.NextDouble();
            var r = Math.Exp(-1 / (decay * Rate));
            var w = 2 * Math.PI * frequency / Rate;
            var c = 2 * r * Math.Cos(w);
            // A two-pole resonator peaks at about 1 / (2 (1 - r) sin w): equalise, or the lowest ones drown the rest.
            var gain = level * 2 * (1 - r) * Math.Sin(w) * 3 * (0.3 + random.NextDouble()) / Math.Sqrt(count);
            var length = Math.Min(Samples(decay * 6) + burst, samples.Length - first);
            double y1 = 0, y2 = 0;
            for (var i = 0; i < length; i++)
            {
                var y = c * y1 - r * r * y2 + (i < burst ? excitation[i] : 0);
                y2 = y1;
                y1 = y;
                samples[first + i] += (float)(gain * y);
            }
        }
    }

    private static void Bounces(float[] samples, Random random, bool large, DebrisMaterial material)
    {
        var at = 0.0;
        var gain = 0.45;
        var hits = random.Next(1, large ? 4 : 3);
        for (var n = 0; n < hits; n++)
        {
            at += (large ? 0.07 : 0.05) * (0.5 + random.NextDouble()) / (1 + n * 0.5);
            if (material == DebrisMaterial.Metal) Body(samples, random, at, 500, 7000, 24, 0.015, 0.06, gain);
            else Body(samples, random, at, 250, 3200, 16, 0.006, 0.02, gain);
            gain *= 0.55;
        }
    }

    private static void Grains(float[] samples, Random random, double start, double seconds, int count, double low, double high, double level)
    {
        for (var n = 0; n < count; n++)
        {
            // Front-loaded: most grains fall early, the rest trickle.
            var at = start + seconds * Math.Pow(random.NextDouble(), 2.2);
            var fade = 1 - (at - start) / seconds * 0.7;
            Noise(samples, random, at, 0.002 + random.NextDouble() * 0.006, low, high, level * fade * (0.3 + random.NextDouble() * 0.7));
        }
    }

    private static void Pieces(float[] samples, Random random, double start, double seconds, int count, DebrisMaterial material, double level)
    {
        for (var n = 0; n < count; n++)
        {
            var at = start + seconds * Math.Pow(random.NextDouble(), 1.6);
            if (Samples(at) >= samples.Length) continue;
            var gain = level * (0.3 + random.NextDouble() * 0.7) * (1 - (at - start) / seconds * 0.6);
            switch (material)
            {
                case DebrisMaterial.Metal:
                    Body(samples, random, at, 400, 7000, 30, 0.02, 0.09, gain * 0.6);
                    break;
                case DebrisMaterial.Wood:
                    Body(samples, random, at, 200, 3000, 20, 0.006, 0.025, gain);
                    break;
                default:
                    Thump(samples, at, 80 + random.NextDouble() * 90, 0.025, gain);
                    Noise(samples, random, at, 0.015, 800, 3500, gain * 0.7);
                    break;
            }
        }
    }

    private static void Splinter(float[] samples, Random random, double start, double seconds, double level)
    {
        for (var n = 0; n < 60; n++)
        {
            var at = start + seconds * Math.Pow(random.NextDouble(), 3);
            Noise(samples, random, at, 0.001 + random.NextDouble() * 0.003, 1500, 9000, level * (0.4 + random.NextDouble() * 0.6));
        }
    }

    private static void Rumble(float[] samples, Random random, double start, double seconds, double level)
    {
        var first = Samples(start);
        var count = Math.Min(Samples(seconds), samples.Length - first);
        double brown = 0, smooth = 0;
        var a = Coefficient(160);
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)count;
            brown = (brown + (random.NextDouble() * 2 - 1) * 0.04) * 0.998;
            smooth += (brown - smooth) * a;
            var envelope = Math.Min(1, t * 12) * Math.Pow(1 - t, 1.5);
            samples[first + i] += (float)(level * 6 * smooth * envelope);
        }
    }

    private static double Coefficient(double cutoff) => 1 - Math.Exp(-2 * Math.PI * cutoff / Rate);

    private static float[] Normalize(float[] samples)
    {
        var peak = 0f;
        foreach (var sample in samples) peak = Math.Max(peak, Math.Abs(sample));
        if (peak > 0)
            for (var i = 0; i < samples.Length; i++) samples[i] *= 0.9f / peak;
        return samples;
    }
}

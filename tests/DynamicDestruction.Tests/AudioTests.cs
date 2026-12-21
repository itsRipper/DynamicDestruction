using System;
using DynamicDestruction.Pure.Audio;
using DynamicDestruction.Pure.Debris;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class AudioTests
{
    public static void Run()
    {
        foreach (var (name, clip) in new[] { ("key", ChargeSynth.Key(2400)), ("armed", ChargeSynth.Armed()), ("beep", ChargeSynth.Beep(0.055)),
                     ("strap", ChargeSynth.Strap()), ("tape", ChargeSynth.Tape()), ("ignite", ChargeSynth.Ignite()), ("fuse", ChargeSynth.Fuse()), ("burner", ChargeSynth.Burner()), ("sizzle", ChargeSynth.Sizzle()) })
        {
            var peak = 0f;
            foreach (var sample in clip) peak = Math.Max(peak, Math.Abs(sample));
            Check(peak > 0.85f && peak <= 0.9001f, "charge sound " + name + " is audible and never clips");
        }
        var window = ChargeSynth.Rate / 20;
        foreach (var (name, loop) in new[] { ("fuse hiss", ChargeSynth.Fuse()), ("torch roar", ChargeSynth.Burner()), ("torch sizzle", ChargeSynth.Sizzle()) })
            Check(Math.Abs(Rms(loop, loop.Length - window, window) - Rms(loop, 0, window)) < 0.05, name + " loops without a level jump");

        var clips = new System.Collections.Generic.List<(string, float[])>();
        foreach (DebrisMaterial material in Enum.GetValues(typeof(DebrisMaterial)))
        {
            clips.Add(("impact-" + material, DestructionSynth.Impact(material, false, 1)));
            clips.Add(("impact-large-" + material, DestructionSynth.Impact(material, true, 2)));
            clips.Add(("break-" + material, DestructionSynth.Break(material, 3)));
            clips.Add(("blow-" + material, DestructionSynth.Blow(material, 5)));
        }
        clips.Add(("collapse", DestructionSynth.Collapse(4)));
        var tail = DestructionSynth.Rate / 50;
        foreach (var (name, clip) in clips)
        {
            var peak = 0f;
            var finite = true;
            foreach (var sample in clip)
            {
                peak = Math.Max(peak, Math.Abs(sample));
                finite &= !float.IsNaN(sample) && !float.IsInfinity(sample);
            }
            Check(finite && peak > 0.85f && peak <= 0.9001f, "destruction sound " + name + " is audible and never clips");
            Check(Rms(clip, clip.Length - tail, tail) < Rms(clip, 0, DestructionSynth.Rate / 10) * 0.15, "destruction sound " + name + " has died away by its end");
        }
        Check(LowShare(DestructionSynth.Impact(DebrisMaterial.Concrete, true, 5)) > LowShare(DestructionSynth.Impact(DebrisMaterial.Metal, true, 5)) * 2,
            "concrete lands with a low thump, metal rings");
        // Noise-built masonry scores about 12 on pitchedness, one clean tone millions.
        foreach (var (name, clip) in clips)
            Check(Tonality(clip) < Tonal, $"destruction sound {name} has no musical pitch ({Tonality(clip):0.0})");
    }

    private const double Tonal = 25;

    private static double Tonality(float[] samples)
    {
        var length = Math.Min(samples.Length, DestructionSynth.Rate * 15 / 100);
        var bins = new double[240];
        for (var k = 0; k < bins.Length; k++)
        {
            var frequency = 200 * Math.Pow(30, k / (double)(bins.Length - 1));
            double re = 0, im = 0;
            var step = 2 * Math.PI * frequency / DestructionSynth.Rate;
            for (var i = 0; i < length; i++)
            {
                var w = samples[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / length));
                re += w * Math.Cos(step * i);
                im += w * Math.Sin(step * i);
            }
            bins[k] = re * re + im * im;
        }
        // A note is a spike over its neighbourhood; a broad low hump (a thud) is not.
        var worst = 0.0;
        var window = new double[25];
        for (var k = 12; k < bins.Length - 12; k++)
        {
            Array.Copy(bins, k - 12, window, 0, window.Length);
            Array.Sort(window);
            worst = Math.Max(worst, bins[k] / Math.Max(1e-12, window[12]));
        }
        return worst;
    }

    private static double LowShare(float[] samples)
    {
        double low = 0, lowEnergy = 0, total = 0;
        var a = 1 - Math.Exp(-2 * Math.PI * 200 / DestructionSynth.Rate);
        foreach (var sample in samples)
        {
            low += (sample - low) * a;
            lowEnergy += low * low;
            total += sample * sample;
        }
        return lowEnergy / Math.Max(1e-12, total);
    }

    private static double Rms(float[] samples, int start, int count)
    {
        double sum = 0;
        for (var i = start; i < start + count; i++) sum += samples[i] * samples[i];
        return Math.Sqrt(sum / count);
    }
}

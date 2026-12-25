using System;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Debris;

// EFT's IL2CPP build strips ParticleSystem's shape, colour-over-lifetime and size-over-lifetime modules, so the torch
// jet is simulated here and written into the particle system every frame. Local space, the jet runs along +Z.
internal sealed class FlameJet
{
    public const int Capacity = 24;
    private const double Rate = 220, Radius = 0.003;
    private static readonly double Spread = Math.Tan(3 * Math.PI / 180);
    private static readonly (double At, Vec3 Colour)[] Colours =
        { (0, new Vec3(0.85, 0.95, 1)), (0.45, new Vec3(0.25, 0.45, 1)), (1, new Vec3(1, 0.55, 0.2)) };

    public struct Particle
    {
        public Vec3 Position, Velocity;
        public double Age, Lifetime, BaseSize;

        private readonly double Progress => Age / Lifetime;
        public readonly double Size => BaseSize * (0.6 + 0.8 * Progress);
        public readonly double Alpha => 0.35 * (Progress < 0.5 ? 0.95 - 0.5 * Progress : 1.4 * (1 - Progress));

        public readonly Vec3 Colour
        {
            get
            {
                var key = Progress < Colours[1].At ? 0 : 1;
                var (from, to) = (Colours[key], Colours[key + 1]);
                var tint = Vec3.Lerp(from.Colour, to.Colour, (Progress - from.At) / (to.At - from.At));
                return new Vec3(tint.X * 0.25, tint.Y * 0.4, tint.Z);
            }
        }
    }

    private readonly Particle[] _particles = new Particle[Capacity];
    private readonly Random _random = new();
    private double _due;

    public int Count { get; private set; }
    public ref readonly Particle this[int index] => ref _particles[index];

    public void Step(double seconds, bool burning)
    {
        for (var index = Count - 1; index >= 0; index--)
        {
            ref var particle = ref _particles[index];
            particle.Age += seconds;
            if (particle.Age >= particle.Lifetime) particle = _particles[--Count];
            else particle.Position += particle.Velocity * seconds;
        }
        if (!burning)
        {
            _due = 0;
            return;
        }
        for (_due += Rate * seconds; _due >= 1; _due--)
            if (Count < Capacity) _particles[Count++] = Emit();
    }

    private Particle Emit()
    {
        var angle = _random.NextDouble() * 2 * Math.PI;
        var offset = Math.Sqrt(_random.NextDouble());
        var (x, y) = (Math.Cos(angle) * offset, Math.Sin(angle) * offset);
        return new Particle
        {
            Position = new Vec3(x * Radius, y * Radius, 0),
            Velocity = new Vec3(x * Spread, y * Spread, 1).Normalized() * Between(1.2, 1.6),
            Lifetime = Between(0.04, 0.06),
            BaseSize = Between(0.006, 0.012),
        };
    }

    private double Between(double min, double max) => min + (max - min) * _random.NextDouble();
}

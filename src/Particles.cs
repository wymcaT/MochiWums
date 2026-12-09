using System;
using System.Collections.Generic;

namespace MochiCatPet
{
    public enum ParticleKind
    {
        Heart = 0,
        Sparkle = 1,
        Sweatdrop = 2,
        SleepZ = 3,
        Puff = 4,
        Powder = 5
    }

    public struct Particle
    {
        public ParticleKind Kind;
        public float X, Y;
        public float Vx, Vy;
        public float Age;
        public float Life;
        public float Size;
        public float Phase;
        public byte R, G, B;
        public byte Alpha;
    }

    public sealed class ParticleSystem
    {
        public readonly List<Particle> Items = new List<Particle>(768);
        private readonly Random _rng;

        public ParticleSystem(Random rng)
        {
            _rng = rng;
        }

        public void SpawnHeart(float x, float y, float scale)
        {
            if (Items.Count >= 48) Items.RemoveAt(0);
            Particle p = new Particle();
            p.Kind = ParticleKind.Heart;
            p.X = x + ((float)_rng.NextDouble() - 0.5f) * 26f * scale;
            p.Y = y + ((float)_rng.NextDouble() - 0.5f) * 14f * scale;
            p.Vx = ((float)_rng.NextDouble() - 0.5f) * 24f * scale;
            p.Vy = -(42f + (float)_rng.NextDouble() * 34f) * scale;
            p.Age = 0f;
            p.Life = 0.85f + (float)_rng.NextDouble() * 0.45f;
            p.Size = (10f + (float)_rng.NextDouble() * 5.5f) * scale;
            p.Phase = (float)_rng.NextDouble() * 6.28f;
            // Warm strawberry / sakura pink variations
            if (_rng.Next(2) == 0) { p.R = 255; p.G = 105; p.B = 152; }
            else { p.R = 255; p.G = 132; p.B = 172; }
            Items.Add(p);
        }

        public void SpawnSparkle(float x, float y, float scale, int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (Items.Count >= 48) Items.RemoveAt(0);
                double ang = _rng.NextDouble() * Math.PI * 2.0;
                float spd = (55f + (float)_rng.NextDouble() * 85f) * scale;
                Particle p = new Particle();
                p.Kind = ParticleKind.Sparkle;
                p.X = x + (float)Math.Cos(ang) * 8f * scale;
                p.Y = y + (float)Math.Sin(ang) * 8f * scale;
                p.Vx = (float)Math.Cos(ang) * spd;
                p.Vy = (float)Math.Sin(ang) * spd - 20f * scale;
                p.Age = 0f;
                p.Life = 0.42f + (float)_rng.NextDouble() * 0.25f;
                p.Size = (7.5f + (float)_rng.NextDouble() * 5f) * scale;
                p.Phase = (float)_rng.NextDouble() * 6.28f;
                int c = _rng.Next(3);
                if (c == 0) { p.R = 255; p.G = 205; p.B = 72; }
                else if (c == 1) { p.R = 255; p.G = 148; p.B = 184; }
                else { p.R = 132; p.G = 212; p.B = 255; }
                Items.Add(p);
            }
        }

        public void SpawnSweatdrop(float x, float y, float scale)
        {
            if (Items.Count >= 48) Items.RemoveAt(0);
            Particle p = new Particle();
            p.Kind = ParticleKind.Sweatdrop;
            p.X = x + ((float)_rng.NextDouble() - 0.5f) * 30f * scale;
            p.Y = y - 10f * scale;
            p.Vx = ((float)_rng.NextDouble() > 0.5 ? 1f : -1f) * (35f + (float)_rng.NextDouble() * 45f) * scale;
            p.Vy = -(70f + (float)_rng.NextDouble() * 55f) * scale;
            p.Age = 0f;
            p.Life = 0.65f + (float)_rng.NextDouble() * 0.25f;
            p.Size = (8.5f + (float)_rng.NextDouble() * 3.5f) * scale;
            p.Phase = 0f;
            p.R = 105; p.G = 192; p.B = 255;
            Items.Add(p);
        }

        public void SpawnSleepZ(float x, float y, float scale)
        {
            if (Items.Count >= 48) Items.RemoveAt(0);
            Particle p = new Particle();
            p.Kind = ParticleKind.SleepZ;
            p.X = x + ((float)_rng.NextDouble() - 0.5f) * 14f * scale;
            p.Y = y;
            p.Vx = 14f * scale;
            p.Vy = -30f * scale;
            p.Age = 0f;
            p.Life = 1.65f;
            p.Size = (9f + (float)_rng.NextDouble() * 4f) * scale;
            p.Phase = (float)_rng.NextDouble() * 6.28f;
            p.R = 122; p.G = 146; p.B = 212;
            Items.Add(p);
        }

        public void SpawnLandingPuff(float x, float y, float scale)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                if (Items.Count >= 48) Items.RemoveAt(0);
                Particle p = new Particle();
                p.Kind = ParticleKind.Puff;
                p.X = x + side * 24f * scale;
                p.Y = y - 4f * scale;
                p.Vx = side * (62f + (float)_rng.NextDouble() * 35f) * scale;
                p.Vy = -(14f + (float)_rng.NextDouble() * 18f) * scale;
                p.Age = 0f;
                p.Life = 0.34f + (float)_rng.NextDouble() * 0.14f;
                p.Size = (7.5f + (float)_rng.NextDouble() * 4.5f) * scale;
                p.Phase = 0f;
                p.R = 240; p.G = 242; p.B = 248;
                Items.Add(p);
            }
        }

        public void SpawnPowderGrain(float x, float y, float scale, byte r, byte g, byte b, float windDir)
        {
            if (Items.Count >= 900) return;
            Particle p = new Particle();
            p.Kind = ParticleKind.Powder;
            p.X = x + ((float)_rng.NextDouble() - 0.5f) * 4f * scale;
            p.Y = y + ((float)_rng.NextDouble() - 0.5f) * 4f * scale;
            float spread = (float)_rng.NextDouble();
            p.Vx = windDir * (35f + spread * 145f) * scale + ((float)_rng.NextDouble() - 0.5f) * 55f * scale;
            p.Vy = -(28f + (float)_rng.NextDouble() * 115f) * scale;
            p.Age = 0f;
            p.Life = 0.42f + (float)_rng.NextDouble() * 0.44f;
            p.Size = (1.6f + (float)_rng.NextDouble() * 3.1f) * scale;
            p.Phase = (float)_rng.NextDouble() * 6.28f;
            p.R = r;
            p.G = g;
            p.B = b;
            p.Alpha = 255;
            Items.Add(p);
        }

        public void Update(float dt)
        {
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                Particle p = Items[i];
                p.Age += dt;
                if (p.Age >= p.Life)
                {
                    Items.RemoveAt(i);
                    continue;
                }
                if (p.Kind == ParticleKind.Powder)
                {
                    // Swirling breeze drift: gentle spiral curl + airy deceleration!
                    float swirl = (float)Math.Sin(p.Age * 9.5f + p.Phase);
                    float lift = (float)Math.Cos(p.Age * 6.5f + p.Phase);
                    p.X += (p.Vx + swirl * 38f) * dt;
                    p.Y += (p.Vy + lift * 22f) * dt;
                    p.Vx *= (1f - dt * 0.75f);
                    p.Vy -= 35f * dt; // gentle buoyancy upward like fine dust in a sunbeam
                }
                else if (p.Kind == ParticleKind.Heart || p.Kind == ParticleKind.SleepZ)
                {
                    p.X += (p.Vx + (float)Math.Sin(p.Age * 4.2f + p.Phase) * 18f) * dt;
                    p.Y += p.Vy * dt;
                    p.Vy *= (1f - dt * 0.4f);
                }
                else if (p.Kind == ParticleKind.Sweatdrop)
                {
                    p.Vy += 380f * dt;
                    p.X += p.Vx * dt;
                    p.Y += p.Vy * dt;
                }
                else if (p.Kind == ParticleKind.Sparkle)
                {
                    p.Vx *= (1f - dt * 3.8f);
                    p.Vy *= (1f - dt * 3.8f);
                    p.X += p.Vx * dt;
                    p.Y += p.Vy * dt;
                }
                else
                {
                    p.Vx *= (1f - dt * 4.5f);
                    p.Vy *= (1f - dt * 4.5f);
                    p.X += p.Vx * dt;
                    p.Y += p.Vy * dt;
                }
                Items[i] = p;
            }
        }
    }
}

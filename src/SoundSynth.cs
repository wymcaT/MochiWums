using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MochiCatPet
{
    public enum CatSoundKind
    {
        Boop = 0,
        Hop = 1,
        Land = 2,
        Pickup = 3,
        Purr = 4,
        Dissolve = 5
    }

    public sealed class SoundSynth : IDisposable
    {
        private readonly byte[][] _wavs = new byte[6][];
        private readonly GCHandle[] _pins = new GCHandle[6];
        private readonly double[] _lastPlayed = new double[6];
        private readonly double[] _cooldowns = new double[] { 0.09, 0.16, 0.14, 0.16, 0.45, 0.30 };

        public SoundSynth()
        {
            _wavs[(int)CatSoundKind.Boop] = BuildBoopWav();
            _wavs[(int)CatSoundKind.Hop] = BuildHopWav();
            _wavs[(int)CatSoundKind.Land] = BuildLandWav();
            _wavs[(int)CatSoundKind.Pickup] = BuildPickupWav();
            _wavs[(int)CatSoundKind.Purr] = BuildPurrWav();
            _wavs[(int)CatSoundKind.Dissolve] = BuildDissolveWav();

            for (int i = 0; i < _wavs.Length; i++)
            {
                _pins[i] = GCHandle.Alloc(_wavs[i], GCHandleType.Pinned);
            }
        }

        public void Play(CatSoundKind kind, bool enabled, double nowSec)
        {
            if (!enabled) return;
            int idx = (int)kind;
            if (nowSec - _lastPlayed[idx] < _cooldowns[idx]) return;
            _lastPlayed[idx] = nowSec;
            try
            {
                Win32.PlaySound(_wavs[idx], IntPtr.Zero, Win32.SND_MEMORY | Win32.SND_ASYNC | Win32.SND_NODEFAULT);
            }
            catch
            {
            }
        }

        public void StopAll()
        {
            try
            {
                Win32.PlaySound(null, IntPtr.Zero, 0);
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            try
            {
                Win32.PlaySound(null, IntPtr.Zero, 0);
            }
            catch { }
            for (int i = 0; i < _pins.Length; i++)
            {
                if (_pins[i].IsAllocated) _pins[i].Free();
            }
        }

        private static byte[] BuildBoopWav()
        {
            // Soft bubbly jelly poke: warm pitch arc 330 -> 540 -> 420 Hz
            return Synthesize(0.115, 0.24, delegate(double t, double dur, ref double phase)
            {
                double u = t / dur;
                double freq = 330.0 + 230.0 * Math.Sin(Math.Min(1.0, u * 1.35) * Math.PI);
                phase += 2.0 * Math.PI * freq / 22050.0;
                double env = Math.Sin(u * Math.PI) * Math.Exp(-u * 2.2);
                return (Math.Sin(phase) + 0.18 * Math.Sin(phase * 2.0)) * env;
            });
        }

        private static byte[] BuildHopWav()
        {
            // Cute springy boing upward glide 250 -> 560 Hz
            return Synthesize(0.145, 0.22, delegate(double t, double dur, ref double phase)
            {
                double u = t / dur;
                double freq = 250.0 + 310.0 * (1.0 - Math.Exp(-u * 4.5));
                phase += 2.0 * Math.PI * freq / 22050.0;
                double env = Math.Pow(Math.Sin(u * Math.PI), 0.7) * Math.Exp(-u * 1.8);
                return (Math.Sin(phase) + 0.22 * Math.Sin(phase * 2.0)) * env;
            });
        }

        private static byte[] BuildLandWav()
        {
            // Soft squishy landing puff-duang: 220 -> 125 Hz with tiny wobble
            return Synthesize(0.12, 0.22, delegate(double t, double dur, ref double phase)
            {
                double u = t / dur;
                double freq = 215.0 * Math.Exp(-u * 1.4) + 85.0 + 18.0 * Math.Sin(u * 24.0);
                phase += 2.0 * Math.PI * freq / 22050.0;
                double env = Math.Sin(Math.Min(1.0, u * 4.0) * Math.PI * 0.5) * Math.Exp(-u * 4.2);
                return Math.Sin(phase) * env;
            });
        }

        private static byte[] BuildPickupWav()
        {
            // Stretchy soft lift chirp: 290 -> 480 Hz
            return Synthesize(0.125, 0.20, delegate(double t, double dur, ref double phase)
            {
                double u = t / dur;
                double freq = 290.0 + 195.0 * u * u;
                phase += 2.0 * Math.PI * freq / 22050.0;
                double env = Math.Sin(u * Math.PI) * Math.Exp(-u * 1.2);
                return (Math.Sin(phase) + 0.14 * Math.Sin(phase * 2.0)) * env;
            });
        }

        private static byte[] BuildPurrWav()
        {
            // Cozy happy two-note soft chime (D5 -> G5)
            return Synthesize(0.19, 0.19, delegate(double t, double dur, ref double phase)
            {
                double u = t / dur;
                double freq = (u < 0.44) ? 587.33 : 783.99;
                phase += 2.0 * Math.PI * freq / 22050.0;
                double localU = (u < 0.44) ? (u / 0.44) : ((u - 0.44) / 0.56);
                double env = Math.Sin(Math.Min(1.0, localU * 5.0) * Math.PI * 0.5) * Math.Exp(-localU * 3.6);
                return (Math.Sin(phase) + 0.12 * Math.Sin(phase * 2.0)) * env;
            });
        }

        private static byte[] BuildDissolveWav()
        {
            // Gentle magical powder-breeze shimmer + soft descending fairy chime
            Random rng = new Random(1337);
            double lp1 = 0.0, lp2 = 0.0, phase2 = 0.0;
            return Synthesize(0.58, 0.18, delegate(double t, double dur, ref double phase)
            {
                double u = t / dur;
                // Band-passed airy sand/breeze whisper
                double white = rng.NextDouble() * 2.0 - 1.0;
                lp1 += 0.24 * (white - lp1);
                lp2 += 0.05 * (white - lp2);
                double airy = (lp1 - lp2) * 1.45;

                // Soft twinkling farewell chime (A5 -> E5)
                double freq = 880.0 - 220.0 * u;
                phase += 2.0 * Math.PI * freq / 22050.0;
                phase2 += 2.0 * Math.PI * (freq * 1.5) / 22050.0;
                double chime = (0.55 * Math.Sin(phase) + 0.25 * Math.Sin(phase2)) * Math.Exp(-u * 3.4);

                double env = Math.Sin(Math.Min(1.0, u * 4.5) * Math.PI * 0.5) * Math.Pow(1.0 - u, 1.35);
                return (airy * 0.65 + chime * 0.55) * env;
            });
        }

        private delegate double WaveFunc(double t, double dur, ref double phase);

        private static byte[] Synthesize(double durationSec, double gain, WaveFunc fn)
        {
            const int sampleRate = 22050;
            int samples = (int)(sampleRate * durationSec);
            int dataBytes = samples * 2;
            using (MemoryStream ms = new MemoryStream(44 + dataBytes))
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                // Standard PCM WAV header (mono, 16-bit, 22050Hz)
                bw.Write(new char[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + dataBytes);
                bw.Write(new char[] { 'W', 'A', 'V', 'E' });
                bw.Write(new char[] { 'f', 'm', 't', ' ' });
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)1); // Mono
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(new char[] { 'd', 'a', 't', 'a' });
                bw.Write(dataBytes);

                double phase = 0.0;
                for (int i = 0; i < samples; i++)
                {
                    double t = (double)i / sampleRate;
                    double s = fn(t, durationSec, ref phase) * gain;
                    if (s > 0.98) s = 0.98;
                    if (s < -0.98) s = -0.98;
                    bw.Write((short)(s * 32767.0));
                }
                return ms.ToArray();
            }
        }
    }
}

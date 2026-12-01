using System;
using System.Collections.Generic;

namespace RhinoCraft
{
    public enum StepSound { Grass, Stone, Wood, Glass }

    /// <summary>
    /// Procedurally synthesised, Minecraft-flavoured sound effects (no audio files needed).
    /// </summary>
    internal static class Sfx
    {
        private const int SR = AudioEngine.SampleRate;
        private static readonly Random Rng = new Random(1234);

        public static float[][] GrassSteps, StoneSteps, WoodSteps, GlassSteps;
        public static float[] Land, Hurt, Break, Place, Click, Whoosh, Pop, Death;
        public static readonly Dictionary<int, float[]> PianoNotes = new Dictionary<int, float[]>();

        private static bool _built;

        public static void Build()
        {
            if (_built) return;
            _built = true;
            GrassSteps = new float[4][];
            StoneSteps = new float[4][];
            WoodSteps = new float[4][];
            GlassSteps = new float[3][];
            for (int i = 0; i < 4; i++)
            {
                GrassSteps[i] = MakeGrass(i);
                StoneSteps[i] = MakeStone(i);
                WoodSteps[i] = MakeWood(i);
            }
            for (int i = 0; i < 3; i++) GlassSteps[i] = MakeGlass(i);
            Land = MakeLand();
            Hurt = MakeHurt();
            Break = MakeBreak();
            Place = MakePlace();
            Click = MakeClick();
            Whoosh = MakeWhoosh();
            Pop = MakePop();
            Death = MakeDeath();
            // C major pentatonic across two octaves (MIDI numbers) - calm "C418-ish" palette
            foreach (int midi in new[] { 48, 52, 55, 57, 60, 62, 64, 67, 69, 72, 74, 76, 79 })
                PianoNotes[midi] = MakePiano(midi);
        }

        public static float[] Step(StepSound kind)
        {
            switch (kind)
            {
                case StepSound.Stone: return StoneSteps[Rng.Next(StoneSteps.Length)];
                case StepSound.Wood: return WoodSteps[Rng.Next(WoodSteps.Length)];
                case StepSound.Glass: return GlassSteps[Rng.Next(GlassSteps.Length)];
                default: return GrassSteps[Rng.Next(GrassSteps.Length)];
            }
        }

        // ---------------------------------------------------------------- helpers
        private static float[] Buf(double seconds) => new float[(int)(seconds * SR)];

        private static float Noise(Random r) => (float)(r.NextDouble() * 2 - 1);

        private static void Normalize(float[] s, float peak)
        {
            float m = 1e-6f;
            for (int i = 0; i < s.Length; i++) m = Math.Max(m, Math.Abs(s[i]));
            float k = peak / m;
            for (int i = 0; i < s.Length; i++) s[i] *= k;
        }

        private static void FadeEdges(float[] s, int fadeIn = 32, int fadeOut = 256)
        {
            for (int i = 0; i < Math.Min(fadeIn, s.Length); i++) s[i] *= i / (float)fadeIn;
            for (int i = 0; i < Math.Min(fadeOut, s.Length); i++) s[s.Length - 1 - i] *= i / (float)fadeOut;
        }

        /// <summary>Simple resonant band-pass (state variable filter).</summary>
        private static void BandPass(float[] s, double freq, double q)
        {
            double f = 2 * Math.Sin(Math.PI * Math.Min(freq, SR / 6.0) / SR);
            double low = 0, band = 0;
            double damp = 1.0 / q;
            for (int i = 0; i < s.Length; i++)
            {
                double high = s[i] - low - damp * band;
                band += f * high;
                low += f * band;
                s[i] = (float)band;
            }
        }

        private static void LowPass(float[] s, double alpha)
        {
            double y = 0;
            for (int i = 0; i < s.Length; i++) { y += alpha * (s[i] - y); s[i] = (float)y; }
        }

        private static void HighPass(float[] s, double alpha)
        {
            double y = 0, xPrev = 0;
            for (int i = 0; i < s.Length; i++)
            {
                double x = s[i];
                y = alpha * (y + x - xPrev);
                xPrev = x;
                s[i] = (float)y;
            }
        }

        // ---------------------------------------------------------------- footsteps
        private static float[] MakeGrass(int variant)
        {
            var r = new Random(100 + variant);
            var s = Buf(0.14);
            double gate = 1;
            for (int i = 0; i < s.Length; i++)
            {
                if (i % 55 == 0) gate = 0.35 + 0.65 * r.NextDouble();
                double t = i / (double)SR;
                double env = Math.Min(1, t / 0.010) * Math.Exp(-t * 28);
                s[i] = (float)(Noise(r) * gate * env);
            }
            LowPass(s, 0.18 + 0.03 * variant);
            HighPass(s, 0.985);
            FadeEdges(s, 64, 256);
            Normalize(s, 0.28f);
            return s;
        }

        private static float[] MakeStone(int variant)
        {
            var r = new Random(200 + variant);
            var s = Buf(0.11);
            double f0 = 240 + 38 * variant;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double env = Math.Min(1, t / 0.006) * Math.Exp(-t * 44);
                double thud = Math.Sin(2 * Math.PI * f0 * t) * Math.Exp(-t * 65) * 0.55;
                s[i] = (float)((Noise(r) * 0.55 + thud) * env);
            }
            LowPass(s, 0.19);
            HighPass(s, 0.97);
            FadeEdges(s, 48, 220);
            Normalize(s, 0.26f);
            return s;
        }

        private static float[] MakeWood(int variant)
        {
            var r = new Random(300 + variant);
            var s = Buf(0.13);
            double f0 = 175 + 28 * variant;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double knock = Math.Sin(2 * Math.PI * f0 * t) * Math.Exp(-t * 40)
                             + 0.35 * Math.Sin(2 * Math.PI * f0 * 2.3 * t) * Math.Exp(-t * 65);
                double softNoise = t < 0.010 ? Noise(r) * (1 - t / 0.010) * 0.25 : 0;
                s[i] = (float)(knock * Math.Min(1, t / 0.004) + softNoise);
            }
            LowPass(s, 0.25);
            FadeEdges(s, 48, 220);
            Normalize(s, 0.28f);
            return s;
        }

        private static float[] MakeGlass(int variant)
        {
            var r = new Random(400 + variant);
            var s = Buf(0.10);
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double env = Math.Min(1, t / 0.004) * Math.Exp(-t * 48);
                s[i] = (float)((Math.Sin(2 * Math.PI * (1450 + 180 * variant) * t) * 0.3 + Noise(r) * 0.4) * env);
            }
            LowPass(s, 0.35);
            HighPass(s, 0.90);
            FadeEdges(s, 48, 200);
            Normalize(s, 0.22f);
            return s;
        }

        // ---------------------------------------------------------------- events
        private static float[] MakeLand()
        {
            var r = new Random(7);
            var s = Buf(0.3);
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double env = Math.Min(1, t / 0.003) * Math.Exp(-t * 16);
                s[i] = (float)((Noise(r) + 1.4 * Math.Sin(2 * Math.PI * (75 - 30 * t) * t)) * env);
            }
            LowPass(s, 0.08);
            FadeEdges(s);
            Normalize(s, 0.8f);
            return s;
        }

        private static float[] MakeHurt()
        {
            // the infamous "oof": short vowel-ish tone sliding down
            var s = Buf(0.3);
            double phase = 0;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double f = 250 - 110 * (t / 0.3);
                phase += 2 * Math.PI * f / SR;
                double env = Math.Min(1, t / 0.012) * Math.Exp(-t * 9);
                double v = Math.Sin(phase) + 0.6 * Math.Sin(2 * phase) + 0.35 * Math.Sin(3 * phase) + 0.15 * Math.Sin(5 * phase);
                s[i] = (float)(v * env);
            }
            BandPass(s, 700, 1.2);
            FadeEdges(s);
            Normalize(s, 0.8f);
            return s;
        }

        private static float[] MakeDeath()
        {
            var s = Buf(0.7);
            double phase = 0;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double f = 230 - 120 * (t / 0.7);
                phase += 2 * Math.PI * f / SR;
                double env = Math.Min(1, t / 0.02) * Math.Exp(-t * 4);
                double v = Math.Sin(phase) + 0.5 * Math.Sin(2 * phase) + 0.3 * Math.Sin(3 * phase);
                s[i] = (float)(v * env);
            }
            BandPass(s, 600, 1.0);
            FadeEdges(s);
            Normalize(s, 0.8f);
            return s;
        }

        private static float[] MakeBreak()
        {
            var r = new Random(11);
            var s = Buf(0.3);
            double gate = 1;
            for (int i = 0; i < s.Length; i++)
            {
                if (i % 90 == 0) gate = 0.2 + r.NextDouble();
                double t = i / (double)SR;
                double env = Math.Min(1, t / 0.002) * Math.Exp(-t * 13);
                s[i] = (float)(Noise(r) * gate * env);
            }
            LowPass(s, 0.3);
            HighPass(s, 0.95);
            FadeEdges(s);
            Normalize(s, 0.75f);
            return s;
        }

        private static float[] MakePlace()
        {
            var r = new Random(13);
            var s = Buf(0.14);
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double env = Math.Min(1, t / 0.002) * Math.Exp(-t * 35);
                s[i] = (float)((Noise(r) * 0.8 + Math.Sin(2 * Math.PI * 160 * t) * 0.8) * env);
            }
            LowPass(s, 0.4);
            FadeEdges(s);
            Normalize(s, 0.7f);
            return s;
        }

        private static float[] MakeClick()
        {
            var s = Buf(0.05);
            double phase = 0;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double f = 1900 - 9000 * t;
                phase += 2 * Math.PI * f / SR;
                s[i] = (float)(Math.Sign(Math.Sin(phase)) * 0.5 * Math.Exp(-t * 110));
            }
            LowPass(s, 0.5);
            FadeEdges(s, 8, 64);
            Normalize(s, 0.45f);
            return s;
        }

        private static float[] MakeWhoosh()
        {
            var r = new Random(17);
            var s = Buf(0.35);
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / 0.35 / SR;
                double env = Math.Sin(Math.PI * t);
                s[i] = (float)(Noise(r) * env * env);
            }
            BandPass(s, 600, 0.8);
            FadeEdges(s);
            Normalize(s, 0.35f);
            return s;
        }

        private static float[] MakePop()
        {
            var s = Buf(0.12);
            double phase = 0;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double f = 500 + 1600 * t / 0.12;
                phase += 2 * Math.PI * f / SR;
                s[i] = (float)(Math.Sin(phase) * Math.Exp(-t * 30));
            }
            FadeEdges(s);
            Normalize(s, 0.5f);
            return s;
        }

        private static float[] MakePiano(int midi)
        {
            double f = 440.0 * Math.Pow(2, (midi - 69) / 12.0);
            var s = Buf(3.5);
            double detune = 1.0015;
            for (int i = 0; i < s.Length; i++)
            {
                double t = i / (double)SR;
                double env = Math.Min(1, t / 0.012) * Math.Exp(-t * 1.4);
                double w = 2 * Math.PI * f * t;
                double v = Math.Sin(w) + 0.5 * Math.Sin(w * detune)
                         + 0.35 * Math.Sin(2 * w) * Math.Exp(-t * 2.5)
                         + 0.12 * Math.Sin(3 * w) * Math.Exp(-t * 4)
                         + 0.05 * Math.Sin(4.02 * w) * Math.Exp(-t * 6);
                s[i] = (float)(v * env);
            }
            FadeEdges(s, 64, 4000);
            Normalize(s, 0.5f);
            return s;
        }
    }
}

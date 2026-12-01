using System;

namespace RhinoCraft
{
    /// <summary>
    /// Calm C418-inspired generative ambient piano music ("Sweden / Wet Hands" vibe).
    /// Plays sparse, gentle pentatonic chords and single notes with tranquil pauses.
    /// </summary>
    internal sealed class MusicBox
    {
        private static readonly int[][] Chords =
        {
            new[] { 48, 55, 64, 72 },   // Cmaj9-ish
            new[] { 57, 64, 69, 76 },   // Am7
            new[] { 52, 55, 62, 67 },   // Em7-ish
            new[] { 48, 57, 62, 69 },   // C6/9
            new[] { 55, 60, 67, 74 },   // Gsus
        };

        private static readonly int[] MelodyPool = { 60, 62, 64, 67, 69, 72, 74, 76, 79 };

        private readonly Random _rng = new Random(418);
        private double _nextNoteIn = 3.5;
        private int _phraseStep;
        private int _chordIndex;
        private int _phraseLen = 12;

        public void Reset()
        {
            _nextNoteIn = 2.5;
            _phraseStep = 0;
            _chordIndex = 0;
        }

        public void Update(double dt, AudioEngine audio, bool enabled)
        {
            if (!enabled || audio == null || !audio.IsRunning) return;

            _nextNoteIn -= dt;
            if (_nextNoteIn > 0) return;

            if (_phraseStep == 0)
            {
                _chordIndex = _rng.Next(Chords.Length);
                _phraseLen = 10 + _rng.Next(8);
            }

            var chord = Chords[_chordIndex];
            if (_phraseStep % 4 == 0)
            {
                // Soft arpeggiated / rolled chord
                int bass = chord[0];
                int mid = chord[1 + _rng.Next(chord.Length - 1)];
                PlayMidi(audio, bass, 0.16f, -0.18f);
                PlayMidi(audio, mid, 0.14f, 0.12f);
                if (_rng.NextDouble() < 0.65)
                {
                    int top = chord[chord.Length - 1];
                    PlayMidi(audio, top, 0.11f, 0.25f, 1.002f);
                }
                _nextNoteIn = 1.3 + _rng.NextDouble() * 0.9;
            }
            else
            {
                // Gentle upper melody note
                int note = MelodyPool[_rng.Next(MelodyPool.Length)];
                float pan = (float)(_rng.NextDouble() * 0.5 - 0.25);
                PlayMidi(audio, note, 0.13f, pan);
                _nextNoteIn = 0.65 + _rng.NextDouble() * 1.35;
            }

            _phraseStep++;
            if (_phraseStep >= _phraseLen)
            {
                _phraseStep = 0;
                _chordIndex = (_chordIndex + 1) % Chords.Length;
                // Tranquil Minecraft-style silence between musical phrases
                _nextNoteIn = 8.0 + _rng.NextDouble() * 10.0;
            }
        }

        private static void PlayMidi(AudioEngine audio, int midi, float vol, float pan, float pitch = 1f)
        {
            if (Sfx.PianoNotes != null && Sfx.PianoNotes.TryGetValue(midi, out var samples))
                audio.Play(samples, vol, pitch, pan);
        }
    }
}

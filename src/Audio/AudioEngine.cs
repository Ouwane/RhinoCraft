using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace RhinoCraft
{
    /// <summary>
    /// Tiny real-time software mixer on top of the Win32 waveOut API.
    /// Lets many short procedurally generated sound effects overlap (footsteps, blocks, music).
    /// </summary>
    internal sealed class AudioEngine : IDisposable
    {
        public const int SampleRate = 44100;
        private const int Frames = 512;          // per buffer (~11.6 ms)
        private const int NumBuffers = 6;
        private const uint WAVE_MAPPER = 0xFFFFFFFF;
        private const int WHDR_DONE = 0x1;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hwo, uint uDeviceID, ref WAVEFORMATEX fmt, IntPtr cb, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hwo, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hwo);
        [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hwo);

        private sealed class Voice
        {
            public float[] Samples;
            public double Pos;
            public double Rate;
            public float GainL, GainR;
        }

        private IntPtr _hwo = IntPtr.Zero;
        private readonly IntPtr[] _hdr = new IntPtr[NumBuffers];
        private readonly IntPtr[] _data = new IntPtr[NumBuffers];
        private int _hdrSize;
        private int _flagsOffset;
        private Thread _thread;
        private volatile bool _running;
        private readonly object _lock = new object();
        private readonly List<Voice> _voices = new List<Voice>();

        public volatile float Master = 0.8f;
        public bool IsRunning => _running;

        public bool Start()
        {
            if (_running) return true;
            try
            {
                var fmt = new WAVEFORMATEX
                {
                    wFormatTag = 1,
                    nChannels = 2,
                    nSamplesPerSec = SampleRate,
                    wBitsPerSample = 16,
                    nBlockAlign = 4,
                    nAvgBytesPerSec = SampleRate * 4,
                    cbSize = 0
                };
                if (waveOutOpen(out _hwo, WAVE_MAPPER, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0)
                {
                    _hwo = IntPtr.Zero;
                    return false;
                }
                _hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
                _flagsOffset = (int)Marshal.OffsetOf(typeof(WAVEHDR), "dwFlags");
                for (int i = 0; i < NumBuffers; i++)
                {
                    _data[i] = Marshal.AllocHGlobal(Frames * 4);
                    _hdr[i] = Marshal.AllocHGlobal(_hdrSize);
                    var h = new WAVEHDR { lpData = _data[i], dwBufferLength = (uint)(Frames * 4) };
                    Marshal.StructureToPtr(h, _hdr[i], false);
                    waveOutPrepareHeader(_hwo, _hdr[i], (uint)_hdrSize);
                }
                _running = true;
                _thread = new Thread(Loop) { IsBackground = true, Name = "RhinoCraft Audio", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
                return true;
            }
            catch
            {
                _running = false;
                return false;
            }
        }

        public void Play(float[] samples, float volume = 1f, float pitch = 1f, float pan = 0f)
        {
            if (!_running || samples == null || samples.Length < 2) return;
            pan = Math.Max(-1f, Math.Min(1f, pan));
            var v = new Voice
            {
                Samples = samples,
                Pos = 0,
                Rate = Math.Max(0.1, pitch),
                GainL = volume * (pan <= 0 ? 1f : 1f - pan),
                GainR = volume * (pan >= 0 ? 1f : 1f + pan)
            };
            lock (_lock)
            {
                if (_voices.Count >= 48) _voices.RemoveAt(0);
                _voices.Add(v);
            }
        }

        public void StopAll()
        {
            lock (_lock) _voices.Clear();
        }

        private void Loop()
        {
            var mix = new float[Frames * 2];
            var pcm = new short[Frames * 2];
            // prime all buffers
            for (int i = 0; i < NumBuffers; i++)
            {
                Fill(mix, pcm);
                Marshal.Copy(pcm, 0, _data[i], pcm.Length);
                waveOutWrite(_hwo, _hdr[i], (uint)_hdrSize);
            }
            while (_running)
            {
                bool wrote = false;
                for (int i = 0; i < NumBuffers && _running; i++)
                {
                    int flags = Marshal.ReadInt32(_hdr[i], _flagsOffset);
                    if ((flags & WHDR_DONE) != 0)
                    {
                        Fill(mix, pcm);
                        Marshal.Copy(pcm, 0, _data[i], pcm.Length);
                        waveOutWrite(_hwo, _hdr[i], (uint)_hdrSize);
                        wrote = true;
                    }
                }
                if (!wrote) Thread.Sleep(2);
            }
        }

        private void Fill(float[] mix, short[] pcm)
        {
            Array.Clear(mix, 0, mix.Length);
            lock (_lock)
            {
                for (int vi = _voices.Count - 1; vi >= 0; vi--)
                {
                    var v = _voices[vi];
                    var s = v.Samples;
                    int last = s.Length - 1;
                    bool done = false;
                    for (int f = 0; f < Frames; f++)
                    {
                        int idx = (int)v.Pos;
                        if (idx >= last) { done = true; break; }
                        float frac = (float)(v.Pos - idx);
                        float x = s[idx] + (s[idx + 1] - s[idx]) * frac;
                        mix[2 * f] += x * v.GainL;
                        mix[2 * f + 1] += x * v.GainR;
                        v.Pos += v.Rate;
                    }
                    if (done) _voices.RemoveAt(vi);
                }
            }
            float m = Master;
            for (int i = 0; i < mix.Length; i++)
            {
                float x = mix[i] * m;
                // soft clip
                if (x > 1f) x = 1f; else if (x < -1f) x = -1f;
                x = x * (1.5f - 0.5f * x * x);
                pcm[i] = (short)(x * 32000f);
            }
        }

        public void Dispose()
        {
            if (!_running && _hwo == IntPtr.Zero) return;
            _running = false;
            try { _thread?.Join(500); } catch { }
            if (_hwo != IntPtr.Zero)
            {
                waveOutReset(_hwo);
                for (int i = 0; i < NumBuffers; i++)
                {
                    if (_hdr[i] != IntPtr.Zero)
                    {
                        waveOutUnprepareHeader(_hwo, _hdr[i], (uint)_hdrSize);
                        Marshal.FreeHGlobal(_hdr[i]);
                        _hdr[i] = IntPtr.Zero;
                    }
                    if (_data[i] != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(_data[i]);
                        _data[i] = IntPtr.Zero;
                    }
                }
                waveOutClose(_hwo);
                _hwo = IntPtr.Zero;
            }
        }
    }
}

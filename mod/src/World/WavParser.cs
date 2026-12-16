// Unity-free PCM16 WAV parser (RIFF/WAVE, PCM or WAVE_FORMAT_EXTENSIBLE with PCM sub-format). Unit-tested.
// The acceptance rules are MIRRORED by extractor/validate_pack.py wav_check() (plus the stricter music rule there:
// PCM16, 1-2 channels). Chunk sizes are unsigned 32-bit: a data size larger than the file (truncated file, or
// 0xFFFFFFFF as written by encoders streaming to a pipe) is clamped to the bytes present.
using System;

namespace Bilewater.World
{
    public class WavData
    {
        public int Channels;
        public int SampleRate;
        public int Frames;          // samples per channel
        public float[] Samples;     // interleaved, -1..1
    }

    public static class WavParser
    {
        private static int U16(byte[] b, int o) { return b[o] | (b[o + 1] << 8); }
        private static int I32(byte[] b, int o) { return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24); }
        private static bool Tag(byte[] b, int o, string t)
        {
            return o + 4 <= b.Length && b[o] == t[0] && b[o + 1] == t[1] && b[o + 2] == t[2] && b[o + 3] == t[3];
        }

        /// <summary>Returns null and sets <paramref name="error"/> on any problem. Never throws.</summary>
        public static WavData Parse(byte[] b, out string error)
        {
            error = null;
            try
            {
                if (b == null || b.Length < 12 || !Tag(b, 0, "RIFF") || !Tag(b, 8, "WAVE")) { error = "not a RIFF/WAVE file"; return null; }
                int pos = 12;
                int channels = 0, rate = 0, bits = 0, format = 0;
                bool haveFmt = false;
                int dataOff = -1, dataLen = 0;
                while (pos + 8 <= b.Length)
                {
                    long size = (uint)I32(b, pos + 4);   // unsigned: sizes >= 2^31 are legal (streamed WAVs)
                    int body = pos + 8;
                    if (Tag(b, pos, "fmt "))
                    {
                        if (size < 16 || body + 16 > b.Length) { error = "fmt chunk too short"; return null; }
                        format = U16(b, body);
                        channels = U16(b, body + 2);
                        rate = I32(b, body + 4);
                        bits = U16(b, body + 14);
                        if (format == 0xFFFE)
                        {
                            // WAVE_FORMAT_EXTENSIBLE: cbSize(2) validBits(2) channelMask(4) subFormat GUID(16, first 2 bytes = format)
                            if (size < 40 || body + 26 > b.Length) { error = "extensible fmt chunk too short"; return null; }
                            format = U16(b, body + 24);
                        }
                        haveFmt = true;
                    }
                    else if (Tag(b, pos, "data"))
                    {
                        dataOff = body;
                        dataLen = (int)Math.Min(size, (long)b.Length - body); // tolerate truncated / streamed files
                        break;
                    }
                    long next = body + size + (size & 1); // chunks are word aligned
                    if (next > b.Length) break;
                    pos = (int)next;
                }
                if (!haveFmt) { error = "no fmt chunk"; return null; }
                if (dataOff < 0) { error = "no data chunk"; return null; }
                if (format != 1) { error = "not PCM (format " + format + ")"; return null; }
                if (bits != 16) { error = "only 16-bit PCM is supported (got " + bits + " bit)"; return null; }
                if (channels < 1 || channels > 8) { error = "bad channel count " + channels; return null; }
                if (rate < 1000 || rate > 384000) { error = "bad sample rate " + rate; return null; }
                int frames = dataLen / (2 * channels);
                if (frames <= 0) { error = "no samples"; return null; }
                float[] s = new float[frames * channels];
                int p = dataOff;
                for (int i = 0; i < s.Length; i++, p += 2)
                    s[i] = (short)(b[p] | (b[p + 1] << 8)) / 32768f;
                return new WavData { Channels = channels, SampleRate = rate, Frames = frames, Samples = s };
            }
            catch (Exception e)
            {
                error = e.Message;
                return null;
            }
        }
    }
}

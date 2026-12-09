using System.Buffers.Binary;

namespace Universum.Core.Speech;

/// <summary>
/// Speech or music in a piece of sound (owner, 9. 12. 2026: „pieseň vylúč, musí to byť hovorený prejav“) – UNIVERSUM's own
/// measure of a 16 kHz mono piece. Speech pauses between words and syllables (many quiet moments in every second), its
/// voice changes pitch all the time, and part of it is not voiced at all (consonants); music and singing hold a tone for a
/// long while and sound almost without a break. The score is 1 for speech (also with quieter music under it) and near 0
/// for music, singing, noise or silence.
/// </summary>
public static class SpeechOrMusic
{
    /// <summary>A piece scoring this or more is speech.</summary>
    public const double Threshold = 0.5;

    /// <summary>A piece scoring this or more may be speech under loud music (heard only when no piece is clearly speech).</summary>
    public const double WithMusic = 0.35;

    private const int Rate = 16000;
    private const int Frame = Rate / 50; // 20 ms
    private const double Silence = 1e-5; // −50 dBFS
    private const int PitchFrame = 320; // 40 ms at 8 kHz
    private const int PitchHop = 160; // 20 ms at 8 kHz
    private const int ShortestLag = 16; // 500 Hz
    private const int LongestLag = 100; // 80 Hz
    private const int SteadyFrames = 13; // a tone held for 260 ms or longer

    /// <summary>What the piece sounds like.</summary>
    /// <param name="Score">0 (music, singing, noise, silence) to 1 (speech).</param>
    /// <param name="QuietMoments">Share of the moments of each second clearly quieter than that second (speech ~0.3–0.6, music ~0–0.1).</param>
    /// <param name="SteadyTone">Share of the voiced sound in tones held 260 ms or longer (speech ~0–0.2, music and singing ~0.7–1).</param>
    /// <param name="Voiced">Share of the piece with a pitch (speech ~0.5–0.75, music and singing ~0.95).</param>
    public sealed record Measure(double Score, double QuietMoments, double SteadyTone, double Voiced)
    {
        public bool IsSpeech => Score >= Threshold;
    }

    /// <summary>The measure of a 16-bit mono 16 kHz WAV piece; null when it holds less than a second of sound.</summary>
    public static Measure? OfWave(string wave)
    {
        var data = SpokenLanguage.DataChunk(File.ReadAllBytes(wave));
        if (data.Length < Rate * 2)
        {
            return null;
        }

        var samples = new short[data.Length / 2];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(i * 2, 2));
        }

        return Of(samples);
    }

    /// <summary>The measure of 16 kHz mono samples (at least a second).</summary>
    public static Measure Of(ReadOnlySpan<short> samples)
    {
        var quiet = QuietMoments(samples);
        var (steady, voiced) = Pitch(samples);
        var score = voiced < 0.15
            ? 0 // noise or silence: no voice in it
            : ((2 * Clamp((0.45 - steady) / 0.35)) + Clamp((quiet - 0.08) / 0.3) + Clamp((0.97 - voiced) / 0.3)) / 4;
        return new Measure(score, quiet, steady, voiced);
    }

    // the share of the 20 ms moments of each second at less than half of that second's mean energy (silent seconds left out)
    private static double QuietMoments(ReadOnlySpan<short> samples)
    {
        var frames = samples.Length / Frame;
        var energy = new double[frames];
        for (var f = 0; f < frames; f++)
        {
            double sum = 0;
            foreach (var sample in samples.Slice(f * Frame, Frame))
            {
                double value = sample / 32768.0;
                sum += value * value;
            }

            energy[f] = sum / Frame;
        }

        double total = 0;
        var seconds = 0;
        for (var start = 0; start + 50 <= frames; start += 50)
        {
            var second = energy.AsSpan(start, 50);
            double mean = 0;
            foreach (var e in second)
            {
                mean += e;
            }

            mean /= 50;
            if (mean < Silence)
            {
                continue;
            }

            var quiet = 0;
            foreach (var e in second)
            {
                quiet += e < 0.5 * mean ? 1 : 0;
            }

            total += quiet / 50.0;
            seconds++;
        }

        return seconds == 0 ? 0 : total / seconds;
    }

    // the pitch of every 20 ms (autocorrelation at 8 kHz, the first strong peak – no octave jumps, refined between two
    // lags): the share of the voiced sound in steady tones, and the voiced share of the piece
    private static (double Steady, double Voiced) Pitch(ReadOnlySpan<short> samples)
    {
        var half = new double[samples.Length / 2];
        for (var i = 0; i < half.Length; i++)
        {
            half[i] = (samples[2 * i] + samples[(2 * i) + 1]) / 65536.0; // the mean of two: 8 kHz without aliasing much
        }

        var pitches = new List<double>();
        var squares = new double[PitchFrame + 1];
        var correlation = new double[LongestLag + 2];
        for (var start = 0; start + PitchFrame <= half.Length; start += PitchHop)
        {
            var frame = half.AsSpan(start, PitchFrame);
            double mean = 0;
            foreach (var value in frame)
            {
                mean += value;
            }

            mean /= PitchFrame;
            squares[0] = 0;
            for (var i = 0; i < PitchFrame; i++)
            {
                var value = frame[i] - mean;
                squares[i + 1] = squares[i] + (value * value);
            }

            if (squares[PitchFrame] / PitchFrame < Silence)
            {
                pitches.Add(0);
                continue;
            }

            var strongest = 0.0;
            for (var lag = ShortestLag - 1; lag <= LongestLag + 1; lag++)
            {
                double sum = 0;
                for (var i = 0; i + lag < PitchFrame; i++)
                {
                    sum += (frame[i] - mean) * (frame[i + lag] - mean);
                }

                var norm = Math.Sqrt(squares[PitchFrame - lag] * (squares[PitchFrame] - squares[lag]));
                correlation[lag] = norm > 0 ? sum / norm : 0;
                if (lag is >= ShortestLag and <= LongestLag)
                {
                    strongest = Math.Max(strongest, correlation[lag]);
                }
            }

            var pitch = 0.0;
            for (var lag = ShortestLag; lag <= LongestLag; lag++)
            {
                var c = correlation[lag];
                if (c >= 0.9 * strongest && c >= correlation[lag - 1] && c >= correlation[lag + 1])
                {
                    if (c > 0.6 && lag is > ShortestLag and < LongestLag)
                    {
                        var curve = correlation[lag - 1] - (2 * c) + correlation[lag + 1];
                        var shift = curve < 0 ? 0.5 * (correlation[lag - 1] - correlation[lag + 1]) / curve : 0;
                        pitch = 8000 / (lag + shift);
                    }

                    break;
                }
            }

            pitches.Add(pitch);
        }

        var voiced = pitches.Count(p => p > 0);
        if (pitches.Count == 0 || voiced == 0)
        {
            return (0, 0);
        }

        // tones held: pitch steps under 3 %, the whole run within 6 %, 260 ms or longer
        var steady = 0;
        for (var i = 0; i < pitches.Count;)
        {
            if (pitches[i] <= 0)
            {
                i++;
                continue;
            }

            var (low, high, end) = (pitches[i], pitches[i], i);
            while (end + 1 < pitches.Count && pitches[end + 1] > 0 && Math.Abs(pitches[end + 1] - pitches[end]) / pitches[end] < 0.03 &&
                   Math.Max(high, pitches[end + 1]) / Math.Min(low, pitches[end + 1]) < 1.06)
            {
                end++;
                low = Math.Min(low, pitches[end]);
                high = Math.Max(high, pitches[end]);
            }

            if (end - i + 1 >= SteadyFrames)
            {
                steady += end - i + 1;
            }

            i = end + 1;
        }

        return ((double)steady / voiced, (double)voiced / pitches.Count);
    }

    private static double Clamp(double value) => Math.Clamp(value, 0, 1);
}

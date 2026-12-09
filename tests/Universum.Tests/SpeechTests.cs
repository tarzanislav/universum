using System.Buffers.Binary;
using Universum.Core.Batch;
using Universum.Core.Media;
using Universum.Core.MkvToolNix;
using Universum.Core.Processes;
using Universum.Core.Rules;
using Universum.Core.Templates;
using Universum.Core.Speech;
using Universum.Core.Text;

namespace Universum.Tests;

/// <summary>Recognition of the spoken language: pieces, their vote, the bundled tools and (on Windows CI) the real thing.</summary>
public sealed class SpeechTests
{
    [Test]
    public void PiecesVote()
    {
        static SpeechPiece P(string? language, double p, bool silent = false) => new(TimeSpan.Zero, language, p, silent);

        static CzechSlovakComparison Compared(double margin, string czech = "", string slovak = "") => new(margin, czech, slovak);
        Assert.True(SpokenLanguage.WithComparison(SpokenLanguage.Decide([P("cs", 0.9), P("cs", 0.9)]), Compared(0.3)) is { Language: "sk", SlovakMargin: 0.3 }, "the certainty decides");
        var agreed = SpokenLanguage.WithComparison(SpokenLanguage.Decide([P("cs", 0.8), P("sk", 0.6), P("cs", 0.7)]), Compared(-0.3));
        Assert.True(agreed is { Language: "cs", Doubt: "úseky: čeština 2×, slovenčina 1×" }, "a clear Czech transcription removes the doubt – " + agreed.Doubt);

        // both transcriptions written in Slovak (whisper writes what it hears): Slovak, though the certainty is close
        const string slovakText = "Dobrý večer, vitajte pri dnešnom príbehu. Starý mlynár sa pozerá na rieku a hovorí, že som tu len ja, ale ešte nie je " +
                                  "neskoro, ako to tu teraz je, čo sa stalo a prečo to tak je, keď už tu je.";
        var written = SpokenLanguage.WithComparison(SpokenLanguage.Decide([P("cs", 0.85)]), Compared(0.01, slovakText, slovakText));
        Assert.True(written is { Language: "sk", Doubt: "podľa prepisu slovenčina, nie čeština; rozpoznané len z jedného úseku" }, "the written language decides – " + written.Doubt);
        // the words are Slovak though whisper spelled them with ů and ě (as it does for Slovak speech it takes for Czech)
        const string spelledCzech = "vytajte pri dnešnom príbehu. Malá dedina sa prebůdza, starý mlynář sa pozerá na řeku a hovorí, že dnes sa musí " +
                                    "opraviť koleso, inak nebůde múka. Syn sa usmeje a ide pre vodu, keď je ešte tma.";
        Assert.Equal("sk", new CzechSlovakComparison(-0.03, spelledCzech, spelledCzech).TextLanguage, "words over spelling");
        Assert.Equal("cs", new CzechSlovakComparison(0, "Malá vesnice se probouzí, mlynář se dívá na řeku a říká, že jsem tady jen já, protože když…", "").TextLanguage);
        Assert.Equal<string?>(null, new CzechSlovakComparison(0, "kapor v rybníku pláva", "").TextLanguage, "no telling words");
        var leaning = SpokenLanguage.WithComparison(SpokenLanguage.Decide([P("cs", 0.85)]), Compared(-0.03, "sa sa sa pre pre sa", "se se jsme mě"));
        Assert.True(leaning is { Language: "sk" } && leaning.Doubt!.Contains("čeština alebo slovenčina – overte", StringComparison.Ordinal) &&
                    leaning.Doubt.Contains("podľa prepisu slovenčina", StringComparison.Ordinal),
            "the words lean to Slovak (6 : 4): Slovak to check – " + leaning.Doubt);
        var disputed = SpokenLanguage.WithComparison(SpokenLanguage.Decide([P("cs", 0.9), P("cs", 0.9)]), Compared(-0.3, spelledCzech, spelledCzech));
        Assert.True(disputed is { Language: "sk" } && disputed.Doubt!.Contains("čeština alebo slovenčina – overte", StringComparison.Ordinal), "words against certainty – " + disputed.Doubt);
        Assert.True(SpokenLanguage.WithComparison(SpokenLanguage.Decide([P("cs", 0.85)]), Compared(0.01)) is { Language: "cs" } unsure &&
                    unsure.Doubt == "čeština alebo slovenčina – overte; rozpoznané len z jedného úseku", "nothing tells them apart");
        Assert.Equal<double?>(null, SpokenLanguage.MeanLogProbability("""{"transcription":[{"text":" a","tokens":[{"text":" a","p":0.5}]}]}"""), "too few words");
        Assert.Equal<double?>(null, SpokenLanguage.MeanLogProbability("not json"));

        var clear = SpokenLanguage.Decide([P("cs", 0.95), P("cs", 0.9), P("cs", 0.88)]);
        Assert.Equal("cs", clear.Language);
        Assert.Equal<string?>(null, clear.Doubt, "all agree");

        var mixed = SpokenLanguage.Decide([P("cs", 0.8), P("sk", 0.6), P("cs", 0.7)]);
        Assert.Equal("cs", mixed.Language);
        Assert.True(mixed.Doubt?.StartsWith("čeština alebo slovenčina", StringComparison.Ordinal) == true, mixed.Doubt ?? "no doubt");
        Assert.True(mixed.Doubt!.Contains("čeština 2×", StringComparison.Ordinal) && mixed.Doubt.Contains("slovenčina 1×", StringComparison.Ordinal), mixed.Doubt);

        Assert.True(SpokenLanguage.Decide([P("en", 0.97)]) is { Language: "en", Doubt: "rozpoznané len z jedného úseku" }, "one piece");
        Assert.True(SpokenLanguage.Decide([P(null, 0, true), P(null, 0, true)]) is { Language: null, Doubt: "v úsekoch nie je reč (ticho)" }, "silence");
        Assert.True(SpokenLanguage.Decide([P("en", 0.2), P("de", 0.3)]) is { Language: null, Doubt: not null }, "music: nobody is sure");
        Assert.True(SpokenLanguage.Decide([P("en", 0.8), P("de", 0.8)]) is { Language: null } tie && tie.Doubt!.StartsWith("úseky sa nezhodli", StringComparison.Ordinal), "a tie");
        Assert.True(SpokenLanguage.Decide([P("en", 0.9), P("en", 0.9), P("de", 0.5), P(null, 0, true)]) is { Language: "en", Doubt: "úseky: angličtina 2×, nemčina 1×" }, "a stray piece");
    }

    [Test]
    public void WhisperAndPositions()
    {
        Assert.Equal(("cs", 0.912345), SpokenLanguage.ParseDetected("whisper_init: ...\nwhisper_full_with_state: auto-detected language: cs (p = 0.912345)\n"));
        Assert.Equal<(string, double)?>(null, SpokenLanguage.ParseDetected("error: failed to read audio"));

        Assert.Sequence([TimeSpan.Zero], SpokenLanguage.Positions(TimeSpan.FromSeconds(29)), "a short file: one piece");
        var across = SpokenLanguage.Positions(TimeSpan.FromMinutes(100));
        Assert.True(across.Count == 12 && across[0] == TimeSpan.FromMinutes(6) && across[^1] == TimeSpan.FromMinutes(92) &&
                    across.Zip(across.Skip(1)).All(p => p.Second > p.First),
            "twelve places from 6 to 92 % (owner, 9. 12. 2026: not the opening nor the end titles): " + string.Join(" ", across.Select(p => p.TotalMinutes.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))));
        Assert.True(SpokenLanguage.Positions(null).Count == 12 && SpokenLanguage.Positions(null)[0] == TimeSpan.FromMinutes(1), "unknown length");
        Assert.True(SpokenLanguage.Positions(TimeSpan.FromMinutes(2)).All(p => p <= TimeSpan.FromSeconds(105)), "a piece never starts in the last 15 s");

        var arguments = SpokenLanguage.CutArguments("film.mkv", 1, TimeSpan.FromSeconds(754.5), "piece.wav");
        Assert.True(string.Join(' ', arguments).Contains("-ss 754.5 -i film.mkv -map 0:a:1 -t 15", StringComparison.Ordinal), string.Join(' ', arguments));

        // no path in whisper's arguments (Windows reads them in the system code page): the model in its folder, the piece on the input
        var tools = new SpeechTools(Path.Combine("C:", "Používatelia", "Žltý kôň"), "ffmpeg.exe", "whisper-cli.exe", Path.Combine("C:", "Žltý kôň", "models", "ggml-base.bin"));
        var whisper = SpokenLanguage.WhisperRequest(tools, Path.Combine("C:", "Žltý kôň", "piece.wav"));
        Assert.True(whisper.Arguments.All(a => a.All(char.IsAscii)), string.Join(' ', whisper.Arguments));
        Assert.Equal(Path.Combine("C:", "Žltý kôň", "models"), whisper.WorkingDirectory);
        Assert.Equal(Path.Combine("C:", "Žltý kôň", "piece.wav"), whisper.StandardInputFile);
    }

    [Test]
    public async Task PiecesAreCutHeardAndCounted()
    {
        var folder = NewFolder();
        try
        {
            var tools = FakeTools(folder);
            var runner = new StandIn(tools, at => at < 1500 ? 0.0 : 0.3, "cs", 0.93); // the first three places (to 22 %) are silent
            var result = await SpokenLanguage.DetectAsync(tools, runner, "film.mkv", 1, TimeSpan.FromMinutes(100));
            Assert.Equal("cs", result.Language);
            Assert.Equal(3, result.Pieces.Count(p => p.Silent), "the silent pieces");
            Assert.Equal(3, runner.Heard, "silence is not given to whisper; three pieces that agree are enough");
            Assert.True(runner.Runs == 1 && runner.Cuts.Count == 1, $"the twelve pieces cut in one run of FFmpeg, three heard in one run of whisper ({runner.Cuts.Count}, {runner.Runs})");
            Assert.True(runner.Cuts.All(c => c.Contains("0:a:1", StringComparison.Ordinal)), "the second audio track");

            var unsure = new StandIn(tools, _ => 0.3, "sk", 0.55);
            var slovak = await SpokenLanguage.DetectAsync(tools, unsure, "film.mkv", 0, TimeSpan.FromMinutes(100));
            Assert.Equal("sk", slovak.Language);
            Assert.Equal(6, unsure.Heard, "not sure enough: three more pieces");
            Assert.True(unsure.Runs == 2 && unsure.Cuts.Count == 1, "three more pieces in a second run of whisper, nothing cut again");

            // owner, 9. 12. 2026: songs and music never decide – only the spoken pieces are heard
            var songs = new StandIn(tools, _ => 0.3, "en", 0.95) { MusicAt = at => at < 3000 };
            var spoken = await SpokenLanguage.DetectAsync(tools, songs, "film.mkv", 0, TimeSpan.FromMinutes(100));
            Assert.True(spoken.Language == "en" && songs.Heard == 3 && songs.HeardAt.All(at => at >= 3000) && spoken.Pieces.Count(p => p.Music) == 6,
                $"the music pieces left out: {songs.Heard} heard at {string.Join(" ", songs.HeardAt)}, {spoken.Pieces.Count(p => p.Music)} music");
            var concert = new StandIn(tools, _ => 0.3, "en", 0.95) { MusicAt = _ => true };
            var onlyMusic = await SpokenLanguage.DetectAsync(tools, concert, "film.mkv", 0, TimeSpan.FromMinutes(100));
            Assert.True(onlyMusic.Language is null && concert.Heard == 0 && onlyMusic.Doubt == "v úsekoch je len hudba alebo spev, nie reč",
                "only music: no language – " + onlyMusic.Doubt);
            Assert.True(!Directory.EnumerateDirectories(Path.GetTempPath(), "UNIVERSUM-speech-*").Any(), "the folder of the pieces is deleted");

            // Slovak heard as Czech: the Slovak transcription is surer of its words – Slovak, with a note
            var dubbed = new StandIn(tools, _ => 0.3, "cs", 0.62, l => l == "sk" ? 0.8 : 0.6);
            var fixedUp = await SpokenLanguage.DetectAsync(tools, dubbed, "film.mkv", 0, TimeSpan.FromMinutes(100));
            Assert.Equal("sk", fixedUp.Language);
            Assert.Sequence(["cs", "sk"], dubbed.Transcribed, "the clearest piece transcribed in both");
            Assert.True(fixedUp.SlovakMargin > 0.2 && fixedUp.Doubt?.StartsWith("podľa prepisu slovenčina, nie čeština", StringComparison.Ordinal) == true, fixedUp.Doubt ?? "no doubt");
            Assert.True(!Directory.EnumerateDirectories(Path.GetTempPath(), "UNIVERSUM-speech-*").Any(), "the kept piece and the transcriptions are deleted");

            // the pieces split between Czech and Slovak: the transcriptions are compared all the same – a suggestion to check
            var split = new StandIn(tools, _ => 0.3, null, 0, l => l == "sk" ? 0.8 : 0.6) { Languages = ["cs", "sk", "cs", "sk", "en"] };
            var splitResult = await SpokenLanguage.DetectAsync(tools, split, "film.mkv", 0, TimeSpan.FromMinutes(100));
            Assert.True(splitResult is { Language: "sk", NeedsOwnConfirmation: true } && split.Transcribed.Count == 2, $"split vote: {splitResult.Language} {splitResult.Doubt}");
            var close = await SpokenLanguage.DetectAsync(tools, new StandIn(tools, _ => 0.3, "cs", 0.9, l => l == "sk" ? 0.71 : 0.7), "film.mkv", 0, TimeSpan.FromMinutes(100));
            Assert.True(close is { Language: "cs", Doubt: not null } && close.Doubt.StartsWith("čeština alebo slovenčina – overte", StringComparison.Ordinal), "too close: " + close.Doubt);
            var english = new StandIn(tools, _ => 0.3, "en", 0.9, _ => 0.9);
            await SpokenLanguage.DetectAsync(tools, english, "film.mkv", 0, TimeSpan.FromMinutes(100));
            Assert.Equal(0, english.Transcribed.Count, "only Czech or Slovak is transcribed");

            // owner, 9. 12. 2026: a written language is only checked – six places, the two most spoken pieces, no Czech-or-Slovak comparison
            var checking = new StandIn(tools, _ => 0.3, "cs", 0.9, _ => 0.9);
            var checkedResults = await SpokenLanguage.DetectManyAsync(tools, checking, [new SpeechTrack("film.mkv", 0, TimeSpan.FromMinutes(100), Checking: true)]);
            Assert.True(checkedResults[0].Language == "cs" && checking.Heard == 2 && checking.Transcribed.Count == 0 && checking.Cuts.Single().Split(" -y ").Length == 7,
                $"checked on fewer places: {checking.Heard} heard, {checking.Transcribed.Count} transcribed, {checking.Cuts.Single().Split(" -y ").Length - 1} cut");

            var broken = new StandIn(tools, _ => 0.3, null, 0);
            await Assert.ThrowsAsync<SpeechException>(() => SpokenLanguage.DetectAsync(tools, broken, "film.mkv", 0, TimeSpan.FromMinutes(100)));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Test]
    public async Task TheAccurateModelTellsCzechFromSlovakOnAFewSeconds()
    {
        var folder = NewFolder();
        try
        {
            var tools = FakeTools(folder, accurate: true);
            Assert.True(tools.Accurate is not null && tools.Writer == tools.Accurate, "the accurate model installed – it also writes down dictation");
            // Slovak speech heard as Czech by the quick model: the accurate model writes down Slovak words
            var dubbed = new StandIn(tools, _ => 0.3, "cs", 0.62, _ => 0.7) { Said = "Vitajte pri dnešnom vymyslenom príbehu. Malá dědina sa prebůdza do rána." };
            var steps = new List<SpeechProgress>();
            var result = await SpokenLanguage.DetectAsync(tools, dubbed, "film.mkv", 0, TimeSpan.FromMinutes(100), new Gauge(steps.Add));
            Assert.Equal("sk", result.Language);
            Assert.True(dubbed.Accurate == 1 && dubbed.AccurateRuns == 1 && dubbed.Transcribed.SequenceEqual(["cs"]), "the clip written down once by the accurate model: " + string.Join(",", dubbed.Transcribed));
            Assert.True(result.Doubt?.StartsWith("podľa prepisu slovenčina, nie čeština", StringComparison.Ordinal) == true && !result.NeedsOwnConfirmation, "decided, the change noted: " + result.Doubt);
            var czech = new StandIn(tools, _ => 0.3, "sk", 0.6, _ => 0.7) { Said = "Malá vesnice pod horami se probouzí. Starý mlynář otevírá dveře a říká, že jsme doma." };
            Assert.Equal("cs", (await SpokenLanguage.DetectAsync(tools, czech, "film.mkv", 0, TimeSpan.FromMinutes(100))).Language, "Czech words, ř: Czech");
            Assert.True(steps.Count > 3 && steps.Zip(steps.Skip(1)).All(p => p.Second.Fraction >= p.First.Fraction - 1e-9) && steps[^1] is { Fraction: 1, Stage: SpeechStage.Done },
                "the gauge only goes forward, up to 100 %: " + string.Join(" ", steps.Select(p => $"{p.Fraction:0.00}{p.Stage.ToString()[0]}")));
            Assert.True(steps.Any(p => p.Stage == SpeechStage.CzechOrSlovak), "the Czech-or-Slovak stage reported");
            Assert.True(!Directory.EnumerateDirectories(Path.GetTempPath(), "UNIVERSUM-speech-*").Any(), "the pieces and the clip deleted");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Test]
    public async Task ManyTracksAtOnce()
    {
        var folder = NewFolder();
        try
        {
            // an English track and two Slovak ones the quick model hears as Czech: the accurate model runs once for both
            var tools = FakeTools(folder, accurate: true);
            var runner = new StandIn(tools, _ => 0.3, null, 0, _ => 0.7)
            {
                Languages = ["en", "en", "en", "cs", "cs", "cs", "cs", "cs", "cs"],
                Said = "Vitajte pri dnešnom vymyslenom príbehu, dedina sa prebúdza.",
            };
            var tracks = new[] { new SpeechTrack("a.mkv", 0, TimeSpan.FromMinutes(90)), new SpeechTrack("b.mkv", 1, TimeSpan.FromMinutes(95)), new SpeechTrack("c.mkv", 0, TimeSpan.FromMinutes(100)) };
            var decided = new List<(int, string?)>();
            var steps = new List<double>();
            var results = await SpokenLanguage.DetectManyAsync(tools, runner, tracks, (t, r) => decided.Add((t, r.Language)),
                new ManyGauge(p => steps.Add(p.Step.Fraction)));
            Assert.True(results.Select(r => r.Language).SequenceEqual(["en", "sk", "sk"]), string.Join(", ", results.Select(r => r.Language)));
            Assert.True(runner.AccurateRuns == 1 && runner.Accurate == 2, $"the accurate model loaded once for both ({runner.AccurateRuns} runs, {runner.Accurate} clips)");
            Assert.True(decided.First() == (0, "en") && decided.Count == 3, "English decided at once, the others at the end: " + string.Join(" ", decided));
            Assert.True(runner.Cuts.Count == 3 && runner.Cuts.All(c => c.Split(" -y ").Length == 13), "each track cut once (twelve pieces a run)");
            Assert.True(steps.Count > 5 && steps.Zip(steps.Skip(1)).All(p => p.Second >= p.First - 1e-9) && Math.Abs(steps[^1] - 1) < 1e-9, "the gauge only goes forward, to 100 %");
            Assert.True(!Directory.EnumerateDirectories(Path.GetTempPath(), "UNIVERSUM-speech-*").Any(), "everything deleted");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private sealed class ManyGauge(Action<(int Track, SpeechProgress Step)> report) : IProgress<(int Track, SpeechProgress Step)>
    {
        public void Report((int Track, SpeechProgress Step) value) => report(value);
    }

    [Test]
    public void CzechAndSlovakByWordsLettersAndEndings()
    {
        // what the accurate model wrote down from a few seconds of invented synthetic speech (CI, 1. 11. 2026)
        Assert.Equal("cs", CzechOrSlovak.DecideWeighed("Malá mesnice pod horami se probovní do chladného rána. Starý mliná dotemírá dveře a dívá se na namrlou reku. Říká jsme, že..."));
        Assert.Equal("sk", CzechOrSlovak.DecideWeighed("Vitajte pri dnešnom vymyslenom príbehu. Malá dědina pod horami sa prebůdza do chladného rána. Starým liná rotvára dvere a pod..."));
        Assert.Equal<string?>(null, CzechOrSlovak.DecideWeighed("Malá dědina pod horami."), "too little to tell");
        Assert.Equal("sk", CzechOrSlovak.DecideWeighed("Musíš to urobiť hneď, ľudia čakajú."), "-ť and ľ");
    }

    [Test]
    public void TheClipOfSpeechAndTheEncodersWindow()
    {
        var folder = NewFolder();
        try
        {
            // 12 s of silence, 6 s of loud sound, 12 s of silence: the clip of 9 s holds all the sound
            var wave = Path.Combine(folder, "piece.wav");
            var samples = new short[16000 * 30];
            for (var i = 16000 * 12; i < 16000 * 18; i++)
            {
                samples[i] = (short)(Math.Sin(i * 0.05) * 9000);
            }

            var bytes = new byte[44 + (samples.Length * 2)];
            "RIFF"u8.CopyTo(bytes);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
            "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 16000);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 32000);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
            "data"u8.CopyTo(bytes.AsSpan(36));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), samples.Length * 2);
            Buffer.BlockCopy(samples, 0, bytes, 44, samples.Length * 2);
            File.WriteAllBytes(wave, bytes);

            var clip = Path.Combine(folder, "clip.wav");
            Assert.Equal<double?>(9, SpokenLanguage.SpeechClip(wave, clip, 9), "nine seconds");
            var loudness = SpokenLanguage.Loudness(clip);
            Assert.True(loudness > -20, $"the clip is the sound, not the silence ({loudness:0.0} dB)");
            Assert.True(new FileInfo(clip).Length == 44 + (9 * 32000), "a WAV of nine seconds");

            Assert.Equal(474, SpokenLanguage.AudioContext(9), "50 positions a second and an edge");
            Assert.Equal(1500, SpokenLanguage.AudioContext(40), "never more than the whole window");
            var listen = SpokenLanguage.ListenRequest(new SpeechTools(folder, "ffmpeg", "whisper", "/models/ggml-base.bin"), folder, ["piece-1.wav", "piece-2.wav"]);
            Assert.True(string.Join(' ', listen.Arguments).EndsWith("-f piece-1.wav -f piece-2.wav", StringComparison.Ordinal) && listen.Arguments.Contains("-dl") &&
                        listen.WorkingDirectory == folder && listen.Background, string.Join(' ', listen.Arguments));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private sealed class Gauge(Action<SpeechProgress> report) : IProgress<SpeechProgress>
    {
        public void Report(SpeechProgress value) => report(value);
    }

    [Test]
    public async Task AFileGoesToTheStandardInput()
    {
        var file = Path.Combine(Path.GetTempPath(), $"universum-input-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "kapor v rybníku\n");
        try
        {
            var request = OperatingSystem.IsWindows()
                ? new ProcessRequest("cmd.exe", ["/c", "more"]) { StandardInputFile = file, Timeout = TimeSpan.FromSeconds(30) }
                : new ProcessRequest("cat", []) { StandardInputFile = file, Timeout = TimeSpan.FromSeconds(30) };
            var result = await new ProcessRunner().RunAsync(request);
            Assert.True(result.ExitCode == 0 && result.StandardOutput.Contains("kapor v rybn", StringComparison.Ordinal), result.StandardOutput + result.StandardError);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public async Task AMissingInputFileDoesNotHang()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"universum-missing-{Guid.NewGuid():N}.wav");
        var request = OperatingSystem.IsWindows()
            ? new ProcessRequest("cmd.exe", ["/c", "more"]) { StandardInputFile = missing, Timeout = TimeSpan.FromSeconds(20) }
            : new ProcessRequest("cat", []) { StandardInputFile = missing, Timeout = TimeSpan.FromSeconds(20) };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await new ProcessRunner().RunAsync(request);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10) && result.StandardOutput.Trim().Length == 0, $"the input is closed at once ({watch.Elapsed.TotalSeconds:0.0} s)");
    }

    [Test]
    public async Task ManifestGuardsTheTools()
    {
        var folder = NewFolder();
        try
        {
            Assert.Equal<SpeechTools?>(null, SpeechTools.In(folder), "nothing installed");
            var tools = FakeTools(folder);
            await tools.VerifyAsync();

            File.WriteAllText(Path.Combine(folder, "whisper", "ggml-cpu-extra.dll"), "not listed");
            var stray = await Assert.ThrowsAsync<SpeechException>(() => tools.VerifyAsync());
            Assert.True(stray.Message.Contains("neznámy súbor whisper/ggml-cpu-extra.dll", StringComparison.Ordinal), stray.Message);
            File.Delete(Path.Combine(folder, "whisper", "ggml-cpu-extra.dll"));
            await (SpeechTools.In(folder + Path.DirectorySeparatorChar) ?? throw new InvalidOperationException("folder with a separator")).VerifyAsync();

            File.AppendAllText(tools.Whisper, "changed");
            var error = await Assert.ThrowsAsync<SpeechException>(() => tools.VerifyAsync());
            Assert.True(error.Message.Contains("whisper", StringComparison.Ordinal) && error.Message.Contains("zmenený", StringComparison.Ordinal), error.Message);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// The real tools (Windows CI puts them in UNIVERSUM_SPEECH_DIR) on invented synthetic speech: Czech, English
    /// and Slovak audio tracks without a language.
    /// </summary>
    [Test]
    public async Task RealSpeechIsRecognised()
    {
        var folder = Environment.GetEnvironmentVariable("UNIVERSUM_SPEECH_DIR");
        if (string.IsNullOrEmpty(folder))
        {
            Assert.Skip("UNIVERSUM_SPEECH_DIR not set");
        }

        var tools = SpeechTools.In(folder!) ?? throw new InvalidOperationException("speech tools missing in " + folder);
        await tools.VerifyAsync();
        var installation = await TestData.RequireMkvToolNixAsync();
        var file = await new MkvMergeInspector(installation, new ProcessRunner()).InspectAsync(TestData.Media("speech-und.mkv"));
        var heard = new List<string?>();
        for (var ordinal = 0; ordinal < 3; ordinal++)
        {
            var result = await SpokenLanguage.DetectAsync(tools, new ProcessRunner(), file.Path, ordinal, file.Duration);
            Console.WriteLine($"      audio {ordinal + 1}: {result.Language ?? "?"} ({string.Join(", ", result.Pieces.Select(p => $"{p.Language}:{p.Probability:0.00}"))}) {result.Doubt}");
            heard.Add(result.Language);
        }

        Assert.True(heard[0] is "cs" or "sk", "Czech speech heard as " + heard[0]);
        Assert.Equal("en", heard[1], "English speech");
        Assert.True(heard[2] is "cs" or "sk", "Slovak speech heard as " + heard[2]);
    }

    [Test]
    public void SpeechIsToldFromMusicAndSinging()
    {
        // owner, 9. 12. 2026: „pieseň vylúč, musí to byť hovorený prejav“ – UNIVERSUM's own measure: speech pauses and changes
        // its pitch, music and singing hold their tones
        static SpeechOrMusic.Measure Of(double[] sound) => SpeechOrMusic.Of([.. sound.Select(s => (short)(s * 0.7 * 32767))]);
        var speech = Of(Sounds.Speech(15, 1));
        var other = Of(Sounds.Speech(15, 7));
        var song = Of(Sounds.Song(15));
        var tune = Of(Sounds.Tune(15));
        var withMusic = Of([.. Sounds.Speech(15, 3).Zip(Sounds.Tune(15), (s, m) => (0.8 * s) + (0.2 * m))]);
        var noise = Of(Sounds.Noise(15));
        var silence = Of(new double[16000 * 15]);
        string Show(SpeechOrMusic.Measure m) => $"{m.Score:0.00} (q {m.QuietMoments:0.00}, s {m.SteadyTone:0.00}, v {m.Voiced:0.00})";
        Assert.True(speech.IsSpeech && other.IsSpeech && speech.Score > 0.8, "speech: " + Show(speech) + " " + Show(other));
        Assert.True(withMusic.IsSpeech, "speech over quieter music: " + Show(withMusic));
        Assert.True(!song.IsSpeech && song.Score < SpeechOrMusic.WithMusic, "singing: " + Show(song));
        Assert.True(!tune.IsSpeech && tune.Score < 0.2, "music: " + Show(tune));
        Assert.True(noise.Score == 0 && silence.Score == 0, "noise and silence have no voice: " + Show(noise) + " " + Show(silence));
    }

    [Test]
    public void EachFilmIsHeardOnItsOwn()
    {
        static MediaTrack Audio(int id, string? name = null) =>
            new() { Id = id, Number = id + 1, Type = TrackType.Audio, CodecId = "A_AC3", Name = name, Language = LanguageTag.Undetermined };
        static MediaFile Film(string path) => new()
        {
            Path = path, ContainerType = "Matroska",
            Tracks = [new MediaTrack { Id = 0, Number = 1, Type = TrackType.Video, CodecId = "V_MPEG4/ISO/AVC", Language = LanguageTag.Undetermined }, Audio(1), Audio(2, "CZ Dabing")],
        };

        var films = new BatchGroup("A", 0);
        films.Files.AddRange([Film("a.mkv"), Film("b.mkv"), Film("c.mkv")]);
        var key = new SlotKey(TrackType.Audio, 0);

        // films: every file on its own; the track named "CZ Dabing" is known
        var (targets, known) = SpeechTargets.ForGroups([films], series: false);
        Assert.Equal(3, targets.Count, "the unnamed track of each film");
        Assert.Equal(3, known, "the named track of each film");
        Assert.True(targets.All(t => !t.ForGroup && t.Key == key), "each for its own file");

        // a series (owner, 9. 12. 2026): its first, middle and last episode, each on its own – then it decides together
        var (episodes, _) = SpeechTargets.ForGroups([films], series: true);
        Assert.True(episodes.Select(e => e.File.Path).SequenceEqual(["a.mkv", "b.mkv", "c.mkv"]) && episodes.All(e => !e.ForGroup), "three episodes");

        // a film heard (or decided) is not heard again; its suggestion wins over the group's for that file only
        SpeechTargets.Keep(targets[1], new LanguageEvidence(LanguageTag.FromCode("en"), Confidence.Medium, EvidenceSource.Speech));
        films.Suggestions[key] = new LanguageEvidence(LanguageTag.FromCode("cs"), Confidence.Medium, EvidenceSource.Speech);
        films.Decisions.SetFileLanguage("c.mkv", key, LanguageTag.FromCode("de"));
        Assert.True(SpeechTargets.ForFiles(films.Files.Select(f => (films, f))).Targets is [{ File.Path: "a.mkv" }], "only the film not heard or decided yet");
        var track = films.Files[0].Tracks[1];
        Assert.Equal("cs", BatchPlanner.Evidence(track, key, films, "a.mkv")?.Language.Primary, "the group's suggestion");
        Assert.Equal("en", BatchPlanner.Evidence(track, key, films, "b.mkv")?.Language.Primary, "the film's own suggestion");
        Assert.True(BatchPlanner.Evidence(track, key, films, "c.mkv") is { Source: EvidenceSource.FileDecision, IsUsable: true } chosen && chosen.Language.Primary == "de",
            "the choice for the film");
        Assert.Equal("cs", BatchPlanner.Evidence(track, key, films)?.Language.Primary, "the group as a whole");
    }

    [Test]
    public void SureSpeechAndTheSpeechOfASeries()
    {
        static SpokenLanguageResult Said(string language, int pieces = 3, string? doubt = null) =>
            new(language, 1, [.. Enumerable.Range(0, pieces).Select(i => new SpeechPiece(TimeSpan.FromMinutes(i), language, 0.9))], doubt);
        static MediaFile Episode(int number) => new()
        {
            Path = $"S01E{number:00}.mkv", ContainerType = "Matroska",
            Tracks = [new MediaTrack { Id = 0, Number = 1, Type = TrackType.Video, CodecId = "V_MPEG4/ISO/AVC", Language = LanguageTag.Undetermined },
                      new MediaTrack { Id = 1, Number = 2, Type = TrackType.Audio, CodecId = "A_AC3", Language = LanguageTag.Undetermined }],
        };

        // owner, 9. 12. 2026: speech heard surely (two or more pieces alike, no doubt) is used by itself; else the most probable
        Assert.True(SpeechTargets.Heard(Said("en"), AutomaticDecisions.Balanced) is { IsUsable: true, Source: EvidenceSource.Speech }, "sure");
        Assert.True(SpeechTargets.Heard(Said("en", pieces: 1), AutomaticDecisions.Balanced) is { IsUsable: false }, "one piece is not sure");
        Assert.True(SpeechTargets.Heard(Said("en", doubt: "reč len pod hlasnou hudbou"), AutomaticDecisions.Balanced) is { IsUsable: false }, "a doubt");
        Assert.True(SpeechTargets.Heard(Said("en"), AutomaticDecisions.Careful) is { IsUsable: false }, "careful: only a suggestion");
        Assert.True(SpeechTargets.Heard(new SpokenLanguageResult(null, 0, [], "nič"), AutomaticDecisions.Balanced) is null, "nothing heard");

        var key = new SlotKey(TrackType.Audio, 0);
        BatchGroup Series()
        {
            var group = new BatchGroup("S", 0);
            group.Files.AddRange(Enumerable.Range(1, 8).Select(Episode));
            return group;
        }

        void Hear(SpeechTarget target, string language, int pieces = 3) => SpeechTargets.Keep(target, SpeechTargets.Heard(Said(language, pieces), AutomaticDecisions.Balanced)!);
        bool IsSeries(BatchGroup _) => true;

        // the sample agrees surely: nothing more is heard, the series' language is used for every episode
        var series = Series();
        var sample = SpeechTargets.ForGroups([series], IsSeries).Targets;
        Assert.True(sample.Select(s => s.File.Path).SequenceEqual(["S01E01.mkv", "S01E05.mkv", "S01E08.mkv"]), "first, middle, last");
        foreach (var target in sample)
        {
            Hear(target, "cs");
        }

        Assert.Equal(0, SpeechTargets.ToFollow([series], IsSeries).Count, "the sample agrees surely");
        SpeechTargets.Settle([series], IsSeries, AutomaticDecisions.Balanced);
        Assert.True(BatchPlanner.Evidence(series.Files[2].Tracks[1], key, series, "S01E03.mkv") is { IsUsable: true } unheard && unheard.Language.Primary == "cs",
            "an episode not heard follows the series");
        Assert.Equal("cs", AudioOf(BatchPlanner.Plan(new BatchAnalysis("/", false, [series], [], []), BatchTemplate.RulesOnly, RuleProfile.Default)[2]), "written without asking");

        // the sample does not agree: every episode is heard; 7 of 8 decide, the other one is the most probable (⚠)
        series = Series();
        sample = SpeechTargets.ForGroups([series], IsSeries).Targets;
        Hear(sample[0], "cs");
        Hear(sample[1], "en");
        Hear(sample[2], "cs", pieces: 1);
        var follow = SpeechTargets.ToFollow([series], IsSeries);
        Assert.Equal(5, follow.Count, "the other episodes");
        foreach (var target in follow)
        {
            Hear(target, "cs");
        }

        SpeechTargets.Settle([series], IsSeries, AutomaticDecisions.Balanced);
        Assert.True(BatchPlanner.Evidence(series.Files[4].Tracks[1], key, series, "S01E05.mkv") is { IsUsable: false } other && other.Language.Primary == "en" &&
                    other.Detail!.Contains("7 z 8"), "a sure other language is not overwritten – it waits for Prijímam");
        Assert.True(BatchPlanner.Evidence(series.Files[7].Tracks[1], key, series, "S01E08.mkv") is { IsUsable: true } unsure && unsure.Language.Primary == "cs",
            "an unsure episode alike the series is used");

        // fewer than 75 % alike: nothing is decided for the series
        series = Series();
        var all = series.Files.SelectMany(f => SpeechTargets.ForFiles([(series, f)]).Targets).ToList();
        for (var i = 0; i < all.Count; i++)
        {
            Hear(all[i], i < 5 ? "cs" : "en");
        }

        SpeechTargets.Settle([series], IsSeries, AutomaticDecisions.Balanced);
        Assert.True(!series.Suggestions.ContainsKey(key), "5 of 8");
        Assert.True(BatchPlanner.Evidence(series.Files[0].Tracks[1], key, series, "S01E01.mkv") is { IsUsable: true }, "each sure episode on its own");

        // careful: the series' language is only suggested
        series = Series();
        foreach (var target in SpeechTargets.ForGroups([series], IsSeries).Targets)
        {
            SpeechTargets.Keep(target, SpeechTargets.Heard(Said("cs"), AutomaticDecisions.Careful)!);
        }

        Assert.Equal(0, SpeechTargets.ToFollow([series], IsSeries, AutomaticDecisions.Careful).Count, "alike, careful");
        SpeechTargets.Settle([series], IsSeries, AutomaticDecisions.Careful);
        Assert.True(series.Suggestions[key] is { IsUsable: false } suggested && suggested.Language.Primary == "cs", "a suggestion");
    }

    [Test]
    public void FullDecisionsUseTheMostProbable()
    {
        var group = new BatchGroup("F", 0);
        group.Files.Add(new MediaFile
        {
            Path = "f.mkv", ContainerType = "Matroska",
            Tracks = [new MediaTrack { Id = 0, Number = 1, Type = TrackType.Video, CodecId = "V_MPEG4/ISO/AVC", Language = LanguageTag.Undetermined },
                      new MediaTrack { Id = 1, Number = 2, Type = TrackType.Audio, CodecId = "A_AC3", Language = LanguageTag.Undetermined }],
        });
        group.Suggestions[new SlotKey(TrackType.Audio, 0)] = new LanguageEvidence(LanguageTag.FromCode("en"), Confidence.Medium, EvidenceSource.Speech);
        string Written(AutomaticDecisions automatic) =>
            AudioOf(BatchPlanner.Plan(new BatchAnalysis("/", false, [group], [], []), BatchTemplate.RulesOnly, RuleProfile.Default with { Automatic = automatic })[0]);
        Assert.Equal("und", Written(AutomaticDecisions.Balanced), "balanced: the most probable waits for Prijímam");
        Assert.Equal("en", Written(AutomaticDecisions.Full), "full: used by itself");
    }

    private static string AudioOf(BatchItem item) => item.Target.Tracks.Single(t => t.Type == TrackType.Audio).Language.Primary;

    private static string NewFolder() => Directory.CreateTempSubdirectory("universum-tools-test-").FullName;

    private static SpeechTools FakeTools(string folder, bool accurate = false)
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        var files = new List<(string, string)> { ($"ffmpeg/ffmpeg{exe}", "ffmpeg"), ($"whisper/whisper-cli{exe}", "whisper"), ($"models/{SpeechTools.ModelName}", "model") };
        if (accurate)
        {
            files.Add(($"models/{SpeechTools.AccurateName}", "accurate model"));
        }

        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
            File.WriteAllText(Path.Combine(folder, path), text);
        }

        SpeechTools.WriteManifestAsync(folder).GetAwaiter().GetResult();
        return SpeechTools.In(folder)!;
    }

    /// <summary>
    /// FFmpeg writes a piece (silent or loud, by its position); whisper hears one language and, asked to transcribe as
    /// Czech or Slovak, is as sure of the words as <paramref name="sureOf"/> says (no transcription without it).
    /// </summary>
    private sealed class StandIn(SpeechTools tools, Func<double, double> amplitudeAt, string? language, double probability, Func<string, double>? sureOf = null)
        : IProcessRunner
    {
        public List<string> Cuts { get; } = [];

        public int Heard { get; private set; }

        public List<string> Transcribed { get; } = [];

        /// <summary>What a transcription writes down.</summary>
        public string? Said { get; init; }

        /// <summary>The language heard in each piece in turn (instead of the one language).</summary>
        public string[]? Languages { get; init; }

        /// <summary>Where a piece is music (a held tone), not speech; by its start in seconds.</summary>
        public Func<double, bool>? MusicAt { get; init; }

        /// <summary>Where the pieces heard by the quick model start, in seconds.</summary>
        public List<double> HeardAt { get; } = [];

        private readonly Dictionary<string, double> _cutAt = new(StringComparer.Ordinal);

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
        {
            Assert.True(request.Background, "speech runs below normal priority");
            if (request.FileName == tools.Ffmpeg)
            {
                // several pieces in one run: the positions in the order of the inputs, the waves after each "-y"
                Cuts.Add(string.Join(' ', request.Arguments));
                var arguments_ = request.Arguments.ToList();
                var positions = arguments_.Select((a, i) => (a, i)).Where(x => x.a == "-ss")
                    .Select(x => double.Parse(arguments_[x.i + 1], System.Globalization.CultureInfo.InvariantCulture)).ToList();
                var waves = arguments_.Select((a, i) => (a, i)).Where(x => x.a == "-y").Select(x => arguments_[x.i + 1]).ToList();
                Assert.True(positions.Count == waves.Count, "a wave for every position");
                for (var i = 0; i < waves.Count; i++)
                {
                    WriteWave(waves[i], amplitudeAt(positions[i]), MusicAt?.Invoke(positions[i]) == true);
                    _cutAt[Path.GetFileName(waves[i])] = positions[i];
                }

                return Task.FromResult(new ProcessResult(0, "", "", TimeSpan.Zero));
            }

            var arguments = request.Arguments.ToList();
            if (arguments.Contains("-ojf"))
            {
                // one piece, or many (the accurate model: "-f" and "-of" for each)
                var as_ = arguments[arguments.IndexOf("-l") + 1];
                var inputs = arguments.Select((a, i) => (a, i)).Where(x => x.a == "-f").Select(x => arguments[x.i + 1]).ToList();
                var outputs = arguments.Select((a, i) => (a, i)).Where(x => x.a == "-of").Select(x => arguments[x.i + 1]).ToList();
                Assert.True(arguments.Contains("-bs") && arguments.Contains("-nf"), "the surest words one by one, no second try");
                if (arguments.Contains("-ac"))
                {
                    AccurateRuns++;
                }

                for (var k = 0; k < inputs.Count; k++)
                {
                    Transcribed.Add(as_);
                    var input = inputs[k] == "-" ? request.StandardInputFile : Path.Combine(request.WorkingDirectory!, inputs[k]);
                    Assert.True(File.Exists(input) && request.WorkingDirectory == Path.GetDirectoryName(input), "the piece is still there, the output next to it");
                    if (arguments.Contains("-ac"))
                    {
                        Accurate++;
                    }

                    if (sureOf is not null)
                    {
                        var p = sureOf(as_).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var tokens = string.Join(",", Enumerable.Range(0, 8).Select(i => $$"""{"text":" slovo{{i}}","id":{{100 + i}},"p":{{p}}}""").Prepend("""{"text":"[_BEG_]","id":50365,"p":0.01}"""));
                        File.WriteAllText(Path.Combine(request.WorkingDirectory!, outputs[k] + ".json"),
                            $$"""{"result":{"language":"{{as_}}"},"transcription":[{"text":" {{Said ?? "..."}}","tokens":[{{tokens}}]}]}""");
                    }
                }

                return Task.FromResult(new ProcessResult(0, "", "", TimeSpan.Zero));
            }

            // the language of each piece – several in one run, each reported on its own line as whisper.cpp writes it
            var files = arguments.Select((a, i) => (a, i)).Where(x => x.a == "-f").Select(x => arguments[x.i + 1]).ToList();
            var error = new System.Text.StringBuilder();
            foreach (var file in files)
            {
                Heard++;
                if (_cutAt.TryGetValue(file, out var cutAt))
                {
                    HeardAt.Add(cutAt);
                }

                var (heardLanguage, p2) = Languages is { } each ? (each[(Heard - 1) % each.Length], 0.9) : (language, probability);
                var name = file == "-" ? "-" : file;
                foreach (var line in new[]
                         {
                             $"main: processing '{name}' (480000 samples, 30.0 sec), 4 threads, 1 processors, 5 beams + best of 5, lang = auto, task = transcribe, timestamps = 1 ...",
                             heardLanguage is null ? "error: failed to process audio" : $"whisper_full_with_state: auto-detected language: {heardLanguage} (p = {p2.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)})",
                         })
                {
                    error.AppendLine(line);
                    request.OnErrorLine?.Invoke(line);
                }
            }

            Runs++;
            return Task.FromResult(new ProcessResult(0, "", error.ToString(), TimeSpan.Zero));
        }

        /// <summary>How many times whisper ran to hear languages.</summary>
        public int Runs { get; private set; }

        /// <summary>Transcriptions by the accurate model (the encoder on a few seconds).</summary>
        public int Accurate { get; private set; }

        /// <summary>Runs of the accurate model (it is loaded once a run).</summary>
        public int AccurateRuns { get; private set; }

        private static void WriteWave(string path, double amplitude, bool music)
        {
            const int rate = 16000;
            var sound = music ? Sounds.Tune(5) : Sounds.Speech(5, path.Length);
            var samples = sound.Length;
            var bytes = new byte[44 + samples * 2];
            "RIFF"u8.CopyTo(bytes);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
            "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), 1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), rate);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), rate * 2);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), 2);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
            "data"u8.CopyTo(bytes.AsSpan(36));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), samples * 2);
            for (var i = 0; i < samples; i++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + i * 2), (short)(amplitude * 32767 * sound[i]));
            }

            File.WriteAllBytes(path, bytes);
        }
    }
}

/// <summary>Made-up sounds for the tests (16 kHz, −1…1): speech-like syllables, singing, a tune, noise.</summary>
internal static class Sounds
{
    private const int Rate = 16000;

    /// <summary>Syllables of 0.12–0.25 s with a gliding pitch, consonant bursts, short gaps and pauses between words.</summary>
    public static double[] Speech(double seconds, int seed)
    {
        var random = new Random(seed);
        var sound = new double[(int)(seconds * Rate)];
        var at = 0;
        var syllable = 0;
        while (at < sound.Length)
        {
            syllable++;
            if (syllable % 4 == 0)
            {
                // a consonant: noise
                var noise = (int)(0.08 * Rate);
                for (var i = 0; i < noise && at + i < sound.Length; i++)
                {
                    sound[at + i] = 0.3 * ((random.NextDouble() * 2) - 1);
                }

                at += noise;
            }
            else
            {
                var length = (int)((0.12 + (random.NextDouble() * 0.13)) * Rate);
                var from = 110 + (random.NextDouble() * 90);
                var to = from * (0.75 + (random.NextDouble() * 0.5));
                var phase = 0.0;
                for (var i = 0; i < length && at + i < sound.Length; i++)
                {
                    var t = (double)i / length;
                    phase += 2 * Math.PI * (from + ((to - from) * t)) / Rate;
                    var envelope = Math.Min(1, Math.Min(i, length - i) / (0.02 * Rate));
                    double value = 0;
                    for (var k = 1; k <= 6; k++)
                    {
                        value += Math.Sin(k * phase) / k;
                    }

                    sound[at + i] = 0.5 * envelope * value;
                }

                at += length;
            }

            at += (int)((syllable % 5 == 0 ? 0.3 : 0.04 + (random.NextDouble() * 0.08)) * Rate);
        }

        return sound;
    }

    /// <summary>Sung vowels held 0.4–1 s on the notes of a tune, with vibrato, almost without breaks.</summary>
    public static double[] Song(double seconds)
    {
        double[] notes = [262, 294, 330, 349, 392, 349, 330, 294];
        double[] lengths = [0.8, 0.4, 0.6, 1.0];
        var sound = new double[(int)(seconds * Rate)];
        var at = 0;
        for (var n = 0; at < sound.Length; n++)
        {
            var length = (int)(lengths[n % lengths.Length] * Rate);
            var phase = 0.0;
            for (var i = 0; i < length && at + i < sound.Length; i++)
            {
                phase += 2 * Math.PI * notes[n % notes.Length] * (1 + (0.02 * Math.Sin(2 * Math.PI * 5.5 * i / Rate))) / Rate;
                var envelope = Math.Min(1, Math.Min(i, length - i) / (0.05 * Rate));
                double value = 0;
                for (var k = 1; k <= 8; k++)
                {
                    value += Math.Sin(k * phase) * (k is 2 or 3 ? 0.8 : 0.3 / k);
                }

                sound[at + i] = 0.4 * envelope * value;
            }

            at += length;
        }

        return sound;
    }

    /// <summary>Notes of 0.5 s on an instrument, a beat on every half second.</summary>
    public static double[] Tune(double seconds)
    {
        double[] notes = [220, 277, 330, 294, 247, 330, 392, 349];
        var sound = new double[(int)(seconds * Rate)];
        var note = (int)(0.5 * Rate);
        for (var i = 0; i < sound.Length; i++)
        {
            var within = i % note;
            var f = notes[(i / note) % notes.Length];
            double value = 0;
            for (var k = 1; k <= 6; k++)
            {
                value += Math.Sin(2 * Math.PI * k * f * i / Rate) / k;
            }

            var beat = within < 0.1 * Rate ? Math.Sin(2 * Math.PI * 60 * within / Rate) * Math.Exp(-within / (0.03 * Rate)) : 0;
            sound[i] = (0.3 * value * Math.Min(1, within / (0.02 * Rate)) * Math.Exp(-0.8 * within / Rate)) + (0.6 * beat);
        }

        return sound;
    }

    /// <summary>Noise without any tone.</summary>
    public static double[] Noise(double seconds)
    {
        var random = new Random(5);
        return [.. Enumerable.Range(0, (int)(seconds * Rate)).Select(_ => 0.3 * ((random.NextDouble() * 2) - 1))];
    }
}

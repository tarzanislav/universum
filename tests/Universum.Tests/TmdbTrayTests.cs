using System.Net.Sockets;
using System.Text;
using Universum.Core.Library;
using Universum.Core.Library.Tmdb;

namespace Universum.Tests;

/// <summary>
/// Zásobník TMDB (owner, 8. 11. 2026): titles gathered from the browser in a note, the links the browser hands over, the
/// titles of TMDB's tabs, and the receiver on 127.0.0.1 that takes only TMDB pages with the key. Invented titles only.
/// </summary>
public sealed class TmdbTrayTests
{
    [Test]
    public void TheCsfdTrayIsAListOfTheTitlesClicked()
    {
        // owner, 17. 12. 2026: Zásobník ČSFD – "[Názov (rok)](odkaz)" per title, by the alphabet, the own lines first
        static CsfdPage Page(int id, string name, int year) => new(id, null, new TabTitle(name, year, MediaKind.Movie));
        var note = CsfdTray.Add("moja poznámka", Page(12345, "Vymyslený film", 2026));
        note = CsfdTray.Add(note, Page(678, "Ďalší vymyslený film", 2024));
        Assert.Equal("moja poznámka\n[Ďalší vymyslený film (2024)](https://www.csfd.cz/film/678/)\n[Vymyslený film (2026)](https://www.csfd.cz/film/12345/)", note);
        note = CsfdTray.Add(note, Page(12345, "Vymyslený film", 2025));
        Assert.True(CsfdTray.Read(note) is [678, 12345] && note.Contains("(2025)", StringComparison.Ordinal) && !note.Contains("(2026)", StringComparison.Ordinal), "the same title once, renamed");
        Assert.True(CsfdTray.IsNote(CsfdTray.NoteUid) && !TmdbTray.IsNote(CsfdTray.NoteUid), "a note of its own");
    }

    [Test]
    public void TheTrayIsAskedFirst()
    {
        // owner, 9. 12. 2026: the titles put into the tray before processing are found first – by any of their names
        static TmdbTitle Title(MediaKind kind, int id, string name, string original, int year, params string[] other) =>
            new(kind, id, name, original, "en", year, []) { OtherTitles = other, OtherTitlesRead = true };
        IReadOnlyList<TmdbTitle> tray =
        [
            Title(MediaKind.Series, 101, "Invented River", "Vymyslená rieka", 2021, "Vymyšlená řeka"),
            Title(MediaKind.Movie, 202, "The Golden Carp", "Zlatý kapor", 2019),
            Title(MediaKind.Movie, 203, "Another Invented Film", "Another Invented Film", 2024),
        ];

        Assert.True(TmdbTray.Find(tray, MediaKind.Series, "Vymyšlená řeka", 2021) is ({ Id: 101 }, true), "a series by its Czech name");
        Assert.True(TmdbTray.Find(tray, MediaKind.Series, "Invented River", null) is ({ Id: 101 }, true), "without a year");
        Assert.True(TmdbTray.Find(tray, MediaKind.Movie, "Zlaty kapor", 2019) is ({ Id: 202 }, true), "a film by its original name");
        Assert.True(TmdbTray.Find(tray, MediaKind.Movie, "Zlaty kapor", 2015) is ({ Id: 202 }, false), "another year – the most probable");
        Assert.True(TmdbTray.Find(tray, MediaKind.Movie, "The Golden Crap", 2019) is ({ Id: 202 }, false), "a small mistake – the most probable");
        Assert.True(TmdbTray.Find(tray, MediaKind.Movie, "Úplne iný film", 2024) is null, "the only film of the year is not taken for another one");
        Assert.True(TmdbTray.Find(tray, MediaKind.Movie, "Invented River", 2021) is null, "a series is no film");
    }

    [Test]
    public void TitlesKeptInTheNote()
    {
        var note = TmdbTray.Add(null, new TmdbTrayEntry(MediaKind.Movie, 111, "Vymyslený film (2026)"));
        note = TmdbTray.Add(note, new TmdbTrayEntry(MediaKind.Series, 222));
        Assert.Sequence(["[Vymyslený film (2026)](https://www.themoviedb.org/movie/111)", "https://www.themoviedb.org/tv/222"], note.Split('\n'), "by the alphabet, a title without a name at the end, a link per line");

        note = TmdbTray.Name(note, MediaKind.Series, 222, "Vymyslený seriál (2025)");
        note = TmdbTray.Add(note, new TmdbTrayEntry(MediaKind.Movie, 111));
        var entries = TmdbTray.Read("moja poznámka\n" + note);
        Assert.Sequence(["Movie 111 Vymyslený film (2026)", "Series 222 Vymyslený seriál (2025)"], entries.Select(e => $"{e.Kind} {e.Id} {e.Name}"),
            "added again: its name kept; text of the user is no title");
        var alphabet = TmdbTray.Read(TmdbTray.Add(TmdbTray.Add(TmdbTray.Add("moja poznámka", new TmdbTrayEntry(MediaKind.Movie, 3, "Žltý vymyslený film (2020)")),
            new TmdbTrayEntry(MediaKind.Movie, 1, "chata vymyslená (2021)")), new TmdbTrayEntry(MediaKind.Movie, 2, "Hora vymyslená (2022)")));
        Assert.Sequence(["Hora vymyslená (2022)", "chata vymyslená (2021)", "Žltý vymyslený film (2020)"], alphabet.Select(e => e.Name!), "the Slovak alphabet (ch after h, Ž last), without case");
        Assert.Equal("https://www.themoviedb.org/movie/111", entries[0].FieldText, "a title field takes the address");
        Assert.Equal(1, TmdbTray.Read(TmdbTray.Remove(note, MediaKind.Movie, 111)).Count, "removed");
        Assert.True(TmdbTray.FromPage("https://www.themoviedb.org/tv/222-vymysleny-serial/season/1/episode/3?language=sk", null) is { Kind: MediaKind.Series, Id: 222 } &&
                    TmdbTray.FromPage("https://www.themoviedb.org/movie/111-vymysleny-film/cast", null) is { Kind: MediaKind.Movie, Id: 111 }, "a season, an episode, the cast: the same title");
        // owner, 8. 11. 2026: an episode is a title of its own, named with its series, and keeps its address
        var episode = TmdbTray.FromPage("https://www.themoviedb.org/tv/222-vymysleny-serial/season/1/episode/3?language=sk", "Vymyslená epizóda — TMDB");
        Assert.True(episode is { Kind: MediaKind.Series, Id: 222, Season: 1, Episode: 3, Name: null, EpisodeTag: "S01E03" } &&
                    episode.FieldText == "https://www.themoviedb.org/tv/222" && episode.Address.AbsoluteUri == "https://www.themoviedb.org/tv/222/season/1/episode/3", "an episode page");
        var withEpisodes = TmdbTray.Add(TmdbTray.Add("", new TmdbTrayEntry(MediaKind.Series, 222)), episode!);
        withEpisodes = TmdbTray.Name(withEpisodes, MediaKind.Series, 222, "Vymyslený seriál (2024)");
        var read = TmdbTray.Read(withEpisodes);
        Assert.True(read is [{ IsEpisode: false, Display: "Vymyslený seriál (2024)" }, { IsEpisode: true, Display: "Vymyslený seriál (2024) · S01E03" }],
            "the series and its episode side by side, both named – " + string.Join(" | ", read.Select(r => r.Display)));
        Assert.True(TmdbTray.Read(TmdbTray.Remove(withEpisodes, read[1])) is [{ IsEpisode: false }], "the episode removed alone");
        Assert.True(TmdbTray.FromPoster("https://www.themoviedb.org/tv/222/season/1/episode/3", "https://image.tmdb.org/t/p/w500/AbCdEf123456.jpg", null, null)?.Entry?.IsEpisode == true,
            "a poster on an episode page knows its series");
        Assert.Equal("moja poznámka", TmdbTray.Clear("moja poznámka\n" + note), "emptied: the own line stays, no TMDB title");
    }

    [Test]
    public void SeriesAndFilmsInNotesOfTheirOwn()
    {
        // owner, 14. 11. 2026: the one tray kept before – its series move to the note of series, the own lines stay
        var kept = string.Join('\n', "moja poznámka", "[Vymyslený film (2026)](https://www.themoviedb.org/movie/111)",
            "[Žltý vymyslený seriál (2020)](https://www.themoviedb.org/tv/222)", "[Antický vymyslený seriál (2021)](https://www.themoviedb.org/tv/333)",
            "[Antický vymyslený seriál (2021)](https://www.themoviedb.org/tv/333/season/1/episode/3)");
        var (series, films) = TmdbTray.Split("", kept);
        Assert.Equal("moja poznámka\n[Vymyslený film (2026)](https://www.themoviedb.org/movie/111)", films, "the films and the own line stay");
        Assert.Sequence(["Series 333 ", "Series 333 S01E03", "Series 222 "], TmdbTray.Read(series).Select(e => $"{e.Kind} {e.Id} {e.EpisodeTag}"),
            "the series moved, by the alphabet, the episode beside its series");
        Assert.True(TmdbTray.Split(series, films) == (series, films), "split once: nothing moves again");

        // a film put in the note of series by hand goes to the films; a title in both notes is kept once
        var (series2, films2) = TmdbTray.Split(series + "\nhttps://www.themoviedb.org/movie/444", films + "\nhttps://www.themoviedb.org/tv/222");
        Assert.True(TmdbTray.Read(series2).All(e => e.Kind == MediaKind.Series) && TmdbTray.Read(series2).Count(e => e.Id == 222) == 1 &&
                    TmdbTray.Read(series2).Single(e => e.Id == 222).Name == "Žltý vymyslený seriál (2020)", "the series once, with its name");
        Assert.True(TmdbTray.Read(films2) is [{ Id: 111 }, { Id: 444, Name: null }], "the film moved to the films – " + films2);

        // the choice beside a title field: the series by the alphabet, then the films by the alphabet
        var entries = TmdbTray.Entries(TmdbTray.Add(series, new TmdbTrayEntry(MediaKind.Series, 555, "Hora vymyslená (2022)")),
            TmdbTray.Add(films, new TmdbTrayEntry(MediaKind.Movie, 666, "Anjel vymyslený (2019)")));
        Assert.Sequence(["Antický vymyslený seriál (2021)", "Antický vymyslený seriál (2021) · S01E03", "Hora vymyslená (2022)", "Žltý vymyslený seriál (2020)", "Anjel vymyslený (2019)", "Vymyslený film (2026)"],
            entries.Select(e => e.Display), "series first, then films, each by the Slovak alphabet");
        Assert.True(TmdbTray.KindOfNote(TmdbTray.SeriesNoteUid) == MediaKind.Series && TmdbTray.KindOfNote(TmdbTray.NoteUid) == MediaKind.Movie &&
                    TmdbTray.KindOfNote("ina-poznamka") is null && TmdbTray.NoteUidOf(MediaKind.Series) == TmdbTray.SeriesNoteUid, "the notes of the system");
    }

    [Test]
    public void OnlyTmdbPagesAreTaken()
    {
        var entry = TmdbTray.FromLink("universum://tmdb?u=" + Uri.EscapeDataString("https://www.themoviedb.org/tv/222-vymysleny-serial?language=sk") +
                                      "&t=" + Uri.EscapeDataString("Vymyslený seriál (TV Series 2014–2016) — The Movie Database (TMDB)"));
        Assert.True(entry is { Kind: MediaKind.Series, Id: 222, Name: "Vymyslený seriál (2014)" }, "a series of TMDB with its title – " + entry);
        Assert.True(TmdbTray.FromLink("universum://tmdb?u=" + Uri.EscapeDataString("https://www.themoviedb.org/movie/111")) is { Kind: MediaKind.Movie, Id: 111, Name: null },
            "a film without a title");
        foreach (var bad in new[]
                 {
                     "universum://tmdb?u=" + Uri.EscapeDataString("https://evil.example/movie/111"),
                     "universum://tmdb?u=" + Uri.EscapeDataString("https://www.themoviedb.org.evil.example/movie/111"),
                     "universum://tmdb?u=" + Uri.EscapeDataString("file:///C:/Windows/movie/111"),
                     "universum://tmdb?u=" + Uri.EscapeDataString("https://www.themoviedb.org/person/333"),
                     "universum://ine?u=" + Uri.EscapeDataString("https://www.themoviedb.org/movie/111"),
                     "https://www.themoviedb.org/movie/111",
                     "C:\\Filmy\\vymyslený.mkv",
                     "universum://tmdb?u=" + new string('a', 5000),
                 })
        {
            Assert.True(TmdbTray.FromLink(bad) is null, "refused: " + bad[..Math.Min(bad.Length, 80)]);
        }
    }

    [Test]
    public void TitlesOfTmdbTabs()
    {
        Assert.Equal(new TabTitle("Vymyslený film", 2026, MediaKind.Movie), TmdbTray.FromTabTitle("Vymyslený film (2026) — The Movie Database (TMDB)"), "a film");
        Assert.Equal(new TabTitle("Vymyslený seriál", 2014, MediaKind.Series), TmdbTray.FromTabTitle("Vymyslený seriál (TV Series 2014-2016) - The Movie Database (TMDB)"), "a series");
        Assert.Equal(new TabTitle("Vymyslený seriál", 2024, MediaKind.Series), TmdbTray.FromTabTitle("Vymyslený seriál (TV seriál 2024– ) — The Movie Database (TMDB)"), "a series, Czech words, still running");
        Assert.Equal(new TabTitle("Vymyslený film: Časť 2", 2025, MediaKind.Movie), TmdbTray.FromTabTitle("Vymyslený film: Časť 2 (2025) — Obsadenie — The Movie Database (TMDB)"), "a sub-page");
        Assert.True(TmdbTray.FromTabTitle("Vymyslený film (2026) – YouTube") is null && TmdbTray.FromTabTitle("Popular Movies — The Movie Database (TMDB)") is null && TmdbTray.FromTabTitle(null) is null,
            "no title of a TMDB film or series");
    }

    [Test]
    public async Task ReceiverTakesOnlyTmdbPagesWithTheKey()
    {
        var key = TmdbTrayListener.NewKey();
        var received = new List<TmdbTrayEntry>();
        var automatic = true;
        using var door = TmdbTrayListener.Start(0, key, entry =>
        {
            lock (received)
            {
                received.Add(entry);
            }

            return Task.CompletedTask;
        }, () => TmdbUserScript.Text(4711, key), () => automatic);

        async Task<string> Send(string request)
        {
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", door.Port);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes(request));
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync();
        }

        static string Post(string key, string body) =>
            $"POST /tmdb HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Universum-Key: {key}\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";

        var good = """{"u":"https://www.themoviedb.org/movie/111-vymysleny-film","t":"Vymyslený film (2026) — The Movie Database (TMDB)"}""";
        Assert.True((await Send(Post(key, good))).StartsWith("HTTP/1.1 204", StringComparison.Ordinal), "a TMDB film with the key");
        Assert.True((await Send(Post("0123456789abcdef0123456789abcdef", good))).StartsWith("HTTP/1.1 403", StringComparison.Ordinal), "another key: refused");
        Assert.True((await Send(Post(key, """{"u":"https://evil.example/movie/1"}"""))).StartsWith("HTTP/1.1 422", StringComparison.Ordinal), "no TMDB page");
        Assert.True((await Send(Post(key, "nie je to JSON"))).StartsWith("HTTP/1.1 400", StringComparison.Ordinal), "no JSON");
        Assert.True((await Send("GET /tmdb HTTP/1.1\r\n\r\n")).StartsWith("HTTP/1.1 404", StringComparison.Ordinal), "nothing else is answered");
        Assert.True((await Send("hello\r\n\r\n")).StartsWith("HTTP/1.1 400", StringComparison.Ordinal), "no HTTP");
        var script = await Send($"GET /universum.user.js?k={key} HTTP/1.1\r\n\r\n");
        Assert.True(script.StartsWith("HTTP/1.1 200", StringComparison.Ordinal) && script.Contains("// ==UserScript==", StringComparison.Ordinal) && script.Contains(key, StringComparison.Ordinal),
            "the script to the one who knows the key");
        Assert.True((await Send("GET /universum.user.js?k=zly HTTP/1.1\r\n\r\n")).StartsWith("HTTP/1.1 403", StringComparison.Ordinal), "not without it");
        lock (received)
        {
            Assert.True(received is [{ Kind: MediaKind.Movie, Id: 111, Name: "Vymyslený film (2026)" }], "one title received");
        }

        // the automatic gathering switched off: pages sent by themselves are not taken, the button's still are
        automatic = false;
        Assert.True((await Send(Post(key, """{"u":"https://www.themoviedb.org/movie/112","a":true}"""))).StartsWith("HTTP/1.1 202", StringComparison.Ordinal), "by itself: not taken");
        Assert.True((await Send(Post(key, """{"u":"https://www.themoviedb.org/movie/113"}"""))).StartsWith("HTTP/1.1 202", StringComparison.Ordinal), "the script 1.0 (by itself): not taken");
        Assert.True((await Send(Post(key, """{"u":"https://www.themoviedb.org/tv/114","a":false}"""))).StartsWith("HTTP/1.1 204", StringComparison.Ordinal), "the button: taken");
        automatic = true;
        Assert.True((await Send(Post(key, """{"u":"https://www.themoviedb.org/movie/115","a":true}"""))).StartsWith("HTTP/1.1 204", StringComparison.Ordinal), "switched on again: taken");
        lock (received)
        {
            Assert.Equal("111 114 115", string.Join(' ', received.Select(e => e.Id)), "what was taken");
        }

        Assert.Throws<ArgumentException>(() => TmdbTrayListener.Start(0, "kratky", _ => Task.CompletedTask, () => ""), "a short key is no key");
    }

    [Test]
    public void TheScriptRunsOnlyOnTmdbAndTalksOnlyToThisComputer()
    {
        var script = TmdbUserScript.Text(47219, "0123456789abcdef0123456789abcdef");
        var matches = script.Split('\n').Where(l => l.Contains("@match", StringComparison.Ordinal)).Select(l => l.Split("@match")[1].Trim()).ToList();
        Assert.Sequence(["https://www.themoviedb.org/movie/*", "https://www.themoviedb.org/tv/*", "https://www.csfd.cz/film/*", "https://www.csfd.sk/film/*"], matches,
            "only the film and series pages of TMDB and ČSFD");
        Assert.True(script.Contains("@connect      127.0.0.1", StringComparison.Ordinal) && !script.Contains("@connect      *", StringComparison.Ordinal) &&
                    script.Contains("'http://127.0.0.1:' + PORT", StringComparison.Ordinal), "only 127.0.0.1");
        Assert.True(script.Contains("sessionStorage.getItem(sent)", StringComparison.Ordinal) && script.Contains("AUTOMATIC && !known", StringComparison.Ordinal),
            "a film or series is sent by itself once per tab (its seasons and episodes are the same title)");
        Assert.True(script.Contains("a: !button", StringComparison.Ordinal), "it says whether it sent by itself (UNIVERSUM takes those only while gathering)");
        Assert.True(matches.Contains("https://www.csfd.cz/film/*") && script.Contains("'/poster'", StringComparison.Ordinal) && script.Contains("imdb.com/title/tt", StringComparison.Ordinal),
            "ČSFD's film pages and posters too (1.3)");
        // owner, 17. 12. 2026: the extension updates the script by itself – only from UNIVERSUM on this computer, with the key
        Assert.True(script.Contains("// @updateURL    http://127.0.0.1:47219/universum.user.js?k=0123456789abcdef0123456789abcdef", StringComparison.Ordinal) &&
                    script.Contains("// @downloadURL  http://127.0.0.1:47219/universum.user.js?k=0123456789abcdef0123456789abcdef", StringComparison.Ordinal) &&
                    TmdbUserScript.Version.StartsWith("2.", StringComparison.Ordinal) && string.CompareOrdinal(TmdbUserScript.Version, "1.4") > 0,
            "updated from this computer, a version above 1.4 – " + TmdbUserScript.Version);
        Assert.True(TmdbUserScript.Bookmarklet.StartsWith("javascript:location.href='universum://tmdb?u='", StringComparison.Ordinal), "the bookmark");
    }

    // 14. 11. 2026: the script is a file of its own – every name in it is put in, and the result is valid JavaScript (node
    // checks it where it is installed, as on the machines of the CI)
    [Test]
    public async Task TheScriptIsValidJavaScript()
    {
        var script = TmdbUserScript.Text(47219, "0123456789abcdef0123456789abcdef", automatic: false);
        Assert.True(!script.Contains("__UNIVERSUM_", StringComparison.Ordinal) && !script.Contains("__T_", StringComparison.Ordinal) &&
                    script.Contains("const AUTOMATIC = false;", StringComparison.Ordinal) && script.Contains("// @version      " + TmdbUserScript.Version, StringComparison.Ordinal),
            "every name of the source put in");
        var file = Path.Combine(Path.GetTempPath(), "universum-skript-" + Guid.NewGuid().ToString("N") + ".js");
        await File.WriteAllTextAsync(file, script);
        try
        {
            System.Diagnostics.Process? node;
            try
            {
                node = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("node", ["--check", file]) { RedirectStandardError = true, UseShellExecute = false });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                node = null;
            }

            if (node is null)
            {
                Assert.Skip("node is not installed");
                return;
            }

            using (node)
            {
                var errors = await node.StandardError.ReadToEndAsync();
                await node.WaitForExitAsync();
                Assert.True(node.ExitCode == 0, "node --check: " + errors);
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public void CsfdPagesAndPostersOnlyFromTheirServers()
    {
        var page = TmdbTray.FromCsfdPage("https://www.csfd.cz/film/12345-vymysleny-film/galerie/", "Vymyslený film (2026) | ČSFD.cz", "tt0000001");
        Assert.Equal(new CsfdPage(12345, "tt0000001", new TabTitle("Vymyslený film", 2026, MediaKind.Movie)), page, "a film of ČSFD with its IMDb ID");
        Assert.Equal(new TabTitle("Vymyslený seriál", 2024, MediaKind.Series), TmdbTray.FromCsfdTitle("Vymyslený seriál (TV seriál) (2024) | ČSFD.sk"), "a series");
        Assert.True(TmdbTray.FromCsfdPage("https://www.csfd.sk/film/77-vymysleny-serial/88-epizoda/", null, "nie je to imdb") is { CsfdId: 77, Imdb: null, Title: null },
            "an episode is its series; no IMDb ID from a bad one");
        foreach (var bad in new[] { "https://evil.example/film/1", "http://www.csfd.cz/film/1", "https://www.csfd.cz/tvurce/1-vymysleny", "https://www.csfd.cz.evil.example/film/1" })
        {
            Assert.True(TmdbTray.FromCsfdPage(bad, null, null) is null, "not ČSFD: " + bad);
        }

        var csfd = TmdbTray.FromPoster("https://www.csfd.cz/film/12345-vymysleny-film/prehled/", "//image.pmgstatic.com/cache/resized/w420/files/images/film/posters/111/222/111222333_ab12cd.jpg",
            "Vymyslený film (2026) | ČSFD.cz", "tt0000001");
        Assert.True(csfd is { Source: TrayPosterSource.Csfd, Csfd.CsfdId: 12345, Entry: null } &&
                    csfd.Images[0].AbsoluteUri == "https://image.pmgstatic.com/files/images/film/posters/111/222/111222333_ab12cd.jpg" &&
                    csfd.Images.Any(i => i.AbsoluteUri.Contains("/w420/", StringComparison.Ordinal)),
            "a ČSFD poster: the original first, the copy shown too – " + string.Join(", ", csfd?.Images ?? []));
        var tmdb = TmdbTray.FromPoster("https://www.themoviedb.org/movie/111-vymysleny-film/images/posters", "https://media.themoviedb.org/t/p/w220_and_h330_face/AbCdEf123456.jpg", null, null);
        Assert.True(tmdb is { Source: TrayPosterSource.Tmdb, Entry: { Kind: MediaKind.Movie, Id: 111 }, TmdbPath: "/AbCdEf123456.jpg" } &&
                    tmdb.Images.Single().AbsoluteUri == "https://image.tmdb.org/t/p/original/AbCdEf123456.jpg", "a TMDB poster: the original");
        foreach (var (where, picture) in new[]
                 {
                     ("https://www.csfd.cz/film/1-x/", "https://evil.example/files/images/film/posters/1/2/3.jpg"),
                     ("https://www.csfd.cz/film/1-x/", "https://image.pmgstatic.com/cache/resized/w100h132crop/files/images/creator/photos/1/2/3.jpg"),
                     ("https://www.csfd.cz/film/1-x/", "http://image.pmgstatic.com/files/images/film/posters/1/2/3.jpg"),
                     ("https://www.csfd.cz/film/1-x/", "https://image.pmgstatic.com/files/images/film/posters/1/2/3.jpg?x=1"),
                     ("https://www.csfd.cz/film/1-x/", "https://image.pmgstatic.com/files/images/film/posters/../../../x.jpg"),
                     ("https://www.themoviedb.org/movie/1", "https://image.pmgstatic.com/files/images/film/posters/1/2/3.jpg"),
                     ("https://www.themoviedb.org/movie/1", "https://image.tmdb.org.evil.example/t/p/w500/abcdef.jpg"),
                     ("https://evil.example/movie/1", "https://image.tmdb.org/t/p/w500/abcdef.jpg"),
                 })
        {
            Assert.True(TmdbTray.FromPoster(where, picture, null, null) is null, $"refused: {where} {picture}");
        }
    }

    [Test]
    public void PostersKeptPerTitleAndPutAsideWhenEmptied()
    {
        var root = Path.Combine(Path.GetTempPath(), "universum-zasobnik-plagaty-" + Guid.NewGuid().ToString("N"));
        try
        {
            var posters = new TrayPosters(Path.Combine(root, "zasobnik-plagaty"));
            byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
            byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9];
            byte[] webp = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, 7];
            var first = posters.Add(MediaKind.Movie, 111, jpeg, TrayPosterSource.Csfd, new DateTime(2026, 11, 8, 10, 0, 0, DateTimeKind.Utc));
            Assert.True(first is not null && posters.Add(MediaKind.Movie, 111, jpeg, TrayPosterSource.Csfd) == first, "the same picture kept once");
            posters.Add(MediaKind.Movie, 111, png, TrayPosterSource.Tmdb, new DateTime(2026, 11, 8, 11, 0, 0, DateTimeKind.Utc));
            posters.Add(MediaKind.Series, 111, webp, TrayPosterSource.Csfd);
            Assert.True(posters.Add(MediaKind.Movie, 111, "<html>"u8.ToArray(), TrayPosterSource.Csfd) is null, "no picture, nothing kept");
            var of = posters.Of(MediaKind.Movie, 111);
            Assert.True(of is [{ Source: TrayPosterSource.Tmdb }, { Source: TrayPosterSource.Csfd }] && of[0].Path.EndsWith(".png", StringComparison.Ordinal), "the newest first, per title");
            Assert.Equal(1, posters.Of(MediaKind.Series, 111).Count, "a series apart from a film of the same ID");
            Assert.True(posters.Clear(MediaKind.Movie) && posters.Of(MediaKind.Movie, 111).Count == 0, "emptied");
            Assert.Equal(1, posters.Of(MediaKind.Series, 111).Count, "emptying the films leaves the posters of series");
            posters.Add(MediaKind.Movie, 222, jpeg, TrayPosterSource.Csfd);
            Assert.True(posters.Clear(MediaKind.Series) && posters.Of(MediaKind.Series, 111).Count == 0, "the series emptied apart");
            posters.Restore(MediaKind.Movie);
            Assert.True(posters.Of(MediaKind.Movie, 111).Count == 2 && posters.Of(MediaKind.Movie, 222).Count == 1 && posters.Of(MediaKind.Series, 111).Count == 0,
                "the films back, and the one picked since stays; the series still aside");
            posters.Restore(MediaKind.Series);
            Assert.Equal(1, posters.Of(MediaKind.Series, 111).Count, "the series back");
            posters.Remove(posters.Of(MediaKind.Movie, 222)[0]);
            Assert.Equal(0, posters.Of(MediaKind.Movie, 222).Count, "one removed");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task ReceiverTakesCsfdPagesAndPosters()
    {
        var key = TmdbTrayListener.NewKey();
        var pages = new List<(CsfdPage Page, bool ByItself)>();
        var posters = new List<TrayPosterRequest>();
        var automatic = false;
        using var door = TmdbTrayListener.Start(0, key, (TmdbTrayEntry _, bool _) => Task.CompletedTask, () => "", () => automatic,
            (page, byItself) =>
            {
                lock (pages)
                {
                    pages.Add((page, byItself));
                }

                return Task.CompletedTask;
            },
            poster =>
            {
                lock (posters)
                {
                    posters.Add(poster);
                }

                return Task.CompletedTask;
            });

        async Task<string> Post(string path, string body)
        {
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", door.Port);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes($"POST {path} HTTP/1.1\r\nX-Universum-Key: {key}\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}"));
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return (await reader.ReadToEndAsync())[..12];
        }

        var film = """{"u":"https://www.csfd.cz/film/12345-vymysleny-film/","t":"Vymyslený film (2026) | ČSFD.cz","m":"tt0000001","a":true,"o":"Invented  Film","g":"Komedie / Drama","c":"Česko","p":"Vymyslený   dej."}""";
        Assert.Equal("HTTP/1.1 202", await Post("/csfd", film), "by itself while not gathering: answered");
        automatic = true;
        Assert.Equal("HTTP/1.1 202", await Post("/csfd", film), "by itself while gathering – not taken (owner, 17. 12. 2026)");
        Assert.Equal("HTTP/1.1 202", await Post("/csfd", film.Replace("\"a\":true", "\"a\":false", StringComparison.Ordinal)), "the click on Do UNIVERSUM");
        Assert.Equal("HTTP/1.1 422", await Post("/csfd", """{"u":"https://evil.example/film/1"}"""), "no ČSFD page");
        Assert.Equal("HTTP/1.1 202", await Post("/poster",
            """{"u":"https://www.csfd.cz/film/12345-vymysleny-film/","i":"//image.pmgstatic.com/cache/resized/w420/files/images/film/posters/1/2/12_ab.jpg","a":false}"""), "a poster");
        Assert.Equal("HTTP/1.1 422", await Post("/poster", """{"u":"https://www.csfd.cz/film/12345-vymysleny-film/","i":"https://evil.example/x.jpg"}"""), "not from ČSFD's picture server");
        for (var i = 0; i < 50 && (pages.Count < 1 || posters.Count < 1); i++)
        {
            await Task.Delay(20);
        }

        lock (pages)
        {
            Assert.True(pages is [{ Page.CsfdId: 12345, Page.Imdb: "tt0000001", ByItself: false }], "only the page clicked taken (owner, 17. 12. 2026: ČSFD never by itself)");
            Assert.True(pages[0].Page is { Original: "Invented Film", Genres: "Komedie / Drama", Countries: "Česko", Plot: "Vymyslený dej." }, "what the page says of its title (22. 11. 2026)");
        }

        lock (posters)
        {
            Assert.True(posters is [{ Source: TrayPosterSource.Csfd, Csfd.CsfdId: 12345 }], "one poster taken");
        }
    }
}

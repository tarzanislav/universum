using System.Globalization;
using Universum.Core.Media;
using Universum.Core.Text;

namespace Universum.Core.Rules;

/// <summary>What the amount of a subtitle track says of it.</summary>
public enum ForcedVerdict
{
    /// <summary>The amount does not tell (no statistics, or between forced and full): the flag or the name decides.</summary>
    Unknown,

    /// <summary>Clearly few subtitles: forced.</summary>
    Forced,

    /// <summary>Clearly full subtitles: never forced, whatever the flag or the name says.</summary>
    Full,
}

/// <summary>
/// Forced subtitles recognised by their amount (owner, 30. 10. 2026; 9. 12. 2026: „Forced majú pár kB, nemôžu mať 30 kB …
/// sú oproti full, SDH a CC titulkom absolútne a neporovnateľne menšie“ – a full track wrongly marked forced must not
/// happen). The track statistics of the file (number of subtitles, bytes) are compared with the fullest subtitle track
/// of the same kind in the same file – text with text, image (PGS, VobSub) with image: an image track counts two frames
/// for a subtitle (shown, cleared) and megabytes of pictures –, and with the length of the film. Only a clear verdict
/// counts: forced = at most 15 % of the subtitles and of the bytes of the full track; full = half of it or more, or
/// many subtitles a minute. A flag or a name "Forced" on clearly full subtitles is wrong and is not followed. A choice
/// of the user wins over all of it.
/// </summary>
public static class ForcedSubtitles
{
    /// <summary>A track with at most this share of the fullest track's subtitles (and bytes) is forced.</summary>
    public const double Share = 0.15;

    /// <summary>A track with this share of the fullest track's subtitles (or bytes) or more is full.</summary>
    public const double FullShare = 0.5;

    /// <summary>The fullest track must hold at least this many subtitles to compare with (a short film has few anyway).</summary>
    public const int FullMinimum = 100;

    /// <summary>Fewer subtitles a minute of the film than this: forced (a text track also small in bytes).</summary>
    public const double PerMinute = 1.5;

    /// <summary>This many subtitles a minute of the film or more: full (speech is subtitled every few seconds).</summary>
    public const double FullPerMinute = 4;

    /// <summary>Forced text subtitles hold at most this many bytes (a few kB; 30 kB is a full track).</summary>
    public const long MostForcedBytes = 15_000;

    /// <summary>
    /// Why the track is forced by its amount ("85 titulkov z 1 240 v najväčšej stope"), or null when it is not clearly
    /// forced (or when the file has no statistics of it).
    /// </summary>
    public static string? ByAmount(MediaFile file, MediaTrack track) => Judge(file, track) is (ForcedVerdict.Forced, { } why) ? why : null;

    /// <summary>Why the track is clearly full subtitles by its amount (a flag or name "Forced" on it is wrong), or null.</summary>
    public static string? FullByAmount(MediaFile file, MediaTrack track) => Judge(file, track) is (ForcedVerdict.Full, { } why) ? why : null;

    /// <summary>The verdict of the amount of a subtitle track and why.</summary>
    public static (ForcedVerdict Verdict, string? Why) Judge(MediaFile file, MediaTrack track)
    {
        if (track.Type != TrackType.Subtitles || track.StatisticsFrames is not { } frames || frames <= 0)
        {
            return (ForcedVerdict.Unknown, null);
        }

        var fullest = file.Tracks.Where(t => t.Type == TrackType.Subtitles && t.Id != track.Id && t.IsTextSubtitles == track.IsTextSubtitles && t.StatisticsFrames is > 0)
            .OrderByDescending(t => t.StatisticsFrames).FirstOrDefault();
        if (fullest is { StatisticsFrames: { } full } && full >= FullMinimum)
        {
            var share = (double)frames / full;
            double? bytesShare = track.StatisticsBytes is { } bytes && fullest.StatisticsBytes is { } fullBytes && fullBytes > 0 ? (double)bytes / fullBytes : null;
            var against = track.IsTextSubtitles
                ? CoreText.F("{0} titulkov oproti {1} v najväčšej textovej titulkovej stope", Count(frames), Count(full))
                : CoreText.F("{0} titulkov oproti {1} v najväčšej obrázkovej titulkovej stope", Count(frames), Count(full));
            if (share <= Share && bytesShare is null or <= Share)
            {
                return (ForcedVerdict.Forced, against);
            }

            if (share >= FullShare || bytesShare >= FullShare)
            {
                return (ForcedVerdict.Full, against);
            }
        }

        // the length of the film tells the rest: subtitles a minute (an image track shows and clears each subtitle)
        if (file.Duration is { TotalMinutes: >= 20 } duration)
        {
            var subtitles = track.IsTextSubtitles ? frames : (frames + 1) / 2;
            var perMinute = subtitles / duration.TotalMinutes;
            var why = CoreText.F("{0} titulkov na {1} minút filmu", Count(subtitles), (int)duration.TotalMinutes);
            if (perMinute < PerMinute && !(track.IsTextSubtitles && track.StatisticsBytes > MostForcedBytes))
            {
                return (ForcedVerdict.Forced, why);
            }

            if (perMinute >= FullPerMinute || (track.IsTextSubtitles && track.StatisticsBytes >= 2 * MostForcedBytes))
            {
                return (ForcedVerdict.Full, why);
            }
        }
        else if (track.IsTextSubtitles && track.StatisticsBytes >= 2 * MostForcedBytes)
        {
            // without the length: a text track of more than 30 kB is full subtitles
            return (ForcedVerdict.Full, CoreText.F("{0} kB textu", Count(track.StatisticsBytes.Value / 1000)));
        }

        return (ForcedVerdict.Unknown, null);
    }

    /// <summary>A subtitle track without a single subtitle (by the statistics of the file): it is removed.</summary>
    public static bool IsEmpty(MediaTrack track) =>
        track.Type == TrackType.Subtitles && track.StatisticsFrames == 0 && track.StatisticsBytes is null or 0;

    private static string Count(long value) => value.ToString("#,0", CultureInfo.GetCultureInfo("sk-SK"));
}

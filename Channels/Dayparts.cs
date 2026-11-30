using System.Globalization;
using Jellyfin.Plugin.QuasiTV.Configuration;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>A channel's time block, resolved against the library.</summary>
public sealed record BlockDef(
    ScheduleBlock Source,
    IReadOnlySet<DayOfWeek> Days,
    int StartMinute,
    int LengthMinutes,
    bool Lineup,
    IReadOnlyList<Unit> Units,
    IReadOnlyList<(int Minute, Unit Unit)> Slots);

/// <summary>One airing of a block: the block plus its real start and end.</summary>
public readonly record struct Occurrence(BlockDef Block, DateTime StartUtc, DateTime EndUtc, DateTime StartLocal);

/// <summary>Time-of-day programming: which block is on when, and when lineup slots air.</summary>
public static class Dayparts
{
    /// <summary>"20:30" → 1230 minutes after midnight; null if not a time.</summary>
    public static int? Minutes(string? hm)
    {
        if (string.IsNullOrWhiteSpace(hm))
        {
            return null;
        }

        var parts = hm.Trim().Split(':');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hh)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mm)
            || hh < 0 || hh > 23 || mm < 0 || mm > 59)
        {
            return null;
        }

        return (hh * 60) + mm;
    }

    /// <summary>Resolve a configured block (titles, genres, lineup) against the library; null if it can't run.</summary>
    public static BlockDef? Resolve(ScheduleBlock b, LibraryIndex idx)
    {
        var start = Minutes(b.Start);
        var end = Minutes(b.End);
        if (start is null || end is null || b.Days.Count == 0)
        {
            return null;
        }

        var length = ((end.Value - start.Value) + 1440) % 1440;
        if (length == 0)
        {
            length = 1440; // same start and end: all day
        }

        var days = b.Days.Where(d => d >= 0 && d <= 6).Select(d => (DayOfWeek)d).ToHashSet();
        var lineup = string.Equals(b.Mode, "lineup", StringComparison.OrdinalIgnoreCase);
        var slots = new List<(int, Unit)>();
        if (lineup)
        {
            foreach (var slot in b.Lineup)
            {
                var m = Minutes(slot.Time);
                var unit = ChannelRules.TitleUnit(slot.TitleId, idx);
                if (m is null || unit is null)
                {
                    continue;
                }

                // Minutes from the block's start (a 12:30 AM slot in a 10 PM block is 150, not -1290).
                var rel = ((m.Value - start.Value) + 1440) % 1440;
                if (rel < length)
                {
                    slots.Add((rel, unit));
                }
            }

            slots.Sort((a, c) => a.Item1.CompareTo(c.Item1));
        }

        return new BlockDef(b, days, start.Value, length, lineup, lineup ? Array.Empty<Unit>() : ChannelRules.BlockUnits(b, idx), slots);
    }

    /// <summary>The block on the air at <paramref name="utc"/> (the first one listed wins if they overlap).</summary>
    public static Occurrence? Active(IReadOnlyList<BlockDef> blocks, DateTime utc, TimeZoneInfo tz)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
        foreach (var b in blocks)
        {
            // Today's airing, or yesterday's if it runs past midnight.
            foreach (var day in new[] { local.Date, local.Date.AddDays(-1) })
            {
                if (!b.Days.Contains(day.DayOfWeek))
                {
                    continue;
                }

                var s = day.AddMinutes(b.StartMinute);
                var e = s.AddMinutes(b.LengthMinutes);
                if (local >= s && local < e)
                {
                    return new Occurrence(b, ToUtc(s, tz), ToUtc(e, tz), s);
                }
            }
        }

        return null;
    }

    /// <summary>The next time any block starts after <paramref name="utc"/>, within <paramref name="horizon"/>.</summary>
    public static DateTime? NextStart(IReadOnlyList<BlockDef> blocks, DateTime utc, TimeZoneInfo tz, TimeSpan horizon)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, tz);
        DateTime? best = null;
        for (var d = 0; d <= 2; d++)
        {
            var day = local.Date.AddDays(d);
            foreach (var b in blocks.Where(b => b.Days.Contains(day.DayOfWeek)))
            {
                var s = ToUtc(day.AddMinutes(b.StartMinute), tz);
                if (s > utc && s - utc <= horizon && (best is null || s < best))
                {
                    best = s;
                }
            }
        }

        return best;
    }

    /// <summary>When each lineup slot of this airing starts (real time), in order.</summary>
    public static List<(DateTime Utc, Unit Unit)> SlotTimes(Occurrence occ, TimeZoneInfo tz)
        => occ.Block.Slots.Select(s => (ToUtc(occ.StartLocal.AddMinutes(s.Minute), tz), s.Unit)).ToList();

    /// <summary>Key for one airing of a block (lineup progress is tracked per airing).</summary>
    public static string Key(Occurrence occ)
        => occ.Block.Source.Id + "@" + occ.StartLocal.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);

    /// <summary>Fingerprint of the blocks, so editing them re-plans the channel.</summary>
    public static string Signature(IReadOnlyList<BlockDef> blocks)
        => string.Join(";", blocks.Select(b =>
            $"{b.Source.Id}:{string.Join("", b.Days.OrderBy(d => d))}:{b.StartMinute}:{b.LengthMinutes}:{b.Lineup}:"
            + string.Join(",", b.Units.Select(u => u.Id.ToString("N")).OrderBy(x => x, StringComparer.Ordinal)) + ":"
            + string.Join(",", b.Slots.Select(s => $"{s.Minute}={s.Unit.Id:N}"))));

    private static DateTime ToUtc(DateTime local, TimeZoneInfo tz)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        try
        {
            return TimeZoneInfo.ConvertTimeToUtc(unspecified, tz);
        }
        catch (ArgumentException)
        {
            // Inside the spring-forward gap: use the first valid minute after it.
            return TimeZoneInfo.ConvertTimeToUtc(unspecified.AddHours(1), tz);
        }
    }
}

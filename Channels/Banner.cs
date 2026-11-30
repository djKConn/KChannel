using System.Globalization;
using System.Text;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// Cable-box style info bar burned into the first few seconds after tuning in: the channel (logo, or number + name
/// on its color), what's on now with times, a progress bar and minutes left, what's next, the clock, date and badges.
/// (TV apps can't show live-program progress themselves, so we draw it into the picture.)
/// </summary>
public static class Banner
{
    private static readonly object Gate = new();
    private static string? _fontDir;

    /// <summary>Returns the extra filter chain (starting with ",") or "" if the banner is off / fonts unavailable.
    /// Writes the text into temp files in <paramref name="workDir"/> (avoids ffmpeg escaping problems).</summary>
    public static string Filter(QuasiChannel channel, Slot slot, DateTime nowUtc, string workDir, string? logo = null, int frameHeight = 720, double layoutWidth = 1280)
    {
        var cfg = Plugin.Instance!.Configuration;
        if (!cfg.ShowBanner)
        {
            return string.Empty;
        }

        var fonts = FontDir();
        if (fonts is null)
        {
            return string.Empty;
        }

        var inv = CultureInfo.InvariantCulture;
        var us = CultureInfo.GetCultureInfo("en-US");
        var tz = ResolveTimeZone(cfg.TimeZoneId);
        string Local(DateTime utc, string format) => TimeZoneInfo.ConvertTimeFromUtc(utc, tz).ToString(format, us);
        string G(double v) => v.ToString("0.0", inv);

        var total = (slot.EndUtc - slot.StartUtc).TotalSeconds;
        var done = Math.Clamp((nowUtc - slot.StartUtc).TotalSeconds / Math.Max(1, total), 0, 1);
        var left = Math.Max(1, (int)Math.Ceiling((slot.EndUtc - nowUtc).TotalMinutes));
        var accent = Bumper.ChannelAccent(channel);
        var secs = Math.Clamp(cfg.BannerSeconds, 1, 30).ToString(inv);

        // What's on, and what's next.
        var item = slot.Item;
        string title, epLine;
        if (item is Episode ep)
        {
            title = ep.SeriesName ?? ep.Series?.Name ?? item.Name ?? string.Empty;
            var num = ep.IndexNumber is int e ? $"S{ep.ParentIndexNumber ?? 1} · E{e}  " : string.Empty;
            epLine = num + (ep.Name ?? string.Empty);
        }
        else
        {
            title = item.Name ?? string.Empty;
            epLine = string.Join(" · ", new[] { item.ProductionYear?.ToString(inv) ?? string.Empty, Bumper.RuntimeText(item) }.Where(x => x.Length > 0));
        }

        string nextLine = string.Empty, nextSub = string.Empty;
        try
        {
            var next = ChannelScheduler.Slots(channel, slot.EndUtc, slot.EndUtc.AddHours(6)).FirstOrDefault(x => x.StartUtc >= slot.EndUtc.AddSeconds(-1));
            if (next is not null)
            {
                var (nt, ns) = Bumper.DescribeItem(next.Item);
                nextLine = $"{Local(next.ItemStartUtc, "h:mm tt")}  {nt}";
                nextSub = ns;
            }
        }
        catch (Exception)
        {
            // no next program
        }

        var rating = item.OfficialRating ?? (item as Episode)?.Series?.OfficialRating ?? string.Empty;
        var hd = item.Height >= 720 ? "HD" : string.Empty;

        Directory.CreateDirectory(workDir);
        var fileNo = 0;
        string Txt(string text)
        {
            var f = Path.Combine(workDir, $"i{fileNo++}.txt");
            File.WriteAllText(f, text, new UTF8Encoding(false));
            return f;
        }

        // Laid out on a 720-line grid; positions are expressions of the frame size so it fits any program.
        var on = $":enable='lt(t\\,{secs})'";
        var alpha = $":alpha='min(1\\,min(t/0.4\\,({secs}-t)/0.4))'";
        var sb = new StringBuilder();
        void Dt(string font, string text, double size, string x, double y, string color)
        {
            if (text.Length == 0)
            {
                return;
            }

            sb.Append(CultureInfo.InvariantCulture, $",drawtext=fontfile={Path.Combine(fonts, Typeset.Files[font])}:textfile={Txt(text)}:expansion=none:fontcolor={color}:fontsize=h*{G(size)}/720:x={x}:y=h*{G(y)}/720{alpha}{on}");
        }

        string L(double v) => $"h*{G(v)}/720";
        const double Top = 720 - 44 - 148, X0 = 256;
        var midW = Math.Max(300, layoutWidth - X0 - 300);
        // Its own setting, separate from the corner logo's.
        var useImage = logo is not null && !string.Equals(cfg.BannerChannelDisplay, "NumberName", StringComparison.OrdinalIgnoreCase);

        // panel + channel block on the left
        sb.Append(CultureInfo.InvariantCulture, $",drawbox=x=ih*56/720:y=ih*{G(Top)}/720:w=iw-ih*112/720:h=ih*148/720:color=0x0E121A@0.88:t=fill{on}");
        if (useImage)
        {
            sb.Append(CultureInfo.InvariantCulture, $",drawbox=x=ih*56/720:y=ih*{G(Top)}/720:w=ih*170/720:h=ih*148/720:color=0x05070B@0.6:t=fill{on}");
        }
        else
        {
            sb.Append(CultureInfo.InvariantCulture, $",drawbox=x=ih*56/720:y=ih*{G(Top)}/720:w=ih*170/720:h=ih*148/720:color={accent}:t=fill{on}");
            Dt(Typeset.CondHeavy, Typeset.Fit(Typeset.CondHeavy, channel.Number.ToString(inv), 64, 150), 64, "h*141/720-text_w/2", Top + 20, "0x0B0F19");
            Dt(Typeset.CondBold, Typeset.Fit(Typeset.CondBold, channel.Name, 24, 150), 24, "h*141/720-text_w/2", Top + 98, "0x0B0F19");
        }

        // row 1: NOW  Title  S2 · E7  Name
        Dt(Typeset.CondBold, "NOW", 18, L(X0), Top + 30, accent);
        var t = Typeset.Fit(Typeset.CondBold, title, 36, midW * 0.62);
        Dt(Typeset.CondBold, t, 36, L(X0 + 50), Top + 18, "white");
        var ex = X0 + 50 + Typeset.Width(Typeset.CondBold, t, 36) + 14;
        Dt(Typeset.Sans, Typeset.Fit(Typeset.Sans, epLine, 18, Math.Max(40, X0 + midW - ex)), 18, L(ex), Top + 32, "white@0.75");

        // row 2: start [======      ] end   18 min left
        const double Ry = Top + 70;
        Dt(Typeset.Sans, Local(slot.StartUtc, "h:mm tt"), 16, L(X0), Ry, "white@0.7");
        sb.Append(CultureInfo.InvariantCulture, $",drawbox=x=ih*{G(X0 + 80)}/720:y=ih*{G(Ry + 5)}/720:w=max(ih*20/720\\,iw-ih*{G(X0 + 580)}/720):h=ih*8/720:color=white@0.15:t=fill{on}");
        sb.Append(CultureInfo.InvariantCulture, $",drawbox=x=ih*{G(X0 + 80)}/720:y=ih*{G(Ry + 5)}/720:w=max(ih*4/720\\,(iw-ih*{G(X0 + 580)}/720)*{done.ToString("0.0000", inv)}):h=ih*8/720:color={accent}:t=fill{on}");
        Dt(Typeset.Sans, Local(slot.EndUtc, "h:mm tt"), 16, "w-h*486/720", Ry, "white@0.7");
        Dt(Typeset.SansBold, $"{left} min left", 16, "w-h*300/720-text_w", Ry, "white");

        // row 3: NEXT
        sb.Append(CultureInfo.InvariantCulture, $",drawbox=x=ih*{G(X0)}/720:y=ih*{G(Top + 104)}/720:w=iw-ih*{G(X0 + 300)}/720:h=max(1\\,ih/720):color=white@0.1:t=fill{on}");
        if (nextLine.Length > 0)
        {
            Dt(Typeset.CondBold, "NEXT", 16, L(X0), Top + 116, "white@0.6");
            var nl = Typeset.Fit(Typeset.SansBold, nextLine, 17, midW * 0.6);
            Dt(Typeset.SansBold, nl, 17, L(X0 + 50), Top + 115, "white");
            Dt(Typeset.Sans, nextSub, 16, L(X0 + 50 + Typeset.Width(Typeset.SansBold, nl, 17) + 12), Top + 116, "white@0.6");
        }

        // right column: clock, date, rating / HD badges
        sb.Append(CultureInfo.InvariantCulture, $",drawbox=x=iw-ih*276/720:y=ih*{G(Top + 16)}/720:w=max(1\\,ih/720):h=ih*116/720:color=white@0.1:t=fill{on}");
        Dt(Typeset.CondBold, Local(nowUtc, "h:mm tt"), 40, "w-h*80/720-text_w", Top + 20, "white");
        Dt(Typeset.Sans, Local(nowUtc, "ddd, MMM d"), 15, "w-h*80/720-text_w", Top + 68, "white@0.65");
        double bx = 80;
        var pad = Math.Max(2, (int)Math.Round(4 * frameHeight / 720.0));
        foreach (var badge in new[] { hd, rating }.Where(b => b.Length > 0))
        {
            sb.Append(CultureInfo.InvariantCulture, $",drawtext=fontfile={Path.Combine(fonts, Typeset.Files[Typeset.SansBold])}:textfile={Txt(badge)}:expansion=none:fontcolor=white:fontsize=h*12/720:x=w-h*{G(bx + 4)}/720-text_w:y=h*{G(Top + 100)}/720:box=1:boxcolor=white@0.16:boxborderw={pad}{alpha}{on}");
            bx += Typeset.Width(Typeset.SansBold, badge, 12) + 16;
        }

        // the channel's own logo in the left block
        if (useImage)
        {
            var local = Path.Combine(workDir, "banner-logo" + Path.GetExtension(logo!).ToLowerInvariant());
            File.Copy(logo!, local, true);
            var lw = Math.Max(16, (int)Math.Round(150 * frameHeight / 720.0 / 2) * 2);
            var lh = Math.Max(16, (int)Math.Round(110 * frameHeight / 720.0 / 2) * 2);
            sb.Append(CultureInfo.InvariantCulture, $"[ibbase];movie={local},scale={lw}:{lh}:force_original_aspect_ratio=decrease:flags=lanczos,format=rgba[iblogo];");
            sb.Append(CultureInfo.InvariantCulture, $"[ibbase][iblogo]overlay=x=main_h*141/720-overlay_w/2:y=main_h*{G(Top + 74)}/720-overlay_h/2:enable='lt(t\\,{secs})'");
        }

        return sb.ToString();
    }

    internal static TimeZoneInfo ResolveTimeZone(string? id)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
        }
        catch (Exception)
        {
            // fall through
        }

        return TimeZoneInfo.Local;
    }

    /// <summary>Extract the bundled DejaVu fonts next to the plugin settings (once).</summary>
    internal static string? FontDir()
    {
        lock (Gate)
        {
            if (_fontDir is not null)
            {
                return _fontDir;
            }

            try
            {
                var dir = Path.Combine(ChannelScheduler.BaseDir(), "fonts");
                Directory.CreateDirectory(dir);
                var asm = typeof(Plugin).Assembly;
                foreach (var name in Typeset.Files.Values)
                {
                    var target = Path.Combine(dir, name);
                    if (File.Exists(target))
                    {
                        continue;
                    }

                    var res = asm.GetManifestResourceNames().FirstOrDefault(r => r.EndsWith("." + name, StringComparison.OrdinalIgnoreCase));
                    if (res is null)
                    {
                        return null;
                    }

                    using var src = asm.GetManifestResourceStream(res)!;
                    using var dst = File.Create(target);
                    src.CopyTo(dst);
                }

                _fontDir = dir;
                return dir;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}

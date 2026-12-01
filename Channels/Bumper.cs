using System.Globalization;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// "Coming Up Next" bumper, rendered live by ffmpeg in the channel stream (no pre-rendering):
/// the coming show's backdrop (sharp center, blurred + darkened edges, slow zoom), its logo art (or title),
/// episode chip + name, synopsis, start time, a "Later on" strip with the next three programs,
/// a channel chip, a countdown bar, and a soft stinger mixed low. Laid out on a 1280x720 grid, scaled to the stream.
/// Channel number/name are read at render time, so renaming a channel never breaks bumpers.
/// </summary>
public static class Bumper
{
    private static readonly object Gate = new();
    private static readonly string[] SoundExt = { ".mp3", ".wav", ".m4a", ".aac", ".ogg", ".flac" };

    /// <summary>Folder for your own stingers (random pick per bumper); empty = bundled stinger.</summary>
    public static string SoundsDir => Path.Combine(ChannelScheduler.BaseDir(), "bumper-sounds");

    /// <summary>ffmpeg input + filter arguments (everything before the encoder options). Output labels: [bv] video, [ba] audio.</summary>
    public static List<string>? Build(QuasiChannel channel, Slot slot, TimeSpan offset, int height, string workDir, out TimeSpan length, string? channelLogo = null, TimeSpan endCut = default, bool prepare = false)
    {
        length = slot.Bumper - offset - endCut;
        var fonts = Banner.FontDir();
        if (fonts is null || length <= TimeSpan.Zero)
        {
            return null;
        }

        var inv = CultureInfo.InvariantCulture;
        var cfg = Plugin.Instance!.Configuration;
        var h = height;
        var w = (int)Math.Round(h * 16 / 9.0 / 2) * 2;
        var s = h / 720.0; // layout is designed on a 1280x720 grid and scaled
        // Bumper = [channel ID] + Coming Up Next (or Feature Presentation for movies), one ffmpeg run.
        var total = slot.Bumper.TotalSeconds;
        var totalS = total.ToString("0.000", inv);
        var identSecs = cfg.ShowChannelId ? Math.Clamp(cfg.ChannelIdSeconds, 2, 6) : 0;
        if (total - identSecs < 3)
        {
            identSecs = 0; // planned before the channel ID was turned on: no room for it
        }

        var d = total - identSecs; // length of the Coming Up Next / Feature part
        var ds = d.ToString("0.000", inv);
        var fps = "30000/1001";
        var frames = (int)Math.Ceiling(d * 30000 / 1001.0);

        // The background is composed ONCE at screen size. With a prepared background (rendered during the
        // previous program by Prepare, with a smooth sub-pixel zoom) the bumper just plays that file;
        // otherwise it holds the composed frame still (no zoompan: it shakes and stalls the start).
        var cw = w;
        var ch = h;
        var assets = Assets(cw, ch);
        if (assets is null)
        {
            return null;
        }

        var look = ChannelRules.Override(cfg, channel.Def.Key);
        var accent = AccentHex(string.IsNullOrWhiteSpace(look?.AccentColor) ? cfg.AccentColor : look!.AccentColor);
        var tagline = (look?.Tagline ?? string.Empty).Trim();
        var tz = Banner.ResolveTimeZone(cfg.TimeZoneId);
        var us = CultureInfo.GetCultureInfo("en-US");
        string Clock(DateTime utc, string format) => TimeZoneInfo.ConvertTimeFromUtc(utc, tz).ToString(format, us);

        Directory.CreateDirectory(workDir);
        var fileNo = 0;
        // Everything that decides how the bumper looks, for naming its pre-rendered file.
        var keyParts = new List<string> { "v3", $"{w}x{h}", totalS };
        string Txt(string text)
        {
            keyParts.Add("t:" + text);
            var f = Path.Combine(workDir, $"b{fileNo++}.txt");
            File.WriteAllText(f, text, new UTF8Encoding(false));
            return f;
        }

        string Font(string key) => Path.Combine(fonts, Typeset.Files[key]);
        string Px(double v) => (v * s).ToString("0.0", inv);
        string Num(double v) => v.ToString("0.00", inv);
        string Fade(double from, double dur = 0.5) => $"min(max((t-{Num(from)})/{Num(dur)}\\,0)\\,1)";
        string Slide(double from) => $"20*{s.ToString("0.000", inv)}*max(0\\,1-(t-{Num(from)})/0.5)";

        var draws = new List<string>();
        void Text(string font, string text, double size, double x, double y, string color, double start, bool slide = false)
        {
            if (text.Length == 0)
            {
                return;
            }

            var xs = slide ? $"{Px(x)}-{Slide(start)}" : Px(x);
            draws.Add($"drawtext=fontfile={Font(font)}:textfile={Txt(text)}:expansion=none:fontcolor={color}:fontsize={Px(size)}:x={xs}:y={Px(y)}:alpha='{Fade(start)}'");
        }

        // drawtext with a raw x expression and an optional small rise as it fades in.
        string Dt(string font, string text, double size, string x, double y, string color, double start, bool rise)
        {
            var ys = rise ? $"{Px(y)}+{Num(12 * s)}*max(0\\,1-(t-{Num(start)})/0.5)" : Px(y);
            return $"drawtext=fontfile={Font(font)}:textfile={Txt(text)}:expansion=none:fontcolor={color}:fontsize={Px(size)}:x={x}:y={ys}:alpha='min(max((t-{Num(start)})/0.45\\,0)\\,1)'";
        }

        // 0 → 1 over `dur` seconds after `delay`, easing out (for slides and wipes).
        string Ease(double dur, double delay = 0) => $"(1-pow(1-min(max((t-{Num(delay)})/{Num(dur)}\\,0)\\,1)\\,3))";

        // ---- what's coming
        var item = slot.Item;
        var ep = item as Episode;
        var owner = ep?.Series is not null ? (BaseItem)ep.Series : item;
        var title = ep is not null ? ep.SeriesName ?? ep.Series?.Name ?? item.Name ?? string.Empty : item.Name ?? string.Empty;
        string chip, line;
        if (ep is not null)
        {
            chip = ep.IndexNumber is int e ? $"S{ep.ParentIndexNumber ?? 1} · E{e}" : string.Empty;
            line = ep.Name ?? string.Empty;
        }
        else
        {
            chip = item.OfficialRating ?? string.Empty;
            line = string.Join("  ·  ", new[] { item.ProductionYear?.ToString(inv) ?? string.Empty, Runtime(item) }.Where(x => x.Length > 0));
        }

        var synopsis = Clean(item.Overview) is { Length: > 0 } ov ? ov : Clean(owner.Overview);

        List<Slot> later;
        try
        {
            later = ChannelScheduler.Slots(channel, slot.EndUtc, slot.EndUtc.AddHours(6))
                .Where(x => x.StartUtc >= slot.EndUtc.AddSeconds(-1))
                .Take(3)
                .ToList();
        }
        catch (Exception)
        {
            later = new List<Slot>();
        }

        // ---- inputs: 0 art, 1 mask, 2 scrim, 3 audio, then logo / thumbnails
        var args = new List<string>();
        var image = Backdrop(item);
        keyParts.Add($"bg:{image}|{Stamp(image)}");
        if (image is not null)
        {
            args.AddRange(new[] { "-i", image });
        }
        else
        {
            // No art: Jellyfin-colored gradient (navy → purple → blue).
            args.AddRange(new[] { "-f", "lavfi", "-i", $"gradients=s={cw}x{ch}:c0=0x000B25:c1=0x000B25:c2=0x7A4A9E:c3=0x0088C0:x0=0:y0={ch}:x1={cw}:y1=0:nb_colors=4:speed=0.00001:rate=1:duration=1" });
        }

        args.AddRange(new[] { "-i", assets.Value.Mask });
        args.AddRange(new[] { "-i", assets.Value.Scrim });
        var (sound, custom) = PickSound(assets.Value.Stinger);
        if (sound is not null)
        {
            args.AddRange(new[] { "-i", sound });
        }
        else
        {
            args.AddRange(new[] { "-f", "lavfi", "-t", totalS, "-i", "anullsrc=r=48000:cl=stereo" });
        }

        var nextInput = 4;
        var g = new StringBuilder();   // everything but the background
        var gbg = new StringBuilder(); // the background (differs between pre-rendering and live)

        // A still image, scaled once, repeated so it can fade in cheaply. Returns its label.
        string Still(string path, string label, double bw, double bh, bool cover, double fadeAt)
        {
            var iw = (int)Math.Round(bw * s / 2) * 2;
            var ih = (int)Math.Round(bh * s / 2) * 2;

            keyParts.Add($"img:{path}|{Stamp(path)}|{iw}x{ih}|{cover}");
            args.AddRange(new[] { "-i", path });
            var scale = cover
                ? $"scale={iw}:{ih}:force_original_aspect_ratio=increase:flags=lanczos,crop={iw}:{ih}"
                : $"scale={iw}:{ih}:force_original_aspect_ratio=decrease:flags=lanczos";
            g.Append(CultureInfo.InvariantCulture, $"[{nextInput++}:v]trim=end_frame=1,{scale},setsar=1,format=rgba,loop=loop={frames}:size=1,settb=AVTB,setpts=N/({fps})/TB,fade=t=in:st={Num(fadeAt)}:d=0.5:alpha=1[{label}];");
            return label;
        }

        // ---- background: pre-rendering gets the smooth sub-pixel push-in; drawn live, it holds still (cheap)
        gbg.Append(BackgroundChain(w, h, "0:v", "1:v", "2:v"));
        gbg.Append(CultureInfo.InvariantCulture, $",loop=loop={frames - 1}:size=1,settb=AVTB,setpts=N/({fps})/TB,fps={fps}");
        if (prepare)
        {
            var k = $"0.025*in/{frames.ToString(inv)}";
            gbg.Append(CultureInfo.InvariantCulture, $",perspective=x0='W*{k}':y0='H*{k}':x1='W-W*{k}':y1='H*{k}':x2='W*{k}':y2='H-H*{k}':x3='W-W*{k}':y3='H-H*{k}':interpolation=cubic:eval=frame");
        }

        gbg.Append(",format=yuv420p[bg];");

        var feature = ep is null; // movies (and anything that is not an episode) get the Feature Presentation card
        if (!feature)
        {
            // ---- Coming Up Next (shows)
            var overlays = new List<(string Label, string X, string Y)>();
            const double Left = 84;
            var y = 84.0;

            // ---- "COMING UP NEXT"
            draws.Add($"drawbox=x={Px(Left)}:y={Px(y + 11)}:w={Px(36)}:h={Px(4)}:color={accent}:t=fill:enable='gte(t\\,0.2)'");
            Text(Typeset.CondBold, "COMING UP NEXT", 24, Left + 48, y, accent, 0.2, true);
            y += 44;

            // ---- show logo art, or the title in big type
            var logo = Image(owner, ImageType.Logo) ?? Image(item, ImageType.Logo);
            if (logo is not null)
            {
                overlays.Add((Still(logo, "logo", 600, 170, false, 0.45), Px(Left), $"{Px(y)}+{Px(170)}-overlay_h"));
                y += 170;
            }
            else
            {
                var upper = title.ToUpperInvariant();
                var size = 96.0;
                while (size > 64 && Typeset.Width(Typeset.CondHeavy, upper, size) > 640)
                {
                    size -= 4;
                }

                foreach (var l in Typeset.Wrap(Typeset.CondHeavy, upper, size, 640, 2))
                {
                    Text(Typeset.CondHeavy, l, size, Left, y, "white", 0.45, true);
                    y += size * 0.92;
                }
            }

            y += 18;

            // ---- episode / movie line
            if (chip.Length > 0)
            {
                const double cs = 26;
                var pad = Math.Max(2, (int)Math.Round(8 * s));
                draws.Add($"drawtext=fontfile={Font(Typeset.CondSemi)}:textfile={Txt(chip)}:expansion=none:fontcolor=white:fontsize={Px(cs)}:x={Px(Left + 8)}:y={Px(y + 4)}:box=1:boxcolor=white@0.16:boxborderw={pad}:alpha='{Fade(0.7)}'");
                var x2 = Left + 8 + Typeset.Width(Typeset.CondSemi, chip, cs) + 30;
                Text(Typeset.SansBold, Typeset.Fit(Typeset.SansBold, line, 22, 640 - (x2 - Left)), 22, x2, y + 6, "white", 0.7);
                y += 44;
            }
            else if (line.Length > 0)
            {
                Text(Typeset.SansBold, Typeset.Fit(Typeset.SansBold, line, 22, 640), 22, Left, y, "white", 0.7);
                y += 36;
            }

            // ---- synopsis: two lines at most, only while it clears the lineup strip
            const double StripTop = 557;
            var stripTop = later.Count > 0 ? StripTop : 720 - 60;
            if (synopsis.Length > 0)
            {
                y += 6;
                foreach (var l in Typeset.Wrap(Typeset.Sans, synopsis, 18, 560, 2))
                {
                    if (y + 27 + 48 > stripTop)
                    {
                        break;
                    }

                    Text(Typeset.Sans, l, 18, Left, y, "white@0.8", 0.9);
                    y += 27;
                }
            }

            y += 12;
            if (y + 36 <= stripTop)
            {
                var at = Clock(slot.ItemStartUtc, "h:mm tt");
                Text(Typeset.CondBold, "Starts ", 30, Left, y, "white", 1.0);
                Text(Typeset.CondBold, at, 30, Left + Typeset.Width(Typeset.CondBold, "Starts ", 30), y, accent, 1.0);
            }

            // ---- channel, top right: what the corner-logo setting asks for (image, number box, text)
            var num = channel.Number.ToString(inv);
            var (chImage, chBox, chText) = ChannelBug.Content(channel, channelLogo is not null);
            if (chImage && channelLogo is not null)
            {
                overlays.Add((Still(channelLogo, "chlogo", 220, 64, false, 0), $"main_w-overlay_w-{Px(44)}", Px(30)));
            }
            else
            {
                var label = Typeset.Fit(Typeset.CondBold, chText, 30, 360);
                var boxW = chBox.Length > 0 ? Typeset.Width(Typeset.CondHeavy, chBox, 30) + 20 : 0;
                var labelW = label.Length > 0 ? Typeset.Width(Typeset.CondBold, label, 30) : 0;
                var bx = 1280 - 44 - (boxW + labelW + (boxW > 0 && labelW > 0 ? 10 : 0));
                if (boxW > 0)
                {
                    draws.Add($"drawbox=x={Px(bx)}:y={Px(34)}:w={Px(boxW)}:h={Px(38)}:color={accent}:t=fill");
                    Text(Typeset.CondHeavy, chBox, 30, bx + 10, 38, "0x0B0F19", 0);
                }

                Text(Typeset.CondBold, label, 30, bx + (boxW > 0 ? boxW + 10 : 0), 38, "white", 0);
            }

            // ---- "LATER ON 104": the next three programs
            if (later.Count > 0)
            {
                Text(Typeset.CondBold, $"LATER ON {num}", 20, Left, StripTop, "white@0.7", 1.2);
                var cy = StripTop + 36;
                var cardW = (1280 - (2 * Left) - 32) / 3;
                for (var i = 0; i < later.Count; i++)
                {
                    var next = later[i];
                    var cx = Left + (i * (cardW + 16));
                    draws.Add($"drawbox=x={Px(cx)}:y={Px(cy)}:w={Px(cardW)}:h={Px(83)}:color=white@0.08:t=fill:enable='gte(t\\,1.2)'");
                    var tx = cx + 14;
                    var thumb = Thumbnail(next.Item);
                    if (thumb is not null)
                    {
                        overlays.Add((Still(thumb, $"th{i}", 112, 63, true, 1.2), Px(cx + 10), Px(cy + 10)));
                        tx = cx + 136;
                    }

                    var avail = cx + cardW - 12 - tx;
                    var (nextTitle, nextSub) = Describe(next.Item, inv);
                    Text(Typeset.CondBold, Clock(next.ItemStartUtc, "h:mm"), 22, tx, cy + 7, accent, 1.3);
                    Text(Typeset.SansBold, Typeset.Fit(Typeset.SansBold, nextTitle, 16, avail), 16, tx, cy + 35, "white", 1.3);
                    Text(Typeset.Sans, Typeset.Fit(Typeset.Sans, nextSub, 13, avail), 13, tx, cy + 58, "white@0.65", 1.3);
                }
            }

            // ---- compose: images, text, countdown bar, fades
            var cur = "bg";
            foreach (var (label, ox, oy) in overlays)
            {
                g.Append(CultureInfo.InvariantCulture, $"[{cur}][{label}]overlay=x={ox}:y={oy}:format=auto[o{label}];");
                cur = "o" + label;
            }

            var barH = Math.Max(2, (int)Math.Round(5 * s));
            g.Append(CultureInfo.InvariantCulture, $"color=c={accent}:s={w}x{barH}:r={fps}:d={ds}[tm];");
            g.Append(CultureInfo.InvariantCulture, $"[{cur}]{string.Join(",", draws)},drawbox=x=0:y=ih-{barH}:w=iw:h={barH}:color=white@0.12:t=fill[txt];");
            var fadeOutAt = Math.Max(0.5, d - 0.6).ToString("0.00", inv);
            g.Append(CultureInfo.InvariantCulture, $"[txt][tm]overlay=x='-W+W*t/{ds}':y=H-{barH}:eval=frame:shortest=1");
            g.Append(CultureInfo.InvariantCulture, $",fade=t=in:st=0:d=0.5,fade=t=out:st={fadeOutAt}:d=0.6");
            g.Append(",format=yuv420p,setsar=1[up];");
        }
        else
        {
            // ---- Feature Presentation (movies): letterbox bars, poster, title, details, synopsis, start time
            var fd = new List<string>();
            var cur = "bg";
            const double PosterX = 120, PosterY = 150, PosterW = 280, PosterH = 420;
            double tx = 120;
            var poster = Image(item, ImageType.Primary);
            if (poster is not null)
            {
                var pl = Still(poster, "poster", PosterW, PosterH, true, 0.35);
                g.Append(CultureInfo.InvariantCulture, $"[{cur}][{pl}]overlay=x={Px(PosterX)}:y={Px(PosterY)}+{Num(12 * s)}*max(0\\,1-(t-0.35)/0.5):eval=frame:format=auto[fp];");
                cur = "fp";
                tx = PosterX + PosterW + 56;
            }

            var tw = 1280 - tx - 100;
            var upper = title.ToUpperInvariant();
            var tsize = 112.0;
            while (tsize > 64 && Typeset.Width(Typeset.CondHeavy, upper, tsize) > tw)
            {
                tsize -= 6;
            }

            var tlines = Typeset.Wrap(Typeset.CondHeavy, upper, tsize, tw, 2);
            var rating = item.OfficialRating ?? string.Empty;
            var genres = string.Join(" · ", (item.Genres ?? Array.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Take(2));
            var meta = new[] { item.ProductionYear?.ToString(inv) ?? string.Empty, rating, Runtime(item), genres }.Where(x => x.Length > 0).ToList();
            var syn = synopsis.Length > 0 ? Typeset.Wrap(Typeset.Sans, synopsis, 19, Math.Min(600, tw), 3) : new List<string>();
            var blockH = 40 + ((tlines.Count * tsize * 0.9) + 16) + 46 + (syn.Count > 0 ? (syn.Count * 28) + 14 : 0) + 36;
            var y = 360 - (blockH / 2);

            fd.Add(Dt(Typeset.CondBold, Spaced("FEATURE PRESENTATION"), 24, Px(tx), y, accent, 0.4, false));
            y += 40;
            for (var i = 0; i < tlines.Count; i++)
            {
                fd.Add(Dt(Typeset.CondHeavy, tlines[i], tsize, Px(tx), y + (i * tsize * 0.9), "white", 0.6, true));
            }

            y += (tlines.Count * tsize * 0.9) + 16;
            var mx = tx;
            for (var i = 0; i < meta.Count; i++)
            {
                if (i > 0)
                {
                    fd.Add(Dt(Typeset.Sans, "|", 20, Px(mx + 10), y + 2, "white@0.35", 0.8, false));
                    mx += 32;
                }

                if (rating.Length > 0 && meta[i] == rating)
                {
                    var pad = Math.Max(2, (int)Math.Round(5 * s));
                    fd.Add($"drawtext=fontfile={Font(Typeset.SansBold)}:textfile={Txt(rating)}:expansion=none:fontcolor=white:fontsize={Px(17)}:x={Px(mx + 6)}:y={Px(y + 4)}:box=1:boxcolor=white@0.18:boxborderw={pad}:alpha='{Fade(0.8, 0.45)}'");
                    mx += Typeset.Width(Typeset.SansBold, rating, 17) + 12;
                }
                else
                {
                    var part = Typeset.Fit(Typeset.Sans, meta[i], 20, Math.Max(60, tx + tw - mx));
                    fd.Add(Dt(Typeset.Sans, part, 20, Px(mx), y + 2, "white@0.88", 0.8, false));
                    mx += Typeset.Width(Typeset.Sans, part, 20);
                }
            }

            y += 46;
            for (var i = 0; i < syn.Count; i++)
            {
                fd.Add(Dt(Typeset.Sans, syn[i], 19, Px(tx), y + (i * 28), "white@0.75", 1.0, false));
            }

            if (syn.Count > 0)
            {
                y += (syn.Count * 28) + 14;
            }

            var at = Clock(slot.ItemStartUtc, "h:mm tt");
            fd.Add(Dt(Typeset.CondBold, "Starts ", 28, Px(tx), y, "white", 1.15, false));
            var sx = tx + Typeset.Width(Typeset.CondBold, "Starts ", 28);
            fd.Add(Dt(Typeset.CondBold, at, 28, Px(sx), y, accent, 1.15, false));
            sx += Typeset.Width(Typeset.CondBold, at, 28) + 18;
            fd.Add($"drawbox=x={Px(sx)}:y={Px(y + 4)}:w={Math.Max(1, (int)Math.Round(s))}:h={Px(26)}:color=white@0.3:t=fill:enable='gte(t\\,1.15)'");
            var onLine = Typeset.Fit(Typeset.CondSemi, $"on {channel.Number.ToString(inv)}  {channel.Name.ToUpperInvariant()}", 24, Math.Max(80, 1280 - 60 - (sx + 18)));
            fd.Add(Dt(Typeset.CondSemi, onLine, 24, Px(sx + 18), y + 3, "white@0.72", 1.15, false));

            g.Append(CultureInfo.InvariantCulture, $"[{cur}]{string.Join(",", fd)}[f2];");

            // Letterbox bars slide in from the edges; the countdown bar runs along the bottom one.
            var lb = (int)Math.Round(72 * s);
            g.Append(CultureInfo.InvariantCulture, $"color=c=black:s={w}x{lb}:r={fps}:d={ds}[lbt];color=c=black:s={w}x{lb}:r={fps}:d={ds}[lbb];");
            g.Append(CultureInfo.InvariantCulture, $"[f2][lbt]overlay=x=0:y='-overlay_h+overlay_h*{Ease(0.6)}':eval=frame[f3];");
            g.Append(CultureInfo.InvariantCulture, $"[f3][lbb]overlay=x=0:y='main_h-overlay_h*{Ease(0.6)}':eval=frame[f4];");
            var fbar = Math.Max(2, (int)Math.Round(4 * s));
            g.Append(CultureInfo.InvariantCulture, $"color=c={accent}:s={w}x{fbar}:r={fps}:d={ds}[ftm];");
            var fOut = Math.Max(0.5, d - 0.6).ToString("0.00", inv);
            g.Append(CultureInfo.InvariantCulture, $"[f4][ftm]overlay=x='-W+W*t/{ds}':y=H-{fbar}:eval=frame:shortest=1,fade=t=in:st=0:d=0.4,fade=t=out:st={fOut}:d=0.6,format=yuv420p,setsar=1[up];");
        }

        // ---- channel ID: "You're watching 104 | LOL!" (or the channel's logo) before the card
        if (identSecs > 0)
        {
            var idS = identSecs.ToString("0.000", inv);
            var id = new List<string>();
            g.Append(CultureInfo.InvariantCulture, $"color=c=0x07090F:s={w}x{h}:r={fps}:d={idS},format=yuv420p[id0];");
            // Its own setting, separate from the corner logo's.
            var idImage = channelLogo is not null && !string.Equals(cfg.ChannelIdDisplay, "NumberName", StringComparison.OrdinalIgnoreCase);
            if (idImage && channelLogo is not null)
            {
                var ll = Still(channelLogo, "idlogo", 640, 250, false, 0.15);
                g.Append(CultureInfo.InvariantCulture, $"color=c={accent}:s={w}x{Math.Max(2, (int)Math.Round(8 * s))}:r={fps}:d={idS}[idline];");
                g.Append(CultureInfo.InvariantCulture, $"[id0][{ll}]overlay=x=(main_w-overlay_w)/2:y={Px(340)}-overlay_h/2:format=auto[id1];");
                g.Append(CultureInfo.InvariantCulture, $"[id1][idline]overlay=x='-overlay_w+overlay_w*{Ease(0.6, 0.1)}':y={Px(520)}:eval=frame:format=auto[id2];");
                if (tagline.Length > 0)
                {
                    id.Add(Dt(Typeset.Sans, Typeset.Fit(Typeset.Sans, tagline, 26, 1000), 26, "(w-text_w)/2", 556, "white@0.8", 0.6, true));
                }
            }
            else
            {
                var bandH = (int)Math.Round(220 * s);
                g.Append(CultureInfo.InvariantCulture, $"color=c={accent}:s={w}x{bandH}:r={fps}:d={idS}[idband];");
                g.Append(CultureInfo.InvariantCulture, $"color=c={accent}@0.45:s={w}x{Math.Max(2, (int)Math.Round(10 * s))}:r={fps}:d={idS},format=rgba[idthin];");
                g.Append(CultureInfo.InvariantCulture, $"[id0][idband]overlay=x='-overlay_w+overlay_w*{Ease(0.5)}':y={Px(250)}:eval=frame[id1];");
                g.Append(CultureInfo.InvariantCulture, $"[id1][idthin]overlay=x='-overlay_w+overlay_w*{Ease(0.5, 0.1)}':y={Px(478)}:eval=frame:format=auto[id2];");

                var idNum = channel.Number.ToString(inv);
                var idName = channel.Name;
                var size = 200.0;
                while (size > 90 && Typeset.Width(Typeset.CondHeavy, idNum, size) + Typeset.Width(Typeset.CondHeavy, idName, size) + (78 * size / 200) > 1120)
                {
                    size -= 10;
                }

                idName = Typeset.Fit(Typeset.CondHeavy, idName, size, 1120 - Typeset.Width(Typeset.CondHeavy, idNum, size) - (78 * size / 200));
                var nw = Typeset.Width(Typeset.CondHeavy, idNum, size);
                var mw = Typeset.Width(Typeset.CondHeavy, idName, size);
                var gap = 36 * size / 200;
                var x0 = (1280 - (nw + gap + 6 + gap + mw)) / 2;
                var ty = 250 + ((220 - (size * 0.74)) / 2) + (size * 0.02);
                id.Add(Dt(Typeset.CondHeavy, idNum, size, Px(x0), ty, "0x07090F", 0.3, false));
                id.Add($"drawbox=x={Px(x0 + nw + gap)}:y={Px(285)}:w={Px(6)}:h={Px(150)}:color=0x07090F:t=fill:enable='gte(t\\,0.3)'");
                id.Add(Dt(Typeset.CondHeavy, idName, size, Px(x0 + nw + (2 * gap) + 6), ty, "0x07090F", 0.3, false));
                id.Add(Dt(Typeset.CondSemi, Spaced("YOU'RE WATCHING"), 30, "(w-text_w)/2", 182, "white@0.85", 0.45, true));
                if (tagline.Length > 0)
                {
                    id.Add(Dt(Typeset.Sans, Typeset.Fit(Typeset.Sans, tagline, 24, 1000), 24, "(w-text_w)/2", 520, "white@0.78", 0.7, true));
                }
            }

            var idChain = id.Count > 0 ? string.Join(",", id) + "," : string.Empty;
            g.Append(CultureInfo.InvariantCulture, $"[id2]{idChain}fade=t=in:st=0:d=0.25,fade=t=out:st={Num(identSecs - 0.3)}:d=0.3,format=yuv420p,setsar=1[idv];");
            g.Append("[idv][up]concat=n=2:v=1:a=0,");
        }
        else
        {
            g.Append("[up]");
        }

        // The finished bumper's file: named from everything that decides its look (not where it starts or ends).
        keyParts.Add(g.ToString().Replace(workDir, string.Empty, StringComparison.Ordinal));
        var full = Path.Combine(PrepDir, $"bumper_{Key(string.Join("\u0001", keyParts))}.mkv");

        // endCut > 0: end early (absorbs a small delay carried over from the program before; see the controller).
        var trimEnd = endCut > TimeSpan.Zero ? $":end={(total - endCut.TotalSeconds).ToString("0.000", inv)}" : string.Empty;
        var startS = offset.TotalSeconds.ToString("0.000", inv);

        // ---- audio: stinger mixed low, starts 0.3 s in, fades with the picture
        string Audio(int input)
        {
            var level = custom ? "loudnorm=I=-16:TP=-2," : string.Empty;
            var vol = Math.Clamp(cfg.BumperVolumeDb, -40, 6).ToString(inv);
            var aFadeAt = Math.Max(0.3, total - 0.8).ToString("0.00", inv);
            return $"[{input}:a]{level}volume={vol}dB,aresample=48000,aformat=channel_layouts=stereo,adelay=300|300,afade=t=out:st={aFadeAt}:d=0.8,apad,atrim=0:{totalS},"
                + $"atrim=start={startS}{trimEnd},asetpts=PTS-STARTPTS,arealtime[ba]";
        }

        if (prepare)
        {
            // Render the whole picture to a file (video only; the stinger is mixed when it airs).
            if (File.Exists(full))
            {
                return null; // already done
            }

            g.Append("format=yuv420p[bv]");
            args.AddRange(new[] { "-filter_complex", gbg.ToString() + g, "-map", "[bv]", "-c:v", "libx264", "-preset", "veryfast", "-crf", "17", "-pix_fmt", "yuv420p", "-an", full + ".tmp.mkv" });
            return args;
        }

        if (File.Exists(full))
        {
            // Pre-rendered while the program before it played: just play it (almost no work, so no stall).
            try
            {
                File.SetLastWriteTimeUtc(full, DateTime.UtcNow);
            }
            catch (Exception)
            {
                // only affects cleanup
            }

            var ready = new List<string> { "-i", full };
            if (sound is not null)
            {
                ready.AddRange(new[] { "-i", sound });
            }
            else
            {
                ready.AddRange(new[] { "-f", "lavfi", "-t", totalS, "-i", "anullsrc=r=48000:cl=stereo" });
            }

            var graph = $"[0:v]trim=start={startS}{trimEnd},setpts=PTS-STARTPTS,realtime,format=yuv420p[bv];" + Audio(1);
            ready.AddRange(new[] { "-filter_complex", graph });
            return ready;
        }

        // Not prepared (e.g. tuned in just before it): draw it live.
        g.Append(CultureInfo.InvariantCulture, $"trim=start={startS}{trimEnd},setpts=PTS-STARTPTS,realtime,format=yuv420p[bv];");
        g.Append(Audio(3));
        args.AddRange(new[] { "-filter_complex", gbg.ToString() + g });
        return args;
    }

    /// <summary>Where prepared bumper files live (shared by every stream; old files are cleared by Prepare).</summary>
    public static string PrepDir => Path.Combine(Path.GetTempPath(), "cablepackage-prep");

    private static readonly HashSet<string> Preparing = new();

    /// <summary>
    /// The composed background frame (sharp middle, blurred and darkened edges, vignette, scrim) from the art at
    /// <paramref name="art"/> with the mask and scrim inputs. Ends without a label so a caller can continue the chain.
    /// </summary>
    private static string BackgroundChain(int w, int h, string art, string mask, string scrim)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"[{art}]trim=end_frame=1,scale={w}:{h}:force_original_aspect_ratio=increase:flags=lanczos,crop={w}:{h},setsar=1,format=yuv420p,split[za][zb];");
        sb.Append(CultureInfo.InvariantCulture, $"[za]scale={w / 2 / 2 * 2}:{h / 2 / 2 * 2},gblur=sigma=6,eq=brightness=-0.06:saturation=0.85,scale={w}:{h}[zbl];");
        sb.Append(CultureInfo.InvariantCulture, $"[{mask}]format=gray[zm];[zb]format=yuva420p[zs0];[zs0][zm]alphamerge[zs];");
        sb.Append("[zbl][zs]overlay=format=auto,vignette=angle=PI/4.5[zbg];");
        sb.Append(CultureInfo.InvariantCulture, $"color=c=black:s={w}x{h}:d=1,format=yuva420p[zk];[{scrim}]format=gray[zsm];[zk][zsm]alphamerge[zscr];");
        sb.Append("[zbg][zscr]overlay=format=auto:shortest=1");
        return sb.ToString();
    }

    /// <summary>
    /// Render <paramref name="slot"/>'s whole bumper (channel ID + card, smooth zoom) to a video file ahead of time;
    /// call during the program before it. Runs at low priority; if it isn't ready when the bumper airs, it's drawn live.
    /// </summary>
    public static void Prepare(QuasiChannel channel, Slot slot, int height, string ffmpeg, string? channelLogo, ILogger? log = null)
    {
        var dry = Path.Combine(PrepDir, "dry-" + Guid.NewGuid().ToString("N"));
        string? final = null;
        try
        {
            Directory.CreateDirectory(PrepDir);
            Cleanup();
            var args = Build(channel, slot, TimeSpan.Zero, height, dry, out _, channelLogo, default, prepare: true);
            if (args is null)
            {
                return; // already rendered, or nothing to render
            }

            var tmp = args[^1];
            final = tmp[..^".tmp.mkv".Length];
            lock (Preparing)
            {
                if (!Preparing.Add(final))
                {
                    final = null;
                    return; // another stream is already rendering it
                }
            }

            var full = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-threads", "2" };
            full.AddRange(args);
            var started = DateTime.UtcNow;
            log?.LogInformation("QuasiTV: {Channel} pre-rendering the bumper for {Title} (airs {At:HH:mm} UTC)", channel.Name, slot.Item.Name, slot.StartUtc);
            var (ok, err) = RunTool(ffmpeg, full, TimeSpan.FromMinutes(10));
            if (ok && File.Exists(tmp))
            {
                File.Move(tmp, final, true);
                log?.LogInformation("QuasiTV: {Channel} bumper for {Title} ready ({Seconds:0} s to render)", channel.Name, slot.Item.Name, (DateTime.UtcNow - started).TotalSeconds);
            }
            else
            {
                TryDelete(tmp);
                log?.LogWarning("QuasiTV: {Channel} couldn't pre-render the bumper for {Title}; it will be drawn live. ffmpeg: {Error}", channel.Name, slot.Item.Name, string.IsNullOrWhiteSpace(err) ? "(timed out or no output)" : err);
            }
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "QuasiTV: {Channel} bumper pre-render failed; it will be drawn live", channel.Name);
        }
        finally
        {
            if (final is not null)
            {
                lock (Preparing)
                {
                    Preparing.Remove(final);
                }
            }

            try
            {
                Directory.Delete(dry, true);
            }
            catch (Exception)
            {
                // ignore
            }
        }
    }

    private static (bool Ok, string Error) RunTool(string ffmpeg, IEnumerable<string> args, TimeSpan timeout)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(ffmpeg)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = System.Diagnostics.Process.Start(psi);
        if (p is null)
        {
            return (false, "ffmpeg didn't start");
        }

        try
        {
            p.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
        }
        catch (Exception)
        {
            // not allowed here: run at normal priority
        }

        var stderr = p.StandardError.ReadToEndAsync();
        _ = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try
            {
                p.Kill(true);
            }
            catch (Exception)
            {
                // already gone
            }

            return (false, "timed out");
        }

        var text = stderr.Wait(2000) ? stderr.Result.Trim() : string.Empty;
        return (p.ExitCode == 0, text.Length > 600 ? text[^600..] : text);
    }

    /// <summary>Remove prepared files nobody has used for a few hours.</summary>
    private static void Cleanup()
    {
        try
        {
            foreach (var f in Directory.GetFiles(PrepDir).Where(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromHours(6)))
            {
                TryDelete(f);
            }
        }
        catch (Exception)
        {
            // ignore
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // ignore
        }
    }

    private static string Key(string text)
        => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    private static string Stamp(string? path)
    {
        try
        {
            return path is not null && File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture) : "0";
        }
        catch (Exception)
        {
            return "0";
        }
    }

    /// <summary>Letter-spaced caps for labels ("F E A T U R E"); drawtext has no tracking option.</summary>
    private static string Spaced(string text) => string.Join(" ", text.ToCharArray());

    /// <summary>"#RRGGBB" from settings as ffmpeg's 0xRRGGBB (falls back to the default gold).</summary>
    internal static string AccentHex(string? value)
    {
        var v = (value ?? string.Empty).Trim().TrimStart('#');
        return v.Length == 6 && v.All(Uri.IsHexDigit) ? "0x" + v.ToUpperInvariant() : "0xFFC83D";
    }

    /// <summary>The channel's accent color (its own, else the global one) as ffmpeg 0xRRGGBB.</summary>
    internal static string ChannelAccent(QuasiChannel channel)
    {
        var cfg = Plugin.Instance!.Configuration;
        var look = ChannelRules.Override(cfg, channel.Def.Key);
        return AccentHex(string.IsNullOrWhiteSpace(look?.AccentColor) ? cfg.AccentColor : look!.AccentColor);
    }

    internal static string RuntimeText(BaseItem item) => Runtime(item);

    internal static (string Title, string Sub) DescribeItem(BaseItem item) => Describe(item, CultureInfo.InvariantCulture);

    private static string Clean(string? text)
        => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Runtime(BaseItem item)
    {
        if (item.RunTimeTicks is not long t || t <= 0)
        {
            return string.Empty;
        }

        var m = (int)Math.Round(TimeSpan.FromTicks(t).TotalMinutes);
        return m >= 60 ? $"{m / 60} h {m % 60} m" : $"{m} m";
    }

    private static (string Title, string Sub) Describe(BaseItem item, CultureInfo inv)
    {
        if (item is Episode e)
        {
            var show = e.SeriesName ?? e.Series?.Name ?? e.Name ?? string.Empty;
            var sub = e.IndexNumber is int n ? $"S{e.ParentIndexNumber ?? 1} · E{n}" : e.Name ?? string.Empty;
            return (show, sub);
        }

        var parts = new[] { "Movie", item.ProductionYear?.ToString(inv) ?? string.Empty, item.OfficialRating ?? string.Empty };
        return (item.Name ?? string.Empty, string.Join(" · ", parts.Where(x => x.Length > 0)));
    }

    /// <summary>Wide art for a lineup card: the show's (or movie's) thumb, else its backdrop, else its poster.</summary>
    private static string? Thumbnail(BaseItem item)
    {
        var owner = item is Episode ep && ep.Series is not null ? (BaseItem)ep.Series : item;
        return Image(owner, ImageType.Thumb) ?? Image(owner, ImageType.Backdrop) ?? Image(item, ImageType.Primary) ?? Image(owner, ImageType.Primary);
    }

    private static string? Image(BaseItem item, ImageType type)
    {
        try
        {
            if (item.HasImage(type, 0))
            {
                var p = item.GetImagePath(type, 0);
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                {
                    return p;
                }
            }
        }
        catch (Exception)
        {
            // no usable image
        }

        return null;
    }

    private static string? Backdrop(BaseItem item)
    {
        var owner = item is Episode ep && ep.Series is not null ? (BaseItem)ep.Series : item;
        foreach (var candidate in new[] { owner, item })
        {
            foreach (var type in new[] { ImageType.Backdrop, ImageType.Thumb })
            {
                try
                {
                    if (candidate.HasImage(type, 0))
                    {
                        var p = candidate.GetImagePath(type, 0);
                        if (!string.IsNullOrEmpty(p) && File.Exists(p))
                        {
                            return p;
                        }
                    }
                }
                catch (Exception)
                {
                    // try the next one
                }
            }
        }

        return null;
    }

    private static (string? Path, bool Custom) PickSound(string? bundled)
    {
        try
        {
            if (Directory.Exists(SoundsDir))
            {
                var files = Directory.GetFiles(SoundsDir).Where(f => SoundExt.Contains(Path.GetExtension(f).ToLowerInvariant())).ToArray();
                if (files.Length > 0)
                {
                    return (files[Random.Shared.Next(files.Length)], true);
                }
            }
        }
        catch (Exception)
        {
            // fall back to the bundled stinger
        }

        return (bundled, false);
    }

    /// <summary>Bundled stinger + vignette mask + left scrim (written once per size, next to the plugin settings).</summary>
    private static (string Mask, string Scrim, string? Stinger)? Assets(int w, int h)
    {
        lock (Gate)
        {
            try
            {
                var dir = Path.Combine(ChannelScheduler.BaseDir(), "bumper");
                Directory.CreateDirectory(dir);

                var stinger = Path.Combine(dir, "stinger.mp3");
                if (!File.Exists(stinger))
                {
                    var asm = typeof(Plugin).Assembly;
                    var res = asm.GetManifestResourceNames().FirstOrDefault(r => r.EndsWith(".stinger.mp3", StringComparison.OrdinalIgnoreCase));
                    if (res is not null)
                    {
                        using var src = asm.GetManifestResourceStream(res)!;
                        using var dst = File.Create(stinger);
                        src.CopyTo(dst);
                    }
                }

                // Sharp in the middle (a bit right of center, where the art's subject usually is), blurred towards the edges.
                var mask = Path.Combine(dir, $"mask-{w}x{h}.pgm");
                if (!File.Exists(mask))
                {
                    WritePgm(mask, w, h, (x, y) =>
                    {
                        var dx = (x - w * 0.62) / (w * 0.42);
                        var dy = (y - h * 0.48) / (h * 0.55);
                        var r = Math.Sqrt(dx * dx + dy * dy);
                        return Math.Clamp(1 - (r - 0.45) / 0.55, 0, 1);
                    });
                }

                // Darkens the left side (text) and the bottom (lineup strip) so both read on bright art.
                var scrim = Path.Combine(dir, $"scrim2-{w}x{h}.pgm");
                if (!File.Exists(scrim))
                {
                    WritePgm(scrim, w, h, (x, y) =>
                    {
                        var u = x / (double)w;
                        var left = u < 0.38 ? 0.96 - (u * 0.26) : u < 0.70 ? 0.86 - ((u - 0.38) / 0.32 * 0.66) : Math.Max(0, 0.20 - ((u - 0.70) / 0.30 * 0.20));
                        var v = (y - (h * 0.62)) / (h * 0.38);
                        var floor = v <= 0 ? 0 : Math.Min(1, v) * 0.95;
                        return Math.Clamp(1 - ((1 - left) * (1 - floor)), 0, 1);
                    });
                }

                return (mask, scrim, File.Exists(stinger) ? stinger : null);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    private static void WritePgm(string path, int w, int h, Func<int, int, double> value)
    {
        var header = Encoding.ASCII.GetBytes($"P5\n{w} {h}\n255\n");
        var data = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                data[(y * w) + x] = (byte)Math.Round(value(x, y) * 255);
            }
        }

        var tmp = path + ".tmp";
        using (var f = File.Create(tmp))
        {
            f.Write(header);
            f.Write(data);
        }

        File.Move(tmp, path, true);
    }
}

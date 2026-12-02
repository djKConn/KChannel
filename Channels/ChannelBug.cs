using System.Globalization;
using System.Text;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// The channel logo ("bug") in the top-right corner while programs play. Uses the image set on the
/// channel in Jellyfin's Live TV when there is one; otherwise draws the number and name: [104] LOL!
/// Burned into the program stream and sized from the picture height so it fits any resolution.
/// </summary>
public static class ChannelBug
{
    private static readonly Dictionary<string, (DateTime At, string? Path)> LogoCache = new();

    /// <summary>
    /// Filter chain to append to the program's -vf, or "" when off. <paramref name="logo"/> is the channel's
    /// image from <see cref="JellyfinLogo"/> (null = draw the text version); <paramref name="frameHeight"/> is the
    /// program's output height, used to size the image.
    /// </summary>
    public static string Filter(QuasiChannel channel, string workDir, string? logo, int frameHeight)
    {
        var cfg = Plugin.Instance!.Configuration;
        if (!cfg.ShowChannelBug)
        {
            return string.Empty;
        }

        var (useImage, box, text) = Content(channel, logo is not null);
        var right = !cfg.ChannelBugCorner.EndsWith("Left", StringComparison.OrdinalIgnoreCase);
        var bottom = cfg.ChannelBugCorner.StartsWith("Bottom", StringComparison.OrdinalIgnoreCase);
        var inv = CultureInfo.InvariantCulture;
        string G(double v) => v.ToString("0.0", inv);

        if (useImage && logo is not null)
        {
            // Copy next to the stream's temp files so the path needs no escaping inside the filter graph.
            Directory.CreateDirectory(workDir);
            var local = Path.Combine(workDir, "bug-logo" + Path.GetExtension(logo).ToLowerInvariant());
            File.Copy(logo, local, true);
            var imgW = Math.Max(32, (int)Math.Round(frameHeight * 200 / 720.0 / 2) * 2);
            var imgH = Math.Max(16, (int)Math.Round(frameHeight * 56 / 720.0 / 2) * 2);
            var ox = right ? "main_w-overlay_w-main_h*36/720" : "main_h*36/720";
            var oy = bottom ? "main_h-overlay_h-main_h*28/720" : "main_h*28/720";
            return $"[cfbase];movie={local},scale={imgW}:{imgH}:force_original_aspect_ratio=decrease:flags=lanczos,format=rgba,colorchannelmixer=aa=0.75[cflogo];"
                + $"[cfbase][cflogo]overlay=x={ox}:y={oy}";
        }

        var fonts = Banner.FontDir();
        if (fonts is null || (box.Length == 0 && text.Length == 0))
        {
            return string.Empty;
        }

        Directory.CreateDirectory(workDir);

        // Layout on a 720-line grid: [number box] 8 px [text], 40 px in from the side, 28 px from the top/bottom.
        const double Size = 24, Margin = 40, Gap = 8, BoxH = 30, Edge = 28;
        var boxW = box.Length > 0 ? Typeset.Width(Typeset.CondHeavy, box, Size) + 12 : 0;
        var textW = text.Length > 0 ? Typeset.Width(Typeset.CondBold, text, Size) : 0;
        var total = boxW + textW + (boxW > 0 && textW > 0 ? Gap : 0);

        // x of a point `at` px from the left of the group, as an expression in the frame size.
        string X(double at, string wv, string hv) => right
            ? $"{wv}-{hv}*{G(Margin + total - at)}/720"
            : $"{hv}*{G(Margin + at)}/720";
        string Y(double fromTop, string hv) => bottom
            ? $"{hv}-{hv}*{G(Edge + BoxH - fromTop)}/720"
            : $"{hv}*{G(Edge + fromTop)}/720";

        const string Alpha = "0.6";
        var sb = new StringBuilder();
        if (box.Length > 0)
        {
            var fNum = Path.Combine(workDir, "bug-num.txt");
            File.WriteAllText(fNum, box, new UTF8Encoding(false));
            var heavy = Path.Combine(fonts, Typeset.Files[Typeset.CondHeavy]);
            sb.Append(CultureInfo.InvariantCulture, $",drawbox=x={X(0, "iw", "ih")}:y={Y(0, "ih")}:w=ih*{G(boxW)}/720:h=ih*{G(BoxH)}/720:color=white@{Alpha}:t=fill");
            sb.Append(CultureInfo.InvariantCulture, $",drawtext=fontfile={heavy}:textfile={fNum}:expansion=none:fontcolor=0x0B0F19:fontsize=h*{G(Size)}/720:x={X(6, "w", "h")}:y={Y(2, "h")}:alpha={Alpha}");
        }

        if (text.Length > 0)
        {
            var fText = Path.Combine(workDir, "bug-name.txt");
            File.WriteAllText(fText, text, new UTF8Encoding(false));
            var bold = Path.Combine(fonts, Typeset.Files[Typeset.CondBold]);
            var at = boxW > 0 ? boxW + Gap : 0;
            sb.Append(CultureInfo.InvariantCulture, $",drawtext=fontfile={bold}:textfile={fText}:expansion=none:fontcolor=white:fontsize=h*{G(Size)}/720:x={X(at, "w", "h")}:y={Y(2, "h")}:alpha={Alpha}:shadowcolor=black@0.5:shadowx=1:shadowy=1");
        }

        return sb.ToString();
    }

    /// <summary>
    /// What to show for a channel per the settings: the image (when one exists and Logo is chosen), and/or
    /// a number box and a text label. Shared by the corner logo and the bumper.
    /// </summary>
    public static (bool Image, string Box, string Text) Content(QuasiChannel channel, bool hasImage)
    {
        var cfg = Plugin.Instance!.Configuration;
        var num = channel.Number.ToString(CultureInfo.InvariantCulture);
        var name = Typeset.Fit(Typeset.CondBold, channel.Name, 24, 260);
        switch ((cfg.ChannelBugContent ?? "Logo").Trim())
        {
            case "Number":
                return (false, num, string.Empty);
            case "Name":
                return (false, string.Empty, name);
            case "NumberName":
                return (false, num, name);
            case "Custom":
                var custom = Typeset.Fit(Typeset.CondBold, (cfg.ChannelBugText ?? string.Empty).Trim(), 24, 260);
                return custom.Length > 0 ? (false, string.Empty, custom) : (false, num, name);
            default:
                return hasImage ? (true, string.Empty, string.Empty) : (false, num, name);
        }
    }

    /// <summary>
    /// The image set on this channel in Jellyfin's Live TV (its Primary image, else its Logo), or null.
    /// Matches by number and name, then name, then number. Cached for two minutes.
    /// </summary>
    public static string? JellyfinLogo(ILibraryManager library, QuasiChannel channel)
    {
        lock (LogoCache)
        {
            if (LogoCache.TryGetValue(channel.Id, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(2))
            {
                return hit.Path;
            }
        }

        string? path = null;
        try
        {
            var num = channel.Number.ToString(CultureInfo.InvariantCulture);
            var all = library.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.TvChannel },
                    Recursive = true
                })
                .OfType<LiveTvChannel>()
                .ToList();
            bool SameName(BaseItem c) => string.Equals(c.Name?.Trim(), channel.Name.Trim(), StringComparison.OrdinalIgnoreCase);
            var candidates = all.Where(c => c.Number == num && SameName(c))
                .Concat(all.Where(SameName))
                .Concat(all.Where(c => c.Number == num));
            foreach (var c in candidates)
            {
                path = Image(c, ImageType.Primary) ?? Image(c, ImageType.Logo);
                if (path is not null)
                {
                    break;
                }
            }
        }
        catch (Exception)
        {
            path = null;
        }

        lock (LogoCache)
        {
            LogoCache[channel.Id] = (DateTime.UtcNow, path);
        }

        return path;
    }

    private static string? Image(BaseItem item, ImageType type)
    {
        try
        {
            if (item.HasImage(type, 0))
            {
                var p = item.GetImagePath(type, 0);
                if (!string.IsNullOrEmpty(p) && File.Exists(p) && Bumper.Readable(p))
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
}

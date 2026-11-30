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

        if (logo is not null)
        {
            // Copy next to the stream's temp files so the path needs no escaping inside the filter graph.
            Directory.CreateDirectory(workDir);
            var local = Path.Combine(workDir, "bug-logo" + Path.GetExtension(logo).ToLowerInvariant());
            File.Copy(logo, local, true);
            var boxW = Math.Max(32, (int)Math.Round(frameHeight * 200 / 720.0 / 2) * 2);
            var boxH = Math.Max(16, (int)Math.Round(frameHeight * 56 / 720.0 / 2) * 2);
            return $"[cfbase];movie={local},scale={boxW}:{boxH}:force_original_aspect_ratio=decrease,format=rgba,colorchannelmixer=aa=0.75[cflogo];"
                + "[cfbase][cflogo]overlay=x=main_w-overlay_w-main_h*36/720:y=main_h*28/720";
        }

        var fonts = Banner.FontDir();
        if (fonts is null)
        {
            return string.Empty;
        }

        var inv = CultureInfo.InvariantCulture;
        var num = channel.Number.ToString(inv);
        var name = Typeset.Fit(Typeset.CondBold, channel.Name, 24, 260);

        Directory.CreateDirectory(workDir);
        var fNum = Path.Combine(workDir, "bug-num.txt");
        var fName = Path.Combine(workDir, "bug-name.txt");
        File.WriteAllText(fNum, num, new UTF8Encoding(false));
        File.WriteAllText(fName, name, new UTF8Encoding(false));

        // Layout on a 720-line grid: name right-aligned 40 px from the edge, number box 8 px to its left.
        var nameW = Typeset.Width(Typeset.CondBold, name, 24);
        var boxW = Typeset.Width(Typeset.CondHeavy, num, 24) + 12;
        string G(double v) => v.ToString("0.0", inv);
        var boxX = $"iw-ih*{G(40 + nameW + 8 + boxW)}/720";
        var numX = $"w-h*{G(40 + nameW + 8 + boxW - 6)}/720";
        const string Alpha = "0.6";

        var bold = Path.Combine(fonts, Typeset.Files[Typeset.CondBold]);
        var heavy = Path.Combine(fonts, Typeset.Files[Typeset.CondHeavy]);
        return $",drawbox=x={boxX}:y=ih*28/720:w=ih*{G(boxW)}/720:h=ih*30/720:color=white@{Alpha}:t=fill"
            + $",drawtext=fontfile={heavy}:textfile={fNum}:expansion=none:fontcolor=0x0B0F19:fontsize=h*24/720:x={numX}:y=h*30/720:alpha={Alpha}"
            + $",drawtext=fontfile={bold}:textfile={fName}:expansion=none:fontcolor=white:fontsize=h*24/720:x=w-h*40/720-text_w:y=h*30/720:alpha={Alpha}:shadowcolor=black@0.5:shadowx=1:shadowy=1";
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
}

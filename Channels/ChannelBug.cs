using System.Globalization;
using System.Text;

namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// The faint channel logo ("bug") in the top-right corner while programs play: [104] LOL!
/// Burned into the program stream; sized from the picture height so it fits any resolution.
/// </summary>
public static class ChannelBug
{
    /// <summary>Filter chain to append to the program's -vf (starting with ","), or "" when off.</summary>
    public static string Filter(QuasiChannel channel, string workDir)
    {
        var cfg = Plugin.Instance!.Configuration;
        var fonts = Banner.FontDir();
        if (!cfg.ShowChannelBug || fonts is null)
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
}

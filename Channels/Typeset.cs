namespace Jellyfin.Plugin.QuasiTV.Channels;

/// <summary>
/// Text measuring for the on-air graphics. ffmpeg's drawtext can't measure one text from another,
/// so layout (chip widths, wrapping, right-aligned labels) uses the bundled fonts' advance widths,
/// extracted from the TTF files (1/1000 em) for printable ASCII plus a few symbols.
/// </summary>
public static class Typeset
{
    public const string Sans = "Sans";
    public const string SansBold = "SansBold";
    public const string CondSemi = "CondSemi";
    public const string CondBold = "CondBold";
    public const string CondHeavy = "CondHeavy";

    /// <summary>Font file (in <see cref="Banner.FontDir"/>) for each font key.</summary>
    public static readonly IReadOnlyDictionary<string, string> Files = new Dictionary<string, string>
    {
        [Sans] = "DejaVuSans.ttf",
        [SansBold] = "DejaVuSans-Bold.ttf",
        [CondSemi] = "BarlowCondensed-SemiBold.ttf",
        [CondBold] = "BarlowCondensed-Bold.ttf",
        [CondHeavy] = "BarlowCondensed-ExtraBold.ttf",
    };

    private const string Extra = "\u00b7\u2026\u2013";

    private static readonly Dictionary<string, short[]> Advance = new()
    {
        ["Sans"] = new short[] { 318, 401, 460, 838, 636, 950, 780, 275, 390, 390, 500, 838, 318, 361, 318, 337, 636, 636, 636, 636, 636, 636, 636, 636, 636, 636, 337, 337, 838, 838, 838, 531, 1000, 684, 686, 698, 770, 632, 575, 775, 752, 295, 295, 656, 557, 863, 748, 787, 603, 787, 695, 635, 611, 732, 684, 989, 685, 611, 685, 390, 337, 390, 838, 500, 500, 613, 635, 550, 635, 615, 352, 635, 634, 278, 278, 579, 278, 974, 634, 612, 635, 635, 411, 521, 392, 634, 592, 818, 592, 592, 525, 636, 337, 636, 838, 318, 1000, 500 },
        ["SansBold"] = new short[] { 348, 456, 521, 838, 696, 1002, 872, 306, 457, 457, 523, 838, 380, 415, 380, 365, 696, 696, 696, 696, 696, 696, 696, 696, 696, 696, 400, 400, 838, 838, 838, 580, 1000, 774, 762, 734, 830, 683, 683, 821, 837, 372, 372, 775, 637, 995, 837, 850, 733, 850, 770, 720, 682, 812, 774, 1103, 771, 724, 725, 457, 365, 457, 838, 500, 500, 675, 716, 593, 716, 678, 435, 716, 712, 343, 343, 665, 343, 1042, 712, 687, 716, 716, 493, 595, 478, 712, 652, 924, 645, 652, 582, 712, 365, 712, 838, 380, 1000, 500 },
        ["CondSemi"] = new short[] { 200, 269, 306, 606, 434, 772, 581, 152, 279, 279, 361, 439, 199, 325, 211, 386, 450, 274, 425, 426, 459, 428, 429, 392, 434, 423, 252, 218, 439, 439, 439, 413, 759, 456, 462, 457, 472, 435, 415, 462, 477, 224, 443, 477, 415, 538, 507, 467, 457, 455, 461, 434, 452, 478, 471, 665, 460, 456, 406, 330, 386, 330, 413, 405, 206, 434, 437, 422, 437, 426, 291, 431, 439, 215, 211, 433, 199, 665, 439, 432, 441, 441, 313, 398, 282, 438, 415, 592, 417, 403, 368, 319, 171, 319, 480, 215, 679, 377 },
        ["CondBold"] = new short[] { 200, 279, 346, 616, 444, 766, 603, 170, 311, 311, 361, 438, 211, 331, 223, 415, 453, 284, 438, 436, 484, 439, 440, 407, 440, 435, 275, 232, 438, 438, 438, 437, 759, 482, 470, 464, 476, 438, 421, 467, 480, 230, 452, 491, 426, 548, 514, 473, 465, 461, 471, 444, 468, 479, 488, 689, 475, 474, 412, 345, 415, 345, 422, 421, 220, 446, 445, 434, 445, 436, 298, 441, 447, 219, 217, 449, 209, 675, 447, 442, 448, 448, 324, 412, 291, 447, 436, 613, 439, 423, 373, 344, 186, 344, 490, 225, 709, 380 },
        ["CondHeavy"] = new short[] { 200, 289, 385, 626, 454, 761, 624, 188, 343, 343, 362, 437, 223, 337, 235, 444, 456, 294, 451, 446, 508, 450, 451, 422, 446, 446, 298, 246, 437, 437, 437, 462, 760, 508, 477, 470, 480, 441, 427, 473, 483, 235, 462, 505, 437, 558, 522, 479, 474, 467, 481, 454, 485, 480, 506, 707, 490, 492, 419, 360, 444, 360, 432, 437, 234, 457, 453, 445, 453, 446, 305, 451, 455, 223, 223, 465, 219, 685, 455, 452, 456, 456, 336, 426, 299, 455, 456, 635, 462, 442, 377, 370, 201, 370, 500, 235, 739, 383 },
    };

    /// <summary>Width of <paramref name="text"/> at <paramref name="size"/> px (unknown characters count as 0.6 em).</summary>
    public static double Width(string font, string text, double size)
    {
        var tab = Advance[font];
        double sum = 0;
        foreach (var c in text)
        {
            int i;
            if (c >= 32 && c < 127)
            {
                i = c - 32;
            }
            else
            {
                var k = Extra.IndexOf(c);
                i = k >= 0 ? 95 + k : -1;
            }

            sum += i >= 0 ? tab[i] : 600;
        }

        return sum * size / 1000.0;
    }

    /// <summary>Cut <paramref name="text"/> with an ellipsis so it fits in <paramref name="maxWidth"/>.</summary>
    public static string Fit(string font, string text, double size, double maxWidth)
    {
        if (Width(font, text, size) <= maxWidth)
        {
            return text;
        }

        var t = text;
        while (t.Length > 0 && Width(font, t.TrimEnd() + "\u2026", size) > maxWidth)
        {
            t = t[..^1];
        }

        return t.TrimEnd() + "\u2026";
    }

    /// <summary>Word-wrap into at most <paramref name="maxLines"/> lines; the last line gets an ellipsis if text was left over.</summary>
    public static List<string> Wrap(string font, string text, double size, double maxWidth, int maxLines)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var cur = string.Empty;
        var used = 0;
        foreach (var word in words)
        {
            var t = cur.Length == 0 ? word : cur + " " + word;
            if (Width(font, t, size) <= maxWidth)
            {
                cur = t;
                used++;
                continue;
            }

            if (cur.Length > 0)
            {
                lines.Add(cur);
            }

            if (lines.Count == maxLines)
            {
                cur = string.Empty;
                break;
            }

            cur = word;
            used++;
        }

        if (cur.Length > 0 && lines.Count < maxLines)
        {
            lines.Add(cur);
        }

        if (lines.Count > 0 && used < words.Length)
        {
            // Text left over: end the last line with an ellipsis.
            var t = lines[^1];
            while (t.Length > 0 && Width(font, t.TrimEnd() + "\u2026", size) > maxWidth)
            {
                t = t[..^1];
            }

            lines[^1] = t.TrimEnd() + "\u2026";
        }

        for (var i = 0; i < lines.Count; i++)
        {
            lines[i] = Fit(font, lines[i], size, maxWidth);
        }

        return lines;
    }
}

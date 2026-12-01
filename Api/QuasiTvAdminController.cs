using Jellyfin.Plugin.QuasiTV.Channels;
using Jellyfin.Plugin.QuasiTV.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.LiveTv;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.QuasiTV.Api;

/// <summary>Channel editor API used by the plugin's dashboard page. Admins only.</summary>
[ApiController]
[Route("QuasiTV/admin")]
[Authorize(Policy = "RequiresElevation")]
public class QuasiTvAdminController : ControllerBase
{
    private readonly ILibraryManager _library;
    private readonly ITunerHostManager _tuners;
    private readonly IListingsManager _listings;
    private readonly IConfigurationManager _serverConfig;

    public QuasiTvAdminController(ILibraryManager library, ITunerHostManager tuners, IListingsManager listings, IConfigurationManager serverConfig)
    {
        _library = library;
        _tuners = tuners;
        _listings = listings;
        _serverConfig = serverConfig;
    }

    private const string M3uPath = "/QuasiTV/channels.m3u";
    private const string GuidePath = "/QuasiTV/guide.xml";

    private static string BaseUrl => (string.IsNullOrWhiteSpace(Config.InternalUrl) ? "http://localhost:8096" : Config.InternalUrl).TrimEnd('/');

    private static string M3uUrl => BaseUrl + M3uPath + "?token=" + Config.StreamToken;

    private static string GuideUrl => BaseUrl + GuidePath + "?token=" + Config.StreamToken;

    private LiveTvOptions LiveTv => _serverConfig.GetConfiguration<LiveTvOptions>("livetv");

    private TunerHostInfo? OurTuner => LiveTv.TunerHosts.FirstOrDefault(t => (t.Url ?? string.Empty).Contains(M3uPath, StringComparison.OrdinalIgnoreCase));

    private ListingsProviderInfo? OurGuide => LiveTv.ListingProviders.FirstOrDefault(p => (p.Path ?? string.Empty).Contains(GuidePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Is Channel Free hooked up to Jellyfin Live TV (M3U tuner + XMLTV guide)?</summary>
    [HttpGet("livetv-status")]
    public IActionResult LiveTvStatus()
    {
        var tuner = OurTuner;
        var guide = OurGuide;
        return Ok(new
        {
            tuner = tuner is not null,
            guide = guide is not null,
            tunerCurrent = tuner is not null && string.Equals(tuner.Url, M3uUrl, StringComparison.OrdinalIgnoreCase),
            guideCurrent = guide is not null && string.Equals(guide.Path, GuideUrl, StringComparison.OrdinalIgnoreCase),
            m3uUrl = M3uUrl,
            guideUrl = GuideUrl
        });
    }

    /// <summary>One click: add (or fix) the M3U tuner and the XMLTV guide provider in Jellyfin Live TV.</summary>
    [HttpPost("connect-livetv")]
    public async Task<IActionResult> ConnectLiveTv()
    {
        var step = "tuner";
        try
        {
            var tuner = OurTuner;
            if (tuner is null)
            {
                await _tuners.SaveTunerHost(new TunerHostInfo
                {
                    Type = "m3u",
                    Url = M3uUrl,
                    FriendlyName = "Channel Free",
                    TunerCount = 0,
                    ImportFavoritesOnly = false
                }).ConfigureAwait(false);
            }
            else if (!string.Equals(tuner.Url, M3uUrl, StringComparison.OrdinalIgnoreCase))
            {
                tuner.Url = M3uUrl;
                await _tuners.SaveTunerHost(tuner).ConfigureAwait(false);
            }

            step = "guide";
            var guide = OurGuide;
            if (guide is null)
            {
                await _listings.SaveListingProvider(new ListingsProviderInfo
                {
                    Type = "xmltv",
                    Path = GuideUrl,
                    EnableAllTuners = true
                }, false, false).ConfigureAwait(false);
            }
            else if (!string.Equals(guide.Path, GuideUrl, StringComparison.OrdinalIgnoreCase))
            {
                guide.Path = GuideUrl;
                await _listings.SaveListingProvider(guide, false, false).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            return Ok(new
            {
                ok = false,
                step,
                error = ex.Message,
                hint = "Jellyfin couldn't open " + (step == "tuner" ? M3uUrl : GuideUrl) + " — check Internal Jellyfin URL in Setup & settings."
            });
        }

        GuideRefresher.Request();
        return Ok(new { ok = true });
    }

    private static PluginConfiguration Config => Plugin.Instance!.Configuration;

    public sealed class ItemRequest
    {
        public Guid ItemId { get; set; }
    }

    public sealed class RankingRequest
    {
        public List<Guid> ItemIds { get; set; } = new();
    }

    public sealed class SettingsRequest
    {
        /// <summary>Weighted mix on/off.</summary>
        public bool? Weighted { get; set; }

        public bool? Enabled { get; set; }

        public string? Name { get; set; }

        public int? Number { get; set; }

        /// <summary>"shuffle" or "inorder".</summary>
        public string? Order { get; set; }

        /// <summary>Episodes in a row (1–6).</summary>
        public int? EpisodesInARow { get; set; }

        /// <summary>Accent color (#RRGGBB); "" = use the global one.</summary>
        public string? Accent { get; set; }

        /// <summary>Tagline under the channel ID; "" = none.</summary>
        public string? Tagline { get; set; }
    }

    /// <summary>A time block to add or update (Id empty = new).</summary>
    public sealed class BlockRequest
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public List<int> Days { get; set; } = new();

        public string Start { get; set; } = "20:00";

        public string End { get; set; } = "22:00";

        public string Mode { get; set; } = "shuffle";

        public List<Guid> Titles { get; set; } = new();

        public List<string> Genres { get; set; } = new();

        public List<SlotRequest> Lineup { get; set; } = new();
    }

    public sealed class SlotRequest
    {
        public string Time { get; set; } = "20:00";

        public Guid TitleId { get; set; }
    }

    public sealed class ShowBlockRequest
    {
        public Guid ItemId { get; set; }

        /// <summary>0 = use the channel default.</summary>
        public int Count { get; set; }
    }

    public sealed class GenreRequest
    {
        public string Genre { get; set; } = string.Empty;

        /// <summary>movies | shows | all (for include).</summary>
        public string Scope { get; set; } = "all";

        /// <summary>include | exclude | clear.</summary>
        public string Mode { get; set; } = "include";

        /// <summary>genre | tag | studio.</summary>
        public string Kind { get; set; } = "genre";
    }

    public sealed class CreateRequest
    {
        public string Name { get; set; } = string.Empty;
    }

    /// <summary>All channels (on and off) for the editor list.</summary>
    [HttpGet("channels")]
    public IActionResult List()
    {
        var idx = ChannelScheduler.Index(_library);
        var live = ChannelScheduler.GetChannels(_library).ToDictionary(c => c.Def.Key, StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow;

        var list = ChannelRules.AllDefs(idx, Config)
            .OrderBy(d => d.Number)
            .Select(d =>
            {
                var pool = ChannelRules.Pool(d, idx, Config);
                live.TryGetValue(d.Key, out var ch);
                var cur = ch is null ? null : ChannelScheduler.Current(ch, now);
                return new
                {
                    key = d.Key,
                    name = d.Name,
                    number = d.Number,
                    kind = d.Kind.ToString(),
                    enabled = ChannelRules.IsEnabled(d, Config),
                    count = pool.Count,
                    now = cur is null ? null : Title(cur.Item),
                    nowEndsUtc = cur?.EndUtc
                };
            });

        return Ok(list);
    }

    /// <summary>Every genre (or keyword tag with ?kind=tag) in the library with how many movies / shows have it.</summary>
    [HttpGet("genres")]
    public IActionResult Genres([FromQuery] string? kind)
    {
        var idx = ChannelScheduler.Index(_library);
        var tags = string.Equals(kind, "tag", StringComparison.OrdinalIgnoreCase);
        var studios = string.Equals(kind, "studio", StringComparison.OrdinalIgnoreCase);
        Func<BaseItem, string[]?> field = tags ? i => i.Tags : studios ? i => i.Studios : i => i.Genres;

        var movies = idx.Movies.SelectMany(m => field(m) ?? Array.Empty<string>()).GroupBy(g => g, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var shows = idx.Series.SelectMany(x => field(x) ?? Array.Empty<string>()).GroupBy(g => g, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var list = movies.Keys.Union(shows.Keys, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Any(char.IsLetterOrDigit))
            .Where(g => !g.StartsWith("quasi:", StringComparison.OrdinalIgnoreCase) && !g.StartsWith("cable:", StringComparison.OrdinalIgnoreCase))
            .Select(g => new { name = g, movies = movies.GetValueOrDefault(g), shows = shows.GetValueOrDefault(g) })
            .Where(g => !tags || g.movies + g.shows >= 2) // keywords: skip one-offs
            .OrderBy(g => g.name, StringComparer.OrdinalIgnoreCase);
        return Ok(list);
    }

    /// <summary>Include / exclude / clear a whole genre or keyword tag on a channel.</summary>
    [HttpPost("channels/{key}/genres")]
    public IActionResult Genre([FromRoute] string key, [FromBody] GenreRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Genre))
        {
            return BadRequest();
        }

        var o = Edit(key);
        var g = req.Genre.Trim();
        var kind = (req.Kind ?? "genre").ToLowerInvariant();
        var include = kind == "tag" ? o.IncludeTags : kind == "studio" ? o.IncludeStudios : o.IncludeGenres;
        var exclude = kind == "tag" ? o.ExcludeTags : kind == "studio" ? o.ExcludeStudios : o.ExcludeGenres;
        include.RemoveAll(e => string.Equals(ChannelRules.SplitGenre(e).Genre, g, StringComparison.OrdinalIgnoreCase));
        exclude.RemoveAll(e => string.Equals(e, g, StringComparison.OrdinalIgnoreCase));

        switch (req.Mode.ToLowerInvariant())
        {
            case "include":
                var scope = req.Scope.ToLowerInvariant() is "movies" or "shows" ? req.Scope.ToLowerInvariant() : "all";
                include.Add(scope + ":" + g);
                break;
            case "exclude":
                exclude.Add(g);
                break;
        }

        return Changed(key);
    }

    /// <summary>Everything on one channel + what's been removed.</summary>
    [HttpGet("channels/{key}")]
    public IActionResult Detail([FromRoute] string key)
    {
        var idx = ChannelScheduler.Index(_library);
        var def = FindDef(idx, key);
        if (def is null)
        {
            return NotFound();
        }

        var pool = ChannelRules.Pool(def, idx, Config);
        var o = ChannelRules.Override(Config, def.Key);

        var items = pool
            .Select(u => Describe(idx, u.Id, u.Reason))
            .Where(x => x is not null)
            .OrderBy(x => x!.name, StringComparer.OrdinalIgnoreCase);

        var collections = (o?.Added ?? new List<Guid>())
            .Where(id => idx.Collections.ContainsKey(id))
            .Select(id => Describe(idx, id, $"Collection · {idx.Collections[id].Members.Count} titles"))
            .Where(x => x is not null);

        var removed = (o?.Removed ?? new List<Guid>())
            .Select(id => Describe(idx, id, "Removed"))
            .Where(x => x is not null)
            .OrderBy(x => x!.name, StringComparer.OrdinalIgnoreCase);

        return Ok(new
        {
            key = def.Key,
            name = def.Name,
            number = def.Number,
            kind = def.Kind.ToString(),
            enabled = ChannelRules.IsEnabled(def, Config),
            order = ChannelRules.InOrder(def, Config) ? "inorder" : "shuffle",
            inARow = o?.EpisodesInARow ?? 1,
            accent = o?.AccentColor ?? string.Empty,
            tagline = o?.Tagline ?? string.Empty,
            defaultAccent = Config.AccentColor,
            blocks = (o?.Blocks ?? new List<ScheduleBlock>()).Select(b => new
            {
                id = b.Id,
                name = b.Name,
                days = b.Days,
                start = b.Start,
                end = b.End,
                mode = b.Mode,
                titles = b.Titles.Select(t => Describe(idx, t, "Block")).Where(x => x is not null),
                genres = b.Genres.Select(e => { var (sc, gn) = ChannelRules.SplitGenre(e); return new { genre = gn, scope = sc }; }),
                lineup = b.Lineup.OrderBy(sl => Dayparts.Minutes(sl.Time) ?? 0).Select(sl => new { time = sl.Time, title = Describe(idx, sl.TitleId, "Lineup") }).Where(x => x.title is not null)
            }),
            weighted = o?.Weighted ?? false,
            ranking = ChannelRules.EffectiveRanking(pool.Select(u => u.Id), o?.Ranking ?? new List<Guid>(), id => items.FirstOrDefault(x => x!.id == id.ToString("N"))?.name ?? string.Empty).Select(g => g.ToString("N")),
            showBlocks = (o?.ShowBlocks ?? new List<ShowBlock>()).ToDictionary(b => b.SeriesId.ToString("N"), b => b.Count),
            keepCredits = Config.KeepCredits.Select(g => g.ToString("N")),
            includeGenres = (o?.IncludeGenres ?? new List<string>()).Select(e => { var (sc, gn) = ChannelRules.SplitGenre(e); return new { genre = gn, scope = sc }; }),
            excludeGenres = o?.ExcludeGenres ?? new List<string>(),
            includeTags = (o?.IncludeTags ?? new List<string>()).Select(e => { var (sc, gn) = ChannelRules.SplitGenre(e); return new { genre = gn, scope = sc }; }),
            excludeTags = o?.ExcludeTags ?? new List<string>(),
            includeStudios = (o?.IncludeStudios ?? new List<string>()).Select(e => { var (sc, gn) = ChannelRules.SplitGenre(e); return new { genre = gn, scope = sc }; }),
            excludeStudios = o?.ExcludeStudios ?? new List<string>(),
            collections,
            items,
            removed
        });
    }

    [HttpPost("channels/{key}/add")]
    public IActionResult Add([FromRoute] string key, [FromBody] ItemRequest req)
    {
        var o = Edit(key);
        o.Removed.Remove(req.ItemId);
        if (!o.Added.Contains(req.ItemId))
        {
            o.Added.Add(req.ItemId);
        }

        return Changed(key);
    }

    [HttpPost("channels/{key}/remove")]
    public IActionResult Remove([FromRoute] string key, [FromBody] ItemRequest req)
    {
        var o = Edit(key);
        var wasAdded = o.Added.Remove(req.ItemId);

        // Taking a collection off just un-adds it (its titles leave with it).
        if (wasAdded && ChannelScheduler.Index(_library).Collections.ContainsKey(req.ItemId))
        {
            return Changed(key);
        }

        if (!o.Removed.Contains(req.ItemId))
        {
            o.Removed.Add(req.ItemId);
        }

        return Changed(key);
    }

    [HttpPost("channels/{key}/restore")]
    public IActionResult Restore([FromRoute] string key, [FromBody] ItemRequest req)
    {
        Edit(key).Removed.Remove(req.ItemId);
        return Changed(key);
    }

    [HttpPost("channels/{key}/settings")]
    public IActionResult Settings([FromRoute] string key, [FromBody] SettingsRequest req)
    {
        var o = Edit(key);

        // Look-only changes (color, tagline) don't touch the schedule: save without re-planning.
        var lookOnly = req.Accent is not null || req.Tagline is not null;
        if (req.Accent is not null)
        {
            var hex = req.Accent.Trim();
            o.AccentColor = System.Text.RegularExpressions.Regex.IsMatch(hex, "^#[0-9A-Fa-f]{6}$") ? hex.ToUpperInvariant() : null;
        }

        if (req.Tagline is not null)
        {
            var t = req.Tagline.Trim();
            o.Tagline = t.Length == 0 ? null : (t.Length > 80 ? t[..80] : t);
        }

        if (lookOnly && req.Enabled is null && req.Name is null && req.Number is null && req.Weighted is null && req.EpisodesInARow is null && req.Order is null)
        {
            Plugin.Instance!.SaveConfiguration();
            return Ok(new { ok = true });
        }

        if (req.Enabled.HasValue)
        {
            o.Enabled = req.Enabled;
        }

        if (req.Name is not null)
        {
            o.Name = string.IsNullOrWhiteSpace(req.Name) ? null : req.Name.Trim();
            var custom = Config.CustomChannels.FirstOrDefault(c => c.Key == key);
            if (custom is not null && o.Name is not null)
            {
                custom.Name = o.Name;
            }
        }

        if (req.Number.HasValue)
        {
            o.Number = req.Number;
        }

        if (req.Weighted.HasValue)
        {
            o.Weighted = req.Weighted.Value;
        }

        if (req.EpisodesInARow.HasValue)
        {
            o.EpisodesInARow = Math.Clamp(req.EpisodesInARow.Value, 1, 6);
        }

        if (req.Order is not null)
        {
            o.Order = string.Equals(req.Order, "inorder", StringComparison.OrdinalIgnoreCase) ? "inorder" : "shuffle";
        }

        return Changed(key);
    }

    /// <summary>Troubleshooting: capture what the next bumper streams.</summary>
    [HttpPost("capture/arm")]
    public IActionResult CaptureArm()
    {
        Troubleshoot.Arm();
        return Ok(new { ok = true });
    }

    [HttpGet("capture/status")]
    public IActionResult CaptureStatus()
    {
        var files = Troubleshoot.Files
            .Select(f => new FileInfo(Path.Combine(Troubleshoot.Dir, f)))
            .Where(f => f.Exists)
            .Select(f => new { name = f.Name, size = f.Length, modifiedUtc = f.LastWriteTimeUtc });
        return Ok(new { armed = Troubleshoot.Armed, capturedUtc = Troubleshoot.CapturedUtc, files });
    }

    [HttpGet("capture/file/{name}")]
    public IActionResult CaptureFile([FromRoute] string name)
    {
        if (!Troubleshoot.Files.Contains(name))
        {
            return NotFound();
        }

        var path = Path.Combine(Troubleshoot.Dir, name);
        if (!System.IO.File.Exists(path))
        {
            return NotFound();
        }

        var type = name.EndsWith(".txt", StringComparison.Ordinal) ? "text/plain" : "application/octet-stream";
        return PhysicalFile(path, type, name);
    }

    /// <summary>Add or update a time block on a channel.</summary>
    [HttpPost("channels/{key}/blocks")]
    public IActionResult SaveBlock([FromRoute] string key, [FromBody] BlockRequest req)
    {
        if (Dayparts.Minutes(req.Start) is null || Dayparts.Minutes(req.End) is null)
        {
            return BadRequest(new { error = "Times must look like 20:00" });
        }

        var days = req.Days.Where(d => d >= 0 && d <= 6).Distinct().OrderBy(d => d).ToList();
        if (days.Count == 0)
        {
            return BadRequest(new { error = "Pick at least one day" });
        }

        var o = Edit(key);
        var block = string.IsNullOrWhiteSpace(req.Id) ? null : o.Blocks.FirstOrDefault(b => b.Id == req.Id);
        if (block is null)
        {
            block = new ScheduleBlock { Id = Guid.NewGuid().ToString("N")[..10] };
            o.Blocks.Add(block);
        }

        var name = (req.Name ?? string.Empty).Trim();
        block.Name = name.Length > 60 ? name[..60] : name;
        block.Days = days;
        block.Start = req.Start.Trim();
        block.End = req.End.Trim();
        block.Mode = string.Equals(req.Mode, "lineup", StringComparison.OrdinalIgnoreCase) ? "lineup" : "shuffle";
        block.Titles = req.Titles.Distinct().ToList();
        block.Genres = req.Genres.Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        block.Lineup = req.Lineup
            .Where(sl => Dayparts.Minutes(sl.Time) is not null && sl.TitleId != Guid.Empty)
            .Select(sl => new LineupSlot { Time = sl.Time.Trim(), TitleId = sl.TitleId })
            .ToList();
        Changed(key);
        return Ok(new { ok = true, id = block.Id });
    }

    [HttpDelete("channels/{key}/blocks/{id}")]
    public IActionResult DeleteBlock([FromRoute] string key, [FromRoute] string id)
    {
        Edit(key).Blocks.RemoveAll(b => b.Id == id);
        return Changed(key);
    }

    /// <summary>Per-show "episodes in a row" (0 = channel default).</summary>
    [HttpPost("channels/{key}/showblock")]
    public IActionResult SetShowBlock([FromRoute] string key, [FromBody] ShowBlockRequest req)
    {
        var o = Edit(key);
        o.ShowBlocks.RemoveAll(b => b.SeriesId == req.ItemId);
        if (req.Count > 0)
        {
            o.ShowBlocks.Add(new ShowBlock { SeriesId = req.ItemId, Count = Math.Clamp(req.Count, 1, 6) });
        }

        return Changed(key);
    }

    public sealed class CreditsRequest
    {
        public Guid ItemId { get; set; }

        /// <summary>true = always play this show's / movie's credits in full.</summary>
        public bool Keep { get; set; }
    }

    /// <summary>Per show / movie: leave the end credits alone (e.g. credits that roll over the final scene).</summary>
    [HttpPost("credits")]
    public IActionResult SetCredits([FromBody] CreditsRequest req)
    {
        Config.KeepCredits.RemoveAll(g => g == req.ItemId);
        if (req.Keep)
        {
            Config.KeepCredits.Add(req.ItemId);
        }

        Plugin.Instance!.SaveConfiguration();

        // Re-plan every channel that carries it, so the change shows up after what's on now.
        foreach (var ch in ChannelScheduler.GetChannels(_library).Where(c => c.Pool.Any(u => u.Id == req.ItemId)).ToList())
        {
            ChannelScheduler.Replan(_library, ch.Def.Key);
        }

        GuideRefresher.Request();
        return Ok(new { ok = true });
    }

    /// <summary>Every on-air channel: throw away the plan after what's on now and plan again
    /// (after turning on bumpers, changing credit settings, or once Intro Skipper has analyzed the library).</summary>
    /// <summary>Guide refresh state for the settings page (pending / waiting for viewers / running with % / idle + last result).</summary>
    [HttpGet("guide-status")]
    public IActionResult GuideStatus() => Ok(GuideRefresher.Status());

    /// <summary>Update the TV guide now (even if someone is watching).</summary>
    [HttpPost("guide-refresh")]
    public IActionResult GuideRefreshNow()
    {
        GuideRefresher.Request();
        return Ok(new { ok = true });
    }

    /// <summary>Pick the starter lineup again from the library (turns channels on/off and renumbers built-in/genre/network ones).</summary>
    [HttpPost("starter-lineup")]
    public IActionResult StarterLineup()
    {
        var idx = ChannelScheduler.Index(_library);
        if (!ChannelRules.PickStarterLineup(idx, Config))
        {
            return Ok(new { ok = false });
        }

        Config.StarterLineupDone = true;
        Plugin.Instance!.SaveConfiguration();
        ChannelScheduler.Invalidate();
        ChannelScheduler.LineupChanged(_library);
        return RebuildAll();
    }

    [HttpPost("rebuild-all")]
    public IActionResult RebuildAll()
    {
        Credits.ClearCache();
        var keys = ChannelScheduler.GetChannels(_library).Select(c => c.Def.Key).ToList();
        foreach (var key in keys)
        {
            ChannelScheduler.Replan(_library, key);
        }

        GuideRefresher.Request();
        return Ok(new { ok = true, channels = keys.Count });
    }

    /// <summary>Throw away the planned schedule after what's on now and plan it again.</summary>
    [HttpPost("channels/{key}/rebuild")]
    public IActionResult Rebuild([FromRoute] string key) => Changed(key);

    /// <summary>Left-to-right order for the weighted mix.</summary>
    [HttpPost("channels/{key}/ranking")]
    public IActionResult Ranking([FromRoute] string key, [FromBody] RankingRequest req)
    {
        var o = Edit(key);
        o.Ranking = req.ItemIds.Distinct().ToList();
        return Changed(key);
    }

    [HttpPost("channels")]
    public IActionResult Create([FromBody] CreateRequest req)
    {
        var name = string.IsNullOrWhiteSpace(req.Name) ? "My Channel" : req.Name.Trim();
        var key = "custom-" + ChannelRules.Slug(name);
        var n = 2;
        while (Config.CustomChannels.Any(c => c.Key == key))
        {
            key = "custom-" + ChannelRules.Slug(name) + "-" + n++;
        }

        var number = 401 + Config.CustomChannels.Count;
        Config.CustomChannels.Add(new CustomChannel { Key = key, Name = name, Number = number });
        Plugin.Instance!.SaveConfiguration();
        ChannelScheduler.Invalidate();
        return Ok(new { key });
    }

    [HttpDelete("channels/{key}")]
    public IActionResult Delete([FromRoute] string key)
    {
        var removed = Config.CustomChannels.RemoveAll(c => c.Key == key);
        if (removed == 0)
        {
            return BadRequest("Only channels you created can be deleted.");
        }

        Config.Overrides.RemoveAll(o => o.Key == key);
        return Changed(key);
    }

    // ------------------------------------------------------------ helpers

    private ChannelDef? FindDef(LibraryIndex idx, string key)
        => ChannelRules.AllDefs(idx, Config).FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));

    private static ChannelOverride Edit(string key)
    {
        var o = ChannelRules.Override(Config, key);
        if (o is null)
        {
            o = new ChannelOverride { Key = key };
            Config.Overrides.Add(o);
        }

        return o;
    }

    private IActionResult Changed(string key)
    {
        Plugin.Instance!.SaveConfiguration();
        ChannelScheduler.Replan(_library, key);
        ChannelScheduler.LineupChanged(_library); // remember the lineup; this refresh covers it
        GuideRefresher.Request();
        return Ok(new { ok = true });
    }

    private sealed record ItemView(string id, string name, string type, int? year, string reason, string? image);

    private ItemView? Describe(LibraryIndex idx, Guid id, string reason)
    {
        if (idx.Collections.TryGetValue(id, out var col))
        {
            return new ItemView(id.ToString("N"), col.Name, "Collection", null, reason, $"Items/{id:N}/Images/Primary?maxHeight=300");
        }

        BaseItem? item = idx.SeriesById.TryGetValue(id, out var show) ? show : null;
        item ??= idx.Playable.TryGetValue(id, out var p) ? p : _library.GetItemById(id);
        if (item is null)
        {
            return null;
        }

        var type = item switch
        {
            Series => "Show",
            Episode => "Episode",
            MediaBrowser.Controller.Entities.Movies.BoxSet => "Collection",
            _ => "Movie"
        };

        return new ItemView(item.Id.ToString("N"), Title(item), type, item.ProductionYear, reason, $"Items/{item.Id:N}/Images/Primary?maxHeight=300");
    }

    private static string Title(BaseItem item)
        => item is Episode ep ? $"{ep.SeriesName} — {ep.Name}" : item.Name ?? "Untitled";
}

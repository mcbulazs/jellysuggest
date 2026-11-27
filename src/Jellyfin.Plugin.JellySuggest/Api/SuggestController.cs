using System.Reflection;
using Jellyfin.Plugin.JellySuggest.Search;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellySuggest.Api;

[ApiController]
[Route("JellySuggest")]
public class SuggestController : ControllerBase
{
    private readonly TitleCatalog _catalog;

    public SuggestController(TitleCatalog catalog)
    {
        _catalog = catalog;
    }

    /// <summary>Title suggestions for what's been typed so far. Signed-in users only.</summary>
    [HttpGet("suggest")]
    [Authorize]
    [Produces("application/json")]
    public ActionResult<IReadOnlyList<Suggestion>> Suggest([FromQuery] string? q, [FromQuery] int? limit)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is { Enabled: false } || string.IsNullOrWhiteSpace(q) || q.Trim().Length < Math.Max(1, config?.MinQueryLength ?? 2))
        {
            return Ok(Array.Empty<Suggestion>());
        }

        if (q.Length > 100)
        {
            q = q[..(char.IsHighSurrogate(q[99]) ? 99 : 100)]; // don't cut an emoji in half
        }

        var max = Math.Clamp(limit ?? config?.MaxSuggestions ?? 10, 1, 30);
        return Ok(_catalog.Search(q, max, User));
    }

    /// <summary>Settings the browser script needs. Signed-in users only.</summary>
    [HttpGet("settings")]
    [Authorize]
    [Produces("application/json")]
    public ActionResult<object> ClientSettings()
    {
        var config = Plugin.Instance?.Configuration;
        return Ok(new { enabled = config?.Enabled ?? true, minQueryLength = config?.MinQueryLength ?? 2 });
    }

    /// <summary>Status for the settings page. Admins only.</summary>
    [HttpGet("status")]
    [Authorize(Policy = "RequiresElevation")]
    [Produces("application/json")]
    public ActionResult<object> Status() => Ok(new
    {
        titles = _catalog.Index.EntryCount,
        tmdbTitles = _catalog.TmdbTitleCount,
        translated = _catalog.TranslatedCount,
        lastRefreshUtc = _catalog.LastTmdbRefreshUtc,
        refreshing = _catalog.Refreshing,
        lastError = _catalog.LastError,
    });

    /// <summary>The browser script. Public, like Jellyfin's own web files.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    public ActionResult Script()
    {
        var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(typeof(Plugin).Namespace + ".Web.client.js");
        if (stream is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=86400";
        return File(stream, "application/javascript; charset=utf-8");
    }
}

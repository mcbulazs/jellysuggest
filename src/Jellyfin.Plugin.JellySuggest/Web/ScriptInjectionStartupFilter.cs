using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellySuggest.Web;

/// <summary>
/// Adds JellySuggest's &lt;script&gt; tag to Jellyfin's web page (index.html) as it is
/// served. Jellyfin 12 has no built-in hook for this, so it's done with middleware,
/// the same approach Jellyfin Enhanced uses; the two don't interfere. Nothing on disk
/// is changed, and any problem serves the page untouched.
/// </summary>
public sealed class ScriptInjectionStartupFilter : IStartupFilter
{
    private readonly ILogger<ScriptInjectionStartupFilter> _logger;
    private int _loggedOnce;

    public ScriptInjectionStartupFilter(ILogger<ScriptInjectionStartupFilter> logger)
    {
        _logger = logger;
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(InvokeAsync);
        next(app);
    };

    internal static bool IsIndexRequest(string? path) =>
        !string.IsNullOrEmpty(path)
        && (path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/web", StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds the tag before &lt;/body&gt;, once.</summary>
    internal static string Inject(string html, string tag)
    {
        if (html.Contains("/JellySuggest/client.js", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        var bodyClose = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return bodyClose < 0 ? html : html[..bodyClose] + tag + "\n" + html[bodyClose..];
    }

    private async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        var plugin = Plugin.Instance;
        if (plugin is null || !plugin.Configuration.Enabled || !HttpMethods.IsGet(context.Request.Method) || !IsIndexRequest(context.Request.Path.Value))
        {
            await next().ConfigureAwait(false);
            return;
        }

        // Ask for a plain, complete response we can rewrite: no compression, no partial
        // response, and no "304 Not Modified" (a browser that cached the page before the
        // plugin was installed would otherwise keep the old page without the script).
        foreach (var header in new[] { "Accept-Encoding", "Range", "If-Range", "If-None-Match", "If-Modified-Since", "If-Unmodified-Since", "If-Match" })
        {
            context.Request.Headers.Remove(header);
        }

        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next().ConfigureAwait(false);
        }
        catch
        {
            context.Response.Body = original;
            throw;
        }

        context.Response.Body = original;
        buffer.Seek(0, SeekOrigin.Begin);

        var isHtml = context.Response.StatusCode == 200
            && (context.Response.ContentType?.Contains("text/html", StringComparison.OrdinalIgnoreCase) ?? false);
        if (!isHtml)
        {
            await buffer.CopyToAsync(original).ConfigureAwait(false);
            return;
        }

        string html;
        using (var reader = new StreamReader(buffer, Encoding.UTF8, true, 1024, leaveOpen: true))
        {
            html = await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        try
        {
            html = Inject(html, plugin.ScriptTag);
            if (Interlocked.Exchange(ref _loggedOnce, 1) == 0)
            {
                _logger.LogInformation("JellySuggest: adding the suggestion script to Jellyfin's web page");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "JellySuggest: couldn't add the script; serving the page unchanged");
        }

        var bytes = Encoding.UTF8.GetBytes(html);
        context.Response.ContentType = "text/html;charset=utf-8";
        context.Response.ContentLength = bytes.Length;
        context.Response.Headers.Remove("ETag");
        context.Response.Headers.Remove("Last-Modified");
        context.Response.Headers.Remove("Accept-Ranges");
        await original.WriteAsync(bytes).ConfigureAwait(false);
    }
}

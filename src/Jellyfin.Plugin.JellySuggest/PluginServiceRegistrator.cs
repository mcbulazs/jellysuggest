using Jellyfin.Plugin.JellySuggest.Search;
using Jellyfin.Plugin.JellySuggest.Web;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellySuggest;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddHttpClient("JellySuggest", c => c.DefaultRequestHeaders.UserAgent.ParseAdd("JellySuggest/1.0"));
        serviceCollection.AddSingleton<TitleCatalog>();
        serviceCollection.AddSingleton<IStartupFilter, ScriptInjectionStartupFilter>();
        serviceCollection.AddHostedService<CatalogStartup>();
    }
}

/// <summary>Loads the title list in the background once Jellyfin has started.</summary>
internal sealed class CatalogStartup : IHostedService
{
    private readonly TitleCatalog _catalog;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<CatalogStartup> _logger;

    public CatalogStartup(TitleCatalog catalog, IHostApplicationLifetime lifetime, ILogger<CatalogStartup> logger)
    {
        _catalog = catalog;
        _lifetime = lifetime;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Wait until Jellyfin is fully up (library ready) so startup isn't slowed down.
        _lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
        {
            try
            {
                await _catalog.StartAsync(_lifetime.ApplicationStopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // shutting down
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "JellySuggest: starting up failed; suggestions stay empty until the daily task runs");
            }
        }));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

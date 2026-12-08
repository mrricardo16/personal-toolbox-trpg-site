using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Trpg.Multiplayer.Api.Tests.Persistence;

/// <summary>
/// Injects test configuration via <see cref="IHostBuilder.ConfigureHostConfiguration"/> before
/// <c>Program.cs</c> calls <c>WebApplication.CreateBuilder(args)</c>, so startup DI registration
/// observes test configuration without mutating process-wide environment variables.
/// </summary>
internal sealed class ConfiguredProgramWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly KeyValuePair<string, string?>[] _hostConfiguration;
    private readonly Action<IWebHostBuilder>? _configureWebHost;

    public ConfiguredProgramWebApplicationFactory(
        IEnumerable<KeyValuePair<string, string?>> hostConfiguration,
        Action<IWebHostBuilder>? configureWebHost = null)
    {
        ArgumentNullException.ThrowIfNull(hostConfiguration);
        _hostConfiguration = hostConfiguration.ToArray();
        _configureWebHost = configureWebHost;
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(_hostConfiguration));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _configureWebHost?.Invoke(builder);
    }
}

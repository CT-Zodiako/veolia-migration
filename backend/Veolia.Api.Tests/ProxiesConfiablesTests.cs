using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Veolia.Api.Infrastructure.Http;

namespace Veolia.Api.Tests;

/// <summary>
/// Only X-Forwarded-For is taken from trusted proxies. IIS ARR does not send X-Forwarded-Proto, so a client
/// could set it and change Request.Scheme; it is not enabled.
/// </summary>
public sealed class ProxiesConfiablesTests
{
    [Fact]
    public void Opciones_EnableOnlyForwardedFor()
    {
        var options = ProxiesConfiables.Opciones(new ConfigurationBuilder().Build());

        Assert.Equal(ForwardedHeaders.XForwardedFor, options.ForwardedHeaders);
    }
}

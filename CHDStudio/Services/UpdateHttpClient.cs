using System.Net.Security;
using System.Security.Authentication;

namespace CHDStudio.Services;

/// <summary>
///     Dedicated HTTP client for GitHub update checks and release-asset downloads. Unlike
///     <see cref="AppHttpClient" />, it keeps the operating system's strict certificate hostname
///     validation, because the downloaded asset is executed or replaces the running application.
/// </summary>
internal static class UpdateHttpClient
{
    private static readonly Lock Lock = new();

    /// <summary>
    ///     Gets the shared strict-TLS <see cref="HttpClient" /> used for update traffic.
    /// </summary>
    internal static HttpClient Client
    {
        get
        {
            lock (Lock)
            {
                if (ExistingClient == null)
                {
                    ExistingHandler = new SocketsHttpHandler
                    {
                        SslOptions = new SslClientAuthenticationOptions
                        {
                            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                        },
                        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
                    };
                    ExistingClient = new HttpClient(ExistingHandler)
                    {
                        Timeout = Timeout.InfiniteTimeSpan
                    };
                    ExistingClient.DefaultRequestHeaders.Add("Accept", "application/json");
                }

                return ExistingClient;
            }
        }
    }

    /// <summary>Gets the shared client once it has been created, or null.</summary>
    internal static HttpClient? ExistingClient { get; private set; }

    /// <summary>Gets the shared handler once it has been created, or null.</summary>
    internal static SocketsHttpHandler? ExistingHandler { get; private set; }

    /// <summary>Disposes the shared update client and handler.</summary>
    internal static void Dispose()
    {
        lock (Lock)
        {
            ExistingClient?.Dispose();
            ExistingClient = null;
            ExistingHandler?.Dispose();
            ExistingHandler = null;
        }
    }
}

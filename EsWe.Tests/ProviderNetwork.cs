using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

[assembly: HostingStartup(typeof(EsWe.Tests.ProviderNetwork))]

namespace EsWe.Tests;

// The catalog and art URLs are pinned in production. For the provider test only,
// resolve them to a real loopback TLS listener. This transport never constructs
// responses, touches system DNS/trust, or changes any application endpoint.
public sealed class ProviderNetwork : IHostingStartup
{
    public static X509Certificate2 LocalCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddDnsName("api.screenscraper.fr");
        names.AddDnsName("api.thegamesdb.net");
        names.AddDnsName("cdn.thegamesdb.net");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }

    public void Configure(IWebHostBuilder builder)
    {
        var host = new Uri(Environment.GetEnvironmentVariable("RETROASSEMBLY_RUN_TIME_MSLEUTH_HOST")!);
        if (!host.IsLoopback || host.Scheme != "https") throw new InvalidOperationException("Expected a local TLS provider");
        var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(
            Environment.GetEnvironmentVariable("ESWE_TEST_PROVIDER_CERT")!));
        builder.ConfigureServices(services =>
        {
            services.PostConfigure<HttpClientFactoryOptions>("mounted-metadata", options =>
            {
                options.HttpClientActions.Add(client => client.DefaultRequestHeaders.Host = "localhost");
                options.HttpMessageHandlerBuilderActions.Add(ResolveLocally);
            });
            services.PostConfigure<HttpClientFactoryOptions>("scraper", options =>
                options.HttpMessageHandlerBuilderActions.Add(ResolveLocally));
        });

        void ResolveLocally(HttpMessageHandlerBuilder chain)
        {
            using var original = (HttpClientHandler)chain.PrimaryHandler;
            chain.PrimaryHandler = new SocketsHttpHandler
            {
                AllowAutoRedirect = original.AllowAutoRedirect,
                UseCookies = original.UseCookies,
                UseProxy = false,
                AutomaticDecompression = original.AutomaticDecompression,
                SslOptions = { CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { cert }
                } },
                ConnectCallback = async (_, cancellation) =>
                {
                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(IPAddress.Loopback, host.Port, cancellation);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }
            };
        }
    }
}

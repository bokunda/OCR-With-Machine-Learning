using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace GlyphLedger.Infrastructure.Webhooks;

public sealed class BlockedAddressException() : IOException("The address is not on the public internet.");

/// <param name="Error">Null on success; otherwise as in WebhookDelivery.Error.</param>
public sealed record WebhookResult(int? StatusCode, string? Error);

/// <summary>Posts signed messages to addresses people typed in, without letting them reach anything private.</summary>
public sealed class WebhookSender(HttpClient httpClient)
{
    public const int MaxUrlLength = 500;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Only https on its usual port, so that this server cannot be used to probe others. Where the name leads is
    /// checked again at every connection.
    /// </summary>
    public static bool IsAcceptableUrl(string? url) =>
        url is { Length: <= MaxUrlLength }
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Port == 443
        && uri.UserInfo.Length == 0
        && uri.Host.Length > 0
        && (uri.HostNameType is UriHostNameType.Dns
            ? uri.Host.Contains('.')
            : IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && PublicAddress.IsPublic(address));

    /// <summary>"t=seconds,v1=hex", where hex is the HMAC-SHA256 of "seconds.body" with the webhook's secret.</summary>
    public static string Sign(string secret, long unixSeconds, string body)
    {
        var signed = $"{unixSeconds.ToString(CultureInfo.InvariantCulture)}.{body}";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signed));
        return $"t={unixSeconds.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexStringLower(hash)}";
    }

    public async Task<WebhookResult> SendAsync(
        string url, string secret, string eventName, Guid deliveryId, string body, CancellationToken ct)
    {
        // Saved addresses are checked again, in case the rules got stricter since.
        if (!IsAcceptableUrl(url))
        {
            return new WebhookResult(null, "blocked_address");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.UserAgent.ParseAdd("GlyphLedger-Webhook/1.0");
        request.Headers.Add("X-GlyphLedger-Event", eventName);
        request.Headers.Add("X-GlyphLedger-Delivery", deliveryId.ToString());
        request.Headers.Add(
            "X-GlyphLedger-Signature", Sign(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), body));

        try
        {
            // The answer's body is nobody's business here, so it is not read.
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return new WebhookResult((int)response.StatusCode, response.IsSuccessStatusCode ? null : "status");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new WebhookResult(null, "timeout");
        }
        catch (HttpRequestException ex)
        {
            return new WebhookResult(null, ex.InnerException is BlockedAddressException ? "blocked_address" : "connection");
        }
    }

    public static SocketsHttpHandler CreateHandler(Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        resolve ??= Dns.GetHostAddressesAsync;
        return new SocketsHttpHandler
        {
            // A redirect or a proxy could lead somewhere that was not checked.
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            ConnectCallback = async (context, ct) =>
            {
                // The checked address is the one connected to; looking the name up again could give another answer.
                var addresses = await resolve(context.DnsEndPoint.Host, ct);
                if (addresses.Length == 0 || !addresses.All(PublicAddress.IsPublic))
                {
                    throw new BlockedAddressException();
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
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

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace HytaleManager;

public static class NetworkInfo
{
    private static readonly string[] PublicIpServices = ["https://api.ipify.org", "https://checkip.amazonaws.com", "https://ipv4.icanhazip.com"];

    /// <summary>This PC's address on the local network: that of the adapter that leads to the router. Null without a network.</summary>
    public static IPAddress? LocalAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .Select(n => n.GetIPProperties())
        .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
        .SelectMany(p => p.UnicastAddresses).Select(a => a.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

    /// <summary>The address players on the internet reach this network at, as a web service sees it. Null if none answers.</summary>
    public static async Task<IPAddress?> PublicAddressAsync(HttpClient http)
    {
        foreach (var service in PublicIpServices)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try
            {
                if (IPAddress.TryParse((await http.GetStringAsync(service, limit.Token).ConfigureAwait(false)).Trim(), out var address)) return address;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
        }
        return null;
    }
}

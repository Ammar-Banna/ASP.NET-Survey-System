using System.Net;
using System.Net.Sockets;

namespace SurveySystem.Web.Infrastructure;

/// <summary>The address rate limits count by.</summary>
public static class ClientAddress
{
    /// <summary>
    /// IPv4: the address. IPv6: its /64 network, because one subscriber gets at least that much and could
    /// otherwise use a new address for every request.
    /// </summary>
    public static string Key(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}

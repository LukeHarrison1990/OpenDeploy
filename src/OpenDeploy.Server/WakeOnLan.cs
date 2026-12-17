using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace OpenDeploy.Server;

/// <summary>Sends Wake-on-LAN "magic packets". Tests replace it.</summary>
public interface IWakeOnLan
{
    /// <param name="macAddresses">The computer's network cards (00-11-22-33-44-55).</param>
    /// <param name="addresses">Its last known IP addresses, to reach its subnet through a router that passes directed broadcasts.</param>
    void Send(IReadOnlyList<string> macAddresses, IReadOnlyList<string> addresses);
}

/// <summary>
/// Wakes computers whose network card and BIOS allow it, by broadcasting a magic packet (the MAC
/// address 16 times) on UDP ports 9 and 7: to this network, and to the computer's own subnet.
/// </summary>
public sealed class WakeOnLan : IWakeOnLan
{
    public void Send(IReadOnlyList<string> macAddresses, IReadOnlyList<string> addresses)
    {
        ArgumentNullException.ThrowIfNull(macAddresses);
        ArgumentNullException.ThrowIfNull(addresses);
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        foreach (var a in addresses)
        {
            // A /24 directed broadcast: the usual size for a school or office subnet.
            if (IPAddress.TryParse(a, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                b[3] = 255;
                targets.Add(new IPAddress(b));
            }
        }
        using var udp = new UdpClient { EnableBroadcast = true };
        foreach (var mac in macAddresses)
        {
            var packet = Packet(mac);
            if (packet is null)
            {
                continue;
            }
            foreach (var target in targets.Distinct())
            {
                foreach (var port in new[] { 9, 7 })
                {
                    try
                    {
                        udp.Send(packet, packet.Length, new IPEndPoint(target, port));
                    }
                    catch (SocketException)
                    {
                        // Not routable from here: the other targets may still work.
                    }
                }
            }
        }
    }

    /// <summary>Six 0xFF bytes, then the MAC address 16 times. Null if the address can't be read.</summary>
    public static byte[]? Packet(string mac)
    {
        ArgumentNullException.ThrowIfNull(mac);
        var hex = mac.Replace("-", string.Empty, StringComparison.Ordinal).Replace(":", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal);
        if (hex.Length != 12 || !long.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            return null;
        }
        var bytes = Convert.FromHexString(hex);
        var packet = new byte[6 + (16 * 6)];
        Array.Fill(packet, (byte)0xFF, 0, 6);
        for (var i = 0; i < 16; i++)
        {
            bytes.CopyTo(packet, 6 + (i * 6));
        }
        return packet;
    }
}

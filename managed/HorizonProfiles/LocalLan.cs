using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Vintagestory.API.Config;
using Vintagestory.Client.NoObf;
using Vintagestory.Server;

namespace VintageStoryNX;

/// <summary>Local identities work only with an explicitly opened private LAN world.</summary>
public static class LocalLan
{
    static readonly object gate = new();
    static WeakReference<ServerConfig>? opened;
    public static void RegisterServer(ServerMain server)
    {
        if (!LocalProfiles.IsActive || server.IsDedicatedServer) return;
        lock (gate) opened = new(server.Config);
    }
    static bool Registered(ServerConfig config)
    {
        lock (gate) return LocalProfiles.IsActive && opened != null && opened.TryGetTarget(out var value) && ReferenceEquals(value, config);
    }
    public static bool VerifyPlayerAuth(ServerConfig config) => !Registered(config) && config.VerifyPlayerAuth;
    public static bool IsPrivateAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        if (b[3] is 0 or 255) return false;
        return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }
    public static bool CheckPeer(ServerMain server, ConnectedClient client)
    {
        if (!Registered(server.Config) || client.IsSinglePlayerClient) return true;
        if (client.Socket != null && IsPrivateAddress(client.Socket.RemoteEndPoint().Address)) return true;
        server.DisconnectPlayer(client, null, "Local profiles support private LAN connections only.");
        return false;
    }
    public static void CheckConnect(string address)
    {
        if (!LocalProfiles.IsActive) return;
        if (Uri.TryCreate(address.Contains("://", StringComparison.Ordinal) ? address : "tcp://" + address, UriKind.Absolute, out var uri)
            && uri.Port is -1 or >= 1 and <= 65535 && IPAddress.TryParse(uri.Host, out var ip) && IsPrivateAddress(ip)) return;
        throw new ArgumentException(Text("Локальный профиль: введите IPv4 хоста, например 192.168.1.20:42420. Для внешних серверов выберите FPlay.",
            "Local profile: enter the host IPv4 address, e.g. 192.168.1.20:42420. Use FPlay mode for public servers."));
    }
    public static bool SupportsIPv6() => !LocalProfiles.IsHorizon && Socket.OSSupportsIPv6;
    public static VintageStorySocket CreateSocket(SocketType type, ProtocolType protocol) => LocalProfiles.IsHorizon
        ? new VintageStorySocket(AddressFamily.InterNetwork, type, protocol) : new VintageStorySocket(type, protocol);
    public static void SetDualMode(VintageStorySocket socket, bool value)
    {
        if (!LocalProfiles.IsHorizon) socket.DualMode = value;
    }
    public static string ConfirmText(string original) => !LocalProfiles.IsActive ? original : Text(
        "Открыть мир для локальных профилей в одной сети? Проверка аккаунта для этой LAN-сессии отключена. Пароль мира, блокировки и ограничения игроков сохраняются. На другом устройстве откройте сетевую игру и выберите этот мир в списке.",
        "Open this world to local profiles on the same network? Account verification is off for this LAN session. World passwords, bans and player limits remain. On the other device, open Multiplayer and select this world from the list.");
    public static string InternetNotice() => Text("Локальный профиль работает только в LAN. Интернет-публикация и UPnP недоступны. Для внешних серверов перезапустите игру и выберите FPlay. Подтверждение оставит мир открытым только для LAN.",
        "Local profiles support LAN only. Internet publishing and UPnP are unavailable. Restart and choose FPlay for public servers. Confirm keeps this world open for LAN only.");
    public static string Text(string ru, string en) => Lang.CurrentLocale?.StartsWith("ru", StringComparison.OrdinalIgnoreCase) == true ? ru : en;
    [DllImport("vsnx_platform", CallingConvention=CallingConvention.Cdecl)]
    static extern int vsnx_local_ipv4([Out] byte[] output, int capacity);
    public static string LocalAddress()
    {
#if VINTAGE_ANDROID
        // Android can report cellular and VPN interfaces before Wi-Fi.
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces()
                .Where(i => i.OperationalStatus == OperationalStatus.Up &&
                    (i.Name.StartsWith("wlan", StringComparison.Ordinal) || i.Name.StartsWith("eth", StringComparison.Ordinal)))
                .OrderByDescending(i => i.Name.StartsWith("wlan", StringComparison.Ordinal)))
            {
                var local = adapter.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(ip => !IPAddress.IsLoopback(ip.Address) && IsPrivateAddress(ip.Address));
                if (local != null) return local.Address.ToString();
            }
        }
        catch (NetworkInformationException) { }
        return Text("Нет адреса Wi-Fi", "Wi-Fi address unavailable");
#else
        if (!LocalProfiles.IsHorizon) return RuntimeEnv.GetLocalIpAddress();
        var output = new byte[16];
        return vsnx_local_ipv4(output, output.Length) == 0 ? Encoding.ASCII.GetString(output, 0, Array.IndexOf(output, (byte)0)) : "Wi-Fi unavailable";
#endif
    }
}

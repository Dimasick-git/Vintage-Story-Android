using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Server;
using Vintagestory.Client;
using Vintagestory.Client.NoObf;
using Vintagestory.Server;

namespace VintageStoryNX;

public static class LocalLanDiscovery
{
    const int DiscoveryPort = 42421;
    const int RequestSize = 16;
    const int HeaderSize = RequestSize + 3;
    const int MaxNameBytes = 160;
    static ReadOnlySpan<byte> Signature => "VSLAN01!"u8;
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly System.Reflection.MethodInfo LoadScreen = typeof(ScreenManager)
        .GetMethod("LoadScreen", [typeof(GuiScreen)])!;
    static readonly System.Reflection.MethodInfo Connect = typeof(ScreenManager)
        .GetMethod("ConnectToMultiplayer", [typeof(string), typeof(string)])!;

    static readonly object HostGate = new();
    static UdpClient? listener;
    static ServerMain? host;

    // These fields belong to the game UI thread. Only the socket query uses a worker.
    static GuiScreen? browser;
    static Action? redraw;
    static CancellationTokenSource? scanning;
    static Task<World[]>? scan;
    static World[] worlds = [];
    static long nextScan;

    readonly record struct World(string Address, string Name, bool PasswordRequired);
    readonly record struct Subnet(uint Address, uint Mask)
    {
        public IPAddress Broadcast => new((long)BinaryPrimitives.ReverseEndianness(Address | ~Mask));
        public bool Contains(IPAddress ip) => (NetworkNumber(ip) & Mask) == (Address & Mask);
    }

    public static void HostOpened(ServerMain server, int gamePort)
    {
        if (!LocalProfiles.IsActive || server.IsDedicatedServer || gamePort is < 1 or > 65535) return;
        lock (HostGate)
        {
            if (ReferenceEquals(server, host) && listener != null) return;
            listener?.Dispose();
            listener = null;
            host = null;
            try
            {
                var socket = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort));
                listener = socket;
                host = server;
                string title = CleanName(server.WorldName);
                bool password = !string.IsNullOrEmpty(server.Config.Password);
                _ = Task.Run(() => ReplyAsync(socket, gamePort, title, password));
            }
            catch (SocketException error)
            {
                Console.WriteLine("LAN discovery listener unavailable: " + error.SocketErrorCode);
            }
        }
    }

    public static void HostClosed(ServerMain server)
    {
        lock (HostGate)
        {
            if (!ReferenceEquals(server, host)) return;
            listener?.Dispose();
            listener = null;
            host = null;
        }
    }

    public static void Browse(GuiScreen screen, Action refresh)
    {
        CloseBrowser();
        if (!LocalProfiles.IsActive || LocalProfiles.IsHorizon) return;
        browser = screen;
        redraw = refresh;
        scanning = new CancellationTokenSource();
        nextScan = 0;
    }

    public static void Poll(GuiScreen screen)
    {
        if (browser == null) return;
        if (!ReferenceEquals(browser, screen) || !LocalProfiles.IsActive)
        {
            CloseBrowser();
            return;
        }
        if (scan is { IsCompleted: false }) return;
        if (scan != null)
        {
            var result = scan.IsCompletedSuccessfully ? scan.Result : [];
            _ = scan.Exception;
            scan = null;
            if (!worlds.SequenceEqual(result))
            {
                worlds = result;
                redraw!();
            }
        }
        long now = Environment.TickCount64;
        if (now < nextScan) return;
        nextScan = now + 3000;
        var cancellation = scanning!.Token;
        scan = Task.Run(() => ScanAsync(cancellation));
    }

    static void CloseBrowser()
    {
        scanning?.Cancel();
        scanning?.Dispose();
        scanning = null;
        browser = null;
        redraw = null;
        scan = null;
        worlds = [];
    }

    public static void Append(List<MultiplayerServerEntry> servers, List<SavegameCellEntry> rows)
    {
        foreach (var world in worlds)
        {
            if (servers.Any(s => string.Equals(s.host, world.Address, StringComparison.OrdinalIgnoreCase))) continue;
            string title = "[LAN] " + world.Name;
            servers.Add(new MultiplayerServerEntry { index = -1, host = world.Address, name = world.Name, password = "" });
            rows.Add(new SavegameCellEntry { Title = title, DetailText = world.Address });
        }
    }

    public static bool IsDiscovered(List<MultiplayerServerEntry> servers, int index) =>
        index >= 0 && index < servers.Count && servers[index].index == -1;

    public static string Title(string original) => LocalProfiles.IsActive
        ? LocalLan.Text("Локальные миры и сохранённые серверы", "LAN worlds and saved servers") : original;

    public static string Hint(string original) => LocalProfiles.IsActive
        ? LocalLan.Text("Откройте мир для LAN на другом устройстве. Он появится здесь автоматически.",
            "Open a world to LAN on the other device. It will appear here automatically.") : original;

    public static bool EnterPassword(GuiScreen screen, List<MultiplayerServerEntry> servers, int index)
    {
        if (!IsDiscovered(servers, index)) return false;
        var entry = servers[index];
        if (!worlds.Any(w => w.Address == entry.host && w.PasswordRequired)) return false;
        var manager = screen.ScreenManager;
        LoadScreen.Invoke(manager, [new PasswordScreen(manager, screen, entry)]);
        return true;
    }

    sealed class PasswordScreen : GuiScreen
    {
        readonly GuiScreen back;
        readonly MultiplayerServerEntry world;

        public PasswordScreen(ScreenManager manager, GuiScreen back, MultiplayerServerEntry world)
            : base(manager, back)
        {
            this.back = back;
            this.world = world;
        }

        public override bool ShouldDisposePreviousScreen => false;

        public override void OnScreenLoaded()
        {
            string password = "";
            var panel = ElementBounds.FixedSize(420, 155).WithAlignment(EnumDialogArea.CenterMiddle);
            ElementComposer = ScreenManager.GuiComposers.Create("lan-password", panel)
                .AddShadedDialogBG(ElementBounds.Fill, true)
                .AddStaticText(world.name, CairoFont.WhiteSmallText(), ElementBounds.Fixed(20, 16, 380, 25))
                .AddStaticText(LocalLan.Text("Пароль мира", "World password"), CairoFont.WhiteSmallText(),
                    ElementBounds.Fixed(20, 49, 380, 20))
                .AddTextInput(ElementBounds.Fixed(20, 72, 380, 28), value => password = value, null, "password")
                .AddButton(LocalLan.Text("Назад", "Back"), OnBackPressed, ElementBounds.Fixed(20, 113, 120, 28))
                .AddButton(LocalLan.Text("Подключиться", "Join"), () =>
                    {
                        Connect.Invoke(ScreenManager, [world.host, password]);
                        return true;
                    }, ElementBounds.Fixed(260, 113, 140, 28))
                .Compose();
        }

        public override bool OnBackPressed()
        {
            LoadScreen.Invoke(ScreenManager, [back]);
            return true;
        }

        public override void Dispose() => ScreenManager.GuiComposers.Dispose("lan-password");
    }

    static async Task ReplyAsync(UdpClient socket, int gamePort, string title, bool password)
    {
        // Use addresses in the UDP envelope, never an advertised address from its payload.
        byte[] name = Encoding.UTF8.GetBytes(title);
        Subnet[] networks = [];
        long nextInterfaceCheck = 0;
        try
        {
            while (true)
            {
                var query = await socket.ReceiveAsync().ConfigureAwait(false);
                if (query.Buffer.Length != RequestSize || !query.Buffer.AsSpan(0, Signature.Length).SequenceEqual(Signature))
                    continue;
                long now = Environment.TickCount64;
                if (now >= nextInterfaceCheck)
                {
                    networks = Subnets();
                    nextInterfaceCheck = now + 3000;
                }
                if (!IsLocalPeer(query.RemoteEndPoint.Address, networks)) continue;
                byte[] response = new byte[HeaderSize + name.Length];
                query.Buffer.CopyTo(response, 0);
                BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(RequestSize), (ushort)gamePort);
                response[RequestSize + 2] = password ? (byte)1 : (byte)0;
                name.CopyTo(response, HeaderSize);
                await socket.SendAsync(response, query.RemoteEndPoint).ConfigureAwait(false);
            }
        }
        catch (ObjectDisposedException) { }
        catch (SocketException error) when (error.SocketErrorCode != SocketError.OperationAborted)
        {
            Console.WriteLine("LAN discovery listener stopped: " + error.SocketErrorCode);
        }
        catch (SocketException) { }
        finally { socket.Dispose(); }
    }

    static async Task<World[]> ScanAsync(CancellationToken cancellation)
    {
        var networks = Subnets();
        if (networks.Length == 0) return [];
        var found = new Dictionary<string, World>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(1000);
        try
        {
            using var socket = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            byte[] request = new byte[RequestSize];
            Signature.CopyTo(request);
            RandomNumberGenerator.Fill(request.AsSpan(Signature.Length));
            foreach (var broadcast in networks.Select(n => n.Broadcast).Distinct())
            {
                try { await socket.SendAsync(request, new IPEndPoint(broadcast, DiscoveryPort), timeout.Token).ConfigureAwait(false); }
                catch (SocketException) { }
            }
            while (found.Count < 32)
            {
                var reply = await socket.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (reply.Buffer.Length is <= HeaderSize or > HeaderSize + MaxNameBytes
                    || !reply.Buffer.AsSpan(0, RequestSize).SequenceEqual(request)
                    || !IsLocalPeer(reply.RemoteEndPoint.Address, networks)) continue;
                int port = BinaryPrimitives.ReadUInt16BigEndian(reply.Buffer.AsSpan(RequestSize));
                if (port == 0 || reply.Buffer[RequestSize + 2] > 1) continue;
                string name;
                try { name = CleanName(Utf8.GetString(reply.Buffer.AsSpan(HeaderSize))); }
                catch (DecoderFallbackException) { continue; }
                string address = new IPEndPoint(reply.RemoteEndPoint.Address, port).ToString();
                found[address] = new(address, name, reply.Buffer[RequestSize + 2] == 1);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
        return found.Values.OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(w => w.Address, StringComparer.Ordinal).ToArray();
    }

    static string CleanName(string title)
    {
        string name = new string((title ?? "").Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
        return name.Length != 0 ? name : LocalLan.Text("Локальный мир", "Local world");
    }

    static bool IsLocalPeer(IPAddress ip, Subnet[] networks) =>
        !IPAddress.IsLoopback(ip) && LocalLan.IsPrivateAddress(ip) && networks.Any(n => n.Contains(ip));

    static uint NetworkNumber(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());

    static Subnet[] Subnets()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                    n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(i => i.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(i.Address)
                    && LocalLan.IsPrivateAddress(i.Address) && i.IPv4Mask != null && i.PrefixLength is > 0 and < 31)
                .Select(i => new Subnet(NetworkNumber(i.Address), NetworkNumber(i.IPv4Mask)))
                .ToArray();
        }
        catch (NetworkInformationException) { return []; }
    }
}

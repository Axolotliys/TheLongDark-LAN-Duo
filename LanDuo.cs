using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using HarmonyLib;
using MelonLoader;

[assembly: MelonInfo(typeof(LanDuo.Mod), "LAN Duo", LanDuo.Mod.BuildVersion, "LAN Duo")]
[assembly: MelonGame("Hinterland", "TheLongDark")]
[assembly: MelonGame("Hinterland", "tld")]

namespace LanDuo;

public sealed class Mod : MelonMod
{
    internal const string BuildVersion = "1.8.1-preview";
    private Refresh refresh;

    public override void OnLateInitializeMelon()
    {
        var multiplayer = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "TLDMultiplayer");
        if (multiplayer == null)
        {
            LoggerInstance.Error("LAN Duo requires 13bit Multiplayer 1.1.2.");
            return;
        }

        try
        {
            var ready = new Refresh(multiplayer);
            Lan.Install(multiplayer);
            refresh = ready;
            LoggerInstance.Msg("LAN Duo active | up to 4 players | some add-on features require exactly 2 | IPv4 LAN, Radmin VPN, Tailscale | UPnP off");
            try { Link.Install(multiplayer); }
            catch (Exception e) { LoggerInstance.Error("Duo network extension unavailable: " + e); }
            try { Wildlife.Install(multiplayer); LoggerInstance.Msg("Duo wildlife active"); }
            catch (Exception e) { LoggerInstance.Error("Duo wildlife unavailable: " + e); }
            try { Wildlife.InstallTracks(multiplayer); if(Wildlife.Tracks) LoggerInstance.Msg("Duo tracks active"); }
            catch (Exception e) { LoggerInstance.Warning("Duo tracks unavailable: " + e); }
            try { Exchange.Install(multiplayer); LoggerInstance.Msg("Duo exchange active | F6 / F7"); }
            catch (Exception e) { LoggerInstance.Error("Duo exchange unavailable: " + e); }
            try { QuickPickup.Install(multiplayer); LoggerInstance.Msg("Duo pickup active"); }
            catch (Exception e) { LoggerInstance.Error("Duo pickup unavailable: " + e); }
            try { Radio.Install(multiplayer); Radio.LoadPreferences(); LoggerInstance.Msg("Duo proximity voice active | Home for settings"); }
            catch (Exception e) { LoggerInstance.Error("Duo voice unavailable: " + e); }
            try { Study.Install(multiplayer); LoggerInstance.Msg("Duo shared reading active"); }
            catch (Exception e) { LoggerInstance.Error("Duo reading unavailable: " + e); }
            try {
                SharedRest.Install(multiplayer);
                SharedRest.InstallClock(typeof(Il2Cpp.TimeOfDay),typeof(Il2Cpp.Rest));
                LoggerInstance.Msg("Duo shared sleep active");
            } catch(Exception e) { LoggerInstance.Error("Duo shared sleep unavailable: "+e); }
            try { Recovery.Install(multiplayer); LoggerInstance.Msg("Duo recovery active | F8"); }
            catch(Exception e) { LoggerInstance.Error("Duo recovery unavailable: "+e); }
            try { Rejoin.Install(multiplayer); LoggerInstance.Msg("Duo reconnect active"); }
            catch(Exception e) { LoggerInstance.Error("Duo reconnect unavailable: "+e); }
            try { JointWork.Install(multiplayer); JointWork.Buttons(); LoggerInstance.Msg("Duo work active | F9"); }
            catch(Exception e) { LoggerInstance.Error("Duo work unavailable: "+e); }
            try { GroupExtras.Install(multiplayer); }
            catch(Exception e) { LoggerInstance.Warning("Duo group extras unavailable: "+e); }
        }
        catch (Exception error)
        {
            LoggerInstance.Error("LAN Duo failed to initialize. Check the 13bit version. " + error);
        }
    }

    public override void OnUpdate()
    {
        GroupExtras.Tick();
        if (Rejoin.Enabled) Rejoin.Tick();
        if (JointWork.Enabled) JointWork.Tick();
        if (Recovery.Enabled) Recovery.Tick();
        if (SharedRest.Enabled) SharedRest.Tick();
        if (Study.Enabled) Study.Tick();
        if (Radio.Enabled) Radio.Tick();
        if (QuickPickup.Enabled) QuickPickup.Tick();
        if (Exchange.Enabled) Exchange.Tick();
        if (refresh == null) return;
        try { refresh.Tick(); }
        catch (Exception error)
        {
            refresh = null;
            LoggerInstance.Error("Extra sync refresh disabled: " + error);
        }
    }
    public override void OnGUI()
    {
        GroupExtras.Draw();
        if (Radio.Enabled) Radio.Draw();
        if (Study.Enabled) Study.Draw();
        if (Exchange.Enabled) Exchange.Draw();
    }
    public override void OnApplicationQuit() { JointWork.Reset(); Radio.Shutdown(); }
    public override void OnDeinitializeMelon() { JointWork.Reset(); Radio.Shutdown(); }
}

internal static class Api
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Static | BindingFlags.Instance;
    internal static Type Network(this Assembly assembly, string type) =>
        assembly.GetType("TLDMultiplayer.Network." + type, true);
    internal static FieldInfo Field(this Type type, string name) =>
        type.GetField(name, Flags) ?? throw new MissingFieldException(type.FullName, name);
    internal static MethodInfo Method(this Type type, string name) =>
        type.GetMethod(name, Flags) ?? throw new MissingMethodException(type.FullName, name);
}

internal static class Lan
{
    internal const string Version = "1.1.2";
    private static FieldInfo limit, endpoint, modVersion, hostAddress, advertised;
    private static MethodInfo reject;
    private static Action<string> showMessage;

    internal static void Install(Assembly multiplayer)
    {
        var info = multiplayer.GetCustomAttributesData()
            .Single(a => a.AttributeType.FullName == "MelonLoader.MelonInfoAttribute");
        if (info.ConstructorArguments[2].Value as string != Version)
            throw new NotSupportedException("Expected 13bit " + Version);

        var session = multiplayer.Network("CoopSession");
        var request = multiplayer.GetType("LiteNetLib.LiteConnectionRequest", true);
        var hello = multiplayer.Network("HelloInfo");
        var menu = multiplayer.Network("MultiplayerMenu");
        limit = session.Field("MaxPlayers");
        endpoint = request.Field("RemoteEndPoint");
        reject = request.GetMethod("Reject", Type.EmptyTypes)
            ?? throw new MissingMethodException("LiteConnectionRequest.Reject");
        modVersion = hello.Field("ModVersion");
        hostAddress = multiplayer.Network("NetworkSettings").Field("HostAddress");
        advertised = multiplayer.Network("CoopNetwork").Field("<ExternalAddress>k__BackingField");
        showMessage = menu.Method("ShowMessage").CreateDelegate<Action<string>>();
        var patches = new HarmonyLib.Harmony("lan.duo.13bit.112");
        void Before(Type type, string method, string handler) =>
            patches.Patch(type.Method(method), prefix: new HarmonyMethod(typeof(Lan).Method(handler)));
        try
        {
            Before(multiplayer.Network("CoopNetwork"), "OpenUpnp", nameof(NoMapping));
            patches.Patch(session.Method("StartHost"),
                prefix: new HarmonyMethod(typeof(Lan).Method(nameof(LimitHost))),
                postfix: new HarmonyMethod(typeof(Lan).Method(nameof(Advertise))));
            Before(session, "OnConnectionRequest", nameof(CheckPeer));
            Before(session, "Connect", nameof(CheckDestination));
            Before(menu, "ConnectNow", nameof(CheckMenuAddress));
            patches.Patch(hello.Method("IncompatibilityWith"),
                postfix: new HarmonyMethod(typeof(Lan).Method(nameof(CheckModVersion))));
        }
        catch
        {
            patches.UnpatchSelf();
            throw;
        }
    }

    private static bool NoMapping() => false;
    private static void LimitHost(object __instance) => limit.SetValue(__instance, 4);

    // The existing pause menu copies this address only when the player asks.
    private static void Advertise(int __0, bool __result)
    {
        if (!__result || __0 == 0) return;
        try
        {
            var adapters = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count > 0)
                .ThenByDescending(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.Wireless80211).ToArray();
            var vpn = adapters.SelectMany(n => n.GetIPProperties().UnicastAddresses
                    .Where(u => MatchesVpn(n.Name, n.Description, u.Address, u.Address))
                    .Select(u => u.Address))
                .OrderBy(a => a.GetAddressBytes()[0]).FirstOrDefault();
            var ip = vpn ?? adapters
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.PrefixLength is > 0 and < 32)
                .Select(u => u.Address)
                .FirstOrDefault(a => !IPAddress.IsLoopback(a) && PrivateAddress(a.GetAddressBytes()));
            advertised.SetValue(null, ip == null ? null : $"{ip}:{__0}");
        }
        catch (NetworkInformationException) { advertised.SetValue(null, null); }
    }

    private static bool CheckPeer(object __0)
    {
        if (endpoint.GetValue(__0) is IPEndPoint peer && IsLan(peer.Address)) return true;
        reject.Invoke(__0, null);
        return false;
    }

    private static bool CheckDestination(ref string __0, int __1)
    {
        if (__1 is < 1 or > 65535 || !IsLocalAddress(__0)) return false;
        // A second instance on the host can use its own advertised address even
        // when the machine's network filter drops self-directed Ethernet UDP.
        var address = IPAddress.Parse(__0);
        try
        {
            if (NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Any(u => u.Address.Equals(address)))
                __0 = IPAddress.Loopback.ToString();
        }
        catch (NetworkInformationException) { return false; }
        return true;
    }

    private static bool CheckMenuAddress()
    {
        var address = (MelonPreferences_Entry<string>)hostAddress.GetValue(null);
        if (IsLocalAddress(address.Value)) return true;
        showMessage("LAN Duo • Укажите локальный IPv4 хоста или его адрес в вашей общей сети Radmin VPN или Tailscale.");
        return false;
    }

    // 13bit already compares the build line and protocol. Additional lines
    // in the game's display string can differ between compatible clients.
    private static void CheckModVersion(object __instance, object __0, ref string __result)
    {
        if (!string.IsNullOrEmpty(__result)) return;
        if ((string)modVersion.GetValue(__instance) != (string)modVersion.GetValue(__0))
            __result = "LAN Duo: use 13bit " + Version + " on both computers";
    }

    internal static bool IsLocalAddress(string text) =>
        IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork &&
        ip.ToString() == text && IsLan(ip);

    private static bool PrivateAddress(byte[] bytes) =>
        bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
        (bytes[0] == 192 && bytes[1] == 168) || (bytes[0] == 169 && bytes[1] == 254);

    private static string Tunnel(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return null;
        var bytes = ip.GetAddressBytes();
        if (bytes[0] == 26) return "Radmin";
        if (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) return "Tailscale";
        return null;
    }

    internal static bool MatchesVpn(string name, string description, IPAddress local, IPAddress peer)
    {
        var tunnel = Tunnel(peer);
        return tunnel != null && Tunnel(local) == tunnel &&
            (name.Contains(tunnel, StringComparison.OrdinalIgnoreCase) ||
             description.Contains(tunnel, StringComparison.OrdinalIgnoreCase));
    }

    private static bool RoutedThroughVpn(IPAddress peer)
    {
        // Ask Windows which source address the route selects. UDP Connect
        // selects a route without sending a datagram or opening a TCP session.
        try
        {
            using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            route.Connect(peer, 27850);
            if (route.LocalEndPoint is not IPEndPoint source) return false;
            return NetworkInterface.GetAllNetworkInterfaces().Any(adapter =>
                adapter.OperationalStatus == OperationalStatus.Up &&
                MatchesVpn(adapter.Name, adapter.Description, source.Address, peer) &&
                adapter.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(source.Address)));
        }
        catch (SocketException) { return false; }
        catch (NetworkInformationException) { return false; }
    }

    internal static bool IsLan(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        if (Tunnel(ip) != null) return RoutedThroughVpn(ip);
        var bytes = ip.GetAddressBytes();
        if (PrivateAddress(bytes))
        {
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (var local in adapter.GetIPProperties().UnicastAddresses)
                    {
                        if (local.Address.AddressFamily == AddressFamily.InterNetwork &&
                            local.PrefixLength > 0 && SameSubnet(bytes, local.Address.GetAddressBytes(),
                                local.IPv4Mask.GetAddressBytes())) return true;
                    }
                }
            }
            catch (NetworkInformationException) { return false; }
        }
        return false;
    }

    internal static bool SameSubnet(byte[] peer, byte[] local, byte[] mask)
    {
        for (int i = 0; i < 4; i++)
            if ((peer[i] & mask[i]) != (local[i] & mask[i])) return false;
        return true;
    }
}

// Schedule the normal 13bit serializers on the next game tick. They retain their
// loading, respawn, inventory and weather-transition safeguards.
internal sealed class Refresh
{
    private readonly Func<bool> active, host, accelerated, unreachable, ready;
    private readonly Func<int> others;
    private readonly Action resendWeather;
    private readonly FieldInfo nextTime, nextWeather, nextCheck, nextOutfit, nextState;
    private bool wasReady, wasFast;

    internal Refresh(Assembly assembly)
    {
        var net = assembly.Network("CoopNetwork");
        var clock = assembly.Network("TimeWeatherSync");
        var scene = assembly.Network("World.WorldSync");
        active = net.Method("get_InSession").CreateDelegate<Func<bool>>();
        host = net.Method("get_IsHost").CreateDelegate<Func<bool>>();
        others = net.Method("get_OtherPlayerCount").CreateDelegate<Func<int>>();
        unreachable = net.Method("get_HostUnreachable").CreateDelegate<Func<bool>>();
        ready = scene.Method("get_SceneSynced").CreateDelegate<Func<bool>>();
        accelerated = clock.Method("get_HostAccelerating").CreateDelegate<Func<bool>>();
        resendWeather = clock.Method("ForceResend").CreateDelegate<Action>();
        nextTime = clock.Field("s_NextTimeSend");
        nextWeather = clock.Field("s_NextWeatherCheck");
        nextCheck = net.Field("s_NextOutfitCheck");
        nextOutfit = net.Field("s_NextOutfitResend");
        nextState = net.Field("s_NextSendTime");
    }

    internal void Tick()
    {
        bool connected = active() && others() > 0 && !unreachable() && ready();
        bool fast = connected && accelerated();
        if (connected && (!wasReady || (wasFast && !fast)))
        {
            nextState.SetValue(null, 0f);
            nextCheck.SetValue(null, 0f);
            nextOutfit.SetValue(null, 0f);
            if (host())
            {
                resendWeather();
                nextWeather.SetValue(null, 0f);
                nextTime.SetValue(null, 0f);
            }
        }
        wasReady = connected;
        wasFast = fast;
    }
}

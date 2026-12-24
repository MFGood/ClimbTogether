using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ClimbTogether.Networking.Transport
{
    public sealed class NetAdapter
    {
        public string Id, Name, Description;
        public IPAddress Address;
        public bool HasGateway, Virtual;
        public NetworkInterfaceType Type;

        public bool LinkLocal => Address.GetAddressBytes()[0] == 169 && Address.GetAddressBytes()[1] == 254;

        public string Label => $"{Name} ({Address})";

        internal int Rank =>
            (LinkLocal ? 8 : 0) + (Virtual ? 4 : 0) + (HasGateway ? 0 : 2)
            + (Type == NetworkInterfaceType.Ethernet || Type == NetworkInterfaceType.Wireless80211 || Type == NetworkInterfaceType.GigabitEthernet ? 0 : 1);
    }

    public static class NetAdapters
    {
        public const string Auto = "";

        private static readonly string[] VirtualHints =
        {
            "virtual", "vmware", "virtualbox", "vbox", "hyper-v", "vethernet", "wsl", "docker", "tailscale", "zerotier",
            "hamachi", "radmin", "wireguard", "tap-", "tap adapter", "tun", "vpn", "npcap", "loopback", "bluetooth",
        };

        public static List<NetAdapter> List()
        {
            var list = new List<NetAdapter>();
            NetworkInterface[] nics;
            try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (Exception e) { CtLog.Debug("Local: listing network adapters failed: " + e.Message); return list; }
            foreach (var n in nics)
            {
                try
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var props = n.GetIPProperties();
                    bool gateway = false;
                    foreach (var g in props.GatewayAddresses)
                        if (g.Address != null && g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) gateway = true;
                    string text = (n.Name + " " + n.Description).ToLowerInvariant();
                    bool virt = false;
                    foreach (var h in VirtualHints) if (text.Contains(h)) { virt = true; break; }
                    foreach (var ua in props.UnicastAddresses)
                    {
                        var a = ua.Address;
                        if (a == null || a.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a)) continue;
                        list.Add(new NetAdapter
                        {
                            Id = n.Id, Name = n.Name, Description = n.Description, Address = a,
                            HasGateway = gateway, Virtual = virt, Type = n.NetworkInterfaceType,
                        });
                    }
                }
                catch (Exception e) { CtLog.Debug($"Local: reading adapter '{n?.Name}' failed: {e.Message}"); }
            }
            var order = new List<NetAdapter>(list);
            list.Sort((x, y) => x.Rank != y.Rank ? x.Rank.CompareTo(y.Rank) : order.IndexOf(x).CompareTo(order.IndexOf(y)));
            return list;
        }

        public static NetAdapter BestGuess(List<NetAdapter> list = null)
        {
            list = list ?? List();
            return list.Count > 0 ? list[0] : null;
        }

        public static bool IsAuto(string key) => string.IsNullOrWhiteSpace(key) || string.Equals(key.Trim(), "auto", StringComparison.OrdinalIgnoreCase);

        public static NetAdapter Find(string key, List<NetAdapter> list = null)
        {
            if (IsAuto(key)) return null;
            key = key.Trim();
            list = list ?? List();
            foreach (var a in list) if (a.Address.ToString() == key) return a;
            foreach (var a in list) if (string.Equals(a.Id, key, StringComparison.OrdinalIgnoreCase)) return a;
            foreach (var a in list) if (string.Equals(a.Name, key, StringComparison.OrdinalIgnoreCase)) return a;
            return null;
        }

        public static string KeyOf(NetAdapter a, List<NetAdapter> list)
        {
            if (a == null) return Auto;
            foreach (var o in list) if (o != a && string.Equals(o.Name, a.Name, StringComparison.OrdinalIgnoreCase)) return a.Address.ToString();
            return a.Name;
        }
    }
}

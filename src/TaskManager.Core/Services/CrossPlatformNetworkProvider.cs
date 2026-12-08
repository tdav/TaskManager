using System.Net.NetworkInformation;
using TaskManager.Core.Interfaces;
using TaskManager.Core.Localization;
using TaskManager.Core.Models;

namespace TaskManager.Core.Services;

public sealed class CrossPlatformNetworkProvider : INetworkProvider
{
    public IReadOnlyList<NetworkAdapterRawSample> GetNetworkAdapters()
    {
        var list = new List<NetworkAdapterRawSample>();
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return list;
        }

        foreach (var nic in interfaces)
        {
            try
            {
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceStatistics stats;
                try
                {
                    stats = nic.GetIPStatistics();
                }
                catch
                {
                    continue;
                }

                long speed = nic.Speed;
                if (speed <= 0 && OperatingSystem.IsLinux())
                {
                    speed = ReadLinuxSysfsLinkSpeedBits(nic.Name);
                }
                if (speed <= 0 && nic.OperationalStatus == OperationalStatus.Up)
                {
                    // Virtual / Wi-Fi / WSL adapters often report -1; default nominal 1 Gbps
                    speed = 1_000_000_000L;
                }

                bool isUp = nic.OperationalStatus == OperationalStatus.Up;
                var loc = Localizer.Instance;
                var stateText = isUp ? loc["Net_Connected"] : loc["Net_Disconnected"];

                long nonUnicastRecv = SafeStat(() => stats.NonUnicastPacketsReceived);
                long nonUnicastSent = 0;
                if (!OperatingSystem.IsLinux())
                {
                    try { nonUnicastSent = stats.NonUnicastPacketsSent; }
                    catch { }
                }
                if (OperatingSystem.IsLinux() && nonUnicastRecv == 0)
                {
                    nonUnicastRecv = ReadLinuxMulticastPackets(nic.Name);
                }

                list.Add(new NetworkAdapterRawSample
                {
                    AdapterId = string.IsNullOrEmpty(nic.Id) ? nic.Name : nic.Id,
                    AdapterName = nic.Name,
                    AdapterDescription = string.IsNullOrWhiteSpace(nic.Description) ? nic.Name : nic.Description,
                    LinkSpeedBitsPerSec = Math.Max(0, speed),
                    IsOperational = isUp,
                    StateText = stateText,
                    BytesSent = Math.Max(0, SafeStat(() => stats.BytesSent)),
                    BytesReceived = Math.Max(0, SafeStat(() => stats.BytesReceived)),
                    UnicastsSent = Math.Max(0, SafeStat(() => stats.UnicastPacketsSent)),
                    UnicastsReceived = Math.Max(0, SafeStat(() => stats.UnicastPacketsReceived)),
                    NonUnicastsSent = Math.Max(0, nonUnicastSent),
                    NonUnicastsReceived = Math.Max(0, nonUnicastRecv)
                });
            }
            catch
            {
                // Skip faulty virtual interface
            }
        }

        return list;
    }

    private static long SafeStat(Func<long> getter)
    {
        try { return getter(); }
        catch { return 0; }
    }

    private static long ReadLinuxSysfsLinkSpeedBits(string ifaceName)
    {
        try
        {
            var path = $"/sys/class/net/{ifaceName}/speed";
            if (File.Exists(path) && long.TryParse(File.ReadAllText(path).Trim(), out var mbps) && mbps > 0)
                return mbps * 1_000_000L;
        }
        catch { }
        return 0;
    }

    private static long ReadLinuxMulticastPackets(string ifaceName)
    {
        try
        {
            var path = $"/sys/class/net/{ifaceName}/statistics/multicast";
            if (File.Exists(path) && long.TryParse(File.ReadAllText(path).Trim(), out var pkts) && pkts > 0)
                return pkts;
        }
        catch { }
        return 0;
    }
}

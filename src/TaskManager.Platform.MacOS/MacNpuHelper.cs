using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace TaskManager.Platform.MacOS;

// The bundle's one Native AOT executable has a separate, non-UI launchd entry point.
// The socket is created by launchd. Clients cannot supply commands, paths or arguments.
[SupportedOSPlatform("macos")]
public static class MacNpuHelper
{
    public const string Argument = "--npu-telemetry-helper";
    internal const string SocketPath = "/var/run/com.github.tdav.taskmanager.ane.sock";
    private const string Plist = "com.github.tdav.taskmanager.ane.plist";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    internal static bool Configure(bool enabled)
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(13)) return false;
        if (!NativeLibrary.TryLoad("/System/Library/Frameworks/ServiceManagement.framework/ServiceManagement", out var library))
            return false;
        try
        {
            var serviceClass = objc_getClass("SMAppService");
            var name = StringMessage(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), Plist);
            var service = Message(serviceClass, sel_registerName("daemonServiceWithPlistName:"), name);
            if (service == 0) return false;
            nint status = Get(service, sel_registerName("status"));
            if (!enabled)
                return status is 0 or 3 || Change(service, sel_registerName("unregisterAndReturnError:"), 0) != 0;
            if (status == 1) return true;
            if (status != 2 && Change(service, sel_registerName("registerAndReturnError:"), 0) == 0)
                return false;
            if (Get(service, sel_registerName("status")) == 2)
                Send(serviceClass, sel_registerName("openSystemSettingsLoginItems"));
            return true;
        }
        finally { NativeLibrary.Free(library); }
    }

    public static void Run()
    {
        if (geteuid() != 0 || launch_activate_socket("Telemetry", out var handles, out var count) != 0) return;
        if (count != 1) { free(handles); return; }
        int fd = Marshal.ReadInt32(handles);
        free(handles);
        using var listener = new Socket(new SafeSocketHandle(fd, ownsHandle: true));
        listener.Listen(4);
        while (listener.Poll(12_000_000, SelectMode.SelectRead))
        {
            try
            {
                using var connection = listener.Accept();
                connection.SendTimeout = 1000;
                var info = new ProcessStartInfo("/usr/bin/powermetrics", "-s ane_power -i 1000 -n 1")
                {
                    UseShellExecute = false, RedirectStandardOutput = true
                };
                info.Environment.Clear();
                info.Environment["LC_ALL"] = "C";
                using var tool = Process.Start(info);
                if (tool == null) return;
                var output = tool.StandardOutput.ReadToEndAsync();
                if (!tool.WaitForExit(5000))
                {
                    tool.Kill();
                    return;
                }
                if (tool.ExitCode != 0) return;
                var (watts, mhz) = MacNpuPowerClient.Parse(output.GetAwaiter().GetResult());
                var line = FormattableString.Invariant($"{watts}|{mhz}");
                connection.Send(Encoding.ASCII.GetBytes(line));
            }
            catch (SocketException) { /* The GUI may have exited while sampling. */ }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { return; }
        }
    }

    [DllImport("libSystem.B.dylib")] private static extern uint geteuid();
    [DllImport("libSystem.B.dylib")] private static extern int launch_activate_socket(string name, out nint handles, out nuint count);
    [DllImport("libSystem.B.dylib")] private static extern void free(nint memory);
    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint StringMessage(nint obj, nint sel, string text);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Message(nint obj, nint sel, nint value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte Change(nint obj, nint sel, nint error);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Get(nint obj, nint sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Send(nint obj, nint sel);
}

internal sealed class MacNpuPowerClient
{
    private Task<(double? Watts, double? MHz)>? pending;
    private (double? Watts, double? MHz) last;
    private long started;

    [SupportedOSPlatform("macos")]
    public (double? Watts, double? MHz) Latest(bool enabled)
    {
        if (!enabled)
        {
            pending = null;
            return last = default;
        }
        if (pending is { IsCompleted: true })
        {
            last = Stopwatch.GetElapsedTime(started).TotalSeconds < 10 && pending.IsCompletedSuccessfully
                ? pending.Result : default;
            pending = null;
        }
        if (pending is null)
        {
            started = Stopwatch.GetTimestamp();
            pending = ReadAsync();
        }
        return last;
    }

    [SupportedOSPlatform("macos")]
    private static async Task<(double?, double?)> ReadAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await client.ConnectAsync(new UnixDomainSocketEndPoint(MacNpuHelper.SocketPath), timeout.Token);
            byte[] bytes = new byte[80];
            int count = 0;
            while (count < bytes.Length)
            {
                int n = await client.ReceiveAsync(bytes.AsMemory(count), SocketFlags.None, timeout.Token);
                if (n == 0) break;
                count += n;
            }
            string[] fields = Encoding.ASCII.GetString(bytes, 0, count).Split('|');
            return fields.Length == 2 ? (Number(fields[0]), Number(fields[1])) : default;
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
        {
            return default;
        }
    }

    private static double? Number(string text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
           && double.IsFinite(value) && value >= 0 ? value : null;

    internal static (double? Watts, double? MHz) Parse(string output)
    {
        double? total = null, sum = null;
        var frequencies = new List<double>();
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("ANE ", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            string[] parts = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || Number(parts[0]) is not double value) continue;
            string label = line[..colon];
            if (parts[1] == "MHz" && label.EndsWith("frequency", StringComparison.OrdinalIgnoreCase))
                frequencies.Add(value);
            if (parts[1] == "mW" && label.EndsWith(" Power", StringComparison.Ordinal))
            {
                if (label == "ANE Power") total = value;
                else sum = (sum ?? 0) + value;
            }
        }
        return ((total ?? sum) / 1000, frequencies.Count > 0 ? frequencies.Average() : null);
    }
}

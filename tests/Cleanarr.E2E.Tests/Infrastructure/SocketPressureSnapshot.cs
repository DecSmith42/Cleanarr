using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     A one-line summary of socket and memory pressure on the machine, taken when Chromium reports
///     <c>net::ERR_NO_BUFFER_SPACE</c>. On Windows that is Winsock running out of buffers, which is either ephemeral-port
///     exhaustion or kernel memory pressure. The counts tell the two apart. Only numbers are recorded: no addresses,
///     ports, process names beyond Chromium's, or machine details, because test output is published.
/// </summary>
internal static class SocketPressureSnapshot
{
    private static readonly TimeSpan NetshTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The marker Chromium uses for the failure this snapshot explains.</summary>
    public const string NoBufferSpace = "ERR_NO_BUFFER_SPACE";

    /// <summary>Builds the summary. Never throws: a part that cannot be read is reported as unavailable.</summary>
    public static string Capture()
    {
        // The volatile counts first: the netsh query can take seconds, and transient pressure may clear meanwhile.
        var tcp = Describe(DescribeTcp);
        var memory = Describe(DescribeMemory);
        var chromium = Describe(DescribeChromium);
        var ports = Describe(DescribeDynamicPortRange);

        return new StringBuilder("Socket pressure snapshot:")
            .Append($" tcp: {tcp};")
            .Append($" dynamic ports: {ports};")
            .Append($" memory: {memory};")
            .Append($" chromium: {chromium};")
            .ToString();
    }

    private static string Describe(Func<string> describe)
    {
        try
        {
            return describe();
        }
        catch (Exception exception)
        {
            return $"unavailable ({exception.GetType().Name})";
        }
    }

    private static string DescribeTcp()
    {
        var properties = IPGlobalProperties.GetIPGlobalProperties();

        var listeners = properties
            .GetActiveTcpListeners()
            .Length;

        var counts = properties
            .GetActiveTcpConnections()
            .GroupBy(connection => connection.State)
            .OrderByDescending(group => group.Count())
            .Select(group => $"{group.Key}={group.Count().ToString(CultureInfo.InvariantCulture)}")
            .Append($"Listen={listeners.ToString(CultureInfo.InvariantCulture)}");

        return string.Join(' ', counts);
    }

    // Windows only. The runner's range may differ from the default 49152-65535, and a small range exhausts sooner.
    private static string DescribeDynamicPortRange()
    {
        if (!OperatingSystem.IsWindows())
            return "n/a";

        using var process = Process.Start(new ProcessStartInfo("netsh", "int ipv4 show dynamicport tcp")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;

        var output = process.StandardOutput.ReadToEndAsync();

        if (!process.WaitForExit(NetshTimeout) || !output.Wait(NetshTimeout))
        {
            process.Kill();

            return "timed out";
        }

        // Keep only the two numbers, so nothing else from the command can reach the log.
        var numbers = output
            .Result
            .Split('\n')
            .Select(line => line.Split(':', 2))
            .Where(parts => parts.Length == 2 && int.TryParse(parts[1].Trim(), CultureInfo.InvariantCulture, out _))
            .Select(parts => parts[1].Trim())
            .ToList();

        return numbers.Count == 2
            ? $"start={numbers[0]} count={numbers[1]}"
            : "unparsed";
    }

    private static string DescribeMemory()
    {
        if (!OperatingSystem.IsWindows())
            return $"process GC heap={MiB(GC.GetTotalMemory(false))}";

        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };

        if (!GlobalMemoryStatusEx(ref status))
            return $"unavailable (error {Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture)})";

        return $"load={status.MemoryLoad.ToString(CultureInfo.InvariantCulture)}% " +
               $"physical free={MiB(status.AvailablePhysical)}/{MiB(status.TotalPhysical)} " +
               $"commit free={MiB(status.AvailablePageFile)}/{MiB(status.TotalPageFile)}";
    }

    private static string DescribeChromium()
    {
        var processes = Process
            .GetProcesses()
            .Where(process => process.ProcessName.StartsWith("chrome", StringComparison.OrdinalIgnoreCase))
            .ToList();

        try
        {
            var handles = processes.Sum(SafeHandleCount);

            return $"processes={processes.Count.ToString(CultureInfo.InvariantCulture)} " +
                   $"handles={handles.ToString(CultureInfo.InvariantCulture)} " +
                   $"test process handles={SafeHandleCount(Process.GetCurrentProcess()).ToString(CultureInfo.InvariantCulture)}";
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    private static long SafeHandleCount(Process process)
    {
        try
        {
            return process.HandleCount;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    private static string MiB(ulong bytes) =>
        $"{(bytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture)}MiB";

    private static string MiB(long bytes) =>
        MiB((ulong)Math.Max(bytes, 0));

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }
}

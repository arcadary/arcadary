using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Arcadary.Core;

internal static class LanHostnameLookup
{
    // SteamOS can synthesize its own name even when the LAN has no such record.
    internal static async Task<IPAddress[]> ResolveAsync(string name, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
            return [];

        if (name.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return await QueryAsync(name, "mdns-ipv4", cancellationToken).ConfigureAwait(false);

        var answer = await QueryAsync(name, "dns", cancellationToken).ConfigureAwait(false);
        if (answer.Length != 0)
            return answer;

        foreach (var domain in SearchDomains())
        {
            answer = await QueryAsync($"{name}.{domain}", "dns", cancellationToken).ConfigureAwait(false);
            if (answer.Length != 0)
                return answer;
        }
        return [];
    }

    private static string[] SearchDomains()
    {
        try
        {
            var search = File.ReadLines("/etc/resolv.conf")
                .Select(line => line.Split('#', 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .LastOrDefault(fields => fields.Length > 1 && fields[0] is "search" or "domain");
            return search is null ? [] : search[1..].Where(name => Uri.CheckHostName(name) == UriHostNameType.Dns).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return []; }
    }

    private static async Task<IPAddress[]> QueryAsync(string name, string protocol, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("/usr/bin/resolvectl")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[] { "-4", "--synthesize=no", "--cache=no", "--legend=no", $"--protocol={protocol}", "query", "--", name })
            start.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return [];
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
                await Task.WhenAll(output, process.StandardError.ReadToEndAsync(cancellationToken),
                    process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
                return process.ExitCode == 0 ? ReadAddresses(await output.ConfigureAwait(false)) : [];
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                throw;
            }
        }
        catch (Win32Exception) { return []; }
    }

    internal static IPAddress[] ReadAddresses(string output) => output
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(word => IPAddress.TryParse(word, out var address) && address.AddressFamily == AddressFamily.InterNetwork &&
            address.ToString() == word ? address : null)
        .OfType<IPAddress>()
        .ToArray();
}

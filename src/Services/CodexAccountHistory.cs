using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TokenBar.Services;

internal static class CodexAccountHistory
{
    public static async Task<long[]?> ReadAsync(DateTime today)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var server = Process.Start(new ProcessStartInfo("codex.exe", "app-server")
        {
            WorkingDirectory = Paths.Home,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        })!;
        server.ErrorDataReceived += (_, _) => { };
        server.BeginErrorReadLine();
        try
        {
            var input = server.StandardInput;
            await input.WriteLineAsync("""{"id":1,"method":"initialize","params":{"clientInfo":{"name":"TokenBar","version":"0.1.0"}}}""");
            while (await server.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                using var message = JsonDocument.Parse(line);
                var root = message.RootElement;
                if (root.Prop("id") is not { ValueKind: JsonValueKind.Number } id) continue;
                if (root.Prop("error") != null) return null;
                if (id.GetInt32() == 1)
                {
                    await input.WriteLineAsync("""{"method":"initialized"}""");
                    await input.WriteLineAsync("""{"id":2,"method":"account/usage/read"}""");
                }
                if (id.GetInt32() == 2) return MonthlyTokens(root.Prop("result"), today);
            }
            return null;
        }
        finally
        {
            server.StandardInput.Close();
            if (!server.WaitForExit(1000)) server.Kill();
        }
    }

    internal static long[]? MonthlyTokens(JsonElement? result, DateTime today)
    {
        if (result.Prop("dailyUsageBuckets") is not { ValueKind: JsonValueKind.Array } buckets) return null;
        var tokens = new long[today.Day];
        foreach (var bucket in buckets.EnumerateArray())
        {
            if (!DateTime.TryParseExact(bucket.Str("startDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) ||
                bucket.Prop("tokens") is not { ValueKind: JsonValueKind.Number } count ||
                !count.TryGetInt64(out long value) || value < 0) return null;
            if (date.Year == today.Year && date.Month == today.Month && date.Day <= today.Day)
                tokens[date.Day - 1] = value;
        }
        return tokens;
    }
}

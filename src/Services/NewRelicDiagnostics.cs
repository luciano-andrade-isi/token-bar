using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using TokenBar.Providers;

namespace TokenBar.Services;

internal static class NewRelicDiagnostics
{
    private const string ProbeMetric = "tokenbar.connection.test";

    public static async Task CheckAsync(NewRelicSettings settings, IProgress<string> status, CancellationToken ct)
    {
        var history = await NewRelicHistory.ReadMonthAsync(settings, DateTime.Today, ct);
        var sources = history?.DayModels.SelectMany(day => day).Select(model => model.Origin)
            .Distinct().OrderBy(name => name);
        string summary = sources == null
            ? "Consulta OK · Sem métricas do Claude neste mês."
            : $"Consulta OK · Origens no mês: {string.Join(", ", sources)}.";
        status.Report(summary + "\nVerificando o envio deste PC…");

        var settingsPath = ClaudeProvider.SettingsPath;
        if (!File.Exists(settingsPath))
        {
            status.Report(summary + "\nEnvio local não configurado. Consulte o guia.");
            return;
        }
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(settingsPath, ct),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var env = doc.RootElement.Prop("env");
        var endpoint = settings.Europe ? "https://otlp.eu01.nr-data.net/v1/metrics" : "https://otlp.nr-data.net/v1/metrics";
        if (env.Str("CLAUDE_CODE_ENABLE_TELEMETRY") != "1" ||
            env.Str("OTEL_METRICS_EXPORTER")?.Split(',').Contains("otlp") != true)
        {
            status.Report(summary + "\nEnvio OTLP desativado no Claude deste PC.");
            return;
        }
        if (env.Str("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT") != endpoint)
        {
            status.Report(summary + "\nConfira o endereço de envio e a região no settings.json do Claude.");
            return;
        }
        var headers = env.Str("OTEL_EXPORTER_OTLP_METRICS_HEADERS") ?? env.Str("OTEL_EXPORTER_OTLP_HEADERS");
        var license = headers?.Split(',').Select(header => header.Trim())
            .FirstOrDefault(header => header.StartsWith("api-key=", StringComparison.OrdinalIgnoreCase))?[8..];
        if (string.IsNullOrWhiteSpace(license) || license.StartsWith("NRAK-", StringComparison.OrdinalIgnoreCase))
        {
            status.Report(summary + "\nO Claude deste PC precisa de uma License key de envio.");
            return;
        }

        var probeId = Guid.NewGuid().ToString("N");
        try
        {
            await SendProbeAsync(endpoint, license, probeId, ct);
            status.Report(summary + "\nEnvio aceito · Aguardando confirmação na conta…");
            var query = $"FROM Metric SELECT count(*) AS received WHERE metricName = '{ProbeMetric}' " +
                $"AND tokenbar.probe = '{probeId}' SINCE 10 minutes ago";
            foreach (var seconds in new[] { 2, 4, 6, 8, 10 })
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), ct);
                var result = await NewRelicHistory.QueryAsync(settings, query, ct);
                if (NewRelicHistory.Results(result).EnumerateArray().Any(row => row.Num("received") > 0))
                {
                    status.Report(summary + "\nEnvio deste PC confirmado na mesma conta.");
                    return;
                }
            }
            status.Report(summary + "\nEnvio aceito, mas ainda não localizado na conta. Confira a License key ou tente mais tarde.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            status.Report(summary + "\nEnvio recusado. Confira a License key do Claude.");
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            status.Report(summary + "\nFalha ao validar o envio. Confira a conexão e a configuração do Claude.");
        }
    }

    // A métrica de diagnóstico é independente de claude_code.token.usage.
    private static async Task SendProbeAsync(string endpoint, string license, string probeId, CancellationToken ct)
    {
        var point = new
        {
            timeUnixNano = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000).ToString(),
            asInt = "1",
            attributes = new[] { new { key = "tokenbar.probe", value = new { stringValue = probeId } } },
        };
        var metric = new { name = ProbeMetric, gauge = new { dataPoints = new[] { point } } };
        var scope = new { scope = new { name = "TokenBar" }, metrics = new[] { metric } };
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { resourceMetrics = new[] { new { scopeMetrics = new[] { scope } } } }),
        };
        request.Headers.Add("api-key", license);
        using var response = await Http.Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(body)) return;
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.Prop("partialSuccess").Num("rejectedDataPoints") > 0)
            throw new InvalidDataException("Métrica de teste recusada");
    }
}

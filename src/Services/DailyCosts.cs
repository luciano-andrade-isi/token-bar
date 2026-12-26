using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using TokenBar.Models;

namespace TokenBar.Services;

internal static class DailyCosts
{
    private static readonly SemaphoreSlim RateLock = new(1, 1);
    private static DateTime _rateDate;
    private static Dictionary<DateTime, decimal> _rates = new();

    public static async Task ApplyAsync(TokenHistory history, string provider)
    {
        var today = history.Start.AddDays(history.Daily.Length - 1);
        var rates = await RatesAsync(today);
        for (int i = 0; i < history.Daily.Length; i++)
        {
            var models = history.DayModels[i];
            if (models.Count == 0) continue;
            var usd = history.DailyCostUsd[i] ?? EstimateUsd(models, provider);
            if (usd.HasValue && rates.TryGetValue(history.Start.AddDays(i), out var rate))
                history.DailyCostBrl[i] = usd.Value * rate;
        }
    }

    private static async Task<Dictionary<DateTime, decimal>> RatesAsync(DateTime today)
    {
        await RateLock.WaitAsync();
        try
        {
            if (_rateDate == today) return _rates;
            var start = new DateTime(today.Year, today.Month, 1).AddDays(-10);
            var url = "https://api.bcb.gov.br/dados/serie/bcdata.sgs.1/dados?formato=json" +
                $"&dataInicial={start:dd'/'MM'/'yyyy}&dataFinal={today:dd'/'MM'/'yyyy}";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var data = await Http.Client.GetFromJsonAsync<JsonElement>(url, timeout.Token);
            var rates = new Dictionary<DateTime, decimal>();
            foreach (var row in data.EnumerateArray())
            {
                if (DateTime.TryParseExact(row.Str("data"), "dd/MM/yyyy", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date) &&
                    decimal.TryParse(row.Str("valor"), NumberStyles.Number, CultureInfo.InvariantCulture,
                        out var rate) && rate > 0)
                    rates[date] = rate;
            }
            // Fins de semana, feriados e dias ainda sem fechamento usam a última cotação publicada.
            for (var day = start.AddDays(1); day <= today; day = day.AddDays(1))
                if (!rates.ContainsKey(day) && rates.TryGetValue(day.AddDays(-1), out var previous))
                    rates[day] = previous;
            if (rates.Count > 0)
            {
                _rates = rates;
                _rateDate = today;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Cotação do dólar: " + ex.GetType().Name);
        }
        finally { RateLock.Release(); }
        return _rates;
    }

    private static decimal? EstimateUsd(List<ModelTokens> models, string provider)
    {
        decimal total = 0;
        foreach (var model in models)
        {
            var usage = model.Usage;
            var name = model.Model.ToLowerInvariant();
            if (provider == "codex" && name == "codex-auto-review") continue;
            // USD por milhão de tokens. Tarifas padrão para registros sem custo informado.
            (decimal input, decimal output, decimal read)? rates = name switch
            {
                "gpt-6.3-astra" or "gpt-6.2-astra" => (8, 40, 0.40m),
                "gpt-6-astra" => (10, 50, 1),
                "gpt-6.2-sol" or "gpt-6.2-sol-work" or "gpt-6.1-sol" => (2, 10, 0.10m),
                "gpt-6-sol" => (2, 10, 0.20m),
                "gpt-6.1-terra" => (1, 5, 0.05m),
                "gpt-6-luna" => (0.10m, 0.50m, 0.01m),
                "gpt-5.6-sol" => (4, 20, 0.40m),
                "gpt-5.6-luna" => (0.20m, 1.20m, 0.02m),
                "gpt-5.3-codex" => (1.75m, 14, 0.175m),
                "claude-opus-5-6" or "claude-opus-5-5" => (4, 20, 0.20m),
                "claude-opus-5" or "claude-opus-4-8" or "claude-opus-4-7" or "claude-opus-4-6" => (5, 25, 0.50m),
                "claude-sonnet-5-6" or "claude-sonnet-5-5" => (2, 10, 0.10m),
                "claude-sonnet-5" => (2, 10, 0.20m),
                "claude-sonnet-4-6" or "claude-sonnet-4-5" => (3, 15, 0.30m),
                "claude-haiku-5-5" => (0.10m, 0.50m, 0.01m),
                "claude-haiku-4-5" => (1, 5, 0.10m),
                "claude-fable-5-2" => (8, 40, 0.20m),
                "claude-fable-5-1" => (10, 50, 0.25m),
                "gemini-4-carbon" => (4, 20, 0.20m),
                "gemini-4-hydrogen" or "gemini-helium" => (1.50m, 7.50m, 0.075m),
                "gemini-4-neon" => (3, 15, 0.15m),
                _ => null,
            };
            if (rates is not { } price || usage.Output is not { } output || usage.CacheRead is not { } read)
                return null;
            // No Codex a escrita de cache já é cobrada como entrada. Claude e Copilot têm tarifa própria.
            var write = provider == "codex" ? 0 : usage.CacheWrite;
            if (write == null || usage.Tokens < output + write) return null;
            total += (usage.Tokens - output) * price.input + output * price.output +
                read * price.read + write.Value * price.input * 0.25m;
        }
        return total / 1_000_000m;
    }
}

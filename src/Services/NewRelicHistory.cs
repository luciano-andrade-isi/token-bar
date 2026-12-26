using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using TokenBar.Models;

namespace TokenBar.Services;

internal static class NewRelicHistory
{
    public static Task<TokenHistory?> ReadAsync(NewRelicSettings settings, DateTime today) =>
        ReadMonthAsync(settings, today, CancellationToken.None);

    internal static async Task<TokenHistory?> ReadMonthAsync(NewRelicSettings settings, DateTime today, CancellationToken ct)
    {
        var start = new DateTime(today.Year, today.Month, 1);
        var since = new DateTimeOffset(start).ToUnixTimeMilliseconds();
        var until = new DateTimeOffset(today.Date.AddDays(1)).ToUnixTimeMilliseconds();
        var zone = TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana) ? iana : TimeZoneInfo.Local.Id;
        // O Claude Desktop pode substituir os atributos OTEL do usuário. Nesse caso,
        // use a última origem registrada pelo mesmo identificador local do Claude.
        var range = $"SINCE {since} UNTIL {until} WITH TIMEZONE '{zone}'";
        const string origin = "if(tokenbar.device IS NOT NULL, tokenbar.device, " +
            "if(resolvedDevice IS NOT NULL, resolvedDevice, 'PC sem nome'))";
        var nrql = "FROM Metric LEFT JOIN (FROM Metric SELECT latest(tokenbar.device) AS resolvedDevice " +
            "WHERE metricName = 'claude_code.token.usage' AND tokenbar.device IS NOT NULL " +
            $"FACET user.id {range} LIMIT MAX) ON user.id " +
            "SELECT sum(claude_code.token.usage) AS tokens WHERE metricName = 'claude_code.token.usage' " +
            "AND (tokenbar.device IS NOT NULL OR service.name = 'claude-code-desktop') " +
            $"FACET dayOfMonthOf(timestamp, numeric), model, type, {origin} {range} LIMIT MAX";
        var history = Parse(await QueryAsync(settings, nrql, ct), today);
        if (history == null) return null;

        // O Claude calcula o custo por chamada, incluindo o cache e a tarifa do modelo.
        var costs = "FROM Metric SELECT sum(claude_code.cost.usage) AS usd " +
            "WHERE metricName = 'claude_code.cost.usage' " +
            "AND (tokenbar.device IS NOT NULL OR service.name = 'claude-code-desktop') " +
            $"FACET dayOfMonthOf(timestamp, numeric) {range} LIMIT MAX";
        try
        {
            var rows = Results(await QueryAsync(settings, costs, ct));
            foreach (var row in rows.EnumerateArray())
            {
                int day = (int)(row.Num("facet") ?? 0) - 1;
                if (day >= 0 && day < today.Day && row.Prop("usd") is { ValueKind: JsonValueKind.Number } usd &&
                    usd.TryGetDecimal(out var amount) && amount >= 0)
                    history.DailyCostUsd[day] = amount;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Write("New Relic custo: " + ex.GetType().Name);
        }
        return history;
    }

    internal static async Task<JsonElement> QueryAsync(NewRelicSettings settings, string nrql, CancellationToken ct)
    {
        var endpoint = settings.Europe ? "https://api.eu.newrelic.com/graphql" : "https://api.newrelic.com/graphql";
        const string query = """
            query($account: Int!, $nrql: Nrql!) {
              actor { account(id: $account) { nrql(query: $nrql) { results } } }
            }
            """;
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { query, variables = new { account = settings.AccountId, nrql } }),
        };
        request.Headers.Add("API-Key", settings.ReadUserKey());
        using var response = await Http.Client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var result = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return result.RootElement.Clone();
    }

    internal static JsonElement Results(JsonElement root)
    {
        if (root.Prop("errors") != null ||
            root.Prop("data").Prop("actor").Prop("account").Prop("nrql").Prop("results") is not
                { ValueKind: JsonValueKind.Array } rows || rows.GetArrayLength() >= 5000)
            throw new InvalidDataException("Resposta incompleta do New Relic");
        return rows;
    }

    internal static TokenHistory? Parse(JsonElement root, DateTime today)
    {
        var rows = Results(root);
        if (rows.GetArrayLength() == 0) return null;

        var history = new TokenHistory(today) { HasCallCounts = false };
        foreach (var row in rows.EnumerateArray())
        {
            var facet = row.GetProperty("facet");
            // O NerdGraph serializa facetas numéricas como texto e somas como decimais.
            var day = (int)(Json.AsNumber(facet[0]) ?? 0) - 1;
            var model = facet[1].GetString();
            var type = facet[2].GetString();
            var device = facet[3].GetString();
            var amount = row.GetProperty("tokens").GetDecimal();
            var tokens = (long)amount;
            if (day < 0 || day >= today.Day || tokens < 0 || tokens != amount ||
                string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(device))
                throw new InvalidDataException("Métrica inválida");
            var usage = type switch
            {
                "input" => new TokenCounts(tokens, 0, 0, tokens, 0),
                "output" => new TokenCounts(tokens, 0, 0, 0, tokens),
                "cacheCreation" => new TokenCounts(tokens, 0, tokens, 0, 0),
                "cacheRead" => new TokenCounts(0, tokens, 0, 0, 0),
                _ => throw new InvalidDataException("Tipo de token desconhecido"),
            };
            history.AddUsage(day, model, usage, 0, device);
        }
        history.SortModels();
        int first = Array.FindIndex(history.DayModels, day => day.Count > 0) + 1;
        history.Source = $"New Relic · desde {first:00}/{today.Month:00}";
        return history;
    }
}

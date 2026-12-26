namespace TokenBar.Models;

/// <summary>O total inclui a escrita de cache. Campos ausentes no log ficam indisponíveis.</summary>
public readonly record struct TokenCounts(long Tokens, long? CacheRead, long? CacheWrite, long? Input, long? Output)
{
    public static TokenCounts Zero => new(0, 0, 0, 0, 0);
    public long? Uncached => Input + Output;
    public long? Cache => CacheRead + CacheWrite;

    public static TokenCounts operator +(TokenCounts a, TokenCounts b) =>
        new(a.Tokens + b.Tokens, a.CacheRead + b.CacheRead, a.CacheWrite + b.CacheWrite,
            a.Input + b.Input, a.Output + b.Output);
}

/// <summary>Tokens e chamadas de um modelo ou dia.</summary>
public sealed class ModelTokens
{
    public string Model { get; set; } = "";
    public string Origin { get; init; } = "Neste PC";
    public TokenCounts Usage { get; set; } = TokenCounts.Zero;
    public long Tokens => Usage.Tokens;
    public int Calls { get; set; }
}

/// <summary>Uso do mês civil até a data da leitura.</summary>
public sealed class TokenHistory(DateTime today)
{
    public DateTime Start { get; } = new(today.Year, today.Month, 1);
    public ModelTokens[] Daily { get; } = Enumerable.Range(0, today.Day).Select(_ => new ModelTokens()).ToArray();
    public long[]? AccountTokens { get; set; }
    public decimal?[] DailyCostUsd { get; } = new decimal?[today.Day];
    public decimal?[] DailyCostBrl { get; } = new decimal?[today.Day];
    public string Source { get; set; } = "Neste PC";
    /// <summary>As métricas agregadas não fornecem uma contagem de chamadas.</summary>
    public bool HasCallCounts { get; init; } = true;

    public void AddUsage(int day, string model, TokenCounts usage, int calls, string origin)
    {
        Daily[day].Usage += usage;
        Daily[day].Calls += calls;
        var item = DayModels[day].FirstOrDefault(m => m.Model == model && m.Origin == origin);
        if (item == null)
        {
            item = new ModelTokens { Model = model, Origin = origin };
            DayModels[day].Add(item);
        }
        item.Usage += usage;
        item.Calls += calls;
    }

    public void SortModels()
    {
        Models = DayModels.SelectMany(day => day).GroupBy(m => m.Model)
            .Select(group => new ModelTokens
            {
                Model = group.Key, Calls = group.Sum(m => m.Calls),
                Usage = group.Aggregate(TokenCounts.Zero, (sum, m) => sum + m.Usage),
            }).OrderByDescending(m => m.Usage.Uncached).ThenByDescending(m => m.Tokens).ToList();
        foreach (var day in DayModels)
            day.Sort((a, b) => b.Tokens.CompareTo(a.Tokens));
    }

    /// <summary>Ordenados pelo maior uso.</summary>
    public List<ModelTokens> Models { get; set; } = new();
    /// <summary>Uso por modelo e origem em cada dia, ordenado pelo maior uso.</summary>
    public List<ModelTokens>[] DayModels { get; set; } = Enumerable.Range(0, today.Day).Select(_ => new List<ModelTokens>()).ToArray();

    public long Total => Daily.Sum(d => d.Tokens);
    public int Calls => Daily.Sum(d => d.Calls);
}

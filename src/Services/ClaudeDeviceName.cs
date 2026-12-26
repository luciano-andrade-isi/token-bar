using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TokenBar.Providers;

namespace TokenBar.Services;

/// <summary>O Claude lê a origem das métricas ao iniciar uma sessão.</summary>
internal static class ClaudeDeviceName
{
    private const string Attributes = "OTEL_RESOURCE_ATTRIBUTES";
    private const string Device = "tokenbar.device";
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip,
    };

    public static string Read()
    {
        if (!File.Exists(ClaudeProvider.SettingsPath)) return "";
        using var doc = JsonDocument.Parse(File.ReadAllText(ClaudeProvider.SettingsPath), Options);
        return GetName(doc.RootElement.Prop("env").Str(Attributes));
    }

    public static bool IsValid(string name) =>
        Regex.IsMatch(name, @"\A[A-Za-z0-9_-]{1,24}\z") &&
        !name.Equals("Nuvem", StringComparison.OrdinalIgnoreCase);

    private static string GetName(string? attributes)
    {
        foreach (var part in (attributes ?? "").Split(','))
        {
            var entry = part.Split('=', 2);
            if (entry.Length == 2 && entry[0].Trim() == Device) return entry[1].Trim();
        }
        return "";
    }

    public static void Save(string original, string name)
    {
        if (!IsValid(name)) throw new ArgumentException("Nome inválido", nameof(name));
        var path = ClaudeProvider.SettingsPath;
        var file = File.ReadAllBytes(path);
        int bom = file.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var data = file.AsMemory(bom);
        using var doc = JsonDocument.Parse(data, Options);
        var env = doc.RootElement.Prop("env");
        var attributes = env.Str(Attributes);
        if (GetName(attributes) != original)
            throw new InvalidOperationException("O nome do PC mudou fora do TokenBar. Reabra as configurações.");
        if (env is { ValueKind: not JsonValueKind.Object } ||
            env.Prop(Attributes) is { ValueKind: not JsonValueKind.String })
            throw new InvalidDataException("Confira o formato de env e OTEL_RESOURCE_ATTRIBUTES no Claude.");

        var parts = (attributes ?? "").Split(',').ToList();
        int index = parts.FindIndex(part => part.Split('=', 2)[0].Trim() == Device);
        if (index != parts.FindLastIndex(part => part.Split('=', 2)[0].Trim() == Device))
            throw new InvalidOperationException("Há mais de um tokenbar.device no arquivo do Claude. Mantenha apenas um.");
        var updated = $"{Device}={name}";
        if (index >= 0) parts[index] = updated;
        else if (string.IsNullOrWhiteSpace(attributes)) parts[0] = updated;
        else parts.Add(updated);

        // Substitui só o trecho necessário, preservando comentários, formatação e chaves externas.
        var reader = new Utf8JsonReader(data.Span, new JsonReaderOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip,
        });
        reader.Read();
        var replacement = JsonSerializer.Serialize(string.Join(",", parts));
        if (!FindProperty(ref reader, "env"))
            replacement = $"\"env\": {{\"{Attributes}\": {replacement}}}";
        else if (reader.TokenType == JsonTokenType.Null)
            replacement = $"{{\"{Attributes}\": {replacement}}}";
        else if (!FindProperty(ref reader, Attributes))
            replacement = $"\"{Attributes}\": {replacement}";
        int start = bom + (int)reader.TokenStartIndex;
        int end = bom + (int)reader.BytesConsumed;
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            start = end;
            if (reader.Read() && reader.TokenType != JsonTokenType.EndObject) replacement += ",";
        }

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(file.AsSpan(0, start));
                stream.Write(Encoding.UTF8.GetBytes(replacement));
                stream.Write(file.AsSpan(end));
            }
            using var check = JsonDocument.Parse(File.ReadAllText(temp), Options);
            if (GetName(check.RootElement.Prop("env").Str(Attributes)) != name)
                throw new InvalidDataException("Não foi possível verificar o novo nome do PC.");
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(file))
                throw new InvalidOperationException("O arquivo do Claude mudou durante a edição. Tente salvar novamente.");
            File.Replace(temp, path, null);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static bool FindProperty(ref Utf8JsonReader reader, string name)
    {
        var scan = reader;
        while (scan.Read() && scan.TokenType == JsonTokenType.PropertyName)
        {
            bool match = scan.ValueTextEquals(name);
            scan.Read();
            if (match)
            {
                reader = scan;
                return true;
            }
            scan.Skip();
        }
        return false;
    }
}

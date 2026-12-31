using System.Text.Json.Serialization;

namespace FrpBan.Models;

/// <summary>One append-only WAL mutation for <see cref="Services.BanService"/>.</summary>
internal sealed record BanWalRecord(
    string Op,
    BanEntry? Entry = null,
    string? Ip = null);

/// <summary>frps plugin callback payloads.</summary>
[JsonSerializable(typeof(PluginRequest))]
[JsonSerializable(typeof(PluginResponse))]
[JsonSerializable(typeof(LoginContent))]
[JsonSerializable(typeof(NewUserConnContent))]
internal partial class ServerJsonContext : JsonSerializerContext
{
}

/// <summary>The persisted ban file format, indented so operators can inspect it.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<BanEntry>))]
[JsonSerializable(typeof(BanEntry[]))]
internal partial class BanStoreJsonContext : JsonSerializerContext
{
}

/// <summary>Compact single-line NDJSON serialization for incremental ban WAL entries.</summary>
[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BanWalRecord))]
internal partial class BanWalJsonContext : JsonSerializerContext
{
}

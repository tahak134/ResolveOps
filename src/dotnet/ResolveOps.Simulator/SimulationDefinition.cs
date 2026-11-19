using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ResolveOps.Simulator;

public sealed record ScenarioDefinition(int Seed, DateTimeOffset BusinessTime, FixtureLine[] Lines,
    FaultRule[]? Faults = null, int DispatchAfterSeconds = 60, bool ReverseEvents = false, int SchemaVersion = 1);
public sealed record FixtureLine(string Reference, string Sku, int Quantity, int UnitPriceCents, int Stock);
public sealed record FaultRule(string Point, int Occurrence, string Effect, int DelaySeconds = 0);
public sealed record AdvanceClock(long ExpectedVersion, int Seconds);

internal static class SimulationDefinition
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static readonly DateTimeOffset MaximumTime = DateTimeOffset.Parse("2100-01-01T00:00:00Z");
    internal static string Reference(Guid id) => $"eval-{id:N}";
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    internal static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
    internal static bool ValidKey(string? value) => value is not null && Regex.IsMatch(value, "^[A-Za-z0-9._:-]{1,128}$");

    internal static string? Canonical(ScenarioDefinition definition)
    {
        if (definition.SchemaVersion != 1 || definition.Lines is null || definition.Lines.Length is < 1 or > 10 ||
            definition.DispatchAfterSeconds is < 1 or > 2592000 ||
            definition.BusinessTime < DateTimeOffset.Parse("2000-01-01T00:00:00Z") || definition.BusinessTime >= MaximumTime ||
            definition.Lines.Any(x => x is null || !ValidFixtureReference(x.Reference) || !ValidFixtureReference(x.Sku) ||
                x.Quantity is < 1 or > 100 || x.Stock < 0 || x.UnitPriceCents <= 0) ||
            definition.Lines.Count(x => x.Reference == "primary") != 1 ||
            definition.Lines.Select(x => x.Reference).Distinct(StringComparer.Ordinal).Count() != definition.Lines.Length ||
            definition.Lines.GroupBy(x => x.Sku).Any(x => x.Select(y => y.Stock).Distinct().Count() != 1)) return null;
        var faults = definition.Faults ?? [];
        if (faults.Length > 32 || faults.Any(x => x is null || x.Occurrence is < 1 or > 1000 || !ValidFault(x)) ||
            faults.Select(x => (x.Point, x.Occurrence)).Distinct().Count() != faults.Length) return null;
        return Serialize(definition with
        {
            BusinessTime = definition.BusinessTime.ToUniversalTime(),
            Lines = definition.Lines.OrderBy(x => x.Reference, StringComparer.Ordinal).ToArray(),
            Faults = faults.OrderBy(x => x.Point, StringComparer.Ordinal).ThenBy(x => x.Occurrence).ToArray()
        });
    }

    private static bool ValidFixtureReference(string? value) => value is not null && Regex.IsMatch(value, "^[A-Za-z0-9._-]{1,64}$");
    private static bool ValidFault(FaultRule rule) => rule.Point switch
    {
        "refund.request" or "replacement.request" => rule.Effect is "http_429" or "http_503" && rule.DelaySeconds == 0,
        "refund.before_commit" or "replacement.before_commit" => rule.Effect == "fail" && rule.DelaySeconds == 0,
        "refund.after_commit_before_response" or "replacement.after_commit_before_response" => rule.Effect == "connection_drop" && rule.DelaySeconds == 0,
        "replacement.stock" => rule.Effect == "stale_stock" && rule.DelaySeconds == 0,
        "refund.updated" or "replacement.updated" or "shipment.updated" or "inventory.updated" =>
            rule.Effect is "drop_event" or "duplicate_event" && rule.DelaySeconds == 0 ||
            rule.Effect == "delay_event" && rule.DelaySeconds is > 0 and <= 2592000,
        _ => false
    };
}

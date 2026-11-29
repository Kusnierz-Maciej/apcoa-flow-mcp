using ApcoaFlowApiClient.Models;

namespace ApcoaFlowMcp.Apcoa;

/// <summary>
/// License plates as users type them ("abc 123 45", "m-ab 123") vs as the API stores them ("ABC12345"): every plate
/// argument is matched with spaces, hyphens and dots removed, case-insensitively (German plates are written with a
/// hyphen, Polish and Nordic ones with or without a space).
/// </summary>
public static class Plates
{
    public static string Normalize(string? plate) =>
        new string((plate ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '.' or '·')).ToArray()).ToUpperInvariant();

    /// <summary>
    /// The account's default vehicle (<c>isDefault</c>), else the first; null without vehicles. A parking's price rows
    /// are this car's prices (2026-11-29: they show the default car's spent free time, not another car's).
    /// </summary>
    public static Vehicle? Default(IEnumerable<Vehicle> vehicles) =>
        vehicles.FirstOrDefault(v => v.IsDefault) ?? vehicles.FirstOrDefault();

    /// <summary>The account vehicle with this plate, or null.</summary>
    public static Vehicle? Find(IEnumerable<Vehicle> vehicles, string? plate)
    {
        var wanted = Normalize(plate);
        return wanted.Length == 0 ? null : vehicles.FirstOrDefault(v => Normalize(v.LicensePlate) == wanted);
    }
}

using System.ComponentModel;
using System.Globalization;
using System.Text;
using ApcoaFlowApiClient;
using ApcoaFlowApiClient.Api;
using ApcoaFlowApiClient.Models;
using ApcoaFlowMcp.Apcoa;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace ApcoaFlowMcp.Tools;

/// <summary>
/// The MCP tools. Each public method with <c>[McpServerTool]</c> is registered by <see cref="ToolRegistration"/>
/// (a fresh instance per call, from the request's services). Naming: a <b>parking</b> is the place, a
/// <b>session</b> is parking there. docs/MCP-TOOLS.md is the human-facing reference: update it with any change here.
/// </summary>
[McpServerToolType]
public sealed class ApcoaFlowTools(
    IApcoaFlowApi api,
    ParkingFinder finder,
    Pricing pricing,
    Sessions sessions,
    IOptions<ApcoaFlowToolsOptions> options,
    TimeProvider time,
    ILogger<ApcoaFlowTools> logger)
{
    private readonly ApcoaFlowToolsOptions _options = options.Value;

    private const string ParkingNameDescription =
        "The parking's name exactly as find_parkings shows it. Shown in the permission prompt so the user can confirm " +
        "the right parking; not sent to the API.";

    private const string OptionalParkingNameDescription =
        "The parking's name as find_parkings shows it. Shown in the permission prompt so the user sees which parking; " +
        "not sent to the API. Optional.";

    private const string ConfirmedCostDescription =
        "For a PAID stay: the exact amount from this tool's previous answer (in the parking's currency, as quoted), after " +
        "the user agreed to it. Omit on the first call; a free stay never needs it.";

    /// <summary>Two parkings whose distances differ by less than this are too close to call from a phone's GPS.</summary>
    public const double GpsToleranceMeters = 30;

    private const string LicensePlateDescription = "License plate of one of the account's vehicles (see get_vehicles), e.g. \"ABC12345\"; whitespace and case don't matter.";

    // ── Vehicles ───────────────────────────────────────────────────────────────────────────────

    [McpServerTool(Name = "get_vehicles", Title = "Get vehicles", ReadOnly = true, Idempotent = true)]
    [Description("List the vehicles (license plates) on the account. Returns one line per vehicle as " +
                 "\"plate [default] - description\".")]
    public Task<string> GetVehiclesAsync(CancellationToken ct = default)
        => ToolErrors.GuardAsync("get_vehicles", logger, async () =>
    {
        using var _ = logger.BeginScope("{Tool}", "get_vehicles");
        var vehicles = await api.GetVehiclesAsync(ct);
        logger.LogInformation("get_vehicles: {Count} vehicle(s) [{Plates}]",
            vehicles.Count, string.Join(", ", vehicles.Select(v => v.LicensePlate)));
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ResultsCount, vehicles.Count);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.LicensePlates, ApcoaTelemetry.Capped(vehicles.Select(v => v.LicensePlate)));
        ApcoaTelemetry.Outcome("ok");
        if (vehicles.Count == 0)
            return "No vehicles on the account.";

        var sb = new StringBuilder();
        foreach (var v in vehicles)
        {
            var isDefault = v.IsDefault ? " [default]" : "";
            var description = string.IsNullOrWhiteSpace(v.Description) ? "" : $" - {v.Description}";
            sb.AppendLine($"{v.LicensePlate}{isDefault}{description}");
        }
        return sb.ToString().TrimEnd();
    });

    // ── Parkings ───────────────────────────────────────────────────────────────────────────────

    [McpServerTool(Name = "find_parkings", Title = "Find APCOA parkings", ReadOnly = true, Idempotent = true)]
    [Description("Find APCOA Flow parkings by name or text (shop brand like \"Biedronka\", town, street, postcode or the " +
                 "parking's location code) and/or near a position. With a position the nearest come first, measured to " +
                 "the parking's outline when it has one (\"you are inside it\" when the position is in it), else to its pin. " +
                 "Returns one line per parking: \"[parkingId] name - distance - address (code …)\"; the first 5 also get a " +
                 "short summary: the free time for the car, then the prices as the APCOA Flow app shows them (e.g. \"free up to 1 h " +
                 "30 min for ABC12345 · Up to 1 hour PLN 0.00 · Up to 2 hours PLN 2.00 · Max day price PLN 90.00\"; \"Max day " +
                 "price\" is the price for the whole day (UTC day) — usually what 24 h from now costs, but use get_price for an " +
                 "exact stay). A shop's free " +
                 "time is per car, so it needs the car: the account's only car, else pass licensePlate (\"paid now for " +
                 "ABC12345\" when that car has used it).")]
    public Task<string> FindParkingsAsync(
        [Description("Name or text to search for: brand, town, street, postcode or location code. Optional when a position is given.")] string? query = null,
        [Description("Latitude of the position to search around (decimal degrees). Give it with longitude.")] double? latitude = null,
        [Description("Longitude of the position to search around (decimal degrees).")] double? longitude = null,
        [Description("Without a query: the radius in metres around the position (default 2000). With a query the nearest matches anywhere are listed.")] double? radiusMeters = null,
        [Description("One of the account's vehicles (see get_vehicles): the free time in the first 5 summaries is for this car (a shop's free time is per car and may be used up). Optional when the account has one car; with several, without it no free time is shown.")] string? licensePlate = null,
        CancellationToken ct = default)
        => ToolErrors.GuardAsync("find_parkings", logger, async () =>
    {
        using var _ = logger.BeginScope("{Tool}", "find_parkings");
        var text = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        var hasPosition = latitude is not null && longitude is not null;
        if (text is null && !hasPosition)
        {
            ApcoaTelemetry.Fail("missing_input", "neither query nor position");
            return "Give a name or text to search for (brand, town, street, location code), a position (latitude and longitude), or both.";
        }

        var radius = radiusMeters is > 0 ? radiusMeters.Value : 2000;
        var found = text is null
            ? await finder.NearAsync(latitude!.Value, longitude!.Value, radius, ct)
            : await finder.SearchAsync(text, hasPosition ? latitude : null, hasPosition ? longitude : null, radius, ct);

        logger.LogInformation("find_parkings '{Query}' at {Lat},{Lon} r={Radius}: {Count} parking(s)",
            text, latitude, longitude, radius, found.Count);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ResultsCount, found.Count);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ParkingIds, ApcoaTelemetry.Capped(found.Select(p => p.Id)));
        ApcoaTelemetry.Outcome("ok");
        if (found.Count == 0)
            return text is null
                ? FormattableString.Invariant($"No APCOA Flow parking within {radius:0} m.")
                : $"No APCOA Flow parking matches \"{text}\".";

        var sb = new StringBuilder();
        var car = await CarForPricesAsync(licensePlate, ct);
        if (car.Note is not null) sb.AppendLine($"({car.Note})");
        var freeNotes = await SummariesAsync(found.Take(FreeCheckCount), car, ct);

        foreach (var p in found)
        {
            sb.Append($"[{p.Id}] {p.Name}");
            if (p.DistanceMeters is { } m)
                sb.Append(p.Inside ? " - you are inside it" : $" - {Text.Meters(m)}{(p.FromOutline ? " (to its edge)" : "")}");
            if (p.Address is not null) sb.Append($" - {p.Address}");
            if (p.Code is not null) sb.Append($" (code {p.Code})");
            if (freeNotes.TryGetValue(p.Id, out var free)) sb.Append($" - {free}");
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    });

    /// <summary>How many search results <c>find_parkings</c> summarises (free time and prices).</summary>
    public const int FreeCheckCount = 5;

    /// <summary>
    /// A short summary per parking: free time, the 1 h / 2 h prices and the day maximum, from one details call with the
    /// hourly prices. The free time needs a car (<see cref="CarForPricesAsync"/>). The price rows are the API's default
    /// car's prices (2026-11-29: no plate, but the default car's spent free time shows), so for that car the free time
    /// is read off them with no quote; for another car it's checked with quotes ("free now for up to … for XYZ123" /
    /// "paid now for XYZ123"). Without a car, only the prices.
    /// </summary>
    private async Task<Dictionary<string, string>> SummariesAsync(IEnumerable<FoundParking> parkings, CarForPrices car, CancellationToken ct)
    {
        var notes = new Dictionary<string, string>();
        foreach (var p in parkings)
        {
            try
            {
                var details = await pricing.DetailsWithCurveAsync(p.Id, ct);
                var curve = TariffTable.Read(details);
                var parts = new List<string>();
                if (car is { Vehicle: { } other, PricesAreItsOwn: false })
                {
                    var window = await pricing.FreeWindowAsync(details, other.Id, ct);
                    parts.Add(window switch
                    {
                        { Minutes: 0 } => $"paid now for {other.LicensePlate}",
                        { AtLeast: false } => $"free now for up to {Text.Duration(window.Minutes)} for {other.LicensePlate}",
                        { Minutes: > 1 } => $"free now for at least {Text.Duration(window.Minutes)} for {other.LicensePlate}",
                        _ => $"free now for {other.LicensePlate} (get_price says for how long)",
                    });
                }
                else if (car.Vehicle is { } own && TariffTable.FreeGuess(curve, details.DefaultLengthOfStayInMinutes) is { } free && curve.Marks.Count > 0)
                    parts.Add($"free {(free.Exact ? "up to" : "for at least")} {Text.Duration(free.Minutes)} for {own.LicensePlate}");

                // The rows the APCOA Flow app shows, as the server wrote them.
                parts.AddRange(curve.Shown.Select(r => $"{r.Label} {r.Price}"));
                if (parts.Count > 0)
                    notes[p.Id] = string.Join(" · ", parts);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ToolErrors.Map(ex) is not null)
            {
                logger.LogInformation("find_parkings: no summary for {Parking} ({Error})", p.Id, ex.Message);
            }
        }
        return notes;
    }

    /// <summary>
    /// The car whose free time read-only tools show (a shop's free time is per car): the given plate's vehicle, else the
    /// account's only car. With several cars and no plate, or a plate not on the account, no car and a
    /// <see cref="CarForPrices.Note"/> asking for one — users can't choose the API's default car (no app call changes
    /// it after the car is added, app 26.12.1), so it's never picked for them. <see cref="CarForPrices.PricesAreItsOwn"/>:
    /// the car is the API's default, whose prices the price rows are, so no quote is needed. One vehicles call.
    /// </summary>
    private async Task<CarForPrices> CarForPricesAsync(string? licensePlate, CancellationToken ct)
    {
        var vehicles = await api.GetVehiclesAsync(ct);
        var rowsCar = Plates.Default(vehicles);
        var plates = string.Join(", ", vehicles.Select(v => v.LicensePlate));
        Vehicle? car;
        if (string.IsNullOrWhiteSpace(licensePlate))
        {
            if (vehicles.Count <= 1) car = vehicles.FirstOrDefault();
            else return new CarForPrices(null, false,
                $"The account has {vehicles.Count} cars ({plates}): pass licensePlate to see the free time for one of them; a shop's free time is per car.");
        }
        else if ((car = Plates.Find(vehicles, licensePlate)) is null)
        {
            ApcoaTelemetry.Fail("plate_not_registered", "free-time check: unknown plate");
            return new CarForPrices(null, false,
                $"\"{Plates.Normalize(licensePlate)}\" isn't one of the account's vehicles ({(plates.Length > 0 ? plates : "none")}), so free time isn't shown; see get_vehicles.");
        }
        return new CarForPrices(car, car is not null && car.Id == rowsCar?.Id, null);
    }

    /// <summary>The car for a read-only price summary (null: none, see <see cref="Note"/>).</summary>
    private sealed record CarForPrices(Vehicle? Vehicle, bool PricesAreItsOwn, string? Note);

    [McpServerTool(Name = "get_parking_details", Title = "Get parking details", ReadOnly = true, Idempotent = true)]
    [Description("Everything about one parking: name and location code, location (address, coordinates, whether it has " +
                 "an outline on the map), status, how sessions work there (started in the app, or automatically by plate " +
                 "recognition), the longest and the usual stay, the pricing (the price rows as the APCOA Flow app shows them, " +
                 "the hour-by-hour price of a stay starting now, and the operator's rules), and amenities (EV charging, season " +
                 "tickets, pre-booking, payment). \"Max day price\" is the price for the whole day (UTC day), usually what " +
                 "24 h from now costs. The free time and the hour-by-hour prices are for one car (a shop's free time " +
                 "is per car): the account's only car, else pass licensePlate. The hour-by-hour prices are exact for a stay of " +
                 "up to 23 h starting now; use get_price for a longer stay or a later start.")]
    public Task<string> GetParkingDetailsAsync(
        [Description("Parking id (from find_parkings)")] string parkingId,
        [Description("One of the account's vehicles (see get_vehicles): the free time and hour-by-hour prices are for this car. Optional when the account has one car.")] string? licensePlate = null,
        [Description(OptionalParkingNameDescription)] string? parkingName = null,
        CancellationToken ct = default)
        => ToolErrors.GuardAsync("get_parking_details", logger, async () =>
    {
        using var _ = logger.BeginScope("{Tool}", "get_parking_details");
        if (!string.IsNullOrWhiteSpace(parkingName)) ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ParkingName, parkingName);
        var p = await pricing.DetailsWithCurveAsync(parkingId.Trim(), ct);
        var pin = await finder.PinAsync(p.Id, p.Coordinates, ct);
        var car = await CarForPricesAsync(licensePlate, ct);
        logger.LogInformation("get_parking_details [{Id}] {Name}", p.Id, p.Name);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ParkingId, p.Id);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ParkingName, p.Name);
        ApcoaTelemetry.Outcome("ok");

        var sb = new StringBuilder($"[{p.Id}] {p.Name}");
        if (!string.IsNullOrWhiteSpace(p.TariffCode)) sb.Append($" (location code {p.TariffCode})");
        sb.AppendLine();

        sb.AppendLine("Location:");
        if (!string.IsNullOrWhiteSpace(p.Address?.DisplayValue)) sb.AppendLine($"  Address: {p.Address.DisplayValue.Trim().TrimStart(',').Trim()}");
        if (p.Coordinates is { } c) sb.AppendLine(FormattableString.Invariant($"  Coordinates: {c.Latitude:0.######}, {c.Longitude:0.######}"));
        if (pin is not null)
            sb.AppendLine(Geo.Ring(pin.GeoBorder) is { Count: >= 3 } ring
                ? $"  Outline on the map: yes ({ring.Count} points; distances are measured to its edge)"
                : "  Outline on the map: no (distances are measured to its pin)");

        sb.AppendLine("Sessions:");
        var status = string.Join(", ", p.ParkingOverview.Select(o => o.Title).Where(t => !string.IsNullOrWhiteSpace(t)));
        if (status.Length > 0) sb.AppendLine($"  Status: {status}");
        sb.AppendLine(p.CtaButtonType switch // same rule as the start tools
        {
            null or "startParking" => "  You start and end a session (start_session / start_free_session, or in the APCOA Flow app).",
            "none" => "  Sessions can't be started here (not in the APCOA Flow app either).",
            _ => "  Sessions can't be started here with these tools.",
        });
        if (p.SessionsStartAutomatically || pin?.ParkingType == "anpr")
            sb.AppendLine("  Plate recognition: sessions start and end automatically when the car enters and leaves.");
        if (p.DefaultLengthOfStayInMinutes is > 0) sb.AppendLine($"  Usual stay: {Text.Duration(p.DefaultLengthOfStayInMinutes.Value)}");
        if (p.MaxDuration is > 0) sb.AppendLine($"  Longest stay: {Text.Duration(p.MaxDuration.Value)}");

        sb.AppendLine("Pricing:");
        var curve = TariffTable.Read(p);
        foreach (var row in curve.Shown)
            sb.AppendLine($"  {row.Label}: {row.Price}"); // as the APCOA Flow app shows them
        if (car.Note is not null)
            sb.AppendLine($"  ({car.Note})");
        if (curve.Marks.Count > 0 && car is { Vehicle: { } own, PricesAreItsOwn: true })
            sb.AppendLine($"  Hour by hour if you start now (for {own.LicensePlate}): {Curve(curve.Marks)}");
        if (car is { Vehicle: { } other, PricesAreItsOwn: false })
        {
            var window = await pricing.FreeWindowAsync(p, other.Id, ct);
            sb.AppendLine(window switch
            {
                { Minutes: 0 } => $"  For {other.LicensePlate} right now: no free time; 1 h costs {(await pricing.QuoteAsync(p.Id, other.Id, 60, ct)).Total} (get_price for other stays)",
                { AtLeast: false } => $"  For {other.LicensePlate} right now: free for up to {Text.Duration(window.Minutes)} (get_price for other stays)",
                { Minutes: > 1 } => $"  For {other.LicensePlate} right now: free for at least {Text.Duration(window.Minutes)} (get_price for other stays)",
                _ => $"  For {other.LicensePlate} right now: free (get_price says for how long)",
            });
        }
        foreach (var section in p.Prices)
        {
            if (!string.IsNullOrWhiteSpace(section.Description))
                sb.AppendLine($"  Rules: {section.Description.Trim()}");
            else if (section.Prices.FirstOrDefault(i => string.IsNullOrWhiteSpace(i.Price) && !string.IsNullOrWhiteSpace(i.Label)) is { } note)
                sb.AppendLine($"  {section.SectionName}: {note.Label!.Trim()}"); // e.g. "Prices include convenience fees"
        }

        var amenities = new List<string>();
        if (p.CanStartCharging) amenities.Add("EV charging");
        if (p.HasAvailableContracts) amenities.Add("season tickets");
        if (p.HasPrebooking) amenities.Add("pre-booking");
        if (p.HasFlexiPermits) amenities.Add("flexi permits");
        if (p.IsMunicipality || pin?.IsMunicipality == true) amenities.Add("municipal parking");
        sb.AppendLine($"Amenities: {(amenities.Count > 0 ? string.Join(", ", amenities) : "none listed")}");
        if (p.AllowedPSPs.Count > 0)
            sb.AppendLine($"Payment: card ({string.Join(", ", p.AllowedPSPs.Select(psp => psp.Length > 0 ? char.ToUpperInvariant(psp[0]) + psp[1..] : psp))})");
        if (!string.IsNullOrWhiteSpace(p.Disclaimer)) sb.AppendLine($"Note: {p.Disclaimer.Trim()}");
        return sb.ToString().TrimEnd();
    });

    [McpServerTool(Name = "get_price", Title = "Get parking price", ReadOnly = true, Idempotent = true)]
    [Description("The price of a stay starting now at a parking for one of the account's vehicles, as APCOA quotes it " +
                 "(free time the parking gives, e.g. a shop's free first 1.5 h, is already included), plus how long the " +
                 "stay can be for free when it is free.")]
    public Task<string> GetPriceAsync(
        [Description("Parking id (from find_parkings)")] string parkingId,
        [Description(LicensePlateDescription)] string licensePlate,
        [Description("Length of the stay in minutes.")] int? durationMinutes = null,
        [Description(EndTime.ParameterDescription)] string? until = null,
        [Description(OptionalParkingNameDescription)] string? parkingName = null,
        CancellationToken ct = default)
        => ToolErrors.GuardAsync("get_price", logger, async () =>
    {
        using var _ = logger.BeginScope("{Tool}", "get_price");
        if (!string.IsNullOrWhiteSpace(parkingName)) ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ParkingName, parkingName);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ParkingId, parkingId);
        if (Until(durationMinutes, until, required: true) is { } pairError)
        {
            ApcoaTelemetry.Fail("bad_duration", pairError);
            return pairError;
        }
        if (durationMinutes is < 1)
        {
            ApcoaTelemetry.Fail("bad_duration", "duration < 1 min");
            return "The duration must be at least 1 minute.";
        }
        var vehicle = Plates.Find(await api.GetVehiclesAsync(ct), licensePlate);
        if (vehicle is null)
        {
            ApcoaTelemetry.Fail("plate_not_registered", "unknown plate");
            return $"\"{Plates.Normalize(licensePlate)}\" isn't one of the account's vehicles. Call get_vehicles for the plates.";
        }
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.LicensePlate, vehicle.LicensePlate);

        var parking = await pricing.DetailsWithCurveAsync(parkingId.Trim(), ct);
        var zone = ParkingTime.Zone(parking.Coordinates);
        DateTimeOffset? end = null;
        if (until is not null)
        {
            if (!EndTime.TryParse(until, time, zone, out var parsed, out var untilError))
            {
                ApcoaTelemetry.Fail("bad_duration", untilError);
                return untilError;
            }
            end = parsed;
        }
        var minutes = end is { } e ? EndTime.MinutesFrom(MinuteNow(), e) : durationMinutes!.Value;
        var quote = await pricing.QuoteAsync(parking.Id, vehicle.Id, minutes, ct);
        var total = quote.Total;
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.Cost, (double)total.Amount);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.Currency, total.Currency);

        var untilText = end is { } shown ? $" (until {Text.LocalTime(shown, time, zone)}{ParkingTime.Suffix(zone)})" : "";
        var sb = new StringBuilder($"{parking.Name}, {vehicle.LicensePlate}, {Text.Duration(minutes)} from now{untilText}: {total}");
        sb.Append(quote.PrepaymentMode == "autoCharge" ? " (charged at start)" : " (charged at the end)");
        sb.AppendLine(".");
        var window = await pricing.FreeWindowAsync(parking, vehicle.Id, ct);
        if (window.Minutes > 0)
            sb.AppendLine(window switch
            {
                { AtLeast: false } => $"Free for up to {Text.Duration(window.Minutes)} for this vehicle right now; longer stays cost money.",
                { Minutes: > 1 } => $"Free for at least {Text.Duration(window.Minutes)} for this vehicle right now (it may be free for longer).",
                _ => "Free right now for this vehicle; the parking doesn't say for how long (ask get_price for a specific length).",
            });
        if (parking.MaxDuration is > 0 && minutes > parking.MaxDuration)
            sb.AppendLine($"Note: the longest allowed stay here is {Text.Duration(parking.MaxDuration.Value)}.");

        logger.LogInformation("get_price [{Id}] {Name}: {Plate}, {Minutes} min → {Total}; free window {Free} min",
            parking.Id, parking.Name, vehicle.LicensePlate, minutes, total, window.Minutes);
        ApcoaTelemetry.Outcome("ok");
        return sb.ToString().TrimEnd();
    });

    // ── Sessions ───────────────────────────────────────────────────────────────────────────────

    [McpServerTool(Name = "get_active_sessions", Title = "Get active parking sessions", ReadOnly = true, Idempotent = true)]
    [Description("The running parking sessions on the account: session id (for extend_session / end_session), parking, " +
                 "plate, start and end time, time left, how it's paid.")]
    public Task<string> GetActiveSessionsAsync(CancellationToken ct = default)
        => ToolErrors.GuardAsync("get_active_sessions", logger, async () =>
    {
        using var _ = logger.BeginScope("{Tool}", "get_active_sessions");
        var sessions = await api.GetSessionsAsync(ct);
        logger.LogInformation("get_active_sessions: {Count} session(s)", sessions.Count);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ResultsCount, sessions.Count);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.SessionIds, ApcoaTelemetry.Capped(sessions.Select(s => s.Id)));
        ApcoaTelemetry.Outcome("ok");
        if (sessions.Count == 0)
            return "No parking session is running.";

        // The API gives UTC; each session is shown in its parking's local time (the zone looked up once per parking).
        foreach (var spaceId in sessions.Select(s => s.Space?.Id).Distinct())
            await ParkingTime.GetZoneAsync(api, spaceId, ct);
        var now = time.GetUtcNow();
        var sb = new StringBuilder();
        foreach (var s in sessions)
            sb.AppendLine(DescribeSession(s, now));
        return sb.ToString().TrimEnd();
    });

    [McpServerTool(Name = "get_session_history", Title = "Get parking history", ReadOnly = true, Idempotent = true)]
    [Description("The account's recent parking sessions, newest first: parking, plate, when it ended (the parking's local " +
                 "time; UTC when its parking can't be found), what it cost.")]
    public Task<string> GetSessionHistoryAsync(CancellationToken ct = default)
        => ToolErrors.GuardAsync("get_session_history", logger, async () =>
    {
        using var _ = logger.BeginScope("{Tool}", "get_session_history");
        var history = await api.GetSessionsHistoryAsync(page: 1, size: 10, ct: ct);
        var totals = string.Join(", ", history.Select(h => Money.TryParse(h.TotalPrice, out var m) ? m : (Money?)null)
            .Where(m => m is not null).GroupBy(m => m!.Value.Currency)
            .Select(g => new Money(g.Key, g.Sum(m => m!.Value.Amount)).ToString()));
        logger.LogInformation("get_session_history: {Count} session(s), {Totals} in total", history.Count, totals.Length == 0 ? "nothing" : totals);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ResultsCount, history.Count);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.SessionIds, ApcoaTelemetry.Capped(history.Select(h => h.Id)));
        ApcoaTelemetry.Outcome("ok");
        if (history.Count == 0)
            return "No past parking sessions on the account.";

        // Entries carry the parking's name, not its id: the id comes from the name cache, else (once per unknown name)
        // from that entry's detail, which has it; the zone then from the id. A failed lookup leaves the time in UTC.
        var idByName = new Dictionary<string, string?>();
        foreach (var h in history.Where(h => !string.IsNullOrWhiteSpace(h.SpaceName)).DistinctBy(h => h.SpaceName))
        {
            var id = ParkingTime.IdByName(h.SpaceName);
            if (id is null)
            {
                try { id = (await api.GetSessionsHistoryDetailsAsync(h.Id, ct))?.SpaceId; }
                catch (Exception ex) when (ex is not OperationCanceledException) // a bonus: never a reason to fail the history
                {
                    logger.LogInformation("get_session_history: no parking id for '{Name}' ({Error}); its times stay in UTC", h.SpaceName, ex.Message);
                }
            }
            if (id is not null) await ParkingTime.GetZoneAsync(api, id, ct);
            idByName[h.SpaceName!] = id;
        }

        var sb = new StringBuilder();
        foreach (var h in history)
        {
            var parkingId = h.SpaceName is not null && idByName.TryGetValue(h.SpaceName, out var known) ? known : null;
            var ended = h.EndDate is { } end
                ? $"ended {(parkingId is null ? Text.LocalTime(end, time) : ParkingTime.At(end, time, parkingId))}"
                : "end time unknown";
            var state = h.State is null or "billed" ? "" : $", {h.State}";
            sb.AppendLine($"{h.SpaceName} - {h.LicensePlate}, {ended}, {Price(h.TotalPrice)}{state}");
        }
        return sb.ToString().TrimEnd();
    });

    // ── Starting, extending, ending ────────────────────────────────────────────────────────────

    [McpServerTool(Name = "start_session", Title = "Start parking session", ReadOnly = false, Destructive = false, Idempotent = false)]
    [Description("Start parking at a parking (from find_parkings) for one of the account's vehicles. MAY COST MONEY. " +
                 "Free (as APCOA quotes it, free time included) → starts at once. Paid → the first call only returns the " +
                 "price; after the user agrees, call again with the same durationMinutes (or until) and confirmedCost. " +
                 "A stay always runs to the longest one at the same price (the whole free time; per started hour, the full " +
                 "hour; a day cap, up to 24 h): the quote and the result say so — tell the user. Paid stays " +
                 "are charged to the account's default saved card. Always confirm the " +
                 "parking and plate with the user first.")]
    public Task<string> StartSessionAsync(
        [Description("Parking id (from find_parkings)")] string parkingId,
        [Description(ParkingNameDescription)] string parkingName,
        [Description(LicensePlateDescription)] string licensePlate,
        [Description("Length of the stay in minutes. Omit to use the whole free time when the parking is free, else the parking's usual duration.")] int? durationMinutes = null,
        [Description(ConfirmedCostDescription)] decimal? confirmedCost = null,
        [Description(EndTime.ParameterDescription)] string? until = null,
        CancellationToken ct = default)
        => RunAsync("start_session", parkingName, durationMinutes, until, end =>
            sessions.StartAsync(parkingId, licensePlate, durationMinutes, confirmedCost, StartMode.Normal, ct, end), confirmedCost);

    [McpServerTool(Name = "start_free_session", Title = "Start free parking session", ReadOnly = false, Destructive = false, Idempotent = false)]
    [Description("Start parking at a parking only if it's free for the vehicle right now (as APCOA quotes it: a free tariff, " +
                 "a shop's free time, any free period). Never charges: if it would cost anything, nothing starts and the " +
                 "price is returned. Without a duration it uses the whole free time.")]
    public Task<string> StartFreeSessionAsync(
        [Description("Parking id (from find_parkings)")] string parkingId,
        [Description(ParkingNameDescription)] string parkingName,
        [Description(LicensePlateDescription)] string licensePlate,
        [Description("Length of the stay in minutes. Omit to use the whole free time.")] int? durationMinutes = null,
        [Description(EndTime.ParameterDescription)] string? until = null,
        CancellationToken ct = default)
        => RunAsync("start_free_session", parkingName, durationMinutes, until, end =>
            sessions.StartAsync(parkingId, licensePlate, durationMinutes, null, StartMode.FreeOnly, ct, end), null);

    [McpServerTool(Name = "start_session_here", Title = "Start parking session here", ReadOnly = false, Destructive = false, Idempotent = false)]
    [Description("Like start_session (MAY COST MONEY), at the parking you're at: the nearest within the radius, measured to " +
                 "the parking's outline when it has one. If two parkings are too close to tell apart by GPS, nothing starts " +
                 "and both are listed: ask the user which, then use start_session.")]
    public Task<string> StartSessionHereAsync(
        [Description("Your current latitude (decimal degrees)")] double latitude,
        [Description("Your current longitude (decimal degrees)")] double longitude,
        [Description(LicensePlateDescription)] string licensePlate,
        [Description("Length of the stay in minutes. Omit to use the whole free time when free, else the parking's usual duration.")] int? durationMinutes = null,
        [Description(ConfirmedCostDescription)] decimal? confirmedCost = null,
        [Description("Search radius in metres. Omit to use the server's default.")] double? radiusMeters = null,
        [Description(EndTime.ParameterDescription)] string? until = null,
        CancellationToken ct = default)
        => HereAsync("start_session_here", latitude, longitude, radiusMeters, (id, name) => RunAsync("start_session_here", name, durationMinutes, until, end =>
            sessions.StartAsync(id, licensePlate, durationMinutes, confirmedCost, StartMode.Normal, ct, end), confirmedCost), ct);

    [McpServerTool(Name = "start_free_session_here", Title = "Start free parking session here", ReadOnly = false, Destructive = false, Idempotent = false)]
    [Description("Like start_free_session (never charges), at the parking you're at: the nearest within the radius, " +
                 "measured to the parking's outline when it has one. Too close to call → lists the candidates instead.")]
    public Task<string> StartFreeSessionHereAsync(
        [Description("Your current latitude (decimal degrees)")] double latitude,
        [Description("Your current longitude (decimal degrees)")] double longitude,
        [Description(LicensePlateDescription)] string licensePlate,
        [Description("Length of the stay in minutes. Omit to use the whole free time.")] int? durationMinutes = null,
        [Description("Search radius in metres. Omit to use the server's default.")] double? radiusMeters = null,
        [Description(EndTime.ParameterDescription)] string? until = null,
        CancellationToken ct = default)
        => HereAsync("start_free_session_here", latitude, longitude, radiusMeters, (id, name) => RunAsync("start_free_session_here", name, durationMinutes, until, end =>
            sessions.StartAsync(id, licensePlate, durationMinutes, null, StartMode.FreeOnly, ct, end), null), ct);

    [McpServerTool(Name = "extend_session", Title = "Extend parking session", ReadOnly = false, Destructive = false, Idempotent = false)]
    [Description("Make a running session longer (session id from get_active_sessions). MAY COST MONEY: free extensions " +
                 "happen at once; a paid one first returns the price, then call again with confirmedCost after the " +
                 "user agrees. Runs to the longest end at the same price (from the parking's hourly prices, e.g. up to a day " +
                 "cap; else the next full hour), checked with a quote; the quote and the result say so. Charged to the default saved card.")]
    public Task<string> ExtendSessionAsync(
        [Description("The session id (from get_active_sessions)")] string sessionId,
        [Description("The session's parking name as get_active_sessions shows it. Shown in the permission prompt; not sent to the API.")] string parkingName,
        [Description("How many minutes to add.")] int? minutes = null,
        [Description(ConfirmedCostDescription)] decimal? confirmedCost = null,
        [Description("Instead of minutes: the new end of the session, in the parking's local time — \"18:00\" (the next 18:00) or \"2026-12-05 18:00\". Give one of the two, not both.")] string? until = null,
        CancellationToken ct = default)
        => RunAsync("extend_session", parkingName, minutes, until, end =>
            sessions.ExtendAsync(sessionId, minutes ?? 0, confirmedCost, ct, end), confirmedCost, untilRequired: true);

    [McpServerTool(Name = "end_session", Title = "End parking session", ReadOnly = false, Destructive = true, Idempotent = true)]
    [Description("End a running session (session id from get_active_sessions) and report the final cost. Always confirm " +
                 "with the user first.")]
    public Task<string> EndSessionAsync(
        [Description("The session id (from get_active_sessions)")] string sessionId,
        [Description("The session's parking name as get_active_sessions shows it. Shown in the permission prompt; not sent to the API.")] string parkingName,
        CancellationToken ct = default)
        => RunAsync("end_session", parkingName, () => sessions.EndAsync(sessionId, ct), null);

    /// <summary><see cref="RunAsync(string, string?, Func{Task{SessionResult}}, decimal?)"/> with a duration given as minutes or as an end time.</summary>
    private Task<string> RunAsync(string tool, string? parkingName, int? minutes, string? until,
        Func<string?, Task<SessionResult>> body, decimal? confirmedCost, bool untilRequired = false)
        => Until(minutes, until, untilRequired) is { } error
            ? RunAsync(tool, parkingName, () => Task.FromResult(new SessionResult(error, "bad_duration", Error: true)), confirmedCost)
            : RunAsync(tool, parkingName, () => body(string.IsNullOrWhiteSpace(until) ? null : until.Trim()), confirmedCost);

    /// <summary>
    /// Why the minutes / <c>until</c> pair can't be used (both given, or neither when <paramref name="required"/>); null
    /// when they're fine. The time itself is read later, in the parking's time zone.
    /// </summary>
    private static string? Until(int? minutes, string? until, bool required = false)
    {
        if (string.IsNullOrWhiteSpace(until))
            return required && minutes is null ? "Give the length of the stay (minutes) or when it should end (until)." : null;
        return minutes is not null ? "Give either the minutes or until, not both." : null;
    }

    private DateTimeOffset MinuteNow()
    {
        var t = time.GetUtcNow();
        return new DateTimeOffset(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, TimeSpan.Zero);
    }

    /// <summary>One log line and the span outcome per write call; soft failures mark the span Error.</summary>
    private Task<string> RunAsync(string tool, string? parkingName, Func<Task<SessionResult>> body, decimal? confirmedCost)
        => ToolErrors.GuardAsync(tool, logger, async () =>
    {
        using var _ = logger.BeginScope("{Tool}", tool);
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.ConfirmedCost, confirmedCost is null ? null : (double)confirmedCost.Value);
        var result = await body();
        if (result.Error) ApcoaTelemetry.Fail(result.Outcome, result.Text);
        else ApcoaTelemetry.Outcome(result.Outcome);
        logger.LogInformation("{Tool} {ParkingName}: {Outcome}; session {SessionId}, {Minutes} min, cost {Cost} (confirmed {Confirmed})",
            tool, parkingName, result.Outcome, result.SessionId ?? "-", result.DurationMinutes?.ToString() ?? "-",
            result.Cost?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-",
            confirmedCost?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-");
        return result.Text;
    });

    /// <summary>
    /// The parking at a position: the nearest within the radius; when two are within <see cref="GpsToleranceMeters"/>
    /// of each other (and the position isn't inside exactly one of them), the candidates are listed instead.
    /// </summary>
    private Task<string> HereAsync(string tool, double latitude, double longitude, double? radiusMeters,
        Func<string, string, Task<string>> start, CancellationToken ct)
        => ToolErrors.GuardAsync(tool, logger, async () =>
    {
        var radius = radiusMeters is > 0 ? radiusMeters.Value : _options.CurrentLocationRadiusMeters;
        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.RadiusMeters, radius);
        var near = await finder.NearAsync(latitude, longitude, radius, ct);
        if (near.Count == 0)
        {
            ApcoaTelemetry.Fail("no_parking_nearby", "nothing within the radius");
            logger.LogInformation("{Tool}: no parking within {Radius} m of {Lat},{Lon}", tool, radius, latitude, longitude);
            return FormattableString.Invariant($"No APCOA Flow parking within {radius:0} m of that position. Use find_parkings with a larger radius or a name.");
        }

        var first = near[0];
        var insideCount = near.Count(p => p.Inside);
        var clear = near.Count == 1
                    || (first.Inside && insideCount == 1)
                    || (!first.Inside && near[1].DistanceMeters - first.DistanceMeters >= GpsToleranceMeters);
        if (!clear)
        {
            var candidates = near.TakeWhile(p => p.Inside || p.DistanceMeters - first.DistanceMeters < GpsToleranceMeters).ToList();
            ApcoaTelemetry.Fail("ambiguous_location", $"{candidates.Count} parkings within GPS tolerance");
            logger.LogInformation("{Tool}: {Count} parkings too close to call at {Lat},{Lon}", tool, candidates.Count, latitude, longitude);
            return "More than one parking is right here, too close to tell apart by GPS. Nothing was started. Ask the user " +
                   "which one, then use start_session (or start_free_session) with its id:\n" +
                   string.Join("\n", candidates.Select(p => $"[{p.Id}] {p.Name} - {(p.Inside ? "you are inside it" : Text.Meters(p.DistanceMeters!.Value))}"));
        }

        ApcoaTelemetry.Tag(ApcoaTelemetry.Tags.DistanceMeters, first.DistanceMeters);
        var note = first.Inside ? "" : $" ({Text.Meters(first.DistanceMeters!.Value)} away)";
        return $"Nearest parking: {first.Name}{note}.\n" + await start(first.Id, first.Name);
    });

    // ── Formatting ─────────────────────────────────────────────────────────────────────────────

    internal string DescribeSession(Session s, DateTimeOffset now)
    {
        var sb = new StringBuilder($"[{s.Id}] {s.Space?.Name ?? "unknown parking"} - {s.Vehicle?.LicensePlate}, from {ParkingTime.At(s.StartDate, time, s.Space?.Id)}");
        if (s.EndDate is { } end)
        {
            var left = end - now;
            sb.Append($" until {ParkingTime.At(end, time, s.Space?.Id)}");
            sb.Append(left > TimeSpan.Zero ? $" ({Text.Duration((int)Math.Ceiling(left.TotalMinutes))} left)" : " (overdue)");
        }
        else
            sb.Append($" ({Text.NoEndReminder})");
        sb.Append(s.PaymentFlow switch
        {
            "prePay" => ", paid at start",
            "postPay" => ", charged at the end",
            _ => "",
        });
        if (!s.SessionCanBeExtended) sb.Append(", can't be extended");
        if (!s.SessionCanBeStopped) sb.Append(", can't be stopped early");
        return sb.ToString();
    }

    /// <summary>"up to 5 h: 0.00 PLN, 6 h: 3.00 PLN, 7–24 h: 5.00 PLN" — runs of hours at the same price.</summary>
    internal static string Curve(List<TariffTable.Mark> marks)
    {
        var parts = new List<string>();
        for (var i = 0; i < marks.Count;)
        {
            var j = i;
            while (j + 1 < marks.Count && marks[j + 1].Price.Amount == marks[i].Price.Amount) j++;
            string Hours(TariffTable.Mark m) => Text.Duration(m.Minutes);
            var span = i == 0 ? $"up to {Hours(marks[j])}" : i == j ? Hours(marks[i]) : $"{Text.Duration(marks[i].Minutes)}–{Hours(marks[j])}";
            parts.Add($"{span}: {marks[i].Price}");
            i = j + 1;
        }
        return string.Join(", ", parts);
    }

    private static string Price(string? apiPrice) => Money.TryParse(apiPrice, out var money) ? money.ToString() : apiPrice ?? "?";
}

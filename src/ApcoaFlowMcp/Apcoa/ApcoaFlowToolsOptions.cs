using System.ComponentModel.DataAnnotations;

namespace ApcoaFlowMcp.Apcoa;

/// <summary>Options for the parking MCP tools. Bound from the "ApcoaFlow" configuration section.</summary>
public class ApcoaFlowToolsOptions
{
    /// <summary>
    /// Default search radius (metres) used by the current-location start tools when finding the
    /// closest parking. Default 300 m. The tool may override per call.
    /// </summary>
    [Range(0d, double.MaxValue, MinimumIsExclusive = true)]
    public double CurrentLocationRadiusMeters { get; set; } = 300d;
}

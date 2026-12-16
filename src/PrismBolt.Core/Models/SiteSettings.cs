namespace PrismBolt.Core.Models;

/// <summary>
/// Per-origin overrides. Introduced in the schema now so later milestones can add
/// UI without further migrations to the core table shape.
/// </summary>
public sealed class SiteSettings
{
    public string Origin { get; set; } = string.Empty;
    public double ZoomFactor { get; set; } = 1.0;
    public string CustomCss { get; set; } = string.Empty;
    public bool DarkMode { get; set; }
    public bool KeepAwake { get; set; }
    public bool AdBlockEnabled { get; set; } = true;
    public string TranslateLanguage { get; set; } = string.Empty;
    public string HiddenSelectors { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

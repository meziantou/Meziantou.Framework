namespace Meziantou.Framework.Diagnostics.ContextSnapshot;

/// <summary>Represents a snapshot of the current culture settings including current culture, UI culture, and globalization mode.</summary>
public sealed class CultureSnapshot
{
    internal CultureSnapshot()
    {
        GlobalizationInvariant = GlobalizationHelper.IsGlobalizationInvariant();
        if (AppContext.TryGetSwitch("System.Globalization.PredefinedCulturesOnly", out var usePredefinedCulturesOnly))
        {
            UsePredefinedCulturesOnly = usePredefinedCulturesOnly;
        }

        CurrentCulture = CultureInfoSnapshot.Get(CultureInfo.CurrentCulture);
        CurrentUICulture = CultureInfoSnapshot.Get(CultureInfo.CurrentUICulture);
        DefaultThreadCurrentCulture = CultureInfoSnapshot.Get(CultureInfo.DefaultThreadCurrentCulture);
        DefaultThreadCurrentUICulture = CultureInfoSnapshot.Get(CultureInfo.DefaultThreadCurrentUICulture);
    }

    public bool GlobalizationInvariant { get; }
    public bool? UsePredefinedCulturesOnly { get; }
    public CultureInfoSnapshot? CurrentCulture { get; }
    public CultureInfoSnapshot? CurrentUICulture { get; }
    public CultureInfoSnapshot? DefaultThreadCurrentCulture { get; }
    public CultureInfoSnapshot? DefaultThreadCurrentUICulture { get; }
}

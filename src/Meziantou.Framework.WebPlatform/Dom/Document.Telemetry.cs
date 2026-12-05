using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Dom;

// The telemetry of the navigation that created the document (see BrowsingContext.Telemetry.cs): it ends when the document
// is completely loaded, or when it is replaced before.
public partial class Document
{
    private WebPlatformTelemetry.Measure _navigationMeasure;
    private bool _navigationTopLevel;

    /// <summary>Gives the document the measure of the navigation that created it, which ends when the document is completely loaded.</summary>
    internal void SetNavigationTelemetry(in WebPlatformTelemetry.Measure measure, bool topLevel)
    {
        if (CompletelyLoaded)
        {
            WebPlatformTelemetry.StopNavigation(measure, topLevel, WebPlatformTelemetry.NavigationOutcomeCompleted);
            return;
        }

        _navigationMeasure = measure;
        _navigationTopLevel = topLevel;
    }

    /// <summary>Returns the measure of the navigation that created the document while it is loading, and removes it from the document.</summary>
    internal WebPlatformTelemetry.Measure TakeNavigationTelemetry()
    {
        var measure = _navigationMeasure;
        _navigationMeasure = default;
        return measure;
    }

    /// <summary>Makes the activity of the navigation that created the document the current activity, while the document is loading.</summary>
    internal WebPlatformTelemetry.ActivityScope EnterNavigationActivity() => WebPlatformTelemetry.EnterActivity(_navigationMeasure.Activity);

    private void AddNavigationTelemetryEvent(string name) => WebPlatformTelemetry.AddEvent(_navigationMeasure, name);

    /// <summary>Ends the measure of the navigation that created the document, if it is still loading.</summary>
    internal void EndNavigationTelemetry(string outcome)
    {
        if (!_navigationMeasure.IsActive)
            return;

        var measure = TakeNavigationTelemetry();
        WebPlatformTelemetry.StopNavigation(measure, _navigationTopLevel, outcome);
    }
}

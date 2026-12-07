using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Dom;

// The telemetry of the navigations (see WebPlatformTelemetry): the measure of a navigation starts with the navigation, moves
// to its document when the document is created, and ends with the load event of the document (see Document.Telemetry.cs).
public sealed partial class BrowsingContext
{
    /// <summary>The measure of the ongoing navigation, until it creates a document.</summary>
    private WebPlatformTelemetry.Measure _navigationMeasure;

    private void StartNavigationTelemetry(UrlRecord url, NavigationHistoryBehavior historyHandling, bool traversal)
    {
        EndNavigationTelemetry(WebPlatformTelemetry.NavigationOutcomeAborted);
        _navigationMeasure = WebPlatformTelemetry.StartNavigation(url, GetNavigationType(historyHandling, traversal), topLevel: Parent is null);
    }

    private static string GetNavigationType(NavigationHistoryBehavior historyHandling, bool traversal)
    {
        if (traversal)
            return WebPlatformTelemetry.NavigationTypeTraverse;

        return historyHandling == NavigationHistoryBehavior.Replace ? WebPlatformTelemetry.NavigationTypeReplace : WebPlatformTelemetry.NavigationTypePush;
    }

    /// <summary>Ends the measure of the ongoing navigation, if any (e.g. it is aborted, or it ends without a new document).</summary>
    private void EndNavigationTelemetry(string outcome)
    {
        if (!_navigationMeasure.IsActive)
            return;

        var measure = _navigationMeasure;
        _navigationMeasure = default;
        WebPlatformTelemetry.StopNavigation(measure, topLevel: Parent is null, outcome);
    }

    /// <summary>
    /// Loads the document of a navigation (see <see cref="LoadDocumentCore"/>): the document takes the measure of the
    /// navigation, which ends with its load event, and the steps that create it are part of the activity of the navigation.
    /// </summary>
    private Document LoadDocument(UrlRecord url, DocumentParameters parameters, DocumentResource resource)
    {
        WebPlatformTelemetry.Measure measure;
        if (_navigationMeasure.IsActive)
        {
            measure = _navigationMeasure;
            _navigationMeasure = default;
            Document.EndNavigationTelemetry(WebPlatformTelemetry.NavigationOutcomeAborted);
        }
        else
        {
            // The document replaces the active document that is still loading (e.g. the result of an XSLT transformation)
            measure = Document.TakeNavigationTelemetry();
        }

        if (!measure.IsActive)
            return LoadDocumentCore(url, parameters, resource);

        WebPlatformTelemetry.AddEvent(measure, WebPlatformTelemetry.NavigationResponseEventName);
        Document document;
        using (WebPlatformTelemetry.EnterActivity(measure.Activity))
        {
            try
            {
                document = LoadDocumentCore(url, parameters, resource);
            }
            catch
            {
                WebPlatformTelemetry.StopNavigation(measure, topLevel: Parent is null, WebPlatformTelemetry.NavigationOutcomeAborted);
                throw;
            }
        }

        document.SetNavigationTelemetry(measure, topLevel: Parent is null);
        return document;
    }
}

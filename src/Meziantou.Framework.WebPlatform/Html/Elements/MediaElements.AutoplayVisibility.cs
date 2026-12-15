using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Dom;

// The optional behavior of the autoplay attribute of the videos (https://html.spec.whatwg.org/multipage/media.html#ready-states):
// as in the browsers, a muted video played by its autoplay attribute is
// paused when it leaves the viewport (or is not rendered anymore), and played again when it comes back. A video that was never
// visible is not paused, and the calls of play() and pause() give the control of the playback to the page.
public partial class HtmlMediaElement
{
    private bool _wasVisibleWhileAutoplaying;
    private bool _wasRenderedWhenAutoplayStarted;
    private bool _pausedWhileNotVisible;

    /// <summary>
    /// Whether the element is in a frame that is not visible and whose document is not allowed to use the
    /// "media-playback-while-not-visible" policy-controlled feature (https://wicg.github.io/iframe-media-pausing/): the element
    /// cannot play, and it is paused when its frame is hidden.
    /// </summary>
    private bool IsBlockedWhileNotVisible
        => IsPausedWhenNotVisible && IsInHiddenFrame(NodeDocument);

    private bool IsPausedWhenNotVisible
        => NodeDocument is { BrowsingContext.Container: not null } document && !PermissionsPolicyAlgorithms.IsAllowedToUse(document, PolicyControlledFeature.MediaPlaybackWhileNotVisible);

    /// <summary>Whether a container of the document is not rendered, is not visible (<c>visibility</c>) or has an empty content box.</summary>
    private static bool IsInHiddenFrame(Document document)
    {
        for (var current = document; current.BrowsingContext?.Container is { } container; current = container.NodeDocument)
        {
            if (!ComputedStyleDeclarations.IsBeingRendered(container) || container.NodeDocument.GetStyleEngine().GetStyle(container).GetComputedValue("visibility") != "visible")
                return true;

            if (StyleEngine.CreateEnvironment(current) is { Width: <= 0 } or { Height: <= 0 })
                return true;
        }

        return false;
    }

    /// <summary>Pauses the element when its frame was hidden. Returns whether its frame must still be observed.</summary>
    internal bool PauseWhenNotVisible()
    {
        if (_paused || !IsPausedWhenNotVisible)
            return false;

        if (!IsInHiddenFrame(NodeDocument))
            return true;

        InternalPauseSteps();
        return false;
    }

    /// <summary>The autoplay attribute started the playback: the visibility of a muted video is observed.</summary>
    private void ObserveAutoplayVisibility()
    {
        var document = NodeDocument;
        if (this is not HtmlVideoElement || !IsMuted || document.BrowsingContext is not { Options.EffectiveFeatures.IntersectionObserverEnabled: true })
            return;

        _wasVisibleWhileAutoplaying = false;
        _wasRenderedWhenAutoplayStarted = ComputedStyleDeclarations.IsBeingRendered(this);
        document.AutoplayIntersectionObserver ??= new IntersectionObserver(document, OnAutoplayIntersection, IntersectionMargin.Zero);

        // The element may be observed since the autoplay of its previous resource: a new observation reports its visibility again
        document.AutoplayIntersectionObserver.Unobserve(this);
        document.AutoplayIntersectionObserver.Observe(this);
    }

    private static void OnAutoplayIntersection(IReadOnlyList<IntersectionObserverEntry> entries, IntersectionObserver observer)
    {
        foreach (var entry in entries)
        {
            if (entry.Target is HtmlMediaElement element && !element.OnAutoplayVisibilityChanged(entry.IsIntersecting))
            {
                observer.Unobserve(element);
            }
        }
    }

    /// <summary>Pauses or resumes the video, and returns whether its visibility must still be observed.</summary>
    private bool OnAutoplayVisibilityChanged(bool isVisible)
    {
        if (!_canAutoplay || !IsMuted || !HasAttributeWithLocalName("autoplay"))
        {
            _pausedWhileNotVisible = false;
            return false;
        }

        if (isVisible)
        {
            _wasVisibleWhileAutoplaying = true;
            if (_pausedWhileNotVisible)
            {
                _pausedWhileNotVisible = false;
                if (_readyState == HaveEnoughData && IsEligibleForAutoplay && IsAllowedToPlay)
                {
                    StartAutoplay();
                    UpdatePlayback();
                }
            }
        }
        else if (!_paused && (_wasVisibleWhileAutoplaying || (_wasRenderedWhenAutoplayStarted && !ComputedStyleDeclarations.IsBeingRendered(this))))
        {
            // The page may hide the video before its first observation (e.g. in a listener of its playing event)
            _pausedWhileNotVisible = true;
            PausePlayback();
        }

        return true;
    }
}

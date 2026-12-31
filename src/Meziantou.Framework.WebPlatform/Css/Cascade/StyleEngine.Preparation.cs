using Meziantou.Framework.WebPlatform.Css.Fonts;
using Meziantou.Framework.WebPlatform.Css.Values;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

internal sealed partial class StyleEngine
{
    private static int s_isPreparationStarted;

    /// <summary>
    /// Creates the data that every rendered document needs on other threads, the first time a browsing context that renders its
    /// documents is created: the rules of the user agent style sheet, the presentational hints and the default font. Most of the
    /// time of the first page of a process is the compilation of the code by the JIT compiler, and this data is the largest part
    /// that does not depend on the page: it is created while the calling thread creates and parses the document.
    /// </summary>
    /// <remarks>
    /// The threads that need the data wait for it, or create it when the thread pool did not start the work yet: nothing depends
    /// on this method.
    /// </remarks>
    /// <param name="scriptingEnabled">Whether the scripts of the browsing context are enabled, which selects the rules of the user agent style sheet.</param>
    public static void StartPreparation(bool scriptingEnabled)
    {
        if (Volatile.Read(ref s_isPreparationStarted) != 0 || Interlocked.Exchange(ref s_isPreparationStarted, 1) != 0)
            return;

        if (OperatingSystem.IsBrowser() || System.Environment.ProcessorCount == 1)
            return;

        // The rules need the properties, which are created while the parser of the style sheets starts
        Prepare(static _ => CssPropertyRegistry.PropertyNameCount);
        Prepare(static scriptingEnabled =>
        {
            GetUserAgentRuleSet((Quirks: false, Html: true, scriptingEnabled, SvgImage: false, ForcedColors: false, VisualHebrew: false));
            return PresentationalHintRuleSet.Value;
        });
        Prepare(static _ => BundledFonts.GetFamilyFonts(BundledFonts.DefaultFamily)[0].Font);

        void Prepare(Func<bool, object> create)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static state =>
            {
                try
                {
                    state.create(state.scriptingEnabled);
                }
                catch (Exception)
                {
                    // It would end the process. The thread that needs the data gets the exception.
                }
            }, (create, scriptingEnabled), preferLocal: false);
        }
    }
}

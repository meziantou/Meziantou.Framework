namespace Meziantou.Framework.Pdf.Objects;

/// <summary>
/// Counts the changes the caches built from several objects depend on: those of the tracked dictionaries and arrays
/// (<see cref="PdfDictionary.IsTracked"/>, <see cref="PdfDictionary.IsFieldTracked"/>, <see cref="PdfArray.IsTracked"/>), and
/// the replacements of the indirect objects.
/// A cache is valid while the count is the one from before it was built: it checks one number, whatever the number of
/// objects. The count is shared by the documents, as the objects do not know theirs: a change of another document only
/// makes a cache be built again.
/// </summary>
internal static class PdfObjectChangeTracker
{
    private static long s_version;

    public static long Version => Interlocked.Read(ref s_version);

    public static void ReportChange() => Interlocked.Increment(ref s_version);
}

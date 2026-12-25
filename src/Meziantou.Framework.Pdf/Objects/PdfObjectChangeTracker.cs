namespace Meziantou.Framework.Pdf.Objects;

/// <summary>
/// Counts the changes the caches built from several objects depend on: those of the tracked dictionaries and arrays
/// (<see cref="PdfDictionary.Track"/>, <see cref="PdfDictionary.TrackField"/>, <see cref="PdfArray.Track"/>), and the
/// replacements of the indirect objects.
/// A cache is valid while the count is the one from before it was built: it checks one number, whatever the number of
/// objects.
/// </summary>
/// <remarks>
/// Each document has a scope (<see cref="PdfIndirectObjectCollection.ChangeScope"/>) with its own count, so that the
/// changes of a document do not make the caches of the others be built again: an application can modify many documents at
/// the same time. There are few scopes, which the documents share once they are all taken, since each tracked object holds
/// the one of its document. An object tracked by two documents reports its changes to all of them.
/// </remarks>
internal static class PdfObjectChangeTracker
{
    /// <summary>The scope of the objects that several documents track: their changes are changes of every scope.</summary>
    private const byte SharedScope = 0;

    private static readonly long[] Versions = new long[byte.MaxValue + 1];
    private static int s_lastScope = -1;

    /// <summary>Gets the scope of a new document.</summary>
    public static byte CreateScope() => (byte)(((uint)Interlocked.Increment(ref s_lastScope) % byte.MaxValue) + 1);

    /// <summary>Gets the scope of an object that is tracked for a document.</summary>
    /// <param name="scope">The scope of the document.</param>
    /// <param name="current">The scope of the object, or <see langword="null"/> when it is not tracked yet.</param>
    public static byte Combine(byte scope, byte? current) => current is null || current == scope ? scope : SharedScope;

    public static long GetVersion(byte scope) => Interlocked.Read(ref Versions[scope]) + (scope == SharedScope ? 0 : Interlocked.Read(ref Versions[SharedScope]));

    public static void ReportChange(byte scope) => Interlocked.Increment(ref Versions[scope]);
}

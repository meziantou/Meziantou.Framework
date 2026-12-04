namespace Meziantou.Framework.WebPlatform.Media;

/// <summary>The media backends combined by <see cref="MediaBackend.Combine"/>, asked in order.</summary>
internal sealed class CompositeMediaBackend(MediaBackend[] backends) : MediaBackend
{
    public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs)
    {
        var result = MediaTypeSupport.NotSupported;
        foreach (var backend in backends)
        {
            var support = backend.CanPlayType(mimeType, codecs);
            if (support > result)
            {
                result = support;
                if (result is MediaTypeSupport.Probably)
                    break;
            }
        }

        return result;
    }

    public override MediaSegmentParser? CreateSegmentParser(string mimeType, IReadOnlyList<string> codecs)
    {
        foreach (var backend in backends)
        {
            if (backend.CreateSegmentParser(mimeType, codecs) is { } parser)
                return parser;
        }

        return null;
    }

    public override MediaResourceMatch Match(MediaResource resource)
    {
        foreach (var backend in backends)
        {
            switch (Match(backend, resource))
            {
                case MediaResourceMatch.NeedMoreData:
                    return MediaResourceMatch.NeedMoreData;
                case MediaResourceMatch.Supported:
                    return MediaResourceMatch.Supported;
            }
        }

        return MediaResourceMatch.NotSupported;
    }

    public override MediaPlayer? CreatePlayer(MediaResource resource)
    {
        foreach (var backend in backends)
        {
            switch (Match(backend, resource))
            {
                // A backend that recognizes the format decides before the next ones: CreatePlayer is called again with more bytes
                case MediaResourceMatch.NeedMoreData:
                    return null;

                // A backend that does not override Match tells it does not play the resource by returning no player
                case MediaResourceMatch.Supported when backend.CreatePlayer(resource) is { } player:
                    return player;
            }
        }

        return null;
    }

    private static MediaResourceMatch Match(MediaBackend backend, MediaResource resource)
    {
        var match = backend.Match(resource);
        return match is MediaResourceMatch.NeedMoreData && resource.IsComplete ? MediaResourceMatch.NotSupported : match;
    }
}

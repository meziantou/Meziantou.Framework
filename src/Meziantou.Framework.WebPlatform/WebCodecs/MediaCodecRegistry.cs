using Meziantou.Framework.WebPlatform.Media;

namespace Meziantou.Framework.WebPlatform.WebCodecs;

/// <summary>The owner of codec implementations registered in a <see cref="MediaCodecRegistry"/>.</summary>
internal interface IMediaCodecOwner
{
    /// <summary>Called when the global object of the owner is destroyed: the owner releases its codec implementations, and does not use codecs anymore.</summary>
    void OnGlobalDestroyed();
}

/// <summary>
/// The codec implementations in use in a global object. They can hold native resources that the garbage collector does not
/// see: each one is disposed once, by its owner, or when its owner was collected, or when the global object is destroyed. It
/// is used by the thread of the event loop of the global object.
/// </summary>
internal sealed class MediaCodecRegistry
{
    private const int MinCollectionThreshold = 16;

    private readonly Dictionary<MediaCodecImplementation, WeakReference<IMediaCodecOwner>> _codecs = new(ReferenceEqualityComparer.Instance);
    private int _collectionThreshold = MinCollectionThreshold;

    /// <summary>Adds a codec implementation used by an owner, which must release it with <see cref="Release"/>.</summary>
    public void Add(IMediaCodecOwner owner, MediaCodecImplementation codec)
    {
        if (_codecs.Count >= _collectionThreshold)
        {
            ReleaseCollectedOwners();
            _collectionThreshold = Math.Max(MinCollectionThreshold, _codecs.Count * 2);
        }

        _codecs.Add(codec, new WeakReference<IMediaCodecOwner>(owner));
    }

    /// <summary>Disposes a codec implementation, unless it is already disposed.</summary>
    public void Release(MediaCodecImplementation codec)
    {
        if (_codecs.Remove(codec))
        {
            codec.Dispose();
        }
    }

    /// <summary>Disposes the codec implementations whose owner was collected by the garbage collector: a page can forget a codec without closing it.</summary>
    private void ReleaseCollectedOwners()
    {
        foreach (var (codec, owner) in _codecs.ToArray())
        {
            if (!owner.TryGetTarget(out _))
            {
                Release(codec);
            }
        }
    }

    /// <summary>Disposes all the codec implementations: the global object is destroyed.</summary>
    public void OnGlobalDestroyed()
    {
        foreach (var (codec, owner) in _codecs.ToArray())
        {
            try
            {
                if (owner.TryGetTarget(out var target))
                {
                    target.OnGlobalDestroyed();
                }

                Release(codec);
            }
#pragma warning disable CA1031 // A codec that fails to be released does not prevent the release of the other resources of the global object
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}

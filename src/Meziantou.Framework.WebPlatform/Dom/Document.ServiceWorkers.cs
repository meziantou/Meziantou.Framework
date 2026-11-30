namespace Meziantou.Framework.WebPlatform.Dom;

public partial class Document
{
    private ServiceWorkerRecord? _activeServiceWorker;
    private string? _environmentId;
    private ServiceWorkerRecord? _exposedController;
    private int _pendingControllerChanges;
    private static readonly Lock ControllerLock = new();

    /// <summary>
    /// The active service worker of the environment the document represents (https://html.spec.whatwg.org/multipage/webappapis.html#concept-environment-active-service-worker):
    /// the service worker that controls the document (or the worker), or null. It is read by the threads of the other
    /// environments and of the service workers.
    /// </summary>
    internal ServiceWorkerRecord? ActiveServiceWorker
    {
        get => Volatile.Read(ref _activeServiceWorker);
        set => Volatile.Write(ref _activeServiceWorker, value);
    }

    /// <summary>
    /// The controller exposed to the scripts (<c>navigator.serviceWorker.controller</c>). It only changes in the tasks queued
    /// by <see cref="ChangeController"/>, after the tasks queued before them: a script never gets a controller that is not
    /// the active worker of its registration object yet. The requests use <see cref="ActiveServiceWorker"/>.
    /// </summary>
    internal ServiceWorkerRecord? ExposedController
    {
        get
        {
            lock (ControllerLock)
            {
                return _pendingControllerChanges > 0 ? _exposedController : ActiveServiceWorker;
            }
        }
    }

    /// <summary>
    /// Changes the active service worker of a client from another thread (e.g. <c>clients.claim()</c>), and queues the task
    /// that exposes it to the scripts and runs <paramref name="notify"/> (the <c>controllerchange</c> event).
    /// </summary>
    internal void ChangeController(ServiceWorkerRecord? worker, Action<Action> queueTask, Action notify)
    {
        // The tasks of two changes are queued in the order of the changes
        lock (ControllerLock)
        {
            if (_pendingControllerChanges++ == 0)
            {
                _exposedController = ActiveServiceWorker;
            }

            ActiveServiceWorker = worker;
            queueTask(() =>
            {
                lock (ControllerLock)
                {
                    _pendingControllerChanges--;
                    _exposedController = _pendingControllerChanges == 0 ? null : worker;
                }

                notify();
            });
        }
    }

    /// <summary>The id of the environment the document represents (https://html.spec.whatwg.org/multipage/webappapis.html#concept-environment-id).</summary>
    internal string EnvironmentId
    {
        get => Volatile.Read(ref _environmentId) ?? Interlocked.CompareExchange(ref _environmentId, Guid.NewGuid().ToString("D"), null) ?? _environmentId;
        set => _environmentId = value;
    }

    /// <summary>The entry of the environment in the service worker clients of its browsing context group, or null.</summary>
    internal ServiceWorkerClientEntry? ServiceWorkerClient { get; set; }
}

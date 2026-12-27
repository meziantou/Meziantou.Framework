using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>https://dom.spec.whatwg.org/#callbackdef-eventlistener</summary>
/// <seealso href="https://dom.spec.whatwg.org/#callbackdef-eventlistener"/>
[IdlInterface("EventListener", "https://dom.spec.whatwg.org/#callbackdef-eventlistener")]
public interface IEventListener
{
    /// <summary>Handles the event dispatched to the listener.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-eventlistener-handleevent"/>
    [IdlMember("handleEvent", "https://dom.spec.whatwg.org/#dom-eventlistener-handleevent")]
    void HandleEvent(Event @event);
}

/// <summary>https://dom.spec.whatwg.org/#dictdef-eventlisteneroptions</summary>
/// <seealso href="https://dom.spec.whatwg.org/#dictdef-eventlisteneroptions"/>
[IdlInterface("EventListenerOptions", "https://dom.spec.whatwg.org/#dictdef-eventlisteneroptions")]
public class EventListenerOptions
{
    /// <summary>Gets a value indicating whether the listener is registered for the capture phase.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-eventlisteneroptions-capture"/>
    [IdlMember("capture", "https://dom.spec.whatwg.org/#dom-eventlisteneroptions-capture")]
    public bool Capture { get; init; }
}

/// <summary>https://dom.spec.whatwg.org/#dictdef-addeventlisteneroptions</summary>
/// <seealso href="https://dom.spec.whatwg.org/#dictdef-addeventlisteneroptions"/>
[IdlInterface("AddEventListenerOptions", "https://dom.spec.whatwg.org/#dictdef-addeventlisteneroptions")]
public sealed class AddEventListenerOptions : EventListenerOptions
{
    /// <summary>
    /// Gets a value indicating whether the listener never calls <c>preventDefault()</c>, or null to use the default.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-addeventlisteneroptions-passive"/>
    [IdlMember("passive", "https://dom.spec.whatwg.org/#dom-addeventlisteneroptions-passive")]
    public bool? Passive { get; init; }

    /// <summary>Gets a value indicating whether the listener is removed after it is invoked once.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-addeventlisteneroptions-once"/>
    [IdlMember("once", "https://dom.spec.whatwg.org/#dom-addeventlisteneroptions-once")]
    public bool Once { get; init; }

    /// <summary>Gets the signal that removes the listener when it is aborted.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-addeventlisteneroptions-signal"/>
    [IdlMember("signal", "https://dom.spec.whatwg.org/#dom-addeventlisteneroptions-signal")]
    public AbortSignal? Signal { get; init; }
}

/// <summary>A callback implemented by a script: the global object of its associated realm.</summary>
internal interface IScriptCallback
{
    /// <summary>The global object of the associated realm of the callback (https://webidl.spec.whatwg.org/#dfn-associated-realm).</summary>
    GlobalScope CallbackGlobal { get; }
}

/// <summary>An event listener (https://dom.spec.whatwg.org/#concept-event-listener).</summary>
internal sealed class EventListenerEntry
{
    public required string Type { get; init; }

    /// <summary>An <see cref="IEventListener"/> or a <see cref="Delegate"/> (<c>Action&lt;Event&gt;</c>).</summary>
    public required object? Callback { get; set; }

    public bool Capture { get; init; }

    public bool? Passive { get; set; }

    /// <summary>Whether <see cref="Passive"/> is the default passive value of the target (https://dom.spec.whatwg.org/#default-passive-value), not an option of the listener.</summary>
    public bool PassiveByDefault { get; set; }

    public bool Once { get; init; }

    /// <summary>The algorithm of the signal of the listener that removes the listener when it is aborted, removed with the listener.</summary>
    public AbortSignal.AbortAlgorithm? AbortAlgorithm { get; set; }

    public bool Removed { get; set; }
}

/// <summary>https://dom.spec.whatwg.org/#interface-eventtarget</summary>
/// <seealso href="https://dom.spec.whatwg.org/#eventtarget"/>
[IdlInterface("EventTarget", "https://dom.spec.whatwg.org/#eventtarget")]
public partial class EventTarget
{
    /// <summary>
    /// The event listener list of an event target that is not a node (or its <see cref="EventTargetData"/> when it has a
    /// relevant global object), or the rare data of a node (see <see cref="Node.RareData"/>), which holds the event listener
    /// list of the node: most nodes have no listeners, and the field is shared to keep them small.
    /// </summary>
    private object? _listenersOrRareData;

    /// <summary>The storage of the rare data of a node (see <see cref="Node.RareData"/>).</summary>
    private protected object? ListenersOrRareData
    {
        get => _listenersOrRareData;
        set => _listenersOrRareData = value;
    }

    /// <summary>A list that has more listeners than this grows geometrically, and keeps a tombstone instead of a removed listener.</summary>
    private const int MaxCopiedListenerCount = 8;

    /// <summary>Replaces a removed listener, so that the others keep their index.</summary>
    private static readonly EventListenerEntry RemovedListenerTombstone = new() { Type = "", Callback = null, Removed = true };

    // Dispatching an event uses the array as the clone of the event listener list
    // (https://dom.spec.whatwg.org/#concept-event-listener-invoke) without copying it: an index of the array never gets another
    // listener once it has one (it can only become a tombstone, which is not invoked), and the listeners added in the free
    // slots at the end of the array are after the ones that the dispatch reads (see EventListenerList). The array of a list
    // that has a few listeners has no free slot and no tombstone.
    private EventListenerEntry?[]? EventListeners
    {
        get => _listenersOrRareData switch
        {
            NodeRareData rareData => rareData.EventListeners,
            EventTargetData data => data.Listeners,
            var listeners => (EventListenerEntry?[]?)listeners,
        };
        set
        {
            if (this is not Node node)
            {
                if (_listenersOrRareData is EventTargetData data)
                {
                    data.Listeners = value;
                }
                else
                {
                    _listenersOrRareData = value;
                }
            }
            else if (value is not null || node.RareDataOrNull is not null)
            {
                node.RareData.EventListeners = value;
            }
        }
    }

    /// <summary>Creates an event target.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-eventtarget-eventtarget"/>
    [IdlMember("constructor", "https://dom.spec.whatwg.org/#dom-eventtarget-eventtarget")]
    public EventTarget()
    {
        // The relevant global object of the event targets that are not nodes is the current global object, if any
        if (this is not Node && GlobalScope.Current is { } global)
        {
            _listenersOrRareData = new EventTargetData { Global = global };
        }
    }

    /// <summary>
    /// The relevant global object (https://html.spec.whatwg.org/multipage/webappapis.html#concept-relevant-global): the window
    /// of the node document for nodes, or the current global object when the target was created (a window or the global
    /// object of a worker), if any.
    /// </summary>
    internal virtual GlobalScope? RelevantGlobal => (_listenersOrRareData as EventTargetData)?.Global;

    /// <summary>Sets the relevant global object of an event target created for another global object (e.g. a transferred message port).</summary>
    internal void SetRelevantGlobalCore(GlobalScope global)
    {
        // A node has the relevant global object of its node document (Node overrides RelevantGlobal)
        if (this is Node)
            return;

        if (_listenersOrRareData is EventTargetData data)
        {
            data.Global = global;
        }
        else
        {
            _listenersOrRareData = new EventTargetData { Listeners = (EventListenerEntry?[]?)_listenersOrRareData, Global = global };
        }
    }

    /// <summary>
    /// The event listener list and the relevant global object of an event target that is not a node: a field of the target
    /// rather than an entry of a table, which would take a GC handle, allocated under a lock shared by all the threads.
    /// </summary>
    private sealed class EventTargetData
    {
        public EventListenerEntry?[]? Listeners { get; set; }

        public GlobalScope? Global { get; set; }
    }

    /// <summary>
    /// The event listener list (https://dom.spec.whatwg.org/#eventtarget-event-listener-list). The listeners added later are not
    /// in the returned span, and the ones removed later are marked as removed (<see cref="EventListenerEntry.Removed"/>), or
    /// replaced with an entry marked as removed.
    /// </summary>
    internal ReadOnlySpan<EventListenerEntry> EventListenerList
    {
        get
        {
            if (EventListeners is not { } listeners)
                return default;

            // The slots before the count are not null
            return listeners.AsSpan(0, GetUsedSlotCount(listeners))!;
        }
    }

    /// <summary>Returns the number of slots before the free ones, which are at the end of the array.</summary>
    private static int GetUsedSlotCount(EventListenerEntry?[] listeners)
    {
        if (listeners[^1] is not null)
            return listeners.Length;

        var low = 0;
        var high = listeners.Length - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (listeners[middle] is null)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    private void AppendEventListener(EventListenerEntry listener)
    {
        if (EventListeners is not { } listeners)
        {
            EventListeners = [listener];
            return;
        }

        var count = GetUsedSlotCount(listeners);
        if (count < listeners.Length)
        {
            listeners[count] = listener;
        }
        else if (count < MaxCopiedListenerCount)
        {
            EventListeners = [.. listeners, listener];
        }
        else
        {
            EventListeners = CopyEventListeners(listeners, count * 2, listener);
        }
    }

    /// <summary>Copies the listeners that are not removed, followed by <paramref name="addedListener"/>.</summary>
    private static EventListenerEntry?[] CopyEventListeners(ReadOnlySpan<EventListenerEntry?> listeners, int capacity, EventListenerEntry? addedListener)
    {
        var result = new EventListenerEntry?[capacity];
        var count = 0;
        foreach (var listener in listeners)
        {
            if (listener is { Removed: false })
            {
                result[count++] = listener;
            }
        }

        if (addedListener is not null)
        {
            result[count] = addedListener;
        }

        return result;
    }

    /// <summary>Removes a listener of the event listener list. Returns false when the list does not contain it.</summary>
    private bool RemoveFromEventListenerList(EventListenerEntry listener)
    {
        if (EventListeners is not { } listeners)
            return false;

        var index = Array.IndexOf(listeners, listener);
        if (index < 0)
            return false;

        if (listeners.Length <= MaxCopiedListenerCount)
        {
            EventListeners = listeners.Length == 1 ? null : [.. listeners.AsSpan(0, index), .. listeners.AsSpan(index + 1)];
            return true;
        }

        listeners[index] = RemovedListenerTombstone;
        var used = listeners.AsSpan(0, GetUsedSlotCount(listeners));
        var remaining = 0;
        foreach (var entry in used)
        {
            if (!ReferenceEquals(entry, RemovedListenerTombstone))
            {
                remaining++;
            }
        }

        if (remaining == 0)
        {
            EventListeners = null;
        }
        else if (remaining <= listeners.Length / 4 || remaining <= MaxCopiedListenerCount)
        {
            EventListeners = CopyEventListeners(used, remaining, addedListener: null);
        }

        return true;
    }

    /// <summary>Registers the listener for events of the given type with the given options.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-eventtarget-addeventlistener"/>
    [IdlMember("addEventListener", "https://dom.spec.whatwg.org/#dom-eventtarget-addeventlistener")]
    public void AddEventListener(string type, IEventListener? callback, AddEventListenerOptions? options = null) => AddEventListenerCore(type, callback, options);

    /// <summary>
    /// Registers the listener for events of the given type, in the capture phase when <c>useCapture</c> is true.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-eventtarget-addeventlistener"/>
    [IdlMember("addEventListener", "https://dom.spec.whatwg.org/#dom-eventtarget-addeventlistener")]
    public void AddEventListener(string type, IEventListener? callback, bool useCapture) => AddEventListenerCore(type, callback, new AddEventListenerOptions { Capture = useCapture });

    /// <summary>Registers the delegate as a listener for events of the given type with the given options.</summary>
    [NotInIdl("Convenience overload for delegates; the delegate is the identity of the listener")]
    public void AddEventListener(string type, Action<Event>? callback, AddEventListenerOptions? options = null) => AddEventListenerCore(type, callback, options);

    /// <summary>
    /// Registers the delegate as a listener for events of the given type, in the capture phase when <c>useCapture</c>
    /// is true.
    /// </summary>
    [NotInIdl("Convenience overload for delegates; the delegate is the identity of the listener")]
    public void AddEventListener(string type, Action<Event>? callback, bool useCapture) => AddEventListenerCore(type, callback, new AddEventListenerOptions { Capture = useCapture });

    /// <summary>https://dom.spec.whatwg.org/#dom-eventtarget-addeventlistener</summary>
    internal void AddEventListenerCore(string type, object? callback, AddEventListenerOptions? options)
    {
        ArgumentNullException.ThrowIfNull(type);

        // Flatten more options
        AddEventListener(new EventListenerEntry
        {
            Type = type,
            Callback = callback,
            Capture = options?.Capture ?? false,
            Passive = options?.Passive,
            Once = options?.Once ?? false,
        }, options?.Signal);
    }

    /// <summary>https://dom.spec.whatwg.org/#add-an-event-listener</summary>
    /// <param name="listener">The listener.</param>
    /// <param name="signal">The signal that removes the listener when it is aborted.</param>
    internal void AddEventListener(EventListenerEntry listener, AbortSignal? signal = null)
    {
        if (signal is { Aborted: true })
            return;

        if (listener.Callback is null)
            return;

        if (listener.Passive is null)
        {
            listener.Passive = GetDefaultPassiveValue(listener.Type);
            listener.PassiveByDefault = listener.Passive.Value;
        }

        foreach (var existing in EventListenerList)
        {
            if (existing.Type == listener.Type && Equals(existing.Callback, listener.Callback) && existing.Capture == listener.Capture)
                return;
        }

        AppendEventListener(listener);
        if (signal is not null)
        {
            listener.AbortAlgorithm = signal.AddAbortAlgorithm(() => RemoveEventListener(listener));
        }

        if (listener.Type is "scroll" or "scrollend" or "scrollsnapchange" or "scrollsnapchanging")
        {
            Css.Layout.LayoutEngine.OnScrollEventListenerAdded(this, listener.Type);
        }

        OnEventListenerAdded(listener);
    }

    /// <summary>Called when an event listener is added to the event listener list (e.g. to keep the target alive while it has listeners).</summary>
    private protected virtual void OnEventListenerAdded(EventListenerEntry listener)
    {
    }

    /// <summary>Called when an event listener is removed from the event listener list.</summary>
    private protected virtual void OnEventListenerRemoved(EventListenerEntry listener)
    {
    }

    /// <summary>Gets whether the event listener list contains a listener for the events of type <paramref name="type"/>.</summary>
    internal bool HasEventListener(string type)
    {
        foreach (var listener in EventListenerList)
        {
            if (listener.Type == type && !listener.Removed)
                return true;
        }

        return false;
    }

    /// <summary>Called when an event handler IDL attribute is set (e.g. onmessage enables the port message queue of a MessagePort).</summary>
    private protected virtual void OnEventHandlerSet(string type)
    {
    }

    // The event handler maps of the event targets that are not nodes (nodes use their rare data)
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EventTarget, Dictionary<string, EventHandlerAttribute>> EventHandlerMaps = [];

    /// <summary>Returns the event handler map (https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-map).</summary>
    internal virtual Dictionary<string, EventHandlerAttribute>? GetEventHandlerMap(bool create)
    {
        if (create)
            return EventHandlerMaps.GetValue(this, _ => new Dictionary<string, EventHandlerAttribute>(StringComparer.Ordinal));

        return EventHandlerMaps.TryGetValue(this, out var map) ? map : null;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#determining-the-target-of-an-event-handler</summary>
    internal virtual EventTarget? GetEventHandlerTarget(string type) => this;

    /// <summary>The getter of an event handler IDL attribute (https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-idl-attributes).</summary>
    internal Action<Event>? GetEventHandler(string type) => Scripting.EventHandlerCallback.ToDelegate(GetEventHandlerCallback(type));

    /// <summary>The setter of an event handler IDL attribute (https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-idl-attributes).</summary>
    internal void SetEventHandler(string type, Action<Event>? value) => SetEventHandlerCallback(type, Scripting.EventHandlerCallback.FromDelegate(value));

    /// <summary>The getter of an event handler IDL attribute, used by the script bindings (https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-idl-attributes).</summary>
    internal Scripting.EventHandlerCallback? GetEventHandlerCallback(string type)
    {
        var target = GetEventHandlerTarget(type);
        if (target?.GetEventHandlerMap(create: false) is { } map && map.TryGetValue(type, out var handler))
            return handler.GetCurrentValue();

        return null;
    }

    /// <summary>The setter of an event handler IDL attribute, used by the script bindings (https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-idl-attributes).</summary>
    internal void SetEventHandlerCallback(string type, Scripting.EventHandlerCallback? value)
    {
        OnEventHandlerSet(type);
        var target = GetEventHandlerTarget(type);
        if (target is null)
            return;

        var map = target.GetEventHandlerMap(create: value is not null);
        if (map is null)
            return;

        if (!map.TryGetValue(type, out var handler))
        {
            if (value is null)
                return;

            handler = new EventHandlerAttribute(target, type);
            map[type] = handler;
        }

        handler.SetValue(value);
    }

    /// <summary>Gets whether this object is the global object of a browsing context (a Window), which only exists when a host emulates one.</summary>
    internal virtual bool IsWindow => false;

    /// <summary>https://dom.spec.whatwg.org/#default-passive-value</summary>
    private bool GetDefaultPassiveValue(string type)
    {
        if (type is not ("touchstart" or "touchmove" or "wheel" or "mousewheel"))
            return false;

        if (IsWindow)
            return true;

        if (this is not Node node)
            return false;

        var document = node.NodeDocument;
        return ReferenceEquals(node, document) || ReferenceEquals(node, document.DocumentElement) || ReferenceEquals(node, document.Body);
    }

    /// <summary>Removes the listener registered for events of the given type and capture setting.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-eventtarget-removeeventlistener"/>
    [IdlMember("removeEventListener", "https://dom.spec.whatwg.org/#dom-eventtarget-removeeventlistener")]
    public void RemoveEventListener(string type, IEventListener? callback, EventListenerOptions? options = null) => RemoveEventListenerCore(type, callback, options?.Capture ?? false);

    /// <summary>Removes the listener registered for events of the given type and capture setting.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-eventtarget-removeeventlistener"/>
    [IdlMember("removeEventListener", "https://dom.spec.whatwg.org/#dom-eventtarget-removeeventlistener")]
    public void RemoveEventListener(string type, IEventListener? callback, bool useCapture) => RemoveEventListenerCore(type, callback, useCapture);

    /// <summary>
    /// Removes the delegate registered as a listener for events of the given type and capture setting.
    /// </summary>
    [NotInIdl("Convenience overload for delegates")]
    public void RemoveEventListener(string type, Action<Event>? callback, EventListenerOptions? options = null) => RemoveEventListenerCore(type, callback, options?.Capture ?? false);

    /// <summary>
    /// Removes the delegate registered as a listener for events of the given type and capture setting.
    /// </summary>
    [NotInIdl("Convenience overload for delegates")]
    public void RemoveEventListener(string type, Action<Event>? callback, bool useCapture) => RemoveEventListenerCore(type, callback, useCapture);

    internal void RemoveEventListenerCore(string type, object? callback, bool capture)
    {
        ArgumentNullException.ThrowIfNull(type);
        foreach (var listener in EventListenerList)
        {
            if (!listener.Removed && listener.Type == type && Equals(listener.Callback, callback) && listener.Capture == capture)
            {
                RemoveEventListener(listener);
                return;
            }
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#remove-an-event-listener</summary>
    internal void RemoveEventListener(EventListenerEntry listener)
    {
        listener.Removed = true;
        listener.AbortAlgorithm?.Remove();
        listener.AbortAlgorithm = null;
        if (RemoveFromEventListenerList(listener))
        {
            OnEventListenerRemoved(listener);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/webappapis.html#erase-all-event-listeners-and-handlers</summary>
    internal void EraseAllEventListenersAndHandlers()
    {
        if (GetEventHandlerMap(create: false) is { } map)
        {
            foreach (var handler in map.Values)
            {
                handler.SetValue(null);
            }
        }

        // https://dom.spec.whatwg.org/#remove-all-event-listeners
        var removedListeners = EventListenerList;
        if (removedListeners.Length > 0)
        {
            EventListeners = null;
            foreach (var listener in removedListeners)
            {
                if (listener.Removed)
                    continue;

                listener.Removed = true;
                listener.AbortAlgorithm?.Remove();
                listener.AbortAlgorithm = null;
                OnEventListenerRemoved(listener);
            }
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-eventtarget-dispatchevent</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-eventtarget-dispatchevent"/>
    [IdlMember("dispatchEvent", "https://dom.spec.whatwg.org/#dom-eventtarget-dispatchevent")]
    public bool DispatchEvent(Event @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.DispatchFlag || !@event.Initialized)
            throw DomException.InvalidState("The event is already being dispatched or is not initialized");

        @event.IsTrusted = false;
        return EventDispatcher.Dispatch(@event, this);
    }

    /// <summary>Fires an event created by the user agent (https://dom.spec.whatwg.org/#concept-event-fire): the event is trusted.</summary>
    internal bool FireEvent(Event @event)
    {
        @event.IsTrusted = true;
        return EventDispatcher.Dispatch(@event, this);
    }

    /// <summary>
    /// The get the parent algorithm (https://dom.spec.whatwg.org/#get-the-parent). The default returns null.
    /// </summary>
    internal virtual EventTarget? GetTheParent(Event @event) => null;

    /// <summary>Whether this target has activation behavior (https://dom.spec.whatwg.org/#eventtarget-activation-behavior).</summary>
    internal virtual bool HasActivationBehavior => false;

    internal virtual void ActivationBehavior(Event @event)
    {
    }

    /// <summary>
    /// Whether the activation behavior of this target handles the click, so that the hyperlink that contains it is not followed
    /// (https://github.com/whatwg/html/issues/10032): false for a control that does nothing or only runs a command.
    /// </summary>
    internal virtual bool HandlesActivation => true;

    /// <summary>Whether this target is a hyperlink element (with or without <c>href</c>).</summary>
    internal virtual bool IsHyperlinkElement => false;

    internal virtual bool HasLegacyPreActivationBehavior => false;

    internal virtual void LegacyPreActivationBehavior()
    {
    }

    internal virtual void LegacyCanceledActivationBehavior()
    {
    }
}

/// <summary>The dispatch algorithm (https://dom.spec.whatwg.org/#concept-event-dispatch).</summary>
internal static class EventDispatcher
{
    /// <summary>The number of exceptions reported on the thread (<see cref="Scripting.ScriptErrors.Report(Exception, GlobalScope?)"/>), to know whether a listener threw an exception.</summary>
    internal static int ReportedExceptionCount
    {
        get => s_reportedExceptionCount;
        set => s_reportedExceptionCount = value;
    }

    [ThreadStatic]
    private static int s_reportedExceptionCount;

    /// <summary>https://dom.spec.whatwg.org/#concept-retarget (a null <paramref name="b"/> retargets <paramref name="a"/> out of all the shadow trees).</summary>
    public static EventTarget? Retarget(EventTarget? a, EventTarget? b)
    {
        while (true)
        {
            if (a is not Node node || node.GetRoot() is not ShadowRoot root)
                return a;

            if (b is Node nodeB && root.IsShadowIncludingInclusiveAncestorOf(nodeB))
                return a;

            a = root.Host;
        }
    }

    public static bool Dispatch(Event @event, EventTarget target, bool legacyTargetOverride = false)
    {
        // The trusted events of the user interactions (the events of Event Timing) are traced, with their default actions
        if (!@event.IsTrusted || !WebPlatformTelemetry.IsInputEventEnabled || !EventCounts.IsConsidered(@event.Type))
            return DispatchCore(@event, target, legacyTargetOverride);

        var measure = WebPlatformTelemetry.StartInputEvent(@event.Type);
        var notCanceled = false;
        Exception? exception = null;
        try
        {
            notCanceled = DispatchCore(@event, target, legacyTargetOverride);
            return notCanceled;
        }
        catch (Exception ex)
        {
            exception = ex;
            throw;
        }
        finally
        {
            WebPlatformTelemetry.StopInputEvent(measure, @event.Type, canceled: exception is null && !notCanceled, exception);
        }
    }

    private static bool DispatchCore(Event @event, EventTarget target, bool legacyTargetOverride)
    {
        // https://html.spec.whatwg.org/multipage/interaction.html#user-activation-processing-model: the activation
        // notification runs before an activation triggering input event is dispatched
        if (target is Node userActivationTarget && Window.IsActivationTriggeringInputEvent(@event))
        {
            Window.NotifyActivation(userActivationTarget.NodeDocument);
        }

        // https://svgwg.org/specs/animations/#TimingAttributes: the event-base conditions of the SMIL animations listen to the
        // elements they refer to, which are resolved again after the changes of the document
        if (target is Node { NodeDocument.SmilOrNull: { } smil })
        {
            smil.ResolveReferencesBeforeEvent();
        }

        if (@event.IsTrusted && @event is MouseEvent or KeyboardEvent && target is Node userInputTarget)
        {
            UserAgentDefaultActions.BeforeDispatch(@event, userInputTarget);
        }

        PerformanceEventTiming? timingEntry = null;
        InteractionContext.Scope interactionContextScope = default;
        if (target.RelevantGlobal is { } targetGlobal)
        {
            @event.SetTimeStampGlobal(targetGlobal);

            // https://w3c.github.io/largest-contentful-paint/#sec-modifications-DOM: a trusted scroll or input event stops the
            // reporting of the largest contentful paint
            (targetGlobal as Window)?.NotifyEventDispatched(@event);

            // https://w3c.github.io/event-timing/#sec-modifications-DOM: the interaction of the event is computed and its
            // event timing entry is initialized
            if (@event.IsTrusted && targetGlobal is Window timingWindow)
            {
                timingEntry = timingWindow.InitializeEventTiming(@event);

                // https://wicg.github.io/soft-navigations/#sec-event-timing-integration: the event of an interaction sets the
                // current interaction context while it is dispatched
                interactionContextScope = timingWindow.Document.EnterInteractionContextForEventDispatch(@event, timingEntry);
            }
        }

        @event.DispatchFlag = true;
        @event.Path = RentEventPath();

        // The legacy target override flag is only used for events fired at a Window: the target is its associated Document
        var targetOverride = legacyTargetOverride && target is Window window ? window.Document : target;

        EventTarget? activationTarget = null;
        EventTarget? activatedHyperlink = null;
        ScrollControlReference? activatedScrollControl = null;
        var originalTarget = target;
        var relatedTarget = Retarget(@event.RelatedTarget, target);
        var clearTargets = false;

        // Not in the DOM standard, but interoperable (https://github.com/whatwg/html/issues/5886): the path of the trusted
        // mousedown, mouseup, click and dblclick events stops at a disabled form control, so they are not dispatched to a
        // disabled form control and do not propagate from its descendants to it and its ancestors
        var stopsAtDisabledFormControls = @event.IsTrusted && @event is MouseEvent && @event.Type is "mousedown" or "mouseup" or "click" or "dblclick";
        if ((!ReferenceEquals(target, relatedTarget) || ReferenceEquals(target, @event.RelatedTarget)) && !(stopsAtDisabledFormControls && IsDisabledFormControl(target)))
        {
            var touchTargets = RetargetTouchTargets(@event, target);
            AppendToEventPath(@event, target, targetOverride, relatedTarget, touchTargets, slotInClosedTree: false);
            var isActivationEvent = @event.Type == "click" && @event is MouseEvent;
            if (isActivationEvent && target.HasActivationBehavior)
            {
                activationTarget = target;
            }

            var slottable = target is Node targetNode && Slots.IsSlottable(targetNode) && targetNode.Slottable?.AssignedSlot is not null ? target : null;
            var slotInClosedTree = false;
            var parent = target.GetTheParent(@event);
            while (parent is not null)
            {
                if (stopsAtDisabledFormControls && IsDisabledFormControl(parent))
                    break;

                if (slottable is not null)
                {
                    slottable = null;
                    if (((Node)parent).GetRoot() is ShadowRoot { Mode: ShadowRootMode.Closed })
                    {
                        slotInClosedTree = true;
                    }
                }

                if (parent is Node parentNode && Slots.IsSlottable(parentNode) && parentNode.Slottable?.AssignedSlot is not null)
                {
                    slottable = parent;
                }

                relatedTarget = Retarget(@event.RelatedTarget, parent);
                touchTargets = RetargetTouchTargets(@event, parent);

                // Without shadow roots in the document, the parents of a node are in its tree
                if (parent is Node node && target is Node currentTargetNode && (!HasAnyShadowRoots(node.NodeDocument) || currentTargetNode.GetRoot().IsShadowIncludingInclusiveAncestorOf(node)))
                {
                    if (isActivationEvent && @event.Bubbles && activationTarget is null && parent.HasActivationBehavior)
                    {
                        activationTarget = parent;
                    }

                    AppendToEventPath(@event, parent, null, relatedTarget, touchTargets, slotInClosedTree);
                }
                else if (parent is not Node)
                {
                    // parent is a Window-like global
                    if (isActivationEvent && @event.Bubbles && activationTarget is null && parent.HasActivationBehavior)
                    {
                        activationTarget = parent;
                    }

                    AppendToEventPath(@event, parent, null, relatedTarget, touchTargets, slotInClosedTree);
                }
                else if (ReferenceEquals(parent, relatedTarget))
                {
                    parent = null;
                }
                else
                {
                    target = parent;
                    if (isActivationEvent && activationTarget is null && target.HasActivationBehavior)
                    {
                        activationTarget = target;
                    }

                    AppendToEventPath(@event, parent, target, relatedTarget, touchTargets, slotInClosedTree);
                }

                if (parent is not null)
                {
                    parent = parent.GetTheParent(@event);
                }

                slotInClosedTree = false;
            }

            var clearTargetsIndex = -1;
            for (var i = @event.Path.Count - 1; i >= 0; i--)
            {
                if (@event.Path[i].ShadowAdjustedTarget is not null)
                {
                    clearTargetsIndex = i;
                    break;
                }
            }

            if (clearTargetsIndex >= 0 && @event.Path[clearTargetsIndex] is var clearTargetsItem &&
                (IsNodeInShadowTree(clearTargetsItem.ShadowAdjustedTarget) || IsNodeInShadowTree(clearTargetsItem.RelatedTarget) || clearTargetsItem.TouchTargetList.Any(IsNodeInShadowTree)))
            {
                clearTargets = true;
            }

            // https://drafts.csswg.org/css-overflow-5/#scroll-marker-activation: a scroll navigation control at the point of a
            // trusted click is the innermost activation target (the pseudo-elements are not in the event path)
            if (isActivationEvent && target is Node clickTarget)
            {
                activatedScrollControl = ScrollControlActions.GetActivationTarget((MouseEvent)@event, clickTarget);
                if (activatedScrollControl is not null)
                {
                    activationTarget = null;
                }
            }

            if (activationTarget is not null && activationTarget.HasLegacyPreActivationBehavior)
            {
                activationTarget.LegacyPreActivationBehavior();
            }

            // The pseudo-element is visible to the targets of the path its originating element is not retargeted against, in the
            // tree of the start of the dispatch: a listener that moves or removes the element does not change them
            if (@event is UIEvent { PseudoTargetValue: { } pseudoTarget } pseudoTargetEvent)
            {
                var origin = pseudoTarget.Element;
                var visibleTargets = new HashSet<EventTarget>(ReferenceEqualityComparer.Instance);
                foreach (var item in @event.Path)
                {
                    if (ReferenceEquals(Retarget(origin, item.InvocationTarget), origin))
                    {
                        visibleTargets.Add(item.InvocationTarget);
                    }
                }

                pseudoTargetEvent.PseudoTargetVisibleTargets = visibleTargets;
            }

            for (var i = @event.Path.Count - 1; i >= 0; i--)
            {
                var item = @event.Path[i];
                @event.EventPhase = item.ShadowAdjustedTarget is not null ? Event.AtTarget : Event.CapturingPhase;
                Invoke(item, i, @event, capturing: true);
            }

            for (var i = 0; i < @event.Path.Count; i++)
            {
                var item = @event.Path[i];
                if (item.ShadowAdjustedTarget is not null)
                {
                    @event.EventPhase = Event.AtTarget;
                }
                else
                {
                    if (!@event.Bubbles)
                        continue;

                    @event.EventPhase = Event.BubblingPhase;
                }

                Invoke(item, i, @event, capturing: false);
            }

            if (isActivationEvent && activatedScrollControl is null && !@event.CanceledFlag)
            {
                (activationTarget, activatedHyperlink) = GetActivationTargets(@event, activationTarget);
            }
        }

        @event.EventPhase = Event.None;
        @event.CurrentTarget = null;
        ReturnEventPath(@event.Path);
        @event.Path = EventPathItem.EmptyPath;
        @event.DispatchFlag = false;
        if (@event is UIEvent uiEvent)
        {
            // The pseudo-element is the one of the interaction: it is not the target of the event when it is dispatched again
            uiEvent.PseudoTargetValue = null;
            uiEvent.PseudoTargetVisibleTargets = null;
        }

        @event.StopPropagationFlag = false;
        @event.StopImmediatePropagationFlag = false;
        if (clearTargets)
        {
            @event.TargetInternal = null;
            @event.RelatedTarget = null;
            @event.TouchTargetList = [];
        }

        if (activationTarget is not null)
        {
            if (!@event.CanceledFlag)
            {
                RunActivationBehavior(activationTarget);
                if (activatedHyperlink is not null)
                {
                    RunActivationBehavior(activatedHyperlink);
                }
            }
            else
            {
                activationTarget.LegacyCanceledActivationBehavior();
            }
        }

        if (activatedScrollControl is not null && !@event.CanceledFlag)
        {
            ScrollControlActions.Activate(activatedScrollControl, byKeyboard: false);
        }

        // The default actions of the user agent for the trusted events of the user interactions (focus, sequential navigation),
        // for the target of the event in its own tree (not retargeted out of its shadow trees: e.g. a press on a button in a
        // shadow tree focuses the button)
        if (@event.IsTrusted && @event is MouseEvent or KeyboardEvent && originalTarget is Node defaultActionTarget)
        {
            UserAgentDefaultActions.Run(@event, defaultActionTarget, @event.CanceledFlag);
        }

        interactionContextScope.Dispose();

        // https://w3c.github.io/event-timing/#finalize-event-timing, with the last target of the event (the entry belongs to
        // the window that computed its interaction, which is the relevant global object of the target unless a listener
        // moved the target to another document)
        if (timingEntry is { Global: Window timingEntryWindow } && target.RelevantGlobal is Window)
        {
            timingEntryWindow.EventTiming.Complete(timingEntry, @event, target);
        }

        target.RelevantGlobal?.EventLoop.OnOperationCompleted();
        return !@event.CanceledFlag;

        void RunActivationBehavior(EventTarget activated)
        {
            // Not in the DOM standard, but as in the browsers: the activation behavior sees the target retargeted against
            // the activation target, not the target of the last invoked listener (retargeted out of the shadow trees) or
            // null when the targets were cleared (e.g. a click in a popover nested in its popovertarget button, in a
            // shadow tree, must not toggle the popover)
            var targetAfterDispatch = @event.TargetInternal;
            @event.TargetInternal = Retarget(originalTarget, activated);
            try
            {
                activated.ActivationBehavior(@event);
            }
            finally
            {
                @event.TargetInternal = targetAfterDispatch;
            }
        }
    }

    /// <summary>
    /// Returns the activation target of a click once its listeners have run, and the hyperlink that is also followed, or null.
    /// The DOM standard chooses the activation target before the listeners run and has a single one, but the browsers choose it
    /// afterwards (a listener may add or remove the <c>href</c> of a link), and follow the hyperlink that contains a control which
    /// does not handle the click (https://github.com/whatwg/html/issues/10032, WPT
    /// html/semantics/forms/the-button-element/controls-inside-link-activation.tentative.html).
    /// </summary>
    /// <param name="event">The click.</param>
    /// <param name="initialTarget">The activation target before the listeners ran, or null.</param>
    private static (EventTarget? ActivationTarget, EventTarget? Hyperlink) GetActivationTargets(Event @event, EventTarget? initialTarget)
    {
        // The legacy-pre-activation behavior (the new state of a checkbox) was already run
        if (initialTarget is { HasLegacyPreActivationBehavior: true })
            return (initialTarget, null);

        EventTarget? activationTarget = null;
        foreach (var item in @event.Path)
        {
            if ((!@event.Bubbles && item.ShadowAdjustedTarget is null) || item.InvocationTarget is not { HasActivationBehavior: true } target)
                continue;

            // Another element with an activation behavior between the control and the hyperlink (e.g. a label) handles the click
            // (WPT dom/events/Event-dispatch-single-activation-behavior.html)
            if (activationTarget is not null)
                return (activationTarget, target.IsHyperlinkElement ? target : null);

            // A control that became a checkbox during the click did not run its legacy-pre-activation behavior
            if (target.HasLegacyPreActivationBehavior)
                return (null, null);

            if (target.HandlesActivation)
                return (target, null);

            activationTarget = target;
        }

        return (activationTarget, null);
    }

    private static bool IsNodeInShadowTree(EventTarget? target) => target is Node node && HasAnyShadowRoots(node.NodeDocument) && node.GetRoot() is ShadowRoot;

    private static bool HasAnyShadowRoots(Document document) => document.HasShadowRoots || document.HasUserAgentShadowRoots;

    /// <summary>The touch target list of the event, each touch target retargeted against the target (empty for most events).</summary>
    private static EventTarget?[] RetargetTouchTargets(Event @event, EventTarget target)
    {
        var touchTargetList = @event.TouchTargetList;
        if (touchTargetList.Count == 0)
            return [];

        var result = new EventTarget?[touchTargetList.Count];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = Retarget(touchTargetList[i], target);
        }

        return result;
    }

    /// <summary>Whether the target is a disabled form control: a button, input, select, textarea or form-associated custom element that is disabled (not a fieldset).</summary>
    private static bool IsDisabledFormControl(EventTarget target) =>
        target is HtmlElement element &&
        (element.TagId is TagId.Button or TagId.Input or TagId.Select or TagId.Textarea || element.IsCustomizedFormAssociatedCustomElement) &&
        Css.Selectors.HtmlElementStates.IsActuallyDisabled(element);

    /// <summary>The list of the path of the next event dispatched by the thread (a dispatch from a listener uses another list).</summary>
    [ThreadStatic]
    private static List<EventPathItem>? s_spareEventPath;

    private static List<EventPathItem> RentEventPath()
    {
        var path = s_spareEventPath ?? new List<EventPathItem>();
        s_spareEventPath = null;
        return path;
    }

    private static void ReturnEventPath(List<EventPathItem> path)
    {
        // (a list grown by a deep tree is not kept)
        const int MaxKeptCapacity = 256;
        path.Clear();
        if (path.Capacity <= MaxKeptCapacity)
        {
            s_spareEventPath = path;
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-event-path-append</summary>
    private static void AppendToEventPath(Event @event, EventTarget invocationTarget, EventTarget? shadowAdjustedTarget, EventTarget? relatedTarget, IReadOnlyList<EventTarget?> touchTargets, bool slotInClosedTree)
    {
        @event.Path.Add(new EventPathItem
        {
            InvocationTarget = invocationTarget,
            InvocationTargetInShadowTree = IsNodeInShadowTree(invocationTarget),
            ShadowAdjustedTarget = shadowAdjustedTarget,
            RelatedTarget = relatedTarget,
            TouchTargetList = touchTargets,
            RootOfClosedTree = invocationTarget is ShadowRoot { Mode: ShadowRootMode.Closed },
            SlotInClosedTree = slotInClosedTree,
        });
    }

    /// <summary>https://dom.spec.whatwg.org/#concept-event-listener-invoke</summary>
    private static void Invoke(in EventPathItem pathItem, int pathIndex, Event @event, bool capturing)
    {
        var targetIndex = pathIndex;
        while (@event.Path[targetIndex].ShadowAdjustedTarget is null)
        {
            targetIndex--;
        }

        @event.TargetInternal = @event.Path[targetIndex].ShadowAdjustedTarget;
        @event.RelatedTarget = pathItem.RelatedTarget;
        @event.TouchTargetList = pathItem.TouchTargetList;
        if (@event.StopPropagationFlag)
            return;

        // Not in the DOM standard, but interoperable (Blink, Gecko and WebKit): the submit and reset events of a nested form
        // do not reach the listeners of the ancestor forms, and their propagation stops there
        if (!capturing && pathItem.InvocationTarget is HtmlFormElement && @event.Type is "submit" or "reset" && !ReferenceEquals(@event.TargetInternal, pathItem.InvocationTarget))
        {
            @event.StopPropagationFlag = true;
            return;
        }

        @event.CurrentTarget = pathItem.InvocationTarget;
        var listeners = pathItem.InvocationTarget.EventListenerList;
        var found = InnerInvoke(@event, listeners, capturing, pathItem.InvocationTargetInShadowTree);
        if (!found && @event.IsTrusted)
        {
            var originalEventType = @event.Type;
            var legacyType = @event.Type switch
            {
                "animationend" => "webkitAnimationEnd",
                "animationiteration" => "webkitAnimationIteration",
                "animationstart" => "webkitAnimationStart",
                "transitionend" => "webkitTransitionEnd",

                // Not in the DOM Standard: the legacy mousewheel event of Blink and WebKit is the wheel event, dispatched with this
                // type to the listeners of the targets that have no wheel listener (Gecko does not fire it)
                "wheel" => "mousewheel",
                _ => null,
            };

            if (legacyType is null)
                return;

            @event.Type = legacyType;
            InnerInvoke(@event, listeners, capturing, pathItem.InvocationTargetInShadowTree);
            @event.Type = originalEventType;
        }
    }

    /// <summary>
    /// The global object of the listener's callback's associated realm (https://dom.spec.whatwg.org/#concept-event-listener-inner-invoke):
    /// the realm of the script callback, or of the function of an event handler.
    /// </summary>
    private static GlobalScope? GetListenerGlobal(object? callback, Event @event) => callback switch
    {
        IScriptCallback scriptCallback => scriptCallback.CallbackGlobal,
        Action<Event> { Target: EventHandlerAttribute eventHandler } when eventHandler.GetCurrentValue() is IScriptCallback scriptCallback => scriptCallback.CallbackGlobal,
        _ => @event.CurrentTarget?.RelevantGlobal,
    };

    /// <summary>The script callback of a listener: the callback of a script listener, or the value of an event handler whose value is a script function.</summary>
    private static IScriptCallback? GetScriptCallback(object? callback) => callback switch
    {
        IScriptCallback scriptCallback => scriptCallback,
        Action<Event> { Target: EventHandlerAttribute eventHandler } when eventHandler.GetCurrentValue() is IScriptCallback scriptCallback => scriptCallback,
        _ => null,
    };

    /// <summary>https://dom.spec.whatwg.org/#concept-event-listener-inner-invoke</summary>
    private static bool InnerInvoke(Event @event, ReadOnlySpan<EventListenerEntry> listeners, bool capturing, bool invocationTargetInShadowTree)
    {
        var found = false;
        foreach (var listener in listeners)
        {
            if (listener.Removed)
                continue;

            if (@event.Type != listener.Type)
                continue;

            found = true;
            if (capturing && !listener.Capture)
                continue;

            // The listeners of a target whose global object is a window of a document that is not fully active are not invoked
            if (@event.CurrentTarget?.RelevantGlobal is Window { } targetGlobal && !targetGlobal.Document.IsFullyActive)
                continue;

            if (!capturing && listener.Capture)
                continue;

            if (listener.Once)
            {
                @event.CurrentTarget!.RemoveEventListener(listener);
            }

            if (listener.Passive == true)
            {
                @event.InPassiveListenerFlag = true;
                @event.DefaultPassiveListenerWindow = listener.PassiveByDefault ? @event.CurrentTarget?.RelevantGlobal as Window : null;
            }

            // The current event (window.event) of the global object of the listener's callback. The global of a .NET
            // listener is the relevant global object of the current target.
            // window.event: the workers have no current event
            var listenerGlobal = GetListenerGlobal(listener.Callback, @event) as Window;
            var currentEvent = listenerGlobal?.CurrentEvent;
            if (listenerGlobal is not null && !invocationTargetInShadowTree)
            {
                listenerGlobal.CurrentEvent = @event;
            }

            // https://w3c.github.io/long-animation-frames/#record-timing-info-for-event-listener: a script listener runs in the
            // long animation frame of the window of the target
            if (@event.CurrentTarget?.RelevantGlobal is Window { EventLoop: { HasPendingScriptEntryPoint: false } targetEventLoop } targetWindow && GetScriptCallback(listener.Callback) is { } scriptCallback)
            {
                targetEventLoop.RecordEventListenerScript(targetWindow, scriptCallback.CallbackGlobal, @event, scriptCallback);
            }

            var reportedExceptions = ReportedExceptionCount;
            Exception? exception = null;
            try
            {
                switch (listener.Callback)
                {
                    case IEventListener eventListener:
                        eventListener.HandleEvent(@event);
                        break;
                    case Action<Event> action:
                        action(@event);
                        break;
                }

                // The exceptions of the script callbacks are reported by the callbacks
                if (ReportedExceptionCount != reportedExceptions)
                {
                    @event.LegacyOutputDidListenersThrowFlag = true;
                }
            }
#pragma warning disable CA1031 // Exceptions thrown by listeners are reported and do not stop the dispatch
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ex;
            }

            if (exception is not null)
            {
                @event.LegacyOutputDidListenersThrowFlag = true;
                Scripting.ScriptErrors.Report(exception, @event.CurrentTarget?.RelevantGlobal);
            }

            if (listenerGlobal is not null)
            {
                listenerGlobal.CurrentEvent = currentEvent;
            }

            @event.InPassiveListenerFlag = false;
            @event.DefaultPassiveListenerWindow = null;
            if (@event.StopImmediatePropagationFlag)
                break;
        }

        return found;
    }
}

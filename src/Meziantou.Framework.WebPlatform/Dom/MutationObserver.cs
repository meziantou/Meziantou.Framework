using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>https://dom.spec.whatwg.org/#callbackdef-mutationcallback</summary>
/// <seealso href="https://dom.spec.whatwg.org/#callbackdef-mutationcallback"/>
[IdlInterface("MutationCallback", "https://dom.spec.whatwg.org/#callbackdef-mutationcallback")]
public delegate void MutationCallback(IReadOnlyList<MutationRecord> mutations, MutationObserver observer);

/// <summary>https://dom.spec.whatwg.org/#dictdef-mutationobserverinit</summary>
/// <seealso href="https://dom.spec.whatwg.org/#dictdef-mutationobserverinit"/>
[IdlInterface("MutationObserverInit", "https://dom.spec.whatwg.org/#dictdef-mutationobserverinit")]
public sealed class MutationObserverInit
{
    /// <summary>
    /// Gets or sets a value indicating whether additions and removals of the children of the target are observed.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserverinit-childlist"/>
    [IdlMember("childList", "https://dom.spec.whatwg.org/#dom-mutationobserverinit-childlist")]
    public bool ChildList
    {
        get;
        set
        {
            field = value;
            HasChildList = true;
        }
    }

    /// <summary>Whether <see cref="ChildList"/> is set: it is implied by <see cref="ActiveTemplateAttributeFilter"/> otherwise.</summary>
    internal bool HasChildList { get; private set; }

    /// <summary>
    /// Gets or sets the names of the attributes of the template elements that patch content (<c>&lt;template for&gt;</c>) that the
    /// records of their mutations expose (<see cref="MutationRecord.ActiveTemplateAttributes"/>), or null when the observer does
    /// not observe the templates. It implies <see cref="ChildList"/>.
    /// </summary>
    /// <seealso href="https://github.com/WICG/declarative-partial-updates/blob/main/fragment-include-explainer.md#activeTemplateAttributeFilter"/>
    [IdlMember("activeTemplateAttributeFilter", "https://github.com/WICG/declarative-partial-updates/blob/main/fragment-include-explainer.md#activeTemplateAttributeFilter")]
    [Experimental(ExperimentalApis.DeclarativePartialUpdates, UrlFormat = ExperimentalApis.UrlFormat)]
    public IReadOnlyList<string>? ActiveTemplateAttributeFilter { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the attribute changes of the target are observed (implied when
    /// <c>attributeOldValue</c> or <c>attributeFilter</c> is set).
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserverinit-attributes"/>
    [IdlMember("attributes", "https://dom.spec.whatwg.org/#dom-mutationobserverinit-attributes")]
    public bool? Attributes { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the data changes of the target are observed (implied when
    /// <c>characterDataOldValue</c> is set).
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserverinit-characterdata"/>
    [IdlMember("characterData", "https://dom.spec.whatwg.org/#dom-mutationobserverinit-characterdata")]
    public bool? CharacterData { get; set; }

    /// <summary>Gets or sets a value indicating whether the descendants of the target are observed too.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserverinit-subtree"/>
    [IdlMember("subtree", "https://dom.spec.whatwg.org/#dom-mutationobserverinit-subtree")]
    public bool Subtree { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the previous value of the changed attribute is recorded.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserverinit-attributeoldvalue"/>
    [IdlMember("attributeOldValue", "https://dom.spec.whatwg.org/#dom-mutationobserverinit-attributeoldvalue")]
    public bool? AttributeOldValue { get; set; }

    /// <summary>Gets or sets a value indicating whether the previous data of the changed node is recorded.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserverinit-characterdataoldvalue"/>
    [IdlMember("characterDataOldValue", "https://dom.spec.whatwg.org/#dom-mutationobserverinit-characterdataoldvalue")]
    public bool? CharacterDataOldValue { get; set; }

    /// <summary>
    /// Gets or sets the local names of the attributes to observe; all the attributes are observed when null.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserverinit-attributefilter"/>
    [IdlMember("attributeFilter", "https://dom.spec.whatwg.org/#dom-mutationobserverinit-attributefilter")]
    public IReadOnlyList<string>? AttributeFilter { get; set; }

    /// <summary>Copies the options and their lists: the changes that the caller makes later do not change an observer.</summary>
    internal MutationObserverInit Clone()
    {
        var result = (MutationObserverInit)MemberwiseClone();
        result.AttributeFilter = AttributeFilter?.ToArray();
        result.ActiveTemplateAttributeFilter = ActiveTemplateAttributeFilter?.ToArray();
        return result;
    }
}

/// <summary>A registered observer (https://dom.spec.whatwg.org/#registered-observer).</summary>
internal class RegisteredObserver(MutationObserver observer, MutationObserverInit options)
{
    public MutationObserver Observer { get; } = observer;

    public MutationObserverInit Options { get; set; } = options;
}

/// <summary>A transient registered observer (https://dom.spec.whatwg.org/#transient-registered-observer).</summary>
internal sealed class TransientRegisteredObserver(MutationObserver observer, MutationObserverInit options, RegisteredObserver source) : RegisteredObserver(observer, options)
{
    public RegisteredObserver Source { get; } = source;
}

/// <summary>https://dom.spec.whatwg.org/#interface-mutationobserver</summary>
/// <seealso href="https://dom.spec.whatwg.org/#mutationobserver"/>
[IdlInterface("MutationObserver", "https://dom.spec.whatwg.org/#mutationobserver")]
public sealed class MutationObserver
{
    // https://dom.spec.whatwg.org/#mutation-observer-counter: the creation indexes increase in the order of creation in
    // every agent (they are only compared)
    private static long s_mutationObserverCounter;

    private readonly MutationCallback _callback;
    private readonly long _creationIndex;
    private readonly WeakNodeList _nodeList = new();
    private readonly WeakNodeList _transientNodeSet = new();
    private readonly List<MutationRecord> _recordQueue = [];

    /// <summary>Creates an observer that invokes the callback with the batched mutation records.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserver-mutationobserver"/>
    [IdlMember("constructor", "https://dom.spec.whatwg.org/#dom-mutationobserver-mutationobserver")]
    public MutationObserver(MutationCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _callback = callback;
        _creationIndex = Interlocked.Increment(ref s_mutationObserverCounter);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-mutationobserver-observe</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserver-observe"/>
    [IdlMember("observe", "https://dom.spec.whatwg.org/#dom-mutationobserver-observe")]
    public void Observe(Node target, MutationObserverInit? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        options = options?.Clone() ?? new MutationObserverInit();
        if ((options.AttributeOldValue is not null || options.AttributeFilter is not null) && options.Attributes is null)
        {
            options.Attributes = true;
        }

        if (options.CharacterDataOldValue is not null && options.CharacterData is null)
        {
            options.CharacterData = true;
        }

        if (options.ActiveTemplateAttributeFilter is not null)
        {
            if (options.HasChildList && !options.ChildList)
                throw new TypeErrorException("activeTemplateAttributeFilter requires childList");

            options.ChildList = true;
        }

        if (!options.ChildList && options.Attributes != true && options.CharacterData != true)
            throw new TypeErrorException("The options must include childList, attributes or characterData");

        if (options.AttributeOldValue == true && options.Attributes == false)
            throw new TypeErrorException("attributeOldValue requires attributes");

        if (options.AttributeFilter is not null && options.Attributes == false)
            throw new TypeErrorException("attributeFilter requires attributes");

        if (options.CharacterDataOldValue == true && options.CharacterData == false)
            throw new TypeErrorException("characterDataOldValue requires characterData");

        foreach (var registered in target.RegisteredObservers)
        {
            // The transient registered observers of a removed or moved subtree are ignored
            if (!ReferenceEquals(registered.Observer, this) || registered is TransientRegisteredObserver)
                continue;

            foreach (var node in _transientNodeSet.GetNodes())
            {
                node.RegisteredObserverList?.RemoveAll(r => r is TransientRegisteredObserver transient && ReferenceEquals(transient.Source, registered));
            }

            registered.Options = options;
            return;
        }

        target.AddRegisteredObserver(new RegisteredObserver(this, options));
        _nodeList.Add(target);
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-mutationobserver-disconnect</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserver-disconnect"/>
    [IdlMember("disconnect", "https://dom.spec.whatwg.org/#dom-mutationobserver-disconnect")]
    public void Disconnect()
    {
        // The nodes no longer have a registered observer whose observer is this object: the next observe() adds them again
        foreach (var node in _nodeList.GetNodes().Concat(_transientNodeSet.GetNodes()))
        {
            node.RegisteredObserverList?.RemoveAll(r => ReferenceEquals(r.Observer, this));
            node.UpdateObserverCount();
        }

        _nodeList.Clear();
        _transientNodeSet.Clear();
        _recordQueue.Clear();
    }

    /// <summary>https://dom.spec.whatwg.org/#dom-mutationobserver-takerecords</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationobserver-takerecords"/>
    [IdlMember("takeRecords", "https://dom.spec.whatwg.org/#dom-mutationobserver-takerecords")]
    public IReadOnlyList<MutationRecord> TakeRecords()
    {
        var records = _recordQueue.ToArray();
        _recordQueue.Clear();
        return records;
    }

    internal void Enqueue(MutationRecord record) => _recordQueue.Add(record);

    /// <summary>
    /// A list of weak references to nodes (https://dom.spec.whatwg.org/#mutationobserver-node-list). The references to the
    /// collected nodes are removed when the list doubles in size: an observer of many short-lived nodes does not grow forever.
    /// </summary>
    private sealed class WeakNodeList
    {
        private const int MinPruneThreshold = 8;

        private readonly List<WeakReference<Node>> _references = [];
        private int _pruneThreshold = MinPruneThreshold;

        public void Add(Node node)
        {
            if (_references.Count >= _pruneThreshold)
            {
                _references.RemoveAll(static reference => !reference.TryGetTarget(out _));
                _pruneThreshold = Math.Max(MinPruneThreshold, _references.Count * 2);
            }

            _references.Add(new WeakReference<Node>(node));
        }

        public List<Node> GetNodes()
        {
            var nodes = new List<Node>(_references.Count);
            foreach (var reference in _references)
            {
                if (reference.TryGetTarget(out var node))
                {
                    nodes.Add(node);
                }
            }

            return nodes;
        }

        public void Clear()
        {
            _references.Clear();
            _pruneThreshold = MinPruneThreshold;
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#add-transient-registered-observers</summary>
    internal static void AddTransientRegisteredObservers(Node node, Node parent)
    {
        var eventLoop = node.NodeDocument.EventLoop;
        for (Node? inclusiveAncestor = parent; inclusiveAncestor is not null; inclusiveAncestor = inclusiveAncestor.ParentNode)
        {
            if (inclusiveAncestor.RegisteredObserverList is not { Count: > 0 } registeredObservers)
                continue;

            foreach (var registered in registeredObservers.ToArray())
            {
                if (!registered.Options.Subtree)
                    continue;

                var observer = registered.Observer;
                var source = registered is TransientRegisteredObserver transient ? transient.Source : registered;
                if (node.RegisteredObservers.Any(r => r is TransientRegisteredObserver existing && ReferenceEquals(existing.Source, source)))
                    continue;

                node.AddRegisteredObserver(new TransientRegisteredObserver(observer, source.Options, source));
                observer._transientNodeSet.Add(node);

                // The observer is notified, so that the transient registered observers are removed even if no record is queued
                if (eventLoop is not null)
                {
                    if (!eventLoop.PendingMutationObservers.Contains(observer))
                    {
                        eventLoop.PendingMutationObservers.Add(observer);
                    }

                    QueueMutationObserverMicrotask(eventLoop);
                }
            }
        }
    }

    /// <summary>https://dom.spec.whatwg.org/#remove-transient-registered-observers</summary>
    private void RemoveTransientRegisteredObservers()
    {
        foreach (var node in _transientNodeSet.GetNodes())
        {
            node.RegisteredObserverList?.RemoveAll(r => r is TransientRegisteredObserver && ReferenceEquals(r.Observer, this));
            node.UpdateObserverCount();
        }

        _transientNodeSet.Clear();
    }

    /// <summary>https://dom.spec.whatwg.org/#queue-a-mutation-observer-compound-microtask</summary>
    internal static void QueueMutationObserverMicrotask(DomEventLoop eventLoop)
    {
        if (eventLoop.MutationObserverMicrotaskQueued)
            return;

        eventLoop.MutationObserverMicrotaskQueued = true;
        eventLoop.QueueMicrotask(() => NotifyMutationObservers(eventLoop));
    }

    /// <summary>https://dom.spec.whatwg.org/#notify-mutation-observers</summary>
    internal static void NotifyMutationObservers(DomEventLoop eventLoop)
    {
        eventLoop.MutationObserverMicrotaskQueued = false;
        var notifySet = eventLoop.PendingMutationObservers.OrderBy(observer => observer._creationIndex).ToArray();
        eventLoop.PendingMutationObservers.Clear();
        var signalSet = eventLoop.TakeSignalSlots();
        NotifyMutationObservers(eventLoop, notifySet, signalSet, index: 0);
    }

    private static void NotifyMutationObservers(DomEventLoop eventLoop, MutationObserver[] notifySet, HtmlSlotElement[] signalSet, int index)
    {
        for (; index < notifySet.Length; index++)
        {
            var mo = notifySet[index];
            var records = mo._recordQueue.ToArray();
            mo._recordQueue.Clear();
            mo.RemoveTransientRegisteredObservers();

            if (records.Length > 0)
            {
                try
                {
                    mo._callback(records, mo);
                }
                catch (Exception ex) when (eventLoop.IsTerminationException(ex))
                {
                    // The callback exceeded a limit of the script engine, which stops this microtask and reports it: another
                    // microtask notifies the next observers
                    eventLoop.QueueMicrotask(() => NotifyMutationObservers(eventLoop, notifySet, signalSet, index + 1));
                    throw;
                }
                catch (Exception ex)
                {
                    Scripting.ScriptErrors.Report(ex);
                }
            }
        }

        foreach (var slot in signalSet)
        {
            slot.FireEvent(new Event("slotchange", new EventInit { Bubbles = true }));
        }
    }

    /// <summary>Returns whether the mutation record of a change of an attribute without namespace has its old value, for one of its observers (see <see cref="QueueMutationRecord"/>).</summary>
    internal static bool RecordsOldAttributeValue(Element target, string localName)
    {
        for (Node? node = target; node is not null; node = node.ParentNode)
        {
            if (node.RegisteredObserverList is not { Count: > 0 } registeredObservers)
                continue;

            foreach (var registered in registeredObservers)
            {
                var options = registered.Options;
                if (options is { Attributes: true, AttributeOldValue: true } && (options.Subtree || ReferenceEquals(node, target)) && (options.AttributeFilter is null || options.AttributeFilter.Contains(localName)))
                    return true;
            }
        }

        return false;
    }

    /// <summary>https://dom.spec.whatwg.org/#queue-a-mutation-record</summary>
    internal static void QueueMutationRecord(string type, Node target, string? name, string? @namespace, string? oldValue, IReadOnlyList<Node> addedNodes, IReadOnlyList<Node> removedNodes, Node? previousSibling, Node? nextSibling)
    {
        Dictionary<MutationObserver, string?>? interestedObservers = null;
        Dictionary<MutationObserver, HashSet<string>>? templateFilters = null;
        var activeTemplate = ActiveTemplate.Current;
        for (Node? node = target; node is not null; node = node.ParentNode)
        {
            if (node.RegisteredObserverList is not { Count: > 0 } registeredObservers)
                continue;

            foreach (var registered in registeredObservers)
            {
                var options = registered.Options;
                if (!ReferenceEquals(node, target) && !options.Subtree)
                    continue;

                if (type == "attributes" && options.Attributes != true)
                    continue;

                if (type == "attributes" && options.AttributeFilter is not null && (!options.AttributeFilter.Contains(name) || @namespace is not null))
                    continue;

                if (type == "characterData" && options.CharacterData != true)
                    continue;

                if (type == "childList" && !options.ChildList)
                    continue;

                interestedObservers ??= [];
                var mo = registered.Observer;
                interestedObservers.TryAdd(mo, null);
                if (activeTemplate.Template is not null && options.ActiveTemplateAttributeFilter is { } templateFilter)
                {
                    templateFilters ??= [];
                    if (!templateFilters.TryGetValue(mo, out var names))
                    {
                        templateFilters[mo] = names = new(StringComparer.Ordinal);
                    }

                    names.UnionWith(templateFilter);
                }

                if ((type == "attributes" && options.AttributeOldValue == true) || (type == "characterData" && options.CharacterDataOldValue == true))
                {
                    interestedObservers[mo] = oldValue;
                }
            }
        }

        if (interestedObservers is null)
            return;

        // The surrounding agent is the one of the node document of the target. The observers of the documents without a
        // browsing context are not notified, but takeRecords() returns their records.
        var eventLoop = target.NodeDocument.EventLoop;
        foreach (var (observer, mappedOldValue) in interestedObservers)
        {
            var record = new MutationRecord(type, target, name, @namespace, mappedOldValue, new StaticNodeList(addedNodes), new StaticNodeList(removedNodes), previousSibling, nextSibling);
            if (templateFilters is not null && templateFilters.TryGetValue(observer, out var names))
            {
                record.ActiveTemplateStatus = activeTemplate.Status;
                record.ActiveTemplateAttributes = activeTemplate.Template!.GetAttributes(observer, names);
            }
            else if (type == "childList" && addedNodes.Count == 0 && removedNodes.Count == 0)
            {
                // The records of the templates without added nor removed nodes are only for the observers of the templates
                continue;
            }

            observer.Enqueue(record);
            if (eventLoop is null)
                continue;

            if (!eventLoop.PendingMutationObservers.Contains(observer))
            {
                eventLoop.PendingMutationObservers.Add(observer);
            }

            QueueMutationObserverMicrotask(eventLoop);
        }
    }
}

/// <summary>https://dom.spec.whatwg.org/#interface-mutationrecord</summary>
/// <seealso href="https://dom.spec.whatwg.org/#mutationrecord"/>
[IdlInterface("MutationRecord", "https://dom.spec.whatwg.org/#mutationrecord")]
public sealed class MutationRecord
{
    internal MutationRecord(string type, Node target, string? attributeName, string? attributeNamespace, string? oldValue, NodeList addedNodes, NodeList removedNodes, Node? previousSibling, Node? nextSibling)
    {
        Type = type;
        Target = target;
        AttributeName = attributeName;
        AttributeNamespace = attributeNamespace;
        OldValue = oldValue;
        AddedNodes = addedNodes;
        RemovedNodes = removedNodes;
        PreviousSibling = previousSibling;
        NextSibling = nextSibling;
    }

    /// <summary>Gets the type of the mutation: <c>attributes</c>, <c>characterData</c> or <c>childList</c>.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-type"/>
    [IdlMember("type", "https://dom.spec.whatwg.org/#dom-mutationrecord-type")]
    public string Type { get; }

    /// <summary>Gets the node the mutation affected.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-target"/>
    [IdlMember("target", "https://dom.spec.whatwg.org/#dom-mutationrecord-target")]
    public Node Target { get; }

    /// <summary>Gets the nodes added by the mutation.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-addednodes"/>
    [IdlMember("addedNodes", "https://dom.spec.whatwg.org/#dom-mutationrecord-addednodes")]
    public NodeList AddedNodes { get; }

    /// <summary>Gets the nodes removed by the mutation.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-removednodes"/>
    [IdlMember("removedNodes", "https://dom.spec.whatwg.org/#dom-mutationrecord-removednodes")]
    public NodeList RemovedNodes { get; }

    /// <summary>Gets the previous sibling of the added or removed nodes, or null.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-previoussibling"/>
    [IdlMember("previousSibling", "https://dom.spec.whatwg.org/#dom-mutationrecord-previoussibling")]
    public Node? PreviousSibling { get; }

    /// <summary>Gets the next sibling of the added or removed nodes, or null.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-nextsibling"/>
    [IdlMember("nextSibling", "https://dom.spec.whatwg.org/#dom-mutationrecord-nextsibling")]
    public Node? NextSibling { get; }

    /// <summary>Gets the local name of the changed attribute, or null.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-attributename"/>
    [IdlMember("attributeName", "https://dom.spec.whatwg.org/#dom-mutationrecord-attributename")]
    public string? AttributeName { get; }

    /// <summary>Gets the namespace of the changed attribute, or null.</summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-attributenamespace"/>
    [IdlMember("attributeNamespace", "https://dom.spec.whatwg.org/#dom-mutationrecord-attributenamespace")]
    public string? AttributeNamespace { get; }

    /// <summary>
    /// Gets the previous value of the attribute or of the data when the observer requested it; otherwise null.
    /// </summary>
    /// <seealso href="https://dom.spec.whatwg.org/#dom-mutationrecord-oldvalue"/>
    [IdlMember("oldValue", "https://dom.spec.whatwg.org/#dom-mutationrecord-oldvalue")]
    public string? OldValue { get; }

    /// <summary>
    /// Gets the status of the template that patches content whose parsing caused the mutation, when the observer observes the
    /// templates (<see cref="MutationObserverInit.ActiveTemplateAttributeFilter"/>): <c>start</c>, <c>update</c>, <c>end</c> or
    /// <c>abort</c>; otherwise null.
    /// </summary>
    /// <seealso href="https://github.com/WICG/declarative-partial-updates/blob/main/fragment-include-explainer.md#activeTemplateStatus"/>
    [IdlMember("activeTemplateStatus", "https://github.com/WICG/declarative-partial-updates/blob/main/fragment-include-explainer.md#activeTemplateStatus")]
    [Experimental(ExperimentalApis.DeclarativePartialUpdates, UrlFormat = ExperimentalApis.UrlFormat)]
    public string? ActiveTemplateStatus { get; internal set; }

    /// <summary>
    /// Gets the attributes that the observer asked for of the template that patches content whose parsing caused the mutation, or
    /// null. The records of an observer for a template share the same object.
    /// </summary>
    /// <seealso href="https://github.com/WICG/declarative-partial-updates/blob/main/fragment-include-explainer.md#activeTemplateAttributes"/>
    [IdlMember("activeTemplateAttributes", "https://github.com/WICG/declarative-partial-updates/blob/main/fragment-include-explainer.md#activeTemplateAttributes")]
    [Experimental(ExperimentalApis.DeclarativePartialUpdates, UrlFormat = ExperimentalApis.UrlFormat)]
    public IReadOnlyDictionary<string, string>? ActiveTemplateAttributes { get; internal set; }
}

/// <summary>A template element that patches content (<c>&lt;template for&gt;</c>) while it is parsed: the mutations of the parser are attributed to it.</summary>
internal sealed class ActiveTemplate(HtmlTemplateElement element)
{
    private readonly List<KeyValuePair<string, string>> _attributes = GetAllAttributes(element);
    private readonly Dictionary<MutationObserver, IReadOnlyDictionary<string, string>> _filteredAttributes = new(ReferenceEqualityComparer.Instance);

    /// <summary>The template to which the mutations of the parser running on this thread are attributed, and the status of their records.</summary>
    [ThreadStatic]
    private static (ActiveTemplate? Template, string? Status) s_current;

    public static (ActiveTemplate? Template, string? Status) Current
    {
        get => s_current;
        set => s_current = value;
    }

    public HtmlTemplateElement Element { get; } = element;

    /// <summary>The parent of the markers when the template started, and whether it was connected.</summary>
    public Node? Target { get; init; }

    public bool IsTargetConnected { get; init; }

    /// <summary>The markers of the template when it started.</summary>
    public ProcessingInstruction? StartMarker { get; init; }

    public ProcessingInstruction? EndMarker { get; init; }

    /// <summary>Whether the target and the markers of the template were not moved nor removed since it started.</summary>
    public bool IsInPlace => Target is { } target && target.IsConnected == IsTargetConnected
        && ReferenceEquals(StartMarker?.ParentNode, target) && (EndMarker is null || ReferenceEquals(EndMarker.ParentNode, target));

    /// <summary>Returns the attributes exposed to an observer: the same object for all the records of the template.</summary>
    public IReadOnlyDictionary<string, string> GetAttributes(MutationObserver observer, HashSet<string> names)
    {
        if (!_filteredAttributes.TryGetValue(observer, out var result))
        {
            var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, value) in _attributes)
            {
                if (names.Contains(name))
                {
                    attributes[name] = value;
                }
            }

            result = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(attributes);
            _filteredAttributes[observer] = result;
        }

        return result;
    }

    private static List<KeyValuePair<string, string>> GetAllAttributes(HtmlTemplateElement element)
    {
        // The nonce is hidden as it is when the element is connected (https://html.spec.whatwg.org/multipage/urls-and-fetching.html#nonce-attributes)
        var hidesNonce = element.NodeDocument.ContentSecurityPoliciesOrNull is { } policies && policies.Exists(policy => policy.IsHeaderDelivered);
        var result = new List<KeyValuePair<string, string>>(element.AttributeCount);
        for (var i = 0; i < element.AttributeCount; i++)
        {
            if (element.GetAttributeNamespace(i) is null)
            {
                var name = element.GetAttributeLocalName(i);
                result.Add(new(name, hidesNonce && name == "nonce" ? "" : element.GetAttributeValue(i)));
            }
        }

        return result;
    }
}

/// <summary>"Report an exception" (https://html.spec.whatwg.org/multipage/webappapis.html#report-an-exception).</summary>
[Obsolete("Use BrowsingContextOptions.UnhandledScriptError, or listen to the error event of the window (Window.ReportException).")]
public static class ExceptionReporter
{
    /// <summary>Raised when an exception is reported (e.g. thrown by an event listener or a mutation observer callback).</summary>
    public static event EventHandler<ExceptionReportedEventArgs>? ExceptionReported;

    internal static void Report(Exception exception)
    {
        ExceptionReported?.Invoke(null, new ExceptionReportedEventArgs(exception));
    }
}

/// <summary>The data of the <see cref="ExceptionReporter.ExceptionReported"/> event.</summary>
[Obsolete("Use BrowsingContextOptions.UnhandledScriptError, or listen to the error event of the window (Window.ReportException).")]
public sealed class ExceptionReportedEventArgs(Exception exception) : EventArgs
{
    /// <summary>The reported exception.</summary>
    public Exception Exception { get; } = exception;
}

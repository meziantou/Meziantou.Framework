using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Dom;

// https://html.spec.whatwg.org/multipage/form-elements.html#the-select-element
public partial class HtmlSelectElement
{
    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#concept-select-size</summary>
    internal long DisplaySize
    {
        get
        {
            var size = GetAttributeValue("size");
            if (size is not null && Microsyntaxes.TryParseNonNegativeInteger(size, out var value))
                return value;

            return HasAttributeWithLocalName("multiple") ? 4 : 1;
        }
    }

    internal bool IsMultiple => HasAttributeWithLocalName("multiple");

    /// <summary>The user picks an option (https://html.spec.whatwg.org/multipage/form-elements.html#concept-select-pick), without a triggering event.</summary>
    internal void PickOption(HtmlOptionElement option)
    {
        if (IsMultiple || Css.Selectors.HtmlElementStates.IsActuallyDisabled(this))
            return;

        option.Selected = true;
        SendUpdateNotifications();
    }

    /// <summary>
    /// The user picks an option (https://html.spec.whatwg.org/multipage/form-elements.html#concept-select-pick) with the
    /// keydown or mouseup event of the interaction (null for the native picker). As in the browsers, the update
    /// notifications are only sent when the selected option changes.
    /// </summary>
    internal void PickOption(HtmlOptionElement option, Event? @event, bool canceled)
    {
        if (IsMultiple || Css.Selectors.HtmlElementStates.IsActuallyDisabled(this))
            return;

        if (@event is not null && canceled)
            return;

        if (@event is MouseEvent { Button: not 0 })
            return;

        var changed = !option.Selectedness;
        if (changed)
        {
            DeselectOptions(except: option);
            option.Selectedness = true;
        }

        option.Dirtiness = true;
        if (changed)
        {
            NodeDocument.InvalidateLayout(rebuildBoxTree: true);
            SendUpdateNotifications();
        }

        // "If select is being rendered as a drop-down box with base appearance, then run the hide popover algorithm given
        // select's select popover."
        if (@event is not null)
        {
            ClosePicker(focusSelect: true, focusVisible: @event is not MouseEvent);
        }
    }

    /// <summary>The position of the press of the button that opened the picker, until the button is released.</summary>
    internal (double X, double Y)? PickerPressPosition { get; set; }

    /// <summary>The characters typed in the picker for the type-ahead, and the time of the last one.</summary>
    internal string? TypeAheadText { get; set; }

    internal double TypeAheadTime { get; set; }

    /// <summary>The user toggles an option of a multiple selection (https://html.spec.whatwg.org/multipage/form-elements.html#concept-select-toggle).</summary>
    internal void ToggleOption(HtmlOptionElement option)
    {
        if (!IsMultiple || Css.Selectors.HtmlElementStates.IsActuallyDisabled(this) || Css.Selectors.HtmlElementStates.IsActuallyDisabled(option))
            return;

        option.Selected = !option.Selectedness;
        SendUpdateNotifications();
    }

    /// <summary>
    /// The user unselects the selected option of a single selection rendered as a list box
    /// (https://html.spec.whatwg.org/multipage/form-elements.html#the-select-element: "set the selectedness of that option
    /// element to false, set its dirtiness to true, and then send select update notifications").
    /// </summary>
    internal void UnselectOption(HtmlOptionElement option)
    {
        if (IsMultiple || !option.Selectedness || Css.Selectors.HtmlElementStates.IsActuallyDisabled(this))
            return;

        option.Selectedness = false;
        option.Dirtiness = true;
        SendUpdateNotifications();
    }

    /// <summary>The user changed the selectedness of the options of a list box: the update notifications are sent.</summary>
    internal void NotifySelectionChangedByUser()
    {
        NodeDocument.InvalidateLayout(rebuildBoxTree: false);
        SendUpdateNotifications();
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#send-select-update-notifications</summary>
    private void SendUpdateNotifications()
    {
        NodeDocument.QueueElementTask(() =>
        {
            UserValidity = true;
            UpdateDescendantSelectedContentElements();
            FireEvent(new Event("input", new EventInit { Bubbles = true, Composed = true }));
            FireEvent(new Event("change", new EventInit { Bubbles = true }));
        });
    }

    /// <summary>
    /// Returns a list of the options of the element
    /// (https://html.spec.whatwg.org/multipage/form-elements.html#concept-select-option-list), which does not change with the
    /// tree. <see cref="EnumerateOptions"/> does not allocate the list.
    /// </summary>
    internal List<HtmlOptionElement> GetListOfOptions()
    {
        var options = new List<HtmlOptionElement>();
        foreach (var option in EnumerateOptions())
        {
            options.Add(option);
        }

        return options;
    }

    /// <summary>
    /// Enumerates the list of options (https://html.spec.whatwg.org/multipage/form-elements.html#concept-select-option-list),
    /// without allocation. The tree must not change during the enumeration.
    /// </summary>
    internal OptionEnumerable EnumerateOptions() => new(this);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly struct OptionEnumerable(HtmlSelectElement select)
    {
        public OptionEnumerator GetEnumerator() => new(select);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal struct OptionEnumerator(HtmlSelectElement select)
    {
        private Node? _next = select.FirstChild;

        public HtmlOptionElement Current { get; private set; } = null!;

        public bool MoveNext()
        {
            while (_next is { } node)
            {
                // The options in a selectedcontent are not options of the select (see GetNearestAncestorSelect). The nearest
                // boundary of a visited optgroup is the select, or an optgroup in the select: the others are skipped.
                var skipDescendants = node is Element { IsHtmlNamespace: true } element &&
                    (element.TagId is TagId.Select or TagId.Hr or TagId.Option or TagId.Datalist or TagId.Selectedcontent ||
                     (element.TagId == TagId.Optgroup && SelectAncestorCache.GetNearestBoundary(element) is { TagId: TagId.Optgroup }));

                _next = skipDescendants ? node.GetNextInTreeOrderSkippingChildren(select) : node.GetNextInTreeOrder(select);
                if (node is HtmlOptionElement option)
                {
                    Current = option;
                    return true;
                }
            }

            return false;
        }
    }

    // The options of the element whose selectedness is true. While nodes are inserted or removed, it has the options whose
    // insertion, moving or removing steps ran: an option is added or removed by its own steps.
    private SelectedOptionSet _selectedOptionSet;

    /// <summary>Called when the selectedness of an option becomes true, or when a selected option is associated with the element.</summary>
    internal void OnOptionSelected(HtmlOptionElement option) => _selectedOptionSet.Add(option);

    /// <summary>Called when the selectedness of an option becomes false, or when a selected option is no longer associated with the element.</summary>
    internal void OnOptionDeselected(HtmlOptionElement option) => _selectedOptionSet.Remove(option);

    /// <summary>Whether the selectedness of an option is true.</summary>
    internal bool HasSelectedOption => _selectedOptionSet.Count > 0;

    /// <summary>Returns the first selected option of the list of options, or null.</summary>
    internal HtmlOptionElement? GetSelectedOption()
    {
        if (_selectedOptionSet.Count == 0)
            return null;

        if (_selectedOptionSet.Single is { } selected && ReferenceEquals(HtmlOptionElement.GetNearestAncestorSelect(selected), this))
            return selected;

        foreach (var option in EnumerateOptions())
        {
            if (option.Selectedness)
                return option;
        }

        return null;
    }

    /// <summary>Sets the selectedness of the options to false, except the one of an option, which does not change.</summary>
    internal void DeselectOptions(HtmlOptionElement? except = null)
    {
        if (_selectedOptionSet.Count == 0)
            return;

        if (_selectedOptionSet.Single is { } selected)
        {
            if (!ReferenceEquals(selected, except))
            {
                selected.Selectedness = false;
            }

            return;
        }

        foreach (var option in _selectedOptionSet.ToArray())
        {
            if (!ReferenceEquals(option, except))
            {
                option.Selectedness = false;
            }
        }
    }

    /// <summary>A set of options that does not allocate for a single option, as most selects have.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private struct SelectedOptionSet
    {
        private HashSet<HtmlOptionElement>? _options;

        /// <summary>The option of the set when there is only one, and it was not in a larger set.</summary>
        public HtmlOptionElement? Single { get; private set; }

        public readonly int Count => Single is not null ? 1 : _options?.Count ?? 0;

        public void Add(HtmlOptionElement option)
        {
            if (Count == 0)
            {
                Single = option;
                return;
            }

            _options ??= [];
            if (Single is { } single)
            {
                _options.Add(single);
                Single = null;
            }

            _options.Add(option);
        }

        public void Remove(HtmlOptionElement option)
        {
            if (ReferenceEquals(Single, option))
            {
                Single = null;
                return;
            }

            if (_options is null || !_options.Remove(option) || _options.Count != 1)
                return;

            foreach (var last in _options)
            {
                Single = last;
            }

            _options.Clear();
        }

        public readonly HtmlOptionElement[] ToArray() => Single is { } single ? [single] : _options is null ? [] : [.. _options];
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#selectedness-setting-algorithm</summary>
    internal bool RunSelectednessSettingAlgorithm()
    {
        if (IsMultiple)
            return false;

        // The common case does not visit the options (e.g. for each option that is appended to the select): one of them is
        // selected. The options that are being removed can still be in the set.
        var selectedCount = 0;
        if (_selectedOptionSet.Single is { } selected)
        {
            selectedCount = ReferenceEquals(HtmlOptionElement.GetNearestAncestorSelect(selected), this) ? 1 : 0;
        }
        else if (_selectedOptionSet.Count > 0)
        {
            foreach (var option in _selectedOptionSet.ToArray())
            {
                if (ReferenceEquals(HtmlOptionElement.GetNearestAncestorSelect(option), this))
                {
                    selectedCount++;
                }
            }
        }

        if (selectedCount == 1)
            return false;

        if (selectedCount > 1)
        {
            HtmlOptionElement? lastSelectedOption = null;
            foreach (var option in EnumerateOptions())
            {
                if (option.Selectedness)
                {
                    lastSelectedOption?.Selectedness = false;
                    lastSelectedOption = option;
                }
            }

            return true;
        }

        // As in the browsers, a display size of 0 (size=0) is a drop-down box too: the specification only selects the first
        // option when the display size is 1 (WPT html/rendering/widgets/the-select-element/select-size-002.html)
        if (_allOptionsAreDisabled || DisplaySize > 1)
            return false;

        foreach (var option in EnumerateOptions())
        {
            if (!option.IsDisabled)
            {
                option.Selectedness = true;
                return true;
            }
        }

        _allOptionsAreDisabled = true;
        return false;
    }

    // Whether the last search of an enabled option found none: the options are not visited again until one may be enabled
    private bool _allOptionsAreDisabled;

    /// <summary>Called when an option may be enabled, because its disabled attribute or the one of its optgroup changed.</summary>
    internal void OnOptionMayBeEnabled() => _allOptionsAreDisabled = false;

    /// <summary>Called when an option is inserted into the list of options, or moved in it.</summary>
    internal void OnOptionInserted(HtmlOptionElement option)
    {
        if (_allOptionsAreDisabled && !option.IsDisabled)
        {
            _allOptionsAreDisabled = false;
        }
    }

    private bool _isUpdatingOptionsInBatch;
    private bool _hasPendingSelectednessUpdate;

    /// <summary>
    /// Inserts or removes options without running the selectedness setting algorithm after each one: it runs once at the end,
    /// which gives the same result since no script runs in between (otherwise adding n options is O(n²)).
    /// </summary>
    internal void UpdateOptionsInBatch<TState>(TState state, Action<HtmlSelectElement, TState> action)
    {
        if (_isUpdatingOptionsInBatch)
        {
            action(this, state);
            return;
        }

        _isUpdatingOptionsInBatch = true;
        try
        {
            action(this, state);
        }
        finally
        {
            _isUpdatingOptionsInBatch = false;
        }

        if (_hasPendingSelectednessUpdate)
        {
            _hasPendingSelectednessUpdate = false;
            RunSelectednessSettingAlgorithm();

            // The selectedcontent elements of a multiple select contain a clone of each option: they are cloned again
            if (IsMultiple)
            {
                QueueSelectedContentUpdate();
            }
            else
            {
                UpdateDescendantSelectedContentElements();
            }
        }
    }

    /// <summary>Returns <see langword="false"/> when the update is deferred to the end of <see cref="UpdateOptionsInBatch"/>.</summary>
    internal bool TryDeferSelectednessUpdate()
    {
        if (!_isUpdatingOptionsInBatch)
            return false;

        _hasPendingSelectednessUpdate = true;
        return true;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#reset-a-select's-selectedness</summary>
    internal void ResetSelectedness(bool hasChanged)
    {
        if (RunSelectednessSettingAlgorithm())
        {
            hasChanged = true;
        }

        if (!hasChanged)
            return;

        UpdateDescendantSelectedContentElements();
    }

    // A pending update of the descendant selectedcontent elements: queued in a microtask (by removing or moving an option), or
    // left to the post-connection steps of the inserted options (when inserting an option changes the selectedness). Updating
    // the descendant selectedcontent elements performs it, so that each mutation updates them once
    // (WPT html/semantics/forms/the-select-element/customizable-select/selectedcontent-queued-update.html).
    private bool _selectedContentUpdateQueued;
    private bool _selectedContentUpdatePending;

    internal bool HasPendingSelectedContentUpdate => _selectedContentUpdateQueued || _selectedContentUpdatePending;

    /// <summary>Whether the element is on the stack of open elements of an HTML or XML parser.</summary>
    internal bool IsOnStackOfOpenElements { get; private set; }

    /// <summary>
    /// The nodes that the updates of the descendant selectedcontent elements can copy, given by the parser that is parsing the
    /// element. It is kept once the element is parsed when these elements are not updated.
    /// </summary>
    internal SelectedContentCopyBudget? SelectedContentCopyBudget
    {
        get
        {
            if (field is { IsCompleted: true } && !_isSelectedContentCopyRefused)
            {
                field = null;
            }

            return field;
        }
        private set;
    }

    // Whether a copy did not fit in the budget
    private bool _isSelectedContentCopyRefused;

    /// <summary>
    /// Counts the nodes of a copy of <paramref name="options"/> into <paramref name="target"/> (see
    /// <see cref="SelectedContentCopyBudget.TryReserve"/>). Returns false when the copy must not be made.
    /// </summary>
    internal bool TryReserveSelectedContentCopy(ReadOnlySpan<HtmlOptionElement> options, bool includesOptions, HtmlSelectedContentElement target)
    {
        if (SelectedContentCopyBudget.TryReserve(SelectedContentCopyBudget, options, includesOptions, target, SelectedContentCount))
            return true;

        _isSelectedContentCopyRefused = true;
        return false;
    }

    /// <summary>The number of selectedcontent elements whose nearest select ancestor is the element.</summary>
    internal int SelectedContentCount => (_selectedContents?.Count ?? 0) - _removedSelectedContentCount;

    /// <summary>Called by the HTML and XML parsers when the element is pushed onto their stack of open elements.</summary>
    internal void OnPushedOntoStackOfOpenElements(SelectedContentCopyBudget selectedContentCopyBudget)
    {
        IsOnStackOfOpenElements = true;
        SelectedContentCopyBudget = selectedContentCopyBudget;
    }

    /// <summary>
    /// Called by the HTML and XML parsers when the element is popped off their stack of open elements: the children parsed steps
    /// (https://html.spec.whatwg.org/multipage/form-elements.html#the-select-element) clone the options of a multiple select,
    /// which are not cloned while it is being parsed.
    /// </summary>
    internal void OnPoppedOffStackOfOpenElements()
    {
        IsOnStackOfOpenElements = false;
        if (IsMultiple)
        {
            CloneOptionsIntoDescendantSelectedContentElements();
        }

        if (SelectedContentCopyBudget is { IsDisabled: false, IsExhausted: false, CountsClosedSelects: false })
        {
            SelectedContentCopyBudget = null;
        }
    }

    /// <summary>Leaves the update of the descendant selectedcontent elements to the post-connection steps of an inserted option.</summary>
    internal void SetSelectedContentUpdatePending() => _selectedContentUpdatePending = true;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-elements.html#queue-an-update-of-a-select's-descendant-selectedcontent-elements:
    /// queues a microtask to update the descendant selectedcontent elements, unless one is already queued (synchronously in a
    /// document without an event loop).
    /// </summary>
    internal void QueueSelectedContentUpdate()
    {
        // The options of a multiple select are cloned once its children are parsed
        if (IsMultiple && IsOnStackOfOpenElements)
            return;

        if (NodeDocument.EventLoop is not { } eventLoop)
        {
            _selectedContentUpdateQueued = true;
            PerformPendingSelectedContentUpdate();
            return;
        }

        if (_selectedContentUpdateQueued)
            return;

        _selectedContentUpdateQueued = true;
        eventLoop.QueueMicrotask(PerformPendingSelectedContentUpdate);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#perform-a-select's-pending-selectedcontent-update</summary>
    internal void PerformPendingSelectedContentUpdate()
    {
        if (!HasPendingSelectedContentUpdate)
            return;

        if (IsMultiple)
        {
            CloneOptionsIntoDescendantSelectedContentElements();
        }
        else
        {
            UpdateDescendantSelectedContentElements();
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-elements.html#update-a-select's-descendant-selectedcontent-elements: for a
    /// multiple select, only the selectedness of the cloned options is updated, and the pending update is left as it is.
    /// </summary>
    internal void UpdateDescendantSelectedContentElements()
    {
        if (IsMultiple)
        {
            foreach (var selectedContent in GetDescendantSelectedContentElements())
            {
                selectedContent.UpdateClonedOptionsSelectedness();
            }

            return;
        }

        _selectedContentUpdateQueued = false;
        _selectedContentUpdatePending = false;
        if (SelectedContentCount == 0 || SelectedContentCopyBudget is { IsDisabled: true })
            return;

        if (!HasSelectedContentToCopy())
        {
            ClearDescendantSelectedContentElements();
            return;
        }

        _filledSelectedContents = null;
        foreach (var selectedContent in GetDescendantSelectedContentElements())
        {
            selectedContent.Update(this);
        }
    }

    /// <summary>Whether an update of the descendant selectedcontent elements copies nodes, or only removes their children.</summary>
    private bool HasSelectedContentToCopy()
    {
        if (GetSelectedOption() is not { } option)
            return false;

        if (SelectedContentCopyBudget is { IsExhausted: true })
        {
            _isSelectedContentCopyRefused = true;
            return false;
        }

        for (var child = option.FirstChild; child is not null; child = child.NextSibling)
        {
            if (!HtmlSelectedContentElement.IsExcludedFromSelectedContent(child))
                return true;
        }

        return false;
    }

    // The selectedcontent elements that may have children since the last update that removed the children of all of them, or
    // null when the last update copied an option. The next update that copies nothing only visits these elements: a select can
    // have many selectedcontent elements and many options whose insertion updates them.
    private List<HtmlSelectedContentElement>? _filledSelectedContents;

    /// <summary>Identifies the content of <see cref="_filledSelectedContents"/> (see <see cref="HtmlSelectedContentElement.FilledVersion"/>).</summary>
    private int _filledSelectedContentsVersion;

    /// <summary>Called when a selectedcontent element of the select may have children, or must be updated.</summary>
    internal void OnSelectedContentFilled(HtmlSelectedContentElement selectedContent)
    {
        if (_filledSelectedContents is null || selectedContent.FilledVersion == _filledSelectedContentsVersion)
            return;

        selectedContent.FilledVersion = _filledSelectedContentsVersion;
        _filledSelectedContents.Add(selectedContent);
    }

    private void ClearDescendantSelectedContentElements()
    {
        List<HtmlSelectedContentElement> selectedContents;
        if (_filledSelectedContents is null)
        {
            selectedContents = GetDescendantSelectedContentElements();
        }
        else if (_filledSelectedContents.Count == 0)
        {
            return;
        }
        else
        {
            selectedContents = _filledSelectedContents.FindAll(IsUpdatedSelectedContent);
            selectedContents.Sort(static (left, right) => ReferenceEquals(left, right) ? 0 : left.IsPrecedingNearbyNode(right) ? -1 : 1);
        }

        _filledSelectedContents = [];
        _filledSelectedContentsVersion++;
        foreach (var selectedContent in selectedContents)
        {
            selectedContent.Clear();
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#clone-a-select's-options-into-its-descendant-selectedcontent-elements</summary>
    internal void CloneOptionsIntoDescendantSelectedContentElements()
    {
        _selectedContentUpdateQueued = false;
        _selectedContentUpdatePending = false;
        if (IsOnStackOfOpenElements)
            return;

        if (SelectedContentCount == 0)
            return;

        _filledSelectedContents = null;
        var options = GetListOfOptions();
        foreach (var selectedContent in GetDescendantSelectedContentElements())
        {
            selectedContent.CloneOptions(this, options);
        }
    }

    // The selectedcontent elements whose nearest select ancestor is the element (null for the ones that were removed). The first
    // ones are in tree order.
    private List<HtmlSelectedContentElement?>? _selectedContents;
    private int _orderedSelectedContentCount;
    private int _removedSelectedContentCount;

    /// <summary>Called when the element becomes the nearest select ancestor of a selectedcontent element.</summary>
    internal void AddSelectedContent(HtmlSelectedContentElement selectedContent)
    {
        _selectedContents ??= [];
        selectedContent.IndexInSelect = _selectedContents.Count;
        selectedContent.FilledVersion = -1;
        _selectedContents.Add(selectedContent);
    }

    /// <summary>Called when the element is no longer the nearest select ancestor of a selectedcontent element.</summary>
    internal void RemoveSelectedContent(HtmlSelectedContentElement selectedContent)
    {
        _selectedContents![selectedContent.IndexInSelect] = null;
        _removedSelectedContentCount++;
        if (_removedSelectedContentCount == _selectedContents.Count)
        {
            _selectedContents = null;
            _filledSelectedContents = null;
            _orderedSelectedContentCount = 0;
            _removedSelectedContentCount = 0;
        }
    }

    /// <summary>Called when a node of the element is moved: the order of its selectedcontent elements may change.</summary>
    internal void OnSelectedContentMayBeMoved() => _orderedSelectedContentCount = 0;

    private List<HtmlSelectedContentElement> GetDescendantSelectedContentElements()
    {
        var result = new List<HtmlSelectedContentElement>(SelectedContentCount);
        if (_selectedContents is null)
            return result;

        OrderSelectedContents(_selectedContents);
        foreach (var selectedContent in _selectedContents)
        {
            if (IsUpdatedSelectedContent(selectedContent!))
            {
                result.Add(selectedContent!);
            }
        }

        return result;
    }

    /// <summary>Sorts the selectedcontent elements in tree order. The parser inserts most of them in this order.</summary>
    private void OrderSelectedContents(List<HtmlSelectedContentElement?> selectedContents)
    {
        if (_removedSelectedContentCount > 0)
        {
            // The order of the other elements does not change
            var orderedCount = 0;
            for (var i = 0; i < _orderedSelectedContentCount; i++)
            {
                orderedCount += selectedContents[i] is null ? 0 : 1;
            }

            selectedContents.RemoveAll(static selectedContent => selectedContent is null);
            _orderedSelectedContentCount = orderedCount;
            _removedSelectedContentCount = 0;
            UpdateIndexes();
        }

        var isOrdered = true;
        for (var i = Math.Max(1, _orderedSelectedContentCount); i < selectedContents.Count && isOrdered; i++)
        {
            isOrdered = selectedContents[i - 1]!.IsPrecedingNearbyNode(selectedContents[i]!);
        }

        _orderedSelectedContentCount = selectedContents.Count;
        if (isOrdered)
            return;

        // The elements that are being removed, which are not in the tree, are the last ones
        var elements = new HashSet<HtmlSelectedContentElement>(selectedContents!);
        selectedContents.Clear();
        for (var node = FirstChild; node is not null && elements.Count > 0; node = node.GetNextInTreeOrder(this))
        {
            if (node is HtmlSelectedContentElement selectedContent && elements.Remove(selectedContent))
            {
                selectedContents.Add(selectedContent);
            }
        }

        selectedContents.AddRange(elements);
        UpdateIndexes();

        void UpdateIndexes()
        {
            for (var i = 0; i < selectedContents.Count; i++)
            {
                selectedContents[i]!.IndexInSelect = i;
            }
        }
    }

    /// <summary>Whether the updates change a selectedcontent element of the list. An element that is being removed can still be in the list.</summary>
    private bool IsUpdatedSelectedContent(HtmlSelectedContentElement selectedContent)
    {
        if (selectedContent.Disabled || !ReferenceEquals(selectedContent.NearestSelectAncestor, this))
            return false;

        var ancestor = SelectAncestorCache.GetNearestSelectedContentBoundary(selectedContent);
        while (ancestor is not null && !ReferenceEquals(ancestor, this))
        {
            ancestor = SelectAncestorCache.GetNearestSelectedContentBoundary(ancestor);
        }

        return ancestor is not null;
    }

    /// <summary>
    /// The state of the control that a traversal restores (see <see cref="FormControlState"/>): the indexes and the values of
    /// the selected options, when the selectedness of an option was changed since the last reset (its dirtiness), or null.
    /// </summary>
    internal List<(int Index, string Value)>? SaveFormControlState()
    {
        var options = GetListOfOptions();
        if (!options.Exists(option => option.Dirtiness))
            return null;

        var state = new List<(int Index, string Value)>();
        for (var i = 0; i < options.Count; i++)
        {
            if (options[i].Selectedness)
            {
                state.Add((i, options[i].Value));
            }
        }

        return state;
    }

    /// <summary>
    /// Restores the state saved by <see cref="SaveFormControlState"/> (no input or change event is fired): an option is found
    /// by its index and its value, else by its value. As in the browsers, the select keeps its state when none of the saved
    /// options is found.
    /// </summary>
    internal void RestoreFormControlState(List<(int Index, string Value)> state)
    {
        var options = GetListOfOptions();
        var selectedOptions = new HashSet<HtmlOptionElement>();
        foreach (var (index, value) in state)
        {
            var option = index < options.Count && options[index].Value == value ? options[index] : options.Find(option => option.Value == value && !selectedOptions.Contains(option));
            if (option is not null && !selectedOptions.Contains(option))
            {
                selectedOptions.Add(option);
                if (!IsMultiple)
                    break;
            }
        }

        if (state.Count > 0 && selectedOptions.Count == 0)
            return;

        foreach (var option in options)
        {
            option.Selectedness = selectedOptions.Contains(option);
            option.Dirtiness = true;
        }

        RunSelectednessSettingAlgorithm();
        NodeDocument.InvalidateLayout(rebuildBoxTree: true);
        UpdateDescendantSelectedContentElements();
    }

    /// <summary>The reset algorithm (https://html.spec.whatwg.org/multipage/form-elements.html#the-select-element:concept-form-reset-control).</summary>
    internal override void ResetFromParser()
    {
        foreach (var option in EnumerateOptions())
        {
            option.Selectedness = option.HasAttributeWithLocalName("selected");
            option.Dirtiness = false;
        }

        RunSelectednessSettingAlgorithm();
        UpdateDescendantSelectedContentElements();
    }

    internal override void AttributeChangeSteps(string localName, string? oldValue, string? value, string? @namespace)
    {
        base.AttributeChangeSteps(localName, oldValue, value, @namespace);
        if (@namespace is not null)
            return;

        if (IsPickerOpen && localName is "size" or "multiple" or "disabled")
        {
            ClosePickerIfInvalid();
        }

        if (localName == "size")
        {
            ResetSelectedness(hasChanged: false);
        }
        else if (localName == "multiple" && (oldValue is null) != (value is null))
        {
            if (value is null)
            {
                // The multiple attribute was removed: keep only the first selected option
                var first = true;
                foreach (var option in EnumerateOptions())
                {
                    if (option.Selectedness)
                    {
                        if (!first)
                        {
                            option.Selectedness = false;
                        }

                        first = false;
                    }
                }
            }

            ResetSelectedness(hasChanged: true);

            // The selectedcontent elements of a multiple select contain a clone of each option
            if (oldValue is null)
            {
                CloneOptionsIntoDescendantSelectedContentElements();
            }
        }
    }
}

// https://html.spec.whatwg.org/multipage/form-elements.html#the-optgroup-element
public partial class HtmlOptGroupElement
{
    internal override void AttributeChangeSteps(string localName, string? oldValue, string? value, string? @namespace)
    {
        base.AttributeChangeSteps(localName, oldValue, value, @namespace);

        // Whenever the disabled attribute is added or removed, the selectedness of the nearest ancestor select is reset
        if (@namespace is null && localName == "disabled" && (oldValue is null) != (value is null) && HtmlOptionElement.GetNearestAncestorSelect(this) is { } select)
        {
            select.OnOptionMayBeEnabled();
            select.ResetSelectedness(hasChanged: false);
        }
    }
}

// https://html.spec.whatwg.org/multipage/form-elements.html#the-option-element
public partial class HtmlOptionElement
{
    private bool _selectedness;

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#concept-option-selectedness</summary>
    internal bool Selectedness
    {
        get => _selectedness;
        set
        {
            if (_selectedness == value)
                return;

            _selectedness = value;
            if (value)
            {
                CachedNearestAncestorSelect?.OnOptionSelected(this);
            }
            else
            {
                CachedNearestAncestorSelect?.OnOptionDeselected(this);
            }

            // Live collections (selectedOptions) depend on the selectedness
            NodeDocument.IncrementDomVersion();
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#concept-option-dirtiness</summary>
    internal bool Dirtiness { get; set; }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#cached-nearest-ancestor-select-element</summary>
    internal HtmlSelectElement? CachedNearestAncestorSelect { get; private set; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-elements.html#source-option: the option of a multiple select that this
    /// element is a clone of, in a selectedcontent element (it is not copied when this element is cloned).
    /// </summary>
    internal HtmlOptionElement? SourceOption { get; set; }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#concept-option-disabled</summary>
    internal bool IsDisabled
    {
        get
        {
            if (HasAttributeWithLocalName("disabled"))
                return true;

            for (var ancestor = SelectAncestorCache.GetNearestBoundary(this); ancestor is not null; ancestor = SelectAncestorCache.GetNearestBoundary(ancestor))
            {
                if (ancestor.TagId is TagId.Select or TagId.Hr or TagId.Datalist or TagId.Option)
                    return false;

                if (ancestor.TagId is TagId.Optgroup)
                    return ancestor.HasAttributeWithLocalName("disabled");
            }

            return false;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#option-element-nearest-ancestor-select</summary>
    private HtmlSelectElement? GetNearestAncestorSelect() => GetNearestAncestorSelect(this);

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#option-element-nearest-ancestor-select</summary>
    internal static HtmlSelectElement? GetNearestAncestorSelect(Element element)
    {
        var hasOptgroup = false;
        for (var ancestor = SelectAncestorCache.GetNearestBoundary(element); ancestor is not null; ancestor = SelectAncestorCache.GetNearestBoundary(ancestor))
        {
            if (ancestor is HtmlSelectElement select)
                return select;

            // The other boundaries are the datalist, hr and option elements, and the selectedcontent elements: the options
            // cloned into them are not associated with the select
            if (ancestor.TagId is not TagId.Optgroup || hasOptgroup)
                return null;

            hasOptgroup = true;
        }

        return null;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#update-an-option's-nearest-ancestor-select</summary>
    private List<HtmlSelectElement> UpdateNearestAncestorSelect()
    {
        var oldSelect = CachedNearestAncestorSelect;
        var newSelect = GetNearestAncestorSelect();
        newSelect?.OnOptionInserted(this);
        if (ReferenceEquals(oldSelect, newSelect))
            return [];

        CachedNearestAncestorSelect = newSelect;
        if (Selectedness)
        {
            oldSelect?.OnOptionDeselected(this);
            newSelect?.OnOptionSelected(this);
        }

        var result = new List<HtmlSelectElement>();
        foreach (var select in new[] { oldSelect, newSelect })
        {
            if (select is null || select.TryDeferSelectednessUpdate())
                continue;

            // While the children of a node are replaced, the selects that lose options are reset once all the children are removed
            // The selectedcontent elements of a multiple select contain a clone of each option: they are updated whatever the
            // selectedness of the option
            if (ReferenceEquals(select, oldSelect) && NodeDocument.DeferSelectRemovalResets(select))
            {
                if (Selectedness || select.IsMultiple)
                {
                    result.Add(select);
                }

                continue;
            }

            var hasChanged = select.RunSelectednessSettingAlgorithm();
            if (Selectedness || hasChanged || select.IsMultiple)
            {
                result.Add(select);
            }
        }

        return result;
    }

    internal override void InsertionSteps()
    {
        base.InsertionSteps();
        DeselectOtherOptionsOfNewSelect();

        // The update of the selectedcontent elements is left to the post-connection steps, which run once the tree is in a
        // consistent state (they do not run in a disconnected tree). The options of a multiple select are cloned in a
        // microtask, so that inserting options one after another does not clone all of them each time.
        if (IsConnected)
        {
            foreach (var changedSelect in UpdateNearestAncestorSelect())
            {
                if (changedSelect.IsMultiple)
                {
                    changedSelect.QueueSelectedContentUpdate();
                }
                else
                {
                    changedSelect.SetSelectedContentUpdatePending();
                }
            }
        }
        else
        {
            UpdateNearestAncestorSelect();
        }
    }

    /// <summary>The post-connection steps perform the pending update of the selectedcontent elements of the select.</summary>
    internal override void PostConnectionSteps()
    {
        base.PostConnectionSteps();
        if (CachedNearestAncestorSelect is { IsMultiple: false, HasPendingSelectedContentUpdate: true } select)
        {
            select.UpdateDescendantSelectedContentElements();
        }
    }

    /// <summary>
    /// As in browsers, an option whose selectedness is true that is inserted or moved into a select is its selected option (the
    /// selectedness setting algorithm would keep the last selected option in tree order).
    /// </summary>
    private void DeselectOtherOptionsOfNewSelect()
    {
        if (!Selectedness || GetNearestAncestorSelect() is not { IsMultiple: false } select || ReferenceEquals(select, CachedNearestAncestorSelect))
            return;

        // The options inserted or moved with this one (e.g. in the same optgroup) have not run their steps yet: the last one
        // of them that is selected wins
        select.DeselectOptions(except: this);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#the-option-element (moving steps)</summary>
    internal override void MovingSteps(bool isSubtreeRoot, Node oldAncestor)
    {
        base.MovingSteps(isSubtreeRoot, oldAncestor);

        // The selectedcontent elements moved with the option have not run their steps yet
        CachedNearestAncestorSelect?.OnSelectedContentMayBeMoved();
        DeselectOtherOptionsOfNewSelect();
        var selects = UpdateNearestAncestorSelect();

        // Moving an option within a multiple select can change the order of its options, which its selectedcontent elements
        // reflect (moving an ancestor of the select does not)
        if (CachedNearestAncestorSelect is { IsMultiple: true } newSelect && newSelect.IsInclusiveAncestorOf(oldAncestor) && !selects.Contains(newSelect))
        {
            selects.Add(newSelect);
        }

        QueueSelectedContentUpdates(selects);
    }

    internal override void RemovingSteps(bool isSubtreeRoot, Node oldAncestor)
    {
        base.RemovingSteps(isSubtreeRoot, oldAncestor);
        QueueSelectedContentUpdates(UpdateNearestAncestorSelect());
    }

    private static void QueueSelectedContentUpdates(List<HtmlSelectElement> selects)
    {
        foreach (var select in selects)
        {
            select.QueueSelectedContentUpdate();
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#update-descendant-selectedcontent-elements-for-an-option</summary>
    internal void UpdateDescendantSelectedContentElements()
    {
        // The options of a multiple select are cloned when the parser finishes parsing the children of the select
        var select = CachedNearestAncestorSelect;
        if (select is null || select.IsMultiple || !Selectedness)
            return;

        select.UpdateDescendantSelectedContentElements();
    }

    internal override void AttributeChangeSteps(string localName, string? oldValue, string? value, string? @namespace)
    {
        base.AttributeChangeSteps(localName, oldValue, value, @namespace);
        if (@namespace is not null || (oldValue is null) == (value is null))
            return;

        if (localName == "selected")
        {
            var hasChanged = false;
            if (!Dirtiness)
            {
                if (value is not null && !Selectedness)
                {
                    Selectedness = true;
                    hasChanged = true;
                }
                else if (value is null && Selectedness)
                {
                    Selectedness = false;
                    hasChanged = true;
                }
            }

            CachedNearestAncestorSelect?.ResetSelectedness(hasChanged);
        }
        else if (localName == "disabled")
        {
            CachedNearestAncestorSelect?.OnOptionMayBeEnabled();
            CachedNearestAncestorSelect?.ResetSelectedness(hasChanged: false);
        }
    }
}

// https://html.spec.whatwg.org/multipage/form-elements.html#the-selectedcontent-element
public partial class HtmlSelectedContentElement
{
    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#selectedcontent-disabled</summary>
    internal bool Disabled { get; private set; }

    /// <summary>The most selectedcontent elements of a select that are all updated when another one is inserted.</summary>
    private const int MaxUpdatedSelectedContents = 100;

    /// <summary>The select returned by the last disabledness recalculation.</summary>
    internal HtmlSelectElement? NearestSelectAncestor { get; private set; }

    /// <summary>The position of the element in the list of its nearest select ancestor.</summary>
    internal int IndexInSelect { get; set; }

    /// <summary>The version of the list of filled elements of its nearest select ancestor that contains the element (see <see cref="HtmlSelectElement.OnSelectedContentFilled"/>).</summary>
    internal int FilledVersion { get; set; } = -1;

    // Whether the element was inserted in a document and its post-connection steps have not updated it yet: an update of its
    // select made in between (e.g. by the post-connection steps of an option inserted before it) leaves nothing to do
    private bool _postConnectionUpdatePending;

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#recalculate-a-selectedcontent-element's-disabledness</summary>
    private HtmlSelectElement? RecalculateDisabledness()
    {
        HtmlSelectElement? nearestSelectAncestor = null;
        Disabled = false;
        for (var ancestor = SelectAncestorCache.GetNearestSelectedContentBoundary(this); ancestor is not null; ancestor = SelectAncestorCache.GetNearestSelectedContentBoundary(ancestor))
        {
            if (ancestor is HtmlSelectElement select && nearestSelectAncestor is null)
            {
                nearestSelectAncestor = select;
                continue;
            }

            Disabled = true;
            break;
        }

        if (!ReferenceEquals(NearestSelectAncestor, nearestSelectAncestor))
        {
            NearestSelectAncestor?.RemoveSelectedContent(this);
            NearestSelectAncestor = nearestSelectAncestor;
            nearestSelectAncestor?.AddSelectedContent(this);
        }

        nearestSelectAncestor?.OnSelectedContentFilled(this);
        return nearestSelectAncestor;
    }

    internal override void InsertionSteps()
    {
        base.InsertionSteps();
        RecalculateDisabledness();
        _postConnectionUpdatePending = IsConnected;
    }

    internal override void ChildrenChangedSteps(bool childrenInserted)
    {
        base.ChildrenChangedSteps(childrenInserted);
        if (FirstChild is not null)
        {
            OnFilled();
        }
    }

    /// <summary>Called when the element has children: the next update of its select must replace them.</summary>
    internal void OnFilled() => NearestSelectAncestor?.OnSelectedContentFilled(this);

    /// <summary>
    /// The post-connection steps (https://html.spec.whatwg.org/multipage/form-elements.html#the-selectedcontent-element): a
    /// pending update of the select's descendant selectedcontent elements (e.g. queued by the removal of an option) is
    /// performed now, which updates this element and the other selectedcontent elements of the select.
    /// </summary>
    internal override void PostConnectionSteps()
    {
        base.PostConnectionSteps();
        var pending = _postConnectionUpdatePending;
        _postConnectionUpdatePending = false;
        var select = RecalculateDisabledness();
        if (select is { HasPendingSelectedContentUpdate: true })
        {
            select.PerformPendingSelectedContentUpdate();
            return;
        }

        if (!pending || Disabled || select is null)
            return;

        // The insertion steps queue an update of the select, which clones all the options of a multiple select into each of
        // its selectedcontent elements (they do nothing while the select is being parsed)
        if (select.IsMultiple)
        {
            if (!select.IsOnStackOfOpenElements)
            {
                select.CloneOptionsIntoDescendantSelectedContentElements();
            }

            return;
        }

        // Every selectedcontent element of the select is updated, not only the inserted one: the parser clears the contents
        // that it inserted in the previous ones (WPT selectedcontent-clone-timing.html). Inserting many elements must not take a
        // quadratic time: the previous ones are not updated above a number that no page needs.
        if (select.SelectedContentCount > MaxUpdatedSelectedContents)
        {
            Update(select);
            return;
        }

        select.UpdateDescendantSelectedContentElements();
    }

    /// <summary>The removing steps: removing an ancestor select may enable the element (WPT selectedcontent-nested-select.html).</summary>
    internal override void RemovingSteps(bool isSubtreeRoot, Node oldAncestor)
    {
        base.RemovingSteps(isSubtreeRoot, oldAncestor);
        RecalculateDisabledness();
    }

    /// <summary>
    /// The moving steps (https://github.com/whatwg/html/pull/12263): moving a selectedcontent element to another select queues
    /// the update of the descendant selectedcontent elements of that select, shared with the removal of its options: the
    /// selectedcontent elements already in the select are updated too, and each element is updated once.
    /// </summary>
    internal override void MovingSteps(bool isSubtreeRoot, Node oldAncestor)
    {
        base.MovingSteps(isSubtreeRoot, oldAncestor);
        var oldSelect = NearestSelectAncestor;
        oldSelect?.OnSelectedContentMayBeMoved();
        var wasDisabled = Disabled;
        var select = RecalculateDisabledness();
        if (Disabled || select is null)
            return;

        // The content is up to date when the element stays in the same select (e.g. an ancestor of the select is moved)
        if (!wasDisabled && ReferenceEquals(select, oldSelect))
            return;

        select.QueueSelectedContentUpdate();
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#update-a-selectedcontent</summary>
    internal void Update(HtmlSelectElement select)
    {
        _postConnectionUpdatePending = false;
        if (Disabled || select.SelectedContentCopyBudget is { IsDisabled: true })
            return;

        var option = select.GetSelectedOption();
        if (option is not null && !select.TryReserveSelectedContentCopy([option], includesOptions: false, this))
        {
            option = null;
        }

        if (option is null)
        {
            Clear();
            return;
        }

        // The update is not an operation with [CEReactions]: the reactions of the clones (their upgrade, enqueued when they are
        // cloned) and the ones of the removed and inserted nodes go to the same element queue, the current one or the backup
        // element queue, in the order they are enqueued. Replacing the children does not push its own element queue, which
        // would run the reactions of the removal before the upgrade of the clones.
        using var reactionsScope = CEReactionsScope.EnterWithoutPush();

        // Clone an option into a selectedcontent (https://html.spec.whatwg.org/multipage/form-elements.html#clone-an-option-into-a-selectedcontent)
        var fragment = new DocumentFragment(option.NodeDocument);
        CloneOptionChildren(option, fragment);
        ReplaceAll(fragment, isNewNode: true);
    }

    /// <summary>Updates the element when there is nothing to copy.</summary>
    internal void Clear()
    {
        _postConnectionUpdatePending = false;
        if (FirstChild is null)
            return;

        // See Update for the custom element reactions
        using var reactionsScope = CEReactionsScope.EnterWithoutPush();
        ReplaceAll(null);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-elements.html#clone-multiple-options-into-a-selectedcontent: the element
    /// contains a clone of every option of the multiple select, with the selectedness of its option (the user agent style
    /// sheet hides the clones that do not match :checked).
    /// </summary>
    /// <param name="select">The nearest select ancestor.</param>
    /// <param name="options">The list of options of the select.</param>
    internal void CloneOptions(HtmlSelectElement select, List<HtmlOptionElement> options)
    {
        _postConnectionUpdatePending = false;
        if (select.SelectedContentCopyBudget is { IsDisabled: true })
            return;

        if (!select.TryReserveSelectedContentCopy(CollectionsMarshal.AsSpan(options), includesOptions: true, this))
        {
            options = [];
        }

        if (options.Count == 0)
        {
            Clear();
            return;
        }

        // See Update for the custom element reactions
        using var reactionsScope = CEReactionsScope.EnterWithoutPush();
        var fragment = new DocumentFragment(NodeDocument);
        foreach (var option in options)
        {
            var optionClone = (HtmlOptionElement)option.Clone(document: null, subtree: false, parent: null, fallbackRegistry: null);
            optionClone.SourceOption = option;
            optionClone.Selectedness = option.Selectedness;
            CloneOptionChildren(option, optionClone);
            fragment.AppendChildCore(optionClone);
        }

        ReplaceAll(fragment, isNewNode: true);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#update-the-selectedness-of-a-selectedcontent's-cloned-options</summary>
    internal void UpdateClonedOptionsSelectedness()
    {
        var changed = false;
        for (var child = FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is HtmlOptionElement { SourceOption: { } sourceOption } clone && clone.Selectedness != sourceOption.Selectedness)
            {
                clone.Selectedness = sourceOption.Selectedness;
                changed = true;
            }
        }

        // The clones that are not selected are hidden (select selectedcontent > option:not(:checked))
        if (changed)
        {
            NodeDocument.InvalidateLayout(rebuildBoxTree: true);
        }
    }

    private static readonly Func<Node, bool> IsExcludedFromSelectedContentPredicate = IsExcludedFromSelectedContent;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-elements.html#clone-an-option's-children: the script, frame, iframe, embed and
    /// object elements (they would run their scripts again or create nested navigables) and their descendants are not cloned, in
    /// the shadow trees too, so the custom elements they contain are not created
    /// </summary>
    private static void CloneOptionChildren(HtmlOptionElement option, Node target)
    {
        for (var child = option.FirstChild; child is not null; child = child.NextSibling)
        {
            if (IsExcludedFromSelectedContent(child))
                continue;

            target.AppendChildCore(child.Clone(document: null, subtree: true, parent: null, fallbackRegistry: null, IsExcludedFromSelectedContentPredicate));
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#is-excluded-from-a-selectedcontent</summary>
    internal static bool IsExcludedFromSelectedContent(Node node) => node is HtmlScriptElement or SvgScriptElement or HtmlFrameElement or HtmlIFrameElement or HtmlEmbedElement or HtmlObjectElement;
}

public partial class Document
{
    private int _replaceAllRemovalDepth;
    private List<HtmlSelectElement>? _pendingSelectRemovalResets;

    /// <summary>
    /// Starts the removal of the children of a node by "replace all" (e.g. <c>select.innerHTML = ''</c>): as in browsers
    /// (https://github.com/whatwg/html/issues/11825), the selectedness setting algorithm of the selects that lose options runs
    /// once all the children are removed, so that it does not select an option that is removed next.
    /// </summary>
    internal void BeginReplaceAllRemoval() => _replaceAllRemovalDepth++;

    /// <summary>Ends the removal of the children of a node by "replace all", and resets the selectedness of the selects that lost options.</summary>
    internal void EndReplaceAllRemoval()
    {
        if (--_replaceAllRemovalDepth > 0 || _pendingSelectRemovalResets is not { } selects)
            return;

        _pendingSelectRemovalResets = null;
        foreach (var select in selects)
        {
            if (select.RunSelectednessSettingAlgorithm())
            {
                select.QueueSelectedContentUpdate();
            }
        }
    }

    /// <summary>Records the select whose option is removed while the children of a node are replaced; returns false when no children are being replaced.</summary>
    internal bool DeferSelectRemovalResets(HtmlSelectElement select)
    {
        if (_replaceAllRemovalDepth == 0)
            return false;

        _pendingSelectRemovalResets ??= [];
        if (!_pendingSelectRemovalResets.Contains(select))
        {
            _pendingSelectRemovalResets.Add(select);
        }

        return true;
    }
}

using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The state of the pointing device for the drag-and-drop events: its position in the viewport of the top-level browsing
/// context (see <see cref="UserInput.MapToTopLevel"/>) and its pressed buttons.
/// </summary>
/// <param name="X">The horizontal position of the pointer in the viewport of the top-level browsing context.</param>
/// <param name="Y">The vertical position of the pointer in the viewport of the top-level browsing context.</param>
/// <param name="Buttons">The pressed buttons (<see cref="MouseEvent.Buttons"/>).</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct DragPointerState(double X, double Y, ushort Buttons);

/// <summary>
/// A drag-and-drop operation (https://html.spec.whatwg.org/multipage/dnd.html#drag-and-drop-processing-model), driven by the
/// user interactions of a host (e.g. the test driver of the web-platform-tests): <see cref="TryStart"/> when the pointer
/// moves with a pressed button (or <see cref="StartFromOutside"/> for a drag from outside the user agent, such as files
/// dragged from the file manager), <see cref="Update"/> each time it moves, and <see cref="End"/> when the button is released.
/// The iterations of the processing model run on each move instead of every 350 ms.
/// </summary>
/// <remarks>
/// As in the browsers, the element under the pointer (the immediate user selection) is the current target element whether
/// or not its dragenter event is canceled: dragenter and dragleave are fired when the pointer enters and leaves elements,
/// dragover is fired at the element under the pointer, and the drop is accepted when the dragover event is canceled (the
/// specification instead makes the body element the current target element when the dragenter event is not canceled).
/// A drop event that is not canceled keeps the current drag operation (the dropEffect of the dragend event), instead of
/// resetting it to "none". There is no feedback (drag image).
/// <para>
/// The operation can cross the documents of nested browsing contexts, whose origins can differ. Each event has the position
/// of the pointer in the viewport of the document of its target, and its <c>relatedTarget</c> is in this document: as for
/// the boundary events of the mouse, it is the container (the <c>iframe</c> element) when the pointer comes from or goes to
/// a nested document, and null when it comes from or goes to another document.
/// </para>
/// <para>
/// A drag from outside the user agent has no source node: there is no dragstart, drag or dragend event, and the drag data
/// store holds the files, the directories and the strings of the <see cref="DragData"/>. A drop on a file input that does
/// not cancel the event selects the files (the files of the directories when the input has the <c>webkitdirectory</c>
/// attribute). As in the browsers, the page reads the directories with <c>webkitGetAsEntry()</c> or
/// <c>getAsFileSystemHandle()</c>. A drop elsewhere does nothing (a browser would open the file).
/// </para>
/// </remarks>
public sealed class DragAndDropOperation
{
    private readonly DragDataStore _store;
    private readonly DragSourceKind _sourceKind;
    private Element? _currentTarget;
    private string _currentDragOperation = "none";

    private DragAndDropOperation(Node? sourceNode, DragDataStore store, DragSourceKind sourceKind)
    {
        SourceNode = sourceNode;
        _store = store;
        _sourceKind = sourceKind;
    }

    private enum DragSourceKind
    {
        Element,
        Link,
        Selection,
        External,
    }

    /// <summary>The source node: the dragged element, the first Text node of the dragged selection (the text control of a selection of its value), or null for a drag from outside the user agent.</summary>
    public Node? SourceNode { get; }

    /// <summary>Whether the operation ended (the button was released, or the drag event was canceled).</summary>
    public bool IsEnded { get; private set; }

    /// <summary>
    /// The steps run when the user attempts to begin a drag operation on <paramref name="node"/> (the node under the
    /// pointer when the button was pressed). Returns null when nothing is dragged or when the dragstart event is canceled.
    /// </summary>
    /// <param name="dragSelection">Whether the selection can be dragged: the press was in the selection (the selection that the moves of the pointer are making is not dragged).</param>
    public static DragAndDropOperation? TryStart(Node node, DragPointerState pointerState, bool dragSelection = true)
    {
        ArgumentNullException.ThrowIfNull(node);
        return TryStartCore(node, FindDraggableElement(node), pointerState, dragSelection);
    }

    /// <summary>
    /// Starts a drag from outside the user agent (e.g. files dragged from the file manager of the operating system) over
    /// the viewport of <paramref name="document"/>: nothing is fired until the first <see cref="Update"/>, the dragenter
    /// event of the element under the pointer.
    /// </summary>
    /// <param name="data">The files, the directories and the strings that are dragged.</param>
    /// <param name="document">The document of the viewport (the top-level document): its clock dates the files that have no last modification date.</param>
    public static DragAndDropOperation StartFromOutside(DragData data, Document document)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(document);
        var now = (document.DefaultView?.EventLoop.TimeProvider ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds();
        var store = new DragDataStore { AllowedEffectsState = data.EffectAllowed, ExternalData = data, DropTime = now };
        foreach (var entry in data.Entries)
        {
            // As in Chromium, a directory is a File with an empty type and no content (its entries are read with the Entries API)
            var file = entry is DragDataFile dataFile ? dataFile.CreateFile(now) : FileApi.File.Create([], "", entry.Name, now);
            store.Items.Add(new DragDataItem(DragDataItemKind.File, file.Type, file) { Entry = entry });
        }

        foreach (var (type, value) in data.Strings)
        {
            store.Items.Add(new DragDataItem(DragDataItemKind.Text, type, value));
        }

        return new DragAndDropOperation(sourceNode: null, store, DragSourceKind.External);
    }

    /// <summary>
    /// The draggable element that a press on <paramref name="node"/> would drag: the first draggable inclusive ancestor in
    /// the flat tree, or null when there is none or when the node is in a text control, a select element or editable content.
    /// </summary>
    /// <remarks>The pointer determines it when the button is pressed, before the mousedown handlers can move the node.</remarks>
    internal static Element? FindDraggableElement(Node node)
    {
        // As in the browsers, a press in a text control, a select element or editable content selects text or an
        // option instead of dragging the element or an ancestor
        for (var current = node as Element ?? HtmlElement.GetFlatTreeParent(node) as Element; current is not null; current = HtmlElement.GetFlatTreeParent(current) as Element)
        {
            if (IsTextControl(current) || current is HtmlSelectElement || current is HtmlElement { IsContentEditable: true })
                return null;

            if (current is HtmlElement { Draggable: true })
                return current;
        }

        return null;
    }

    internal static DragAndDropOperation? TryStartCore(Node node, Element? draggableElement, DragPointerState pointerState, bool dragSelection)
    {
        if (!node.IsConnected && draggableElement is not { IsConnected: true })
            return null;

        // Determine what is being dragged: the selection when the node is selected, else the first draggable inclusive ancestor
        Node? sourceNode;
        var sourceKind = DragSourceKind.Element;
        var store = new DragDataStore();
        if (dragSelection && node.IsConnected && node is HtmlElement and IEditableTextControl { IsTextEditor: true } textControl && textControl.EditSelectionStart < textControl.EditSelectionEnd)
        {
            // The selection of a text control: the control is the source node. As the copy and the cut, the obscured value of a
            // password field is not dragged
            if (textControl.IsPassword)
                return null;

            sourceNode = node;
            sourceKind = DragSourceKind.Selection;
            store.Items.Add(new DragDataItem(DragDataItemKind.Text, "text/plain", textControl.EditValue[textControl.EditSelectionStart..textControl.EditSelectionEnd]));
        }
        else if (dragSelection && node.IsConnected && node.NodeDocument.GetSelection() is { IsCollapsed: false } selection && selection.ContainsNode(node) && GetFirstSelectedText(selection) is { } text)
        {
            sourceNode = text;
            sourceKind = DragSourceKind.Selection;
            store.Items.Add(new DragDataItem(DragDataItemKind.Text, "text/plain", selection.ToString()));
        }
        else
        {
            if (draggableElement is not { IsConnected: true } element)
                return null;

            sourceNode = element;

            // The URLs of the dragged nodes (links and images)
            string? url = null;
            if (element.IsHtml(TagId.A) && element.GetAttributeValue("href") is { } href)
            {
                url = Reflection.EncodingParseAndSerializeUrl(element.NodeDocument, href);
                sourceKind = DragSourceKind.Link;
            }
            else if (element.IsHtml(TagId.Img) && element.GetAttributeValue("src") is { } src)
            {
                url = Reflection.EncodingParseAndSerializeUrl(element.NodeDocument, src);
            }

            if (url is not null)
            {
                store.Items.Add(new DragDataItem(DragDataItemKind.Text, "text/uri-list", url));
            }
        }

        var operation = new DragAndDropOperation(sourceNode, store, sourceKind);
        if (!operation.FireDndEvent("dragstart", sourceNode, relatedTarget: null, pointerState, out _))
            return null;

        // The pointer event stream is suppressed (https://w3c.github.io/pointerevents/#suppressing-a-pointer-event-stream)
        FirePointerEvent("pointercancel", sourceNode, pointerState);
        FirePointerEvent("pointerout", sourceNode, pointerState);
        FirePointerEvent("pointerleave", sourceNode, pointerState);
        return operation;
    }

    /// <summary>An iteration of the drag-and-drop operation while the pointer is over <paramref name="immediateUserSelection"/>.</summary>
    public void Update(Element? immediateUserSelection, DragPointerState pointerState)
    {
        if (IsEnded)
            return;

        if (SourceNode is not null && !FireDndEvent("drag", SourceNode, relatedTarget: null, pointerState, out _))
        {
            _currentDragOperation = "none";
            Finish(pointerState);
            return;
        }

        if (!ReferenceEquals(immediateUserSelection, _currentTarget))
        {
            var previousTarget = _currentTarget;
            if (immediateUserSelection is not null && immediateUserSelection.IsConnected)
            {
                FireDndEvent("dragenter", immediateUserSelection, previousTarget, pointerState, out _);
                _currentTarget = immediateUserSelection;
            }
            else
            {
                _currentTarget = null;
            }

            if (previousTarget is not null)
            {
                FireDndEvent("dragleave", previousTarget, _currentTarget, pointerState, out _);
            }
        }

        if (_currentTarget is not null)
        {
            if (FireDndEvent("dragover", _currentTarget, relatedTarget: null, pointerState, out var dataTransfer))
            {
                _currentDragOperation = AcceptsText(_currentTarget) || AcceptsFiles(_currentTarget) ? GetDefaultDropOperation() : "none";
            }
            else
            {
                _currentDragOperation = GetDragOperation(dataTransfer.EffectAllowed, dataTransfer.DropEffect);
            }
        }
        else
        {
            _currentDragOperation = "none";
        }
    }

    /// <summary>The last iteration, when the user releases the button (or cancels the operation, e.g. with the Escape key).</summary>
    public void End(DragPointerState pointerState, bool canceled = false)
    {
        if (IsEnded)
            return;

        if (canceled || (SourceNode is not null && !FireDndEvent("drag", SourceNode, relatedTarget: null, pointerState, out _)))
        {
            _currentDragOperation = "none";
        }

        Finish(pointerState);
    }

    private void Finish(DragPointerState pointerState)
    {
        IsEnded = true;
        pointerState = pointerState with { Buttons = 0 };
        var target = _currentTarget is { IsConnected: true } ? _currentTarget : null;
        if (_currentDragOperation == "none" || target is null)
        {
            if (target is not null)
            {
                FireDndEvent("dragleave", target, relatedTarget: null, pointerState, out _);
            }

            _currentDragOperation = "none";
        }
        else
        {
            if (!FireDndEvent("drop", target, relatedTarget: null, pointerState, out var dataTransfer))
            {
                _currentDragOperation = dataTransfer.DropEffect;
            }
            else if (AcceptsFiles(target))
            {
                SelectFiles(GetFileInput(target)!);
            }
            else if (AcceptsText(target))
            {
                InsertText(target, (string)_store.Items.Find(i => i.Kind == DragDataItemKind.Text && i.Type == "text/plain")!.Data);
            }
        }

        if (SourceNode is { IsConnected: true })
        {
            FireDndEvent("dragend", SourceNode, relatedTarget: null, pointerState, out _);
        }
    }

    /// <summary>
    /// Fires a DND event (https://html.spec.whatwg.org/multipage/dnd.html#fire-a-dnd-event). Returns false when the event
    /// is canceled; <paramref name="dataTransfer"/> is the DataTransfer object of the event (no longer associated with
    /// the drag data store, with the values of dropEffect and effectAllowed after the dispatch).
    /// </summary>
    private bool FireDndEvent(string type, Node target, Node? relatedTarget, DragPointerState pointerState, out DataTransfer dataTransfer)
    {
        var window = target.NodeDocument.DefaultView;
        _store.Window = window;
        var previousMode = _store.Mode;
        if (type == "dragstart")
        {
            _store.Mode = DragDataStoreMode.ReadWrite;
        }
        else if (type == "drop")
        {
            _store.Mode = DragDataStoreMode.ReadOnly;
        }

        var dropEffect = type switch
        {
            "dragstart" or "drag" or "dragleave" => "none",
            "drop" or "dragend" => _currentDragOperation,
            _ => GetInitialDropEffect(_store.AllowedEffectsState),
        };

        dataTransfer = new DataTransfer(_store, dropEffect, _store.AllowedEffectsState);
        var position = GetPosition(target, pointerState);
        var @event = new DragEvent(type, new DragEventInit
        {
            Bubbles = true,
            Cancelable = type is not ("dragleave" or "dragend"),
            Composed = true,
            View = window,
            RelatedTarget = GetRelatedTarget(target, relatedTarget),
            DataTransfer = dataTransfer,
            ClientX = position.ClientX,
            ClientY = position.ClientY,
            ScreenX = position.ScreenX,
            ScreenY = position.ScreenY,
            Buttons = pointerState.Buttons,
        })
        {
            IsTrusted = true,
        };

        var notCanceled = EventDispatcher.Dispatch(@event, target);
        _store.AllowedEffectsState = dataTransfer.EffectAllowed;

        // The drag data store is in the protected mode, except during the dragstart and drop events
        _store.Mode = previousMode;
        dataTransfer.Disassociate();
        return notCanceled;
    }

    private static void FirePointerEvent(string type, Node target, DragPointerState pointerState)
    {
        var isBoundaryEvent = type == "pointerleave";
        var position = GetPosition(target, pointerState);
        var @event = new PointerEvent(type, new PointerEventInit
        {
            Bubbles = !isBoundaryEvent,
            Cancelable = type == "pointerout",
            Composed = true,
            View = target.NodeDocument.DefaultView,
            ClientX = position.ClientX,
            ClientY = position.ClientY,
            ScreenX = position.ScreenX,
            ScreenY = position.ScreenY,
            Button = -1,
            PointerId = 1,
            PointerType = "mouse",
            IsPrimary = true,
        })
        {
            IsTrusted = true,
        };

        EventDispatcher.Dispatch(@event, target);
    }

    /// <summary>
    /// The related target of an event at <paramref name="target"/> when the pointer comes from or goes to
    /// <paramref name="other"/>: the node, or the container of the nested browsing context that contains it, in the document of
    /// the target. A node of another document is not exposed (the documents may have different origins), and a container is
    /// not its own related target (the pointer enters or leaves its nested document).
    /// </summary>
    private static Element? GetRelatedTarget(Node target, Node? other)
    {
        for (var node = other as Element; node is not null; node = node.NodeDocument.BrowsingContext is { Parent: not null, Container: { } container } ? container : null)
        {
            if (ReferenceEquals(node.NodeDocument, target.NodeDocument))
                return ReferenceEquals(node, target) ? null : node;
        }

        return null;
    }

    /// <summary>The position of the pointer in the viewport of the document of the target of an event, and on the screen.</summary>
    private static (int ClientX, int ClientY, int ScreenX, int ScreenY) GetPosition(Node target, DragPointerState pointerState)
    {
        var (x, y) = UserInput.MapToDocumentCore(target.NodeDocument, pointerState.X, pointerState.Y);
        var topLevel = target.NodeDocument.BrowsingContext?.Top;
        return (Round(x), Round(y), Round(pointerState.X + (topLevel?.ClientWindowLeft ?? 0)), Round(pointerState.Y + (topLevel?.ClientWindowTop ?? 0)));
    }

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    /// <summary>The dropEffect of the dragenter and dragover events, based on effectAllowed and on what is dragged.</summary>
    private string GetInitialDropEffect(string effectAllowed) => effectAllowed switch
    {
        "none" => "none",
        "copy" or "copyLink" or "copyMove" or "all" => "copy",
        "link" or "linkMove" => "link",
        "move" => "move",
        _ => _sourceKind == DragSourceKind.Link ? "link" : "copy",
    };

    /// <summary>The current drag operation after a canceled dragover event, given effectAllowed and dropEffect.</summary>
    private static string GetDragOperation(string effectAllowed, string dropEffect) => dropEffect switch
    {
        "copy" when effectAllowed is "uninitialized" or "copy" or "copyLink" or "copyMove" or "all" => "copy",
        "link" when effectAllowed is "uninitialized" or "link" or "copyLink" or "linkMove" or "all" => "link",
        "move" when effectAllowed is "uninitialized" or "move" or "copyMove" or "linkMove" or "all" => "move",
        _ => "none",
    };

    /// <summary>The drag operation when text is dropped in a text control or in editable content, or files in a file input: a copy, or a move when only moving is allowed.</summary>
    private string GetDefaultDropOperation() => _store.AllowedEffectsState switch
    {
        "none" or "link" => "none",
        "move" or "linkMove" => "move",
        _ => "copy",
    };

    /// <summary>Whether the target is a mutable text control (not disabled or read-only) or editable content, and the drag data store has a text/plain item.</summary>
    private bool AcceptsText(Element target)
        => ((IsTextControl(target) && target is IEditableTextControl { IsEditMutable: true }) || target is HtmlElement { IsContentEditable: true })
           && _store.Items.Exists(i => i.Kind == DragDataItemKind.Text && i.Type == "text/plain");

    /// <summary>Whether the target is a file input that is not disabled and the drag data store has files (the default action of the drop selects them).</summary>
    private bool AcceptsFiles(Element target)
        => GetFileInput(target) is { } input && !Css.Selectors.HtmlElementStates.IsActuallyDisabled(input)
           && _store.Items.Exists(i => i.Kind == DragDataItemKind.File);

    /// <summary>The file input of the target: the target, or the host of the shadow tree of the target (e.g. the button of the input).</summary>
    private static HtmlInputElement? GetFileInput(Element target) => target switch
    {
        HtmlInputElement { InputType: InputType.File } input => input,
        _ when target.GetRootNode() is ShadowRoot { Host: HtmlInputElement { InputType: InputType.File } input } => input,
        _ => null,
    };

    /// <summary>
    /// The default action of a drop on a file input, as in the browsers: the dropped files are selected (only the first one
    /// without the <c>multiple</c> attribute), or, with the <c>webkitdirectory</c> attribute, the files of the dropped
    /// directories, with their path relative to the dropped directory (<c>webkitRelativePath</c>). Then the input and change
    /// events are fired.
    /// </summary>
    private void SelectFiles(HtmlInputElement input)
    {
        var files = new List<FileApi.File>();
        var entries = new List<FileApi.FileSystemEntry>();
        var directoryMode = input.Webkitdirectory;
        foreach (var item in _store.Items)
        {
            if (item.Kind != DragDataItemKind.File)
                continue;

            if (directoryMode && item.Entry is DragDataDirectory directory)
            {
                AddDirectoryFiles(files, directory, directory.Name);
            }
            else if (item.Entry is null or DragDataFile)
            {
                files.Add(item.GetFile(_store.Window));
            }
            else
            {
                continue;
            }

            if (_store.GetEntriesFileSystem() is { } fileSystem)
            {
                entries.Add(fileSystem.GetTopLevelEntry(_store.GetEntry(item)));
            }
        }

        if (files.Count == 0)
            return;

        if (!input.Multiple && !directoryMode)
        {
            files.RemoveRange(1, files.Count - 1);
            if (entries.Count > 1)
            {
                entries.RemoveRange(1, entries.Count - 1);
            }
        }

        input.SelectFilesFromUser(files, entries);

        void AddDirectoryFiles(List<FileApi.File> result, DragDataDirectory directory, string path)
        {
            foreach (var entry in directory.Entries)
            {
                var entryPath = path + "/" + entry.Name;
                switch (entry)
                {
                    case DragDataFile file:
                        result.Add(file.CreateFile(_store.DropTime, entryPath));
                        break;
                    case DragDataDirectory subdirectory:
                        AddDirectoryFiles(result, subdirectory, entryPath);
                        break;
                }
            }
        }
    }

    /// <summary>A textarea element, or an input element in the Text, Search, Tel, URL, Email, Password or Number state.</summary>
    private static bool IsTextControl(Element element) => element switch
    {
        HtmlTextAreaElement => true,
        HtmlInputElement input => input.InputType is InputType.Text or InputType.Search or InputType.Tel or InputType.Url or InputType.Email or InputType.Password or InputType.Number,
        _ => false,
    };

    /// <summary>The default action of the drop event in a text control or in editable content: the text is inserted at the end.</summary>
    private static void InsertText(Element target, string text)
    {
        switch (target)
        {
            case HtmlTextAreaElement textArea:
                textArea.Value += text;
                break;
            case HtmlInputElement input:
                input.Value += text;
                break;
            default:
                target.AppendChild(target.NodeDocument.CreateTextNode(text));
                break;
        }

        var @event = new InputEvent("input", new InputEventInit { Bubbles = true, Composed = true, Data = text, InputType = "insertFromDrop", View = target.NodeDocument.DefaultView })
        {
            IsTrusted = true,
        };

        EventDispatcher.Dispatch(@event, target);
    }

    private static Text? GetFirstSelectedText(Selection selection)
    {
        var range = selection.GetRangeAt(0);
        var root = range.CommonAncestorContainer;
        for (Node? node = root; node is not null; node = node.GetNextInTreeOrder(root))
        {
            if (node is Text text && selection.ContainsNode(text, allowPartialContainment: true))
                return text;
        }

        return null;
    }
}

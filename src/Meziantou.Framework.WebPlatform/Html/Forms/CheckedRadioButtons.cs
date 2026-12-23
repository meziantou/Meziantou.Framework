using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The checked radio buttons of a tree by radio button group (https://html.spec.whatwg.org/multipage/input.html#radio-button-group),
/// kept by the root of the tree: checking a radio button finds the one to uncheck without visiting the tree. The radio buttons
/// register themselves (see <see cref="HtmlInputElement.UpdateCheckedRadioRegistration"/>), except the root of a tree, which has
/// no parent.
/// </summary>
internal sealed class CheckedRadioButtons(Node root)
{
    /// <summary>The first registration of each group: the registrations of a group are a linked list.</summary>
    private readonly Dictionary<(string Name, HtmlFormElement? FormOwner), Registration> _groups = [];

    // The form owner of a radio button whose ancestors do not change can only change in the documents that have external form
    // controls: the groups of such a document are merged by name, and the lookups check the current form owners
    private bool _groupByNameOnly;

    /// <summary>A checked radio button.</summary>
    public sealed class Registration(CheckedRadioButtons owner, HtmlInputElement radio)
    {
        public CheckedRadioButtons Owner { get; } = owner;

        public HtmlInputElement Radio { get; } = radio;

        public (string Name, HtmlFormElement? FormOwner) Key { get; set; }

        public Registration? Previous { get; set; }

        public Registration? Next { get; set; }
    }

    private void UpdateGrouping()
    {
        if (_groupByNameOnly || !root.NodeDocument.HasExternalFormControls)
            return;

        _groupByNameOnly = true;
        var groups = _groups.Values.ToArray();
        _groups.Clear();
        foreach (var group in groups)
        {
            var registration = group;
            while (registration is not null)
            {
                var next = registration.Next;
                Link(registration, (registration.Key.Name, null));
                registration = next;
            }
        }
    }

    /// <summary>Whether the current registration of a radio button is the one it would get.</summary>
    public bool IsCurrent(Registration registration, string name)
    {
        UpdateGrouping();
        return ReferenceEquals(registration.Owner, this) && registration.Key == GetKey(registration.Radio, name);
    }

    public Registration Register(HtmlInputElement radio, string name)
    {
        UpdateGrouping();
        var registration = new Registration(this, radio);
        Link(registration, GetKey(radio, name));
        return registration;
    }

    private (string Name, HtmlFormElement? FormOwner) GetKey(HtmlInputElement radio, string name) => (name, _groupByNameOnly ? null : radio.FormOwner);

    private void Link(Registration registration, (string Name, HtmlFormElement? FormOwner) key)
    {
        registration.Key = key;
        registration.Previous = null;
        ref var first = ref CollectionsMarshal.GetValueRefOrAddDefault(_groups, key, out _);
        registration.Next = first;
        first?.Previous = registration;
        first = registration;
    }

    public void Unregister(Registration registration)
    {
        if (registration.Previous is { } previous)
        {
            previous.Next = registration.Next;
        }
        else if (registration.Next is { } next)
        {
            _groups[registration.Key] = next;
        }
        else
        {
            _groups.Remove(registration.Key);
        }

        registration.Next?.Previous = registration.Previous;
    }

    /// <summary>
    /// Returns the first registration of the radio buttons that can have a name and a form owner (the caller checks each of them
    /// with <see cref="HtmlInputElement.IsInRadioButtonGroupOf"/>), or null.
    /// </summary>
    public Registration? GetCandidates(string name, HtmlFormElement? formOwner)
    {
        UpdateGrouping();
        return _groups.GetValueOrDefault((name, _groupByNameOnly ? null : formOwner));
    }
}

/// <summary>
/// The radio buttons of a tree by radio button group, computed for the whole tree at once: the root of the tree keeps the index
/// until the DOM changes.
/// </summary>
internal sealed class RadioButtonGroupIndex
{
    private readonly Document _document;
    private readonly int _version;
    private readonly int _formOwnerVersion;
    private readonly Dictionary<(string Name, HtmlFormElement? FormOwner), RadioButtonGroup> _groups = [];

    private RadioButtonGroupIndex(Node root)
    {
        _document = root.NodeDocument;
        _version = _document.DomVersion;
        _formOwnerVersion = _document.FormOwnerVersion;
        for (var node = root; node is not null; node = node.GetNextInTreeOrder(root))
        {
            if (node is HtmlInputElement { InputType: InputType.Radio } radio && radio.GetAttributeValue("name") is { Length: > 0 } name)
            {
                ref var group = ref CollectionsMarshal.GetValueRefOrAddDefault(_groups, (name, radio.FormOwner), out _);
                group ??= new();
                group.RadioButtons.Add(radio);
                group.IsRequired |= radio.HasAttributeWithLocalName("required");
            }
        }
    }

    /// <summary>Returns the group of a radio button, or null when the element is not a radio button or has no name.</summary>
    public static RadioButtonGroup? GetGroup(HtmlInputElement radio)
    {
        if (radio.InputType != InputType.Radio || radio.GetAttributeValue("name") is not { Length: > 0 } name)
            return null;

        var root = radio.GetRoot();
        var document = root.NodeDocument;
        if (root.RareDataOrNull?.RadioButtonGroups is not { } index || index._version != document.DomVersion || index._formOwnerVersion != document.FormOwnerVersion || !ReferenceEquals(index._document, document))
        {
            index = new RadioButtonGroupIndex(root);
            root.RareData.RadioButtonGroups = index;
        }

        return index._groups.GetValueOrDefault((name, radio.FormOwner));
    }
}

/// <summary>A radio button group (https://html.spec.whatwg.org/multipage/input.html#radio-button-group).</summary>
internal sealed class RadioButtonGroup
{
    /// <summary>The radio buttons of the group, in tree order.</summary>
    public List<HtmlInputElement> RadioButtons { get; } = [];

    /// <summary>Whether a radio button of the group has a required attribute.</summary>
    public bool IsRequired { get; set; }
}

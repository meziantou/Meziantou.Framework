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
    private readonly Dictionary<Key, Registration> _groups = [];

    // The number of registrations with a form attribute
    private int _formAttributeCount;

    /// <summary>
    /// The key of a registration. The form owner of a radio button with a form attribute depends on the ids of the tree, and on
    /// whether the tree is connected: it is registered by the value of the attribute. The form owner of the other ones only changes
    /// with their ancestors, or when the form that the parser associated with them is removed: they are registered by form owner.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Key(string Name, HtmlFormElement? FormOwner, string? FormAttribute);

    /// <summary>A checked radio button.</summary>
    public sealed class Registration(CheckedRadioButtons owner, HtmlInputElement radio, Key key)
    {
        public CheckedRadioButtons Owner { get; } = owner;

        public HtmlInputElement Radio { get; } = radio;

        public Key Key { get; } = key;

        public Registration? Previous { get; set; }

        public Registration? Next { get; set; }
    }

    /// <summary>Whether the current registration of a radio button is the one it would get.</summary>
    public bool IsCurrent(Registration registration, string name) => ReferenceEquals(registration.Owner, this) && registration.Key == GetKey(registration.Radio, name);

    private static Key GetKey(HtmlInputElement radio, string name) => radio.GetAttributeValue("form") is { } formId ? new(name, FormOwner: null, formId) : new(name, radio.FormOwner, FormAttribute: null);

    public Registration Register(HtmlInputElement radio, string name)
    {
        var registration = new Registration(this, radio, GetKey(radio, name));
        ref var first = ref CollectionsMarshal.GetValueRefOrAddDefault(_groups, registration.Key, out _);
        registration.Next = first;
        first?.Previous = registration;
        first = registration;
        if (registration.Key.FormAttribute is not null)
        {
            _formAttributeCount++;
        }

        return registration;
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
        if (registration.Key.FormAttribute is not null)
        {
            _formAttributeCount--;
        }
    }

    /// <summary>
    /// Returns the first registration of the radio buttons without form attribute that can have a name and a form owner, or null. The
    /// caller checks each of them with <see cref="HtmlInputElement.IsInRadioButtonGroupOf"/>.
    /// </summary>
    public Registration? GetCandidates(string name, HtmlFormElement? formOwner) => _groups.GetValueOrDefault(new Key(name, formOwner, FormAttribute: null));

    /// <summary>
    /// Returns the first registrations of the groups of the radio buttons with a form attribute that can have a name and a form
    /// owner (see <see cref="GetCandidates"/>), or null when there is none.
    /// </summary>
    /// <param name="name">The name of the radio buttons.</param>
    /// <param name="formOwner">The form owner of the radio buttons, or null when they have none.</param>
    /// <param name="isPreviousTree">Whether the radio buttons may have left the tree: their form attributes may refer to the ids of another tree.</param>
    public List<Registration>? GetFormAttributeCandidates(string name, HtmlFormElement? formOwner, bool isPreviousTree)
    {
        if (_formAttributeCount == 0)
            return null;

        // The form attribute only applies in a connected tree, where it is the id of the form owner
        if (formOwner is not null && !isPreviousTree && root.IsConnected)
            return formOwner.IdValue is { } formId && _groups.TryGetValue(new Key(name, FormOwner: null, formId), out var registration) ? [registration] : null;

        List<Registration>? result = null;
        foreach (var (key, first) in _groups)
        {
            if (key.FormAttribute is not null && key.Name == name)
            {
                (result ??= []).Add(first);
            }
        }

        return result;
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

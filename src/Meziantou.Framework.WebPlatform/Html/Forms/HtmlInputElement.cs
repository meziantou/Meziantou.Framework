using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Infra;
using File = Meziantou.Framework.WebPlatform.Dom.FileApi.File;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The states of the type attribute of input elements (https://html.spec.whatwg.org/multipage/input.html#attr-input-type), in the order of EnumeratedAttributes.InputType.</summary>
internal enum InputType : byte
{
    Hidden,
    Text,
    Search,
    Tel,
    Url,
    Email,
    Password,
    Date,
    Month,
    Week,
    Time,
    DateTimeLocal,
    Number,
    Range,
    Color,
    Checkbox,
    Radio,
    File,
    Submit,
    Image,
    Reset,
    Button,
}

/// <summary>The modes of the value IDL attribute (https://html.spec.whatwg.org/multipage/input.html#dom-input-value).</summary>
internal enum InputValueMode : byte
{
    Value,
    Default,
    DefaultOn,
    Filename,
}

public partial class HtmlInputElement : IEditableTextControl
{
    private const double MillisecondsPerDay = 86_400_000;

    private InputType _type = InputType.Text;
    private string _value = "";
    private bool _dirtyValue;

    // Whether the value was last changed by a user edit, as opposed to a change made by a script (tooLong and tooShort only apply to these values)
    private bool _valueEditedByUser;

    // The text typed by the user in a number or email control when it differs from the value: the user interface shows the
    // input of the user, which the value sanitization does not change (e.g. "1e" while typing a number, or the leading spaces
    // of an email address). Null when the control shows the value.
    private string? _userInput;

    private bool _checkedness;
    private bool _dirtyCheckedness;
    private bool _indeterminate;

    // The list is replaced, and never changed, when the selection changes: the FileList objects given to the page (and to the
    // other inputs, with input.files = other.files) read it
    private List<File> _selectedFiles = [];
    private IReadOnlyList<FileApi.FileSystemEntry> _webkitEntries = [];

    /// <summary>
    /// The selected coordinate of an image button (https://html.spec.whatwg.org/multipage/input.html#concept-input-type-image-coordinate):
    /// the offset of the mouse event that activates the button in the image (as in the browsers, the event may be untrusted;
    /// click() selects (0,0)).
    /// </summary>
    internal (int X, int Y) SelectedCoordinate { get; private set; }
    private FileList? _fileList;

    // The selection of text controls (https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#textFieldSelection)
    private int _selectionStart;
    private int _selectionEnd;
    private string _selectionDirection = "none";

    // The compiled pattern regular expression, and the value of the pattern attribute it was compiled from
    private string? _compiledPatternSource;
    private Regex? _compiledPattern;

    // The last value matched against the compiled pattern (and whether it was matched as a list of e-mail addresses), and the result
    private string? _patternMatchedValue;
    private bool _patternMatchedValueIsList;
    private bool _patternMismatch;

    // The legacy-pre-activation state
    private bool _preActivationCheckedness;
    private bool _preActivationIndeterminate;
    private HtmlInputElement? _preActivationCheckedRadio;
    private InputType? _preActivationType;

    internal InputType InputType => _type;

    internal bool Checkedness => _checkedness;

    internal string ValueRaw => _value;

    internal override bool IsLabelable => _type != InputType.Hidden;

    internal static InputValueMode GetValueMode(InputType type) => type switch
    {
        InputType.Hidden or InputType.Submit or InputType.Image or InputType.Reset or InputType.Button => InputValueMode.Default,
        InputType.Checkbox or InputType.Radio => InputValueMode.DefaultOn,
        InputType.File => InputValueMode.Filename,
        _ => InputValueMode.Value,
    };

    private InputValueMode ValueMode => GetValueMode(_type);

    private static InputType ParseType(string? value) => (InputType)EnumeratedAttributes.InputType.GetState(value);

    partial void OnCreated() => SanitizeValue();

    /// <summary>The parser sets the attributes of the element before it runs the reset algorithm.</summary>
    internal override void ResetFromParser()
    {
        _type = ParseType(GetAttributeValue("type"));
        ResetAlgorithm();
        UpdateCheckedRadioRegistration();

        // The image of an element created in the Image Button state
        if (_type == InputType.Image && _imageButtonRequest is null && _imageButtonSource is null)
        {
            OnImageButtonMutation(typeChanged: true);
        }
    }

    /// <summary>
    /// The state of the control that a traversal restores (see <see cref="FormControlState"/>): the value changed since the
    /// last reset, or the checkedness of a checkbox or a radio button, or null. As in the browsers, the values of the
    /// password, file and hidden controls are not saved.
    /// </summary>
    internal object? SaveFormControlState() => _type switch
    {
        InputType.Password or InputType.File or InputType.Hidden => null,
        InputType.Checkbox or InputType.Radio => _dirtyCheckedness ? _checkedness : null,
        _ => ValueMode == InputValueMode.Value && _dirtyValue ? _value : null,
    };

    /// <summary>Restores the state saved by <see cref="SaveFormControlState"/> (no input or change event is fired).</summary>
    internal void RestoreFormControlState(object state)
    {
        switch (state)
        {
            case bool checkedness when _type is InputType.Checkbox or InputType.Radio:
                Checked = checkedness;
                break;
            case string value when ValueMode == InputValueMode.Value:
                Value = value;
                break;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#the-input-element:concept-form-reset-control</summary>
    internal override void ResetAlgorithm()
    {
        TextControlEditing.ClearHistory(this);
        UserValidity = false;
        _dirtyValue = false;
        _valueEditedByUser = false;
        _userInput = null;
        _dirtyCheckedness = false;
        _value = GetAttributeValue("value") ?? "";
        SetCheckedness(HasAttributeWithLocalName("checked"));
        SetSelectedFiles([], fileList: null, entries: []);
        SanitizeValue();
        InvalidateDateTimeFields();
    }

    internal override void AttributeChangeSteps(string localName, string? oldValue, string? value, string? @namespace)
    {
        base.AttributeChangeSteps(localName, oldValue, value, @namespace);
        if (@namespace is not null)
            return;

        switch (localName)
        {
            case "type":
                ChangeType(ParseType(value));
                break;

            case "disabled" or "readonly" or "list" when IsPickerOpen && (!IsMutable || !SupportsPicker):
                ClosePicker();
                break;

            case "src":
                OnImageButtonMutation(typeChanged: false);
                break;

            case "alt" when _type == InputType.Image:
                InvalidateImageButtonRendering(altTextChanged: true);
                break;

            case "value":
                // https://html.spec.whatwg.org/multipage/input.html#the-input-element:concept-input-value-dirty-flag-4
                if (!_dirtyValue)
                {
                    _value = value ?? "";
                    SanitizeValue();
                    InvalidateDateTimeFields();
                }

                break;

            case "alpha" or "colorspace" when _type == InputType.Color:
                // https://html.spec.whatwg.org/multipage/input.html#attr-input-colorspace: update the color well control color
                SanitizeValue();
                break;

            case "checked":
                if (!_dirtyCheckedness)
                {
                    SetCheckedness(value is not null);
                }

                break;

            case "name" or "form":
                if (localName == "form" && value is not null && IsConnected)
                {
                    NodeDocument.RegisterFormAttributeElement(this);
                }

                UncheckOtherRadiosInGroup();

                break;

            case "min" or "max" or "step" or "multiple":
                if (_type is InputType.Range or InputType.Email)
                {
                    SanitizeValue();
                }

                break;
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#input-type-change</summary>
    private void ChangeType(InputType newType)
    {
        var oldType = _type;
        if (oldType == newType)
            return;

        var oldMode = GetValueMode(oldType);
        var newMode = GetValueMode(newType);
        if (oldMode == InputValueMode.Value && _value.Length != 0 && newMode is InputValueMode.Default or InputValueMode.DefaultOn)
        {
            _type = newType;
            SetAttributeValue("value", _value);
        }
        else if (oldMode != InputValueMode.Value && newMode == InputValueMode.Value)
        {
            _value = GetAttributeValue("value") ?? "";
            _dirtyValue = false;
            _valueEditedByUser = false;
        }
        else if (oldMode == InputValueMode.Value && newMode == InputValueMode.Value && !_dirtyValue)
        {
            // As in Gecko and WebKit, the value of a control whose dirty value flag is false is the value of the value content
            // attribute sanitized for the new type (e.g. the #000000 of an empty color input does not stay)
            _value = GetAttributeValue("value") ?? "";
        }
        else if (oldMode != InputValueMode.Filename && newMode == InputValueMode.Filename)
        {
            _value = "";
        }

        var previouslySelectable = SelectionApplies(oldType);
        ClosePicker();
        _type = newType;
        if (oldType == InputType.Image || newType == InputType.Image)
        {
            // The image buttons are not in the controls of their form
            NodeDocument.OnFormOwnersChanged();
        }

        _userInput = null;
        TextControlEditing.ClearHistory(this);
        UncheckOtherRadiosInGroup();
        SanitizeValue();
        if (!previouslySelectable && SelectionApplies(newType))
        {
            _selectionStart = _selectionEnd = 0;
            _selectionDirection = "none";
        }

        OnImageButtonMutation(typeChanged: true);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#the-input-element:concept-node-clone-ext</summary>
    internal override void CloningSteps(Node copy, bool subtree)
    {
        base.CloningSteps(copy, subtree);
        var input = (HtmlInputElement)copy;
        input._type = _type;
        input._value = _value;
        input._dirtyValue = _dirtyValue;
        input._valueEditedByUser = _valueEditedByUser;
        input._userInput = _userInput;
        input._checkedness = _checkedness;
        input._dirtyCheckedness = _dirtyCheckedness;
        input._indeterminate = _indeterminate;
    }

    internal override void InsertionSteps()
    {
        base.InsertionSteps();

        // The other radio buttons of the group are unchecked when the element becomes connected or when its form owner
        // changes, not when it is inserted in a disconnected tree without a form
        if (_type == InputType.Radio && _checkedness)
        {
            if (IsConnected || FormOwner is not null)
            {
                UncheckOtherRadiosInGroup();
            }
            else
            {
                UpdateCheckedRadioRegistration();
            }
        }

        if (IsConnected && HasAttributeWithLocalName("form"))
        {
            NodeDocument.RegisterFormAttributeElement(this);
        }
    }

    internal override void RemovingSteps(bool isSubtreeRoot, Node oldAncestor)
    {
        base.RemovingSteps(isSubtreeRoot, oldAncestor);
        ClosePicker();

        // The form attribute only applies to a connected element: the form owner of a radio button that is disconnected
        // becomes its ancestor form, so the other radio buttons of its new group are unchecked
        if (oldAncestor.IsConnected && HasAttributeWithLocalName("form"))
        {
            OnFormOwnerMayHaveChanged();
        }
        else
        {
            UpdateCheckedRadioRegistration();
        }
    }

    internal override void MovingSteps(bool isSubtreeRoot, Node oldAncestor)
    {
        base.MovingSteps(isSubtreeRoot, oldAncestor);

        // The element stays associated with the form of the parser, which may not contain it anymore
        if ((RareDataOrNull as ElementRareData)?.ParserFormOwner is { } parserForm && !parserForm.Contains(this))
        {
            parserForm.AddExternalParserAssociatedElement(this);
        }

        UpdateCheckedRadioRegistration();
    }

    /// <summary>
    /// The form owner of the element may have changed (https://html.spec.whatwg.org/multipage/input.html#radio-button-state-(type=radio):
    /// "The element's form owner changes"): the other radio buttons of the group of a checked radio button are unchecked (the
    /// group is unchanged when the form owner did not change, and the other radio buttons of the group are already unchecked).
    /// </summary>
    internal void OnFormOwnerMayHaveChanged() => UncheckOtherRadiosInGroup();

    // ----------------------------------------------------------------------------------------------------------------
    // Value
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#dom-input-value</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-value"/>
    [IdlMember("value", "https://html.spec.whatwg.org/multipage/input.html#dom-input-value")]
    public string Value
    {
        get => ValueMode switch
        {
            InputValueMode.Value => _value,
            InputValueMode.Default => GetAttributeValue("value") ?? "",
            InputValueMode.DefaultOn => GetAttributeValue("value") ?? "on",
            _ => _selectedFiles.Count > 0 ? "C:\\fakepath\\" + _selectedFiles[0].Name : "",
        };
        set
        {
            value ??= "";
            switch (ValueMode)
            {
                case InputValueMode.Value:
                    var oldValue = _value;
                    _value = value;
                    _dirtyValue = true;
                    _valueEditedByUser = false;
                    _userInput = null;
                    SanitizeValue();
                    InvalidateDateTimeFields();
                    NodeDocument.OnFormControlStateChangedForStyles(this);
                    TextControlEditing.ClearHistory(this);

                    // The caret of the types whose selection is not exposed (e.g. email) also moves to the end of the value
                    if (_value != oldValue && (SelectionApplies(_type) || AllowsTextEntry))
                    {
                        _selectionStart = _selectionEnd = _value.Length;
                        _selectionDirection = "none";
                    }

                    break;

                case InputValueMode.Default or InputValueMode.DefaultOn:
                    SetAttributeValue("value", value);
                    break;

                default:
                    if (value.Length != 0)
                        throw DomException.InvalidState("The value of a file input can only be set to the empty string");

                    SetSelectedFiles([], fileList: null, entries: []);
                    break;
            }
        }
    }

    /// <summary>Sets the value (as a user agent would) and runs the value sanitization algorithm.</summary>
    internal void SetValueInternal(string value)
    {
        _value = value;
        SanitizeValue();
        InvalidateDateTimeFields();
        NodeDocument.OnFormControlStateChangedForStyles(this);
    }

    /// <summary>
    /// Converts the domain of an e-mail address to ASCII (https://url.spec.whatwg.org/#concept-domain-to-ascii), as the browsers
    /// do when they sanitize the value: the HTML Standard lets the user agents convert the IDN domains for the display and
    /// the editing (https://html.spec.whatwg.org/multipage/input.html#email-state-(type=email)). The value is kept when the
    /// domain is ASCII, or when it cannot be converted.
    /// </summary>
    private static string ConvertEmailDomainToAscii(string address)
    {
        var at = address.LastIndexOf('@', StringComparison.Ordinal);
        if (at < 0 || System.Text.Ascii.IsValid(address.AsSpan(at + 1)))
            return address;

        return Urls.HostParser.ParseDomain(address[(at + 1)..], beStrict: false) is { } domain ? string.Concat(address.AsSpan(0, at + 1), domain) : address;
    }

    /// <summary>The value sanitization algorithm of the type (https://html.spec.whatwg.org/multipage/input.html#value-sanitization-algorithm).</summary>
    private void SanitizeValue()
    {
        switch (_type)
        {
            case InputType.Text or InputType.Search or InputType.Tel or InputType.Password:
                _value = StripNewlines(_value);
                break;

            case InputType.Url:
                _value = StripWhitespace(StripNewlines(_value));
                break;

            case InputType.Email:
                if (HasAttributeWithLocalName("multiple"))
                {
                    _value = string.Join(',', _value.Split(',').Select(address => ConvertEmailDomainToAscii(StripWhitespace(address))));
                }
                else
                {
                    _value = ConvertEmailDomainToAscii(StripWhitespace(StripNewlines(_value)));
                }

                break;

            case InputType.Date:
                if (!Microsyntaxes.TryParseDateString(_value, out _, out _, out _))
                {
                    _value = "";
                }

                break;

            case InputType.Month:
                if (!Microsyntaxes.TryParseMonthString(_value, out _, out _))
                {
                    _value = "";
                }

                break;

            case InputType.Week:
                if (!Microsyntaxes.TryParseWeekString(_value, out _, out _))
                {
                    _value = "";
                }

                break;

            case InputType.Time:
                if (!Microsyntaxes.TryParseTimeString(_value, out _, out _, out _))
                {
                    _value = "";
                }

                break;

            case InputType.DateTimeLocal:
                _value = Microsyntaxes.TryParseLocalDateAndTimeString(_value, out var milliseconds) ? Microsyntaxes.FormatLocalDateAndTime(milliseconds) : "";
                break;

            case InputType.Number:
                if (!Microsyntaxes.IsValidFloatingPointNumber(_value) || !Microsyntaxes.TryParseFloat(_value, out _))
                {
                    _value = "";
                }

                break;

            case InputType.Range:
                SanitizeRange();
                break;

            case InputType.Color:
                _value = UpdateColorWellControlColor();
                break;
        }

        // The selection stays within the bounds of the value when the value changes without the setter (e.g. a type change, a reset)
        _selectionStart = Math.Min(_selectionStart, _value.Length);
        _selectionEnd = Math.Min(_selectionEnd, _value.Length);
    }

    private static string StripNewlines(string value) => value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal) ? value.Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal) : value;

    private static string StripWhitespace(string value) => InfraAscii.StripLeadingAndTrailingAsciiWhitespace(value).ToString();

    /// <summary>The largest integer n such that n and n + 1 are both represented exactly by a double.</summary>
    private const double MaxSafeInteger = (1L << 53) - 1;

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#range-state-(type=range)</summary>
    private void SanitizeRange()
    {
        var minimum = GetMinimum() ?? 0;
        var maximum = GetMaximum() ?? 100;
        double value;
        if (Microsyntaxes.IsValidFloatingPointNumber(_value) && Microsyntaxes.TryParseFloat(_value, out var parsed))
        {
            value = parsed;
        }
        else
        {
            value = maximum < minimum ? minimum : minimum + ((maximum / 2) - (minimum / 2));
        }

        // Underflow, overflow and step mismatch are not possible: the value is clamped to the range and to the step
        if (value < minimum)
        {
            value = minimum;
        }
        else if (maximum >= minimum && value > maximum)
        {
            value = maximum;
        }

        // The step does not change the value when it is smaller than the precision of the value (the quotient has no fractional
        // part, or is not finite)
        if (GetAllowedValueStep() is { } step && GetStepBase() is var stepBase && (value - stepBase) / step is var quotient && Math.Abs(quotient) < MaxSafeInteger)
        {
            var steps = Math.Round(quotient, MidpointRounding.AwayFromZero);
            var rounded = stepBase + (steps * step);
            if ((rounded > maximum && maximum >= minimum) || double.IsPositiveInfinity(rounded))
            {
                rounded = stepBase + ((steps - 1) * step);
            }
            else if (rounded < minimum)
            {
                rounded = stepBase + ((steps + 1) * step);
            }

            value = RoundToStepPrecision(rounded, stepBase, step);
        }

        _value = Microsyntaxes.ToBestFloatingPointRepresentation(value);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/input.html#update-a-color-well-control-color: the value (the value content
    /// attribute when the value is not dirty) is parsed as a CSS color (opaque black on failure) and serialized in the color
    /// space of the colorspace attribute.
    /// </summary>
    private string UpdateColorWellControlColor()
    {
        var value = _dirtyValue ? _value : GetAttributeValue("value");
        var color = value is null ? null : CssValueComputer.ParseCssColorValue(value);
        return SerializeColorWellControlColor(color is null ? null : CssColorConversion.FromColor(color));
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#serialize-a-color-well-control-color</summary>
    private string SerializeColorWellControlColor(CssColorComponents? color)
    {
        var black = new CssColorComponents("srgb", [0, 0, 0], 1);
        var hasAlpha = HasAttributeWithLocalName("alpha");
        if (ColorSpace != "display-p3")
        {
            var srgb = CssColorConversion.Convert(color ?? black, "srgb");

            // The components are rounded to 8 bits (towards +∞)
            static double Round(double? value) => Math.Clamp(Math.Floor((Math.Round((value ?? 0) * 255, 6, MidpointRounding.AwayFromZero) + 0.5)), 0, 255);
            var channels = srgb.Channels.Select(Round).ToArray();
            if (!hasAlpha)
            {
                // The HTML-compatible serialization (https://drafts.csswg.org/css-color-4/#serializing-color-values)
                return string.Create(CultureInfo.InvariantCulture, $"#{(int)channels[0]:x2}{(int)channels[1]:x2}{(int)channels[2]:x2}");
            }

            return CssColor.Create("srgb", [.. channels.Select(c => (double?)(c / 255))], Round(srgb.Alpha) / 255).Serialize();
        }

        var p3 = CssColorConversion.Convert(color ?? black, "display-p3");
        return CssColor.Create("display-p3", [.. p3.Channels.Select(c => (double?)(c ?? 0))], hasAlpha ? p3.Alpha ?? 0 : 1).Serialize();
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#dom-input-checked</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-checked"/>
    [IdlMember("checked", "https://html.spec.whatwg.org/multipage/input.html#dom-input-checked")]
    public bool Checked
    {
        get => _checkedness;
        set
        {
            _dirtyCheckedness = true;
            SetCheckedness(value);
        }
    }

    private void SetCheckedness(bool value)
    {
        _checkedness = value;
        NodeDocument.OnFormControlStateChangedForStyles(this);
        if (value)
        {
            UncheckOtherRadiosInGroup();
        }
        else
        {
            UpdateCheckedRadioRegistration();
        }
    }

    /// <summary>Gets or sets a value indicating whether the checkbox is in the indeterminate state.</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-indeterminate"/>
    [IdlMember("indeterminate", "https://html.spec.whatwg.org/multipage/input.html#dom-input-indeterminate")]
    public bool Indeterminate
    {
        get => _indeterminate;
        set
        {
            _indeterminate = value;
            NodeDocument.OnFormControlStateChangedForStyles(this);
        }
    }

    /// <summary>
    /// The radio buttons of the radio button group (https://html.spec.whatwg.org/multipage/input.html#radio-button-group) of the
    /// element, itself included, in tree order; empty when the element is not a radio button or has no name.
    /// </summary>
    internal IReadOnlyList<HtmlInputElement> GetRadioButtonGroup() => RadioButtonGroupIndex.GetGroup(this)?.RadioButtons ?? [];

    // The registration of the element in the checked radio buttons of its tree
    private CheckedRadioButtons.Registration? _checkedRadioRegistration;

    /// <summary>
    /// Registers the element in the checked radio buttons of its tree, or removes its registration: called when its checkedness,
    /// its type, its name, its tree or its form owner changes.
    /// </summary>
    internal void UpdateCheckedRadioRegistration()
    {
        var current = _checkedRadioRegistration;
        if (_type == InputType.Radio && _checkedness && ParentNode is not null && GetAttributeValue("name") is { Length: > 0 } name)
        {
            var root = GetRoot();
            var checkedRadios = root.RareData.CheckedRadioButtons ??= new CheckedRadioButtons(root);
            if (current is not null && checkedRadios.IsCurrent(current, name))
                return;

            current?.Owner.Unregister(current);
            _checkedRadioRegistration = checkedRadios.Register(this, name);
        }
        else if (current is not null)
        {
            current.Owner.Unregister(current);
            _checkedRadioRegistration = null;
        }
    }

    /// <summary>Whether the element is another radio button of the radio button group of a radio button.</summary>
    private bool IsInRadioButtonGroupOf(HtmlInputElement radio, string name, Node root, HtmlFormElement? formOwner) =>
        !ReferenceEquals(radio, this) && _type == InputType.Radio && GetAttributeValue("name") == name && ReferenceEquals(GetRoot(), root) && ReferenceEquals(FormOwner, formOwner);

    /// <summary>
    /// Returns another checked radio button of the radio button group of the element, or null (also when the element is not a
    /// radio button or has no name). Several radio buttons of a group can be checked in a disconnected tree: it is any of them,
    /// or the first one in tree order when <paramref name="firstInTreeOrder"/> is set.
    /// </summary>
    internal HtmlInputElement? GetOtherCheckedRadioInGroup(bool firstInTreeOrder = false)
    {
        if (_type != InputType.Radio || GetAttributeValue("name") is not { Length: > 0 } name)
            return null;

        var root = GetRoot();
        var formOwner = FormOwner;

        // The root of the tree is not registered
        if (root is HtmlInputElement { _checkedness: true } rootInput && rootInput.IsInRadioButtonGroupOf(this, name, root, formOwner))
            return rootInput;

        if (root.RareDataOrNull?.CheckedRadioButtons is not { } checkedRadios)
            return null;

        HtmlInputElement? result = null;
        Find(checkedRadios.GetCandidates(name, formOwner));
        if ((result is null || firstInTreeOrder) && checkedRadios.GetFormAttributeCandidates(name, formOwner, isPreviousTree: false) is { } candidates)
        {
            foreach (var candidate in candidates)
            {
                Find(candidate);
            }
        }

        return result;

        void Find(CheckedRadioButtons.Registration? registration)
        {
            for (; registration is not null && (result is null || firstInTreeOrder); registration = registration.Next)
            {
                if (registration.Radio.IsInRadioButtonGroupOf(this, name, root, formOwner) && (result is null || registration.Radio.IsPreceding(result)))
                {
                    result = registration.Radio;
                }
            }
        }
    }

    /// <summary>Unchecks the other radio buttons of the group of the element, when it is a checked radio button.</summary>
    private void UncheckOtherRadiosInGroup()
    {
        var previousRadios = _checkedRadioRegistration?.Owner;
        UpdateCheckedRadioRegistration();
        if (_type != InputType.Radio || !_checkedness || GetAttributeValue("name") is not { Length: > 0 } name)
            return;

        var root = GetRoot();
        var formOwner = FormOwner;
        if (root is HtmlInputElement { _checkedness: true } rootInput && rootInput.IsInRadioButtonGroupOf(this, name, root, formOwner))
        {
            rootInput._checkedness = false;
        }

        var checkedRadios = root.RareDataOrNull?.CheckedRadioButtons;
        UncheckRadiosOf(checkedRadios);

        // The radio buttons inserted or removed at the same time, whose steps have not run yet, are still registered in their
        // previous tree
        if (!ReferenceEquals(previousRadios, checkedRadios))
        {
            UncheckRadiosOf(previousRadios);
        }

        if (InsertionRoot?.RareDataOrNull?.CheckedRadioButtons is { } insertedRadios && !ReferenceEquals(insertedRadios, checkedRadios) && !ReferenceEquals(insertedRadios, previousRadios))
        {
            UncheckRadiosOf(insertedRadios);
        }

        void UncheckRadiosOf(CheckedRadioButtons? radios)
        {
            if (radios is null)
                return;

            // A radio button without form owner in its previous tree has the form that contains this tree now
            var isPreviousTree = !ReferenceEquals(radios, checkedRadios);
            Uncheck(radios.GetCandidates(name, formOwner));
            if (formOwner is not null && isPreviousTree)
            {
                Uncheck(radios.GetCandidates(name, formOwner: null));
            }

            if (radios.GetFormAttributeCandidates(name, formOwner, isPreviousTree) is { } candidates)
            {
                foreach (var candidate in candidates)
                {
                    Uncheck(candidate);
                }
            }
        }

        void Uncheck(CheckedRadioButtons.Registration? registration)
        {
            while (registration is not null)
            {
                var radio = registration.Radio;
                registration = registration.Next;
                if (radio.IsInRadioButtonGroupOf(this, name, root, formOwner))
                {
                    radio._checkedness = false;
                    radio.UpdateCheckedRadioRegistration();
                }
            }
        }
    }

    /// <summary>The selected files of a file input (https://html.spec.whatwg.org/multipage/input.html#concept-input-type-file-selected).</summary>
    internal IReadOnlyList<File> SelectedFiles => _selectedFiles;

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#dom-input-files</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-files"/>
    [IdlMember("files", "https://html.spec.whatwg.org/multipage/input.html#dom-input-files")]
    public FileList? Files
    {
        get => _type == InputType.File ? _fileList ??= new FileList(_selectedFiles) : null;
        set
        {
            if (_type != InputType.File || value is null)
                return;

            SetSelectedFiles([.. value], value, entries: []);
        }
    }

    /// <summary>Replaces the selected files, on which the value, the validity and the text of the control depend.</summary>
    /// <param name="fileList">The object that <see cref="Files"/> returns, or null to create it when it is read.</param>
    private void SetSelectedFiles(List<File> files, FileList? fileList, IReadOnlyList<FileApi.FileSystemEntry> entries)
    {
        _selectedFiles = files;
        _fileList = fileList;
        _webkitEntries = entries;
        NodeDocument.OnFormControlStateChangedForStyles(this);
    }

    /// <summary>Gets or sets whether the file input selects a directory: the files of the directory, with their <see cref="File.WebkitRelativePath"/>.</summary>
    /// <seealso href="https://wicg.github.io/entries-api/#dom-htmlinputelement-webkitdirectory"/>
    [IdlMember("webkitdirectory", "https://wicg.github.io/entries-api/#dom-htmlinputelement-webkitdirectory")]
    public bool Webkitdirectory
    {
        get => Reflection.GetBoolean(this, "webkitdirectory");
        set => Reflection.SetBoolean(this, "webkitdirectory", value);
    }

    /// <summary>Gets the entries of the files and the directories that were dropped on the file input (empty for the files selected otherwise).</summary>
    /// <seealso href="https://wicg.github.io/entries-api/#dom-htmlinputelement-webkitentries"/>
    [IdlMember("webkitEntries", "https://wicg.github.io/entries-api/#dom-htmlinputelement-webkitentries")]
    public IReadOnlyList<FileApi.FileSystemEntry> WebkitEntries => _webkitEntries;

    /// <summary>
    /// Selects files as the user does (https://html.spec.whatwg.org/multipage/input.html#update-the-file-selection), e.g. by
    /// dropping them on the input: the trusted input and change events are fired.
    /// </summary>
    internal void SelectFilesFromUser(IReadOnlyList<File> files, IReadOnlyList<FileApi.FileSystemEntry> entries)
    {
        if (_type != InputType.File)
            return;

        SetSelectedFiles([.. files], fileList: null, [.. entries]);
        EventDispatcher.Dispatch(new Event("input", new EventInit { Bubbles = true, Composed = true }) { IsTrusted = true }, this);
        EventDispatcher.Dispatch(new Event("change", new EventInit { Bubbles = true }) { IsTrusted = true }, this);
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#dom-input-list</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-list"/>
    [IdlMember("list", "https://html.spec.whatwg.org/multipage/input.html#dom-input-list")]
    public HtmlDataListElement? List
    {
        get
        {
            if (_type is InputType.Hidden or InputType.Password or InputType.Checkbox or InputType.Radio or InputType.File or InputType.Submit or InputType.Image or InputType.Reset or InputType.Button)
                return null;

            if (GetAttributeValue("list") is not { } id)
                return null;

            var root = GetRoot();
            for (var node = root.FirstChild; node is not null; node = node.GetNextInTreeOrder(root))
            {
                if (node is Element element && element.IdValue == id)
                    return element as HtmlDataListElement;
            }

            return null;
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Numbers and dates
    // ----------------------------------------------------------------------------------------------------------------

    private bool ValueAsNumberApplies => _type is InputType.Date or InputType.Month or InputType.Week or InputType.Time or InputType.DateTimeLocal or InputType.Number or InputType.Range;

    private bool ValueAsDateApplies => _type is InputType.Date or InputType.Month or InputType.Week or InputType.Time;

    /// <summary>The algorithm to convert a string to a number of the type (https://html.spec.whatwg.org/multipage/input.html#concept-input-value-string-number).</summary>
    internal double? ConvertStringToNumber(string value)
    {
        switch (_type)
        {
            case InputType.Date:
                return Microsyntaxes.TryParseDateString(value, out var year, out var month, out var day) ? Microsyntaxes.DateToMilliseconds(year, month, day) : null;
            case InputType.Month:
                return Microsyntaxes.TryParseMonthString(value, out year, out month) ? ((year - 1970) * 12) + month - 1 : null;
            case InputType.Week:
                return Microsyntaxes.TryParseWeekString(value, out year, out var week) ? Microsyntaxes.WeekToMilliseconds(year, week) : null;
            case InputType.Time:
                return Microsyntaxes.TryParseTimeString(value, out var hour, out var minute, out var second) ? Microsyntaxes.TimeToMilliseconds(hour, minute, second) : null;
            case InputType.DateTimeLocal:
                return Microsyntaxes.TryParseLocalDateAndTimeString(value, out var milliseconds) ? milliseconds : null;
            case InputType.Number or InputType.Range:
                return Microsyntaxes.TryParseFloat(value, out var number) ? number : null;
            default:
                return null;
        }
    }

    /// <summary>The algorithm to convert a number to a string of the type (https://html.spec.whatwg.org/multipage/input.html#concept-input-value-number-string).</summary>
    private string ConvertNumberToString(double value)
    {
        switch (_type)
        {
            case InputType.Date:
            {
                var (year, month, day) = Microsyntaxes.DateFromDays((long)Math.Floor(value / MillisecondsPerDay));
                return year > 0 ? Microsyntaxes.FormatDate(year, month, day) : "";
            }

            case InputType.Month:
            {
                var months = (long)Math.Floor(value);
                var year = 1970 + (int)Math.Floor(months / 12.0);
                var month = (int)(((months % 12) + 12) % 12) + 1;
                return year > 0 ? Microsyntaxes.FormatMonth(year, month) : "";
            }

            case InputType.Week:
            {
                var (year, week) = Microsyntaxes.WeekFromMilliseconds(value);
                return year > 0 ? Microsyntaxes.FormatWeek(year, week) : "";
            }

            case InputType.Time:
                return Microsyntaxes.FormatTime(((value % MillisecondsPerDay) + MillisecondsPerDay) % MillisecondsPerDay);
            case InputType.DateTimeLocal:
                return Microsyntaxes.FormatLocalDateAndTime(value);
            default:
                return Microsyntaxes.ToBestFloatingPointRepresentation(value);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#dom-input-valueasnumber</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-valueasnumber"/>
    [IdlMember("valueAsNumber", "https://html.spec.whatwg.org/multipage/input.html#dom-input-valueasnumber")]
    public double ValueAsNumber
    {
        get => ValueAsNumberApplies ? ConvertStringToNumber(_value) ?? double.NaN : double.NaN;
        set
        {
            if (double.IsInfinity(value))
                throw new TypeErrorException("The value must be finite");

            if (!ValueAsNumberApplies)
                throw DomException.InvalidState("valueAsNumber does not apply to this input type");

            Value = double.IsNaN(value) ? "" : ConvertNumberToString(value);
        }
    }

    /// <summary>
    /// Gets or sets the value as a date (https://html.spec.whatwg.org/multipage/input.html#dom-input-valueasdate): null when the
    /// value is empty, or when the attribute does not apply to the type of the element.
    /// </summary>
    /// <remarks>The scripts can read and set the dates after the year 9999, which <see cref="DateTime"/> cannot represent: use <see cref="ValueAsNumber"/> to do the same.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is a date after the year 9999.</exception>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-valueasdate"/>
    [IdlMember("valueAsDate", "https://html.spec.whatwg.org/multipage/input.html#dom-input-valueasdate")]
    public DateTime? ValueAsDate
    {
        get => ValueAsTimeValue is { } timeValue ? DateTime.UnixEpoch.AddMilliseconds(timeValue) : null;
        set => ValueAsTimeValue = value is { } date ? (date.ToUniversalTime() - DateTime.UnixEpoch).TotalMilliseconds : null;
    }

    /// <summary>
    /// The time value (https://tc39.es/ecma262/#sec-time-values-and-time-range) of <c>valueAsDate</c>, for the script bindings: a
    /// number of milliseconds since the epoch, or null. Setting NaN (an invalid date) sets the empty string.
    /// </summary>
    internal double? ValueAsTimeValue
    {
        get
        {
            if (!ValueAsDateApplies || ConvertStringToNumber(_value) is not { } number)
                return null;

            if (_type == InputType.Month)
            {
                var months = (long)number;
                number = Microsyntaxes.DateToMilliseconds(1970 + (int)Math.Floor(months / 12.0), (int)(((months % 12) + 12) % 12) + 1, 1);
            }

            return number;
        }
        set
        {
            if (!ValueAsDateApplies)
                throw DomException.InvalidState("valueAsDate does not apply to this input type");

            if (value is not { } milliseconds || double.IsNaN(milliseconds))
            {
                Value = "";
                return;
            }

            if (_type == InputType.Month)
            {
                var (year, month, _) = Microsyntaxes.DateFromDays((long)Math.Floor(milliseconds / MillisecondsPerDay));
                Value = year > 0 ? Microsyntaxes.FormatMonth(year, month) : "";
                return;
            }

            Value = ConvertNumberToString(milliseconds);
        }
    }

    private double? GetMinimum() => GetAttributeValue("min") is { } min && ConvertStringToNumber(min) is { } value ? value : _type == InputType.Range ? 0 : null;

    private double? GetMaximum() => GetAttributeValue("max") is { } max && ConvertStringToNumber(max) is { } value ? value : _type == InputType.Range ? 100 : null;

    private bool HasPeriodicDomain => _type == InputType.Time;

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#have-range-limitations</summary>
    internal bool HasRangeLimitations => ValueAsNumberApplies && (GetMinimum() is not null || GetMaximum() is not null);

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#concept-input-step</summary>
    private double? GetAllowedValueStep()
    {
        var (defaultStep, scale) = _type switch
        {
            InputType.Date => (1.0, MillisecondsPerDay),
            InputType.Month => (1.0, 1.0),
            InputType.Week => (1.0, 604_800_000.0),
            InputType.Time or InputType.DateTimeLocal => (60.0, 1000.0),
            InputType.Number or InputType.Range => (1.0, 1.0),
            _ => (0.0, 0.0),
        };

        if (scale == 0)
            return null;

        var step = GetAttributeValue("step");
        if (step is null)
            return defaultStep * scale;

        if (InfraAscii.EqualsIgnoreAsciiCase(step, "any"))
            return null;

        if (!Microsyntaxes.TryParseFloat(step, out var parsed) || parsed <= 0)
            return defaultStep * scale;

        // Dates, months and weeks: the step is an integer
        if (_type is InputType.Date or InputType.Month or InputType.Week)
        {
            parsed = Math.Max(1, Math.Round(parsed, MidpointRounding.AwayFromZero));
        }

        return parsed * scale;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#concept-input-min-zero</summary>
    private double GetStepBase()
    {
        if (GetAttributeValue("min") is { } min && ConvertStringToNumber(min) is { } minValue)
            return minValue;

        if (GetAttributeValue("value") is { } value && ConvertStringToNumber(value) is { } valueNumber)
            return valueNumber;

        return _type == InputType.Week ? -259_200_000 : 0;
    }

    /// <summary>
    /// Rounds a value computed from the step base and the step to their number of decimal places: as the browsers, which
    /// compute with decimal numbers, the floating-point error of the arithmetic is removed (e.g. 1.2 - 0.3 is 0.9, not 0.8999999999999999).
    /// </summary>
    private static double RoundToStepPrecision(double value, double stepBase, double step)
    {
        if (GetDecimalPlaces(stepBase) is { } stepBasePlaces && GetDecimalPlaces(step) is { } stepPlaces)
        {
            var digits = Math.Max(stepBasePlaces, stepPlaces);
            if (digits <= 15)
                return Math.Round(value, digits, MidpointRounding.AwayFromZero);
        }

        return value;

        // The number of decimal places of the value rounded to 15 significant digits, or null when it is not representable
        static int? GetDecimalPlaces(double value)
        {
            if (value == 0)
                return 0;

            var magnitude = Math.Abs(value);
            if (magnitude is < 1e-15 or >= 1e27)
                return null;

            // Dividing by 1 with trailing zeros removes the trailing zeros of the decimal
            return (ToDecimalWith15SignificantDigits(value) / 1.000000000000000000000000000000000m).Scale;
        }
    }

    /// <summary>
    /// Converts a double to a decimal rounded to 15 significant digits, so that the decimal fractions such as 0.1 are exact.
    /// The explicit conversion only rounds this way up to .NET 10: .NET 11 converts the double exactly.
    /// </summary>
    private static decimal ToDecimalWith15SignificantDigits(double value)
    {
        Span<char> buffer = stackalloc char[32];
        _ = value.TryFormat(buffer, out var length, "E14", CultureInfo.InvariantCulture);
        return decimal.Parse(buffer[..length], NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>Whether <paramref name="value"/> subtracted from <paramref name="stepBase"/> is an integral multiple of <paramref name="step"/>.</summary>
    private static bool IsIntegralMultiple(double value, double stepBase, double step)
    {
        // As the browsers, compute the remainder with decimal numbers (the conversion rounds the doubles to 15 significant digits,
        // so that the decimal fractions such as 0.1 are exact), and accept the errors that IEEE 754 single precision cannot represent
        if (TryConvertToDecimal(value, out var decimalValue) && TryConvertToDecimal(stepBase, out var decimalStepBase) && TryConvertToDecimal(step, out var decimalStep) && decimalStep != 0)
        {
            try
            {
                var remainder = Math.Abs((decimalValue - decimalStepBase) % decimalStep);
                var acceptableError = decimalStep / (1 << 24);
                return remainder <= acceptableError || remainder >= decimalStep - acceptableError;
            }
            catch (OverflowException)
            {
            }
        }

        var ratio = (value - stepBase) / step;
        return Math.Abs(ratio - Math.Round(ratio, MidpointRounding.ToEven)) < 1e-9 * Math.Max(1, Math.Abs(ratio));

        static bool TryConvertToDecimal(double value, out decimal result)
        {
            if (Math.Abs(value) < (double)decimal.MaxValue)
            {
                result = ToDecimalWith15SignificantDigits(value);
                return true;
            }

            result = 0;
            return false;
        }
    }

    /// <summary>
    /// Increases the value by the given number of steps (one by default) of the <c>step</c> attribute.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-stepup"/>
    [IdlMember("stepUp", "https://html.spec.whatwg.org/multipage/input.html#dom-input-stepup")]
    public void StepUp(int n = 1) => StepValue(n, up: true);

    /// <summary>
    /// Decreases the value by the given number of steps (one by default) of the <c>step</c> attribute.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-stepdown"/>
    [IdlMember("stepDown", "https://html.spec.whatwg.org/multipage/input.html#dom-input-stepdown")]
    public void StepDown(int n = 1) => StepValue(n, up: false);

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#dom-input-stepup</summary>
    private void StepValue(int n, bool up)
    {
        if (!ValueAsNumberApplies)
            throw DomException.InvalidState("stepUp and stepDown do not apply to this input type");

        if (GetAllowedValueStep() is null)
            throw DomException.InvalidState("The element has no allowed value step");

        if (TryGetSteppedValue(n, up, out var value))
        {
            Value = value;
        }
    }

    /// <summary>The value after <paramref name="n"/> steps up or down (https://html.spec.whatwg.org/multipage/input.html#dom-input-stepup), when the value can be stepped.</summary>
    private bool TryGetSteppedValue(int n, bool up, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? steppedValue)
    {
        steppedValue = null;
        if (!ValueAsNumberApplies || GetAllowedValueStep() is not { } step)
            return false;

        var minimum = GetMinimum();
        var maximum = GetMaximum();
        if (minimum > maximum)
            return false;

        var stepBase = GetStepBase();
        if (minimum is { } min && maximum is { } max)
        {
            var firstValid = stepBase + (Math.Ceiling((min - stepBase) / step) * step);
            if (firstValid > max)
                return false;
        }

        // The steps of the standard ignore a negative count, but the browsers step in the direction of its sign: StepUp(-1) is StepDown(1)
        var count = up ? n : -(double)n;
        var increases = count > 0 || (count == 0 && up);

        var currentValue = ConvertStringToNumber(_value);
        var value = currentValue ?? 0;
        var valueBeforeStepping = value;
        if (!IsIntegralMultiple(value, stepBase, step))
        {
            value = increases
                ? stepBase + (Math.Ceiling((value - stepBase) / step) * step)
                : stepBase + (Math.Floor((value - stepBase) / step) * step);
        }
        else
        {
            value += step * count;
        }

        if (minimum is { } minimumValue && value < minimumValue)
        {
            value = stepBase + (Math.Ceiling((minimumValue - stepBase) / step) * step);
        }

        if (maximum is { } maximumValue && value > maximumValue)
        {
            value = stepBase + (Math.Floor((maximumValue - stepBase) / step) * step);
        }

        // As in browsers, a control without a value is stepped to the minimum even when it is greater than zero
        if (currentValue is not null && ((!increases && value > valueBeforeStepping) || (increases && value < valueBeforeStepping)))
            return false;

        steppedValue = ConvertNumberToString(RoundToStepPrecision(value, stepBase, step));
        return true;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#dom-input-showpicker</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/input.html#dom-input-showpicker"/>
    [IdlMember("showPicker", "https://html.spec.whatwg.org/multipage/input.html#dom-input-showpicker")]
    public void ShowPicker()
    {
        if (!IsMutable)
            throw DomException.InvalidState("The element is not mutable");

        // The pickers of the file and color inputs are not guarded by an origin check (their activation behavior shows them)
        if (_type is not (InputType.File or InputType.Color) && !OriginRecord.IsSameOrigin(NodeDocument.Origin, NodeDocument.TopLevelOrigin))
            throw new DomException("showPicker() cannot be called in a cross-origin iframe", "SecurityError");

        if (NodeDocument.RelevantWindow is not { HasTransientActivation: true })
            throw new DomException("showPicker() requires a user activation", "NotAllowedError");

        ShowPickerIfApplicable();
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/input.html#show-the-picker,-if-applicable: the user activation is consumed, then
    /// the picker of an element that supports one is shown. There is no picker user interface (the user does not choose a
    /// value): the picker of the File Upload state (the file chooser) is shown by <see cref="BrowsingContextOptions.ShowFilePicker"/>
    /// (else it closes at once), and the other pickers are open (they match <c>:open</c>) until they are closed (see
    /// <see cref="IsPickerOpen"/>).
    /// </summary>
    private void ShowPickerIfApplicable()
    {
        if (NodeDocument.RelevantWindow is not { HasTransientActivation: true } window || !IsMutable)
            return;

        window.ConsumeUserActivation();
        if (_type == InputType.File)
        {
            window.Options.ShowFilePicker?.Invoke(CallbackContext.For(window), this);
            return;
        }

        if (!SupportsPicker)
            return;

        OpenPicker();
    }

    /// <summary>
    /// Whether the element supports a picker (https://html.spec.whatwg.org/multipage/input.html#input-support-picker), which is
    /// implementation-defined except for the File Upload state. As in the browsers, the Color, Date, Month, Week, Time and Local
    /// Date and Time states support a picker, and so does an element with a suggestions source element (its datalist).
    /// </summary>
    private bool SupportsPicker => _type is InputType.File or InputType.Color or InputType.Date or InputType.Month or InputType.Week or InputType.Time or InputType.DateTimeLocal
        || List is not null;

    /// <summary>
    /// Whether the picker of the element is open (https://html.spec.whatwg.org/multipage/semantics-other.html#selector-open):
    /// it is opened by <see cref="ShowPickerIfApplicable"/>, and, as in the browsers, closed when the user presses a pointing
    /// device outside of the element or presses Escape, and when the element is removed, changes its type or is no longer
    /// mutable. Only one picker of a document is open at a time.
    /// </summary>
    internal bool IsPickerOpen { get; private set; }

    private void OpenPicker()
    {
        var document = NodeDocument;
        if (IsPickerOpen || !IsConnected || !document.IsFullyActive)
            return;

        document.CloseInputPickers(except: this);
        IsPickerOpen = true;
        document.OpenInputPickers.Add(this);
        document.OnFormControlStateChangedForStyles(this);
    }

    /// <summary>Closes the picker of the element, if it is open.</summary>
    internal void ClosePicker()
    {
        if (!IsPickerOpen)
            return;

        var document = NodeDocument;
        IsPickerOpen = false;
        document.OpenInputPickers.Remove(this);
        document.OnFormControlStateChangedForStyles(this);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Constraint validation
    // ----------------------------------------------------------------------------------------------------------------

    private bool ReadonlyApplies => _type is InputType.Text or InputType.Search or InputType.Url or InputType.Tel or InputType.Email or InputType.Password
        or InputType.Date or InputType.Month or InputType.Week or InputType.Time or InputType.DateTimeLocal or InputType.Number;

    private bool RequiredApplies => ReadonlyApplies || _type is InputType.Checkbox or InputType.Radio or InputType.File;

    private bool PatternApplies => _type is InputType.Text or InputType.Search or InputType.Url or InputType.Tel or InputType.Email or InputType.Password;

    /// <summary>Whether the dirname attribute applies to the type of the input (https://html.spec.whatwg.org/multipage/input.html#input-type-attr-summary).</summary>
    internal bool DirNameApplies => _type is InputType.Hidden or InputType.Text or InputType.Search or InputType.Url or InputType.Tel or InputType.Email or InputType.Password
        or InputType.Submit;

    /// <summary>https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#concept-fe-mutable</summary>
    internal bool IsMutable => !Css.Selectors.HtmlElementStates.IsActuallyDisabled(this) && !(ReadonlyApplies && HasAttributeWithLocalName("readonly"));

    // The readonly attribute bars the element from constraint validation even when it does not apply
    private protected override bool IsBarredFromConstraintValidation =>
        _type is InputType.Hidden or InputType.Reset or InputType.Button || HasAttributeWithLocalName("readonly");

    private protected override ValidityFlags ComputeValidity()
    {
        var flags = ValidityFlags.None;

        // valueMissing
        // Checkboxes, radio buttons and file inputs are missing even when they are not mutable
        if (RequiredApplies && HasAttributeWithLocalName("required") && (IsMutable || _type is InputType.Checkbox or InputType.Radio or InputType.File))
        {
            var missing = _type switch
            {
                InputType.Checkbox => !_checkedness,
                // As the browsers, a radio button without a name is not in a radio button group, so it is never missing
                InputType.Radio => !_checkedness && !string.IsNullOrEmpty(GetAttributeValue("name")) && GetOtherCheckedRadioInGroup() is null,
                InputType.File => _selectedFiles.Count == 0,
                _ => _value.Length == 0,
            };

            if (missing)
            {
                flags |= ValidityFlags.ValueMissing;
            }
        }
        else if (_type == InputType.Radio && !_checkedness && GetOtherCheckedRadioInGroup() is null && RadioButtonGroupIndex.GetGroup(this) is { IsRequired: true })
        {
            // Any required radio button makes the whole group required
            flags |= ValidityFlags.ValueMissing;
        }

        // badInput: the user interface shows an input that cannot be converted to a valid floating-point number
        if (_type == InputType.Number && _userInput is { Length: > 0 } && _value.Length == 0)
        {
            flags |= ValidityFlags.BadInput;
        }

        if (_value.Length == 0)
            return flags;

        // tooLong and tooShort (https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#suffering-from-being-too-long)
        if (_dirtyValue && _valueEditedByUser && MaxLengthApplies)
        {
            if (GetAttributeValue("maxlength") is { } maxLength && Microsyntaxes.TryParseNonNegativeInteger(maxLength, out var maximum) && _value.Length > maximum)
            {
                flags |= ValidityFlags.TooLong;
            }

            if (GetAttributeValue("minlength") is { } minLength && Microsyntaxes.TryParseNonNegativeInteger(minLength, out var minimum) && _value.Length < minimum)
            {
                flags |= ValidityFlags.TooShort;
            }
        }

        // typeMismatch
        if (_type == InputType.Email)
        {
            var valid = HasAttributeWithLocalName("multiple") ? _value.Split(',').All(IsValidEmail) : IsValidEmail(_value);
            if (!valid)
            {
                flags |= ValidityFlags.TypeMismatch;
            }
        }
        else if (_type == InputType.Url && !IsValidAbsoluteUrl(_value))
        {
            flags |= ValidityFlags.TypeMismatch;
        }

        // patternMismatch: an empty value never mismatches, so the pattern is not compiled
        if (PatternApplies && _value.Length > 0 && GetAttributeValue("pattern") is { } pattern && GetCompiledPattern(pattern) is { } regex
            && IsPatternMismatch(regex, _value, isList: _type == InputType.Email && HasAttributeWithLocalName("multiple")))
        {
            flags |= ValidityFlags.PatternMismatch;
        }

        // rangeUnderflow, rangeOverflow, stepMismatch
        if (ValueAsNumberApplies && ConvertStringToNumber(_value) is { } number)
        {
            var minimum = GetMinimum();
            var maximum = GetMaximum();
            var reversed = HasPeriodicDomain && minimum is not null && maximum is not null && maximum < minimum;
            if (reversed)
            {
                if (number > maximum && number < minimum)
                {
                    flags |= ValidityFlags.RangeUnderflow | ValidityFlags.RangeOverflow;
                }
            }
            else
            {
                if (number < minimum)
                {
                    flags |= ValidityFlags.RangeUnderflow;
                }

                if (number > maximum)
                {
                    flags |= ValidityFlags.RangeOverflow;
                }
            }

            if (GetAllowedValueStep() is { } step && !IsIntegralMultiple(number, GetStepBase(), step))
            {
                flags |= ValidityFlags.StepMismatch;
            }
        }

        return flags;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#valid-e-mail-address</summary>
    private static bool IsValidEmail(string value) => EmailRegex().IsMatch(value);

    private static bool IsValidAbsoluteUrl(string value) => Urls.UrlParser.Parse(value, baseUrl: null) is not null;

    /// <summary>
    /// Returns the compiled pattern regular expression of the pattern attribute, compiled again only when the attribute
    /// changes: the validity is computed often (e.g. by the :valid and :invalid pseudo-classes when the styles are computed).
    /// </summary>
    private Regex? GetCompiledPattern(string pattern)
    {
        if (!ReferenceEquals(pattern, _compiledPatternSource))
        {
            _compiledPattern = CompilePattern(pattern);
            _compiledPatternSource = pattern;
            _patternMatchedValue = null;
        }

        return _compiledPattern;
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#compiled-pattern-regular-expression</summary>
    private static Regex? CompilePattern(string pattern)
    {
        // The pattern must be valid on its own (e.g. "a)(b" is invalid even though "^(?:a)(b)$" is valid)
        if (EcmaScriptRegex.Translate(pattern) is null)
            return null;

        // The pattern is compiled with the v flag and matches the entire value. Only the result of the match is used, so the
        // patterns that need no backtracking are matched in linear time.
        return EcmaScriptRegex.Create("^(?:" + pattern + ")$", ignoreCase: false, TimeSpan.FromSeconds(1), preferNonBacktracking: true);
    }

    /// <summary>
    /// Returns whether the value does not match the compiled pattern. The result is kept until the value or the pattern changes,
    /// as the validity is computed often (e.g. by the :valid and :invalid pseudo-classes when the styles are computed).
    /// </summary>
    private bool IsPatternMismatch(Regex regex, string value, bool isList)
    {
        if (_patternMatchedValueIsList != isList || !string.Equals(_patternMatchedValue, value, StringComparison.Ordinal))
        {
            _patternMismatch = isList ? !value.Split(',').All(item => IsPatternMatch(regex, item)) : !IsPatternMatch(regex, value);
            _patternMatchedValue = value;
            _patternMatchedValueIsList = isList;
        }

        return _patternMismatch;
    }

    private bool IsPatternMatch(Regex regex, string value)
    {
        // The matches that backtrack share the time budget of the document: when it is spent, the value does not match, as when
        // the timeout of a match expires
        var document = regex.Options.HasFlag(RegexOptions.NonBacktracking) ? null : NodeDocument;
        if (document is not null && document.PatternMatchTimeBudget <= TimeSpan.Zero)
            return false;

        var start = Stopwatch.GetTimestamp();
        try
        {
            return regex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            // As the browsers when the backtracking limit is exceeded (catastrophic backtracking), the value does not match
            return false;
        }
        finally
        {
            document?.PatternMatchTimeBudget -= Stopwatch.GetElapsedTime(start);
        }
    }

    [GeneratedRegex(@"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmailRegex();

    // ----------------------------------------------------------------------------------------------------------------
    // Activation behavior
    // ----------------------------------------------------------------------------------------------------------------

    // As in browsers, a hidden input has no activation behavior (e.g. a click on it activates its label ancestor)
    internal override bool HasActivationBehavior => _type != InputType.Hidden;

    // As in the browsers, the controls that do nothing do not handle the click, nor the ones that only show a popover
    internal override bool HandlesActivation => _type switch
    {
        InputType.Submit or InputType.Image or InputType.Reset => FormOwner is not null || Css.Selectors.HtmlElementStates.IsActuallyDisabled(this),
        InputType.Checkbox or InputType.Radio or InputType.Color or InputType.File or InputType.Date or InputType.Month or InputType.Week or InputType.Time or InputType.DateTimeLocal => true,
        _ => Css.Selectors.HtmlElementStates.IsActuallyDisabled(this),
    };

    internal override bool HasLegacyPreActivationBehavior => _type is InputType.Checkbox or InputType.Radio;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/input.html#the-input-element:legacy-pre-activation-behavior: an activation (a
    /// click, even from <c>click()</c>) is an interaction that changes the checkedness, so it sets the dirty checkedness flag, as
    /// in the browsers: a <c>checked</c> attribute added later does not check the element again (Acid3 test 43).
    /// </summary>
    internal override void LegacyPreActivationBehavior()
    {
        _preActivationType = _type;
        _dirtyCheckedness = true;
        if (_type == InputType.Checkbox)
        {
            _preActivationCheckedness = _checkedness;
            _preActivationIndeterminate = _indeterminate;
            _indeterminate = false;
            SetCheckedness(!_checkedness);
        }
        else if (_type == InputType.Radio)
        {
            _preActivationCheckedness = _checkedness;
            _preActivationCheckedRadio = _checkedness ? this : GetOtherCheckedRadioInGroup(firstInTreeOrder: true);
            SetCheckedness(true);
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/input.html#the-input-element:legacy-canceled-activation-behavior: the changes of
    /// the legacy-pre-activation behavior are reverted according to the type the element had then, as in the browsers, even
    /// when a listener changed the type (WPT dom/events/Event-dispatch-click.tentative.html).
    /// </summary>
    internal override void LegacyCanceledActivationBehavior()
    {
        var preActivationType = _preActivationType;
        _preActivationType = null;
        if (preActivationType == InputType.Checkbox)
        {
            _checkedness = _preActivationCheckedness;
            UpdateCheckedRadioRegistration();
            _indeterminate = _preActivationIndeterminate;
            NodeDocument.OnFormControlStateChangedForStyles(this);
        }
        else if (preActivationType == InputType.Radio)
        {
            // The previously checked element must still be in the radio button group of this element, or in its own group
            // when this element is no longer a radio button
            var previous = _preActivationCheckedRadio;
            _preActivationCheckedRadio = null;
            if (previous is not null && (ReferenceEquals(previous, this) || (_type == InputType.Radio ? GetAttributeValue("name") is { Length: > 0 } name && previous.IsInRadioButtonGroupOf(this, name, GetRoot(), FormOwner) : previous._type == InputType.Radio)))
            {
                previous.SetCheckedness(true);
                if (!ReferenceEquals(previous, this))
                {
                    _checkedness = false;
                }
            }
            else
            {
                _checkedness = false;
            }

            UpdateCheckedRadioRegistration();
            NodeDocument.OnFormControlStateChangedForStyles(this);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/input.html#the-input-element:activation-behaviour</summary>
    internal override void ActivationBehavior(Event @event)
    {
        if (!IsMutable && _type is not (InputType.Checkbox or InputType.Radio))
            return;

        switch (_type)
        {
            case InputType.Checkbox or InputType.Radio:
                // https://html.spec.whatwg.org/multipage/input.html#checkbox-state-(type=checkbox):input-activation-behavior
                if (!IsConnected)
                    return;

                // As in browsers, a click on a radio button that was already checked does not fire input and change events
                if (_type == InputType.Radio && _preActivationType == InputType.Radio && _preActivationCheckedness)
                    return;

                // As in browsers, a change of the checkedness by the user is committed: the user validity becomes true
                if (@event.IsTrusted)
                {
                    UserValidity = true;
                }

                FireEvent(new Event("input", new EventInit { Bubbles = true, Composed = true }));
                FireEvent(new Event("change", new EventInit { Bubbles = true }));
                break;

            case InputType.Submit or InputType.Image:
                if (FormOwner is { } form && NodeDocument.IsFullyActive)
                {
                    if (_type is InputType.Image)
                    {
                        SelectedCoordinate = @event is MouseEvent { IsPositionless: false } mouseEvent && MouseEventGeometry.GetOffsetPosition(mouseEvent, this) is { } offset
                            ? ((int)Math.Round(offset.X, MidpointRounding.AwayFromZero), (int)Math.Round(offset.Y, MidpointRounding.AwayFromZero))
                            : (0, 0);
                    }

                    form.SubmitForm(this, submittedFromSubmitMethod: false);
                }

                break;

            case InputType.Reset:
                if (FormOwner is { } resetForm && NodeDocument.IsFullyActive)
                {
                    resetForm.ResetForm();
                }

                break;

            // https://html.spec.whatwg.org/multipage/input.html#color-state-(type=color):input-activation-behavior and
            // https://html.spec.whatwg.org/multipage/input.html#file-upload-state-(type=file):input-activation-behavior. The
            // HTML Standard gives the date and time states no input activation behavior, but whether they support a picker is
            // implementation-defined (https://html.spec.whatwg.org/multipage/input.html#input-support-picker), and "a common
            // choice is to show the picker, if applicable" (https://html.spec.whatwg.org/multipage/input.html#input-activation-behavior):
            // as in all the browsers, their activation shows their picker, which consumes the user activation.
            case InputType.Color or InputType.File or InputType.Date or InputType.Month or InputType.Week or InputType.Time or InputType.DateTimeLocal:
                ShowPickerIfApplicable();
                break;
        }

        if (FormOwner is not null && _type != InputType.Button)
            return;

        RunPopoverTargetAttributeActivationBehavior(this, @event.Target);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Selection (https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#textFieldSelection)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Whether the type of the input allows text entry (the priority candidates of the scroll anchoring, https://drafts.csswg.org/css-scroll-anchoring/#anchor-priority-candidates).</summary>
    internal bool AllowsTextEntry => SelectionApplies(_type) || _type is InputType.Email or InputType.Number;

    /// <summary>Whether the maxlength and minlength attributes apply to the type of the input (https://html.spec.whatwg.org/multipage/input.html#input-type-attr-summary).</summary>
    private bool MaxLengthApplies => SelectionApplies(_type) || _type == InputType.Email;

    private static bool SelectionApplies(InputType type) => type is InputType.Text or InputType.Search or InputType.Url or InputType.Tel or InputType.Password;

    private bool SelectApplies => SelectionApplies(_type) || _type is InputType.Email or InputType.Date or InputType.Month or InputType.Week or InputType.Time or InputType.DateTimeLocal or InputType.Number or InputType.Color or InputType.File;

    bool IEditableTextControl.IsTextEditor => AllowsTextEntry;

    bool IEditableTextControl.IsEditMutable => IsMutable;

    bool IEditableTextControl.IsMultiline => false;

    bool IEditableTextControl.IsPassword => _type == InputType.Password;

    string IEditableTextControl.EditValue => VisibleText;

    int IEditableTextControl.EditSelectionStart => Math.Min(_selectionStart, VisibleText.Length);

    int IEditableTextControl.EditSelectionEnd => Math.Min(_selectionEnd, VisibleText.Length);

    string IEditableTextControl.EditSelectionDirection => _selectionDirection;

    int? IEditableTextControl.EditMaxLength => _type != InputType.Number && GetAttributeValue("maxlength") is { } maxLength && Microsyntaxes.TryParseNonNegativeInteger(maxLength, out var value) ? (int)Math.Min(value, int.MaxValue) : null;

    string IEditableTextControl.ApplyUserEdit(string value, int selectionStart, int selectionEnd, string direction)
    {
        // The sanitization clamps the selection to the new value: the selection before the edit is compared
        var (oldStart, oldEnd) = (_selectionStart, _selectionEnd);
        _value = _type == InputType.Number ? ConvertUserInputToNumber(value) : value;
        _dirtyValue = true;
        _valueEditedByUser = true;
        SanitizeValue();
        _userInput = _type is InputType.Number or InputType.Email && value != _value ? value : null;
        NodeDocument.OnFormControlStateChangedForStyles(this);
        var length = VisibleText.Length;
        (selectionStart, selectionEnd) = (Math.Min(selectionStart, length), Math.Min(selectionEnd, length));
        TextControlSelection.SetUserSelection(Selection, selectionStart, selectionEnd, direction, changed: oldStart != selectionStart || oldEnd != selectionEnd);
        return VisibleText;
    }

    /// <summary>The text shown in the control: the input of the user when it differs from the value.</summary>
    private string VisibleText => _userInput ?? _value;

    /// <summary>The text shown in a text control: the value, or the input of the user that the value sanitization changed (number and email controls).</summary>
    internal string VisibleValue => _userInput ?? Value;

    /// <summary>
    /// The value of a number control for the input of the user: as in the browsers, a leading "+" and a trailing "." are accepted
    /// (e.g. "1." while typing "1.5" is 1); the empty string when the input cannot be converted to a valid floating-point number
    /// (the control is then suffering from bad input).
    /// </summary>
    private static string ConvertUserInputToNumber(string value)
    {
        var number = value.AsSpan();
        number = number.StartsWith('+') ? number[1..] : number;
        number = number.EndsWith('.') ? number[..^1] : number;
        if (number.Length == 0 || !Microsyntaxes.IsValidFloatingPointNumber(number) || !Microsyntaxes.TryParseFloat(number, out var result))
            return "";

        return number.Length == value.Length ? value : Microsyntaxes.ToBestFloatingPointRepresentation(result);
    }

    void IEditableTextControl.SetUserSelection(int selectionStart, int selectionEnd, string direction) => TextControlSelection.SetUserSelection(Selection, selectionStart, selectionEnd, direction);

    private TextSelection Selection => new(this);

    /// <summary>
    /// Selects all the text of the control (https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-select)
    /// and, as in the browsers, focuses it.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-select"/>
    [IdlMember("select", "https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-select")]
    public void Select()
    {
        if (!SelectApplies)
            return;

        if (SelectionApplies(_type))
        {
            Selection.SetRange(0, _value.Length, "none");
        }
        else if (AllowsTextEntry)
        {
            // The text of the control is selected, but the selection is not exposed to the scripts (e.g. email)
            TextControlSelection.SetUserSelection(Selection, 0, VisibleText.Length, "none");
        }
        else
        {
            return;
        }

        FocusModel.FocusSelectedTextControl(this);
    }

    /// <summary>
    /// Gets or sets the index of the start of the text selection, or null when the selection does not apply to the
    /// input type.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-selectionstart"/>
    [IdlMember("selectionStart", "https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-selectionstart")]
    public uint? SelectionStart
    {
        get => SelectionApplies(_type) ? (uint)_selectionStart : null;
        set
        {
            if (!SelectionApplies(_type))
                throw DomException.InvalidState("The selection does not apply to this input type");

            Selection.SetStart(value ?? 0);
        }
    }

    /// <summary>
    /// Gets or sets the index of the end of the text selection, or null when the selection does not apply to the input
    /// type.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-selectionend"/>
    [IdlMember("selectionEnd", "https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-selectionend")]
    public uint? SelectionEnd
    {
        get => SelectionApplies(_type) ? (uint)_selectionEnd : null;
        set
        {
            if (!SelectionApplies(_type))
                throw DomException.InvalidState("The selection does not apply to this input type");

            Selection.SetEnd(value ?? 0);
        }
    }

    /// <summary>
    /// Gets or sets the direction of the text selection (<c>forward</c>, <c>backward</c> or <c>none</c>), or null when
    /// the selection does not apply to the input type.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-selectiondirection"/>
    [IdlMember("selectionDirection", "https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-selectiondirection")]
    public string? SelectionDirection
    {
        get => SelectionApplies(_type) ? _selectionDirection : null;
        set
        {
            if (!SelectionApplies(_type))
                throw DomException.InvalidState("The selection does not apply to this input type");

            Selection.SetRange(_selectionStart, _selectionEnd, value);
        }
    }

    /// <summary>Replaces the selected text with the given text.</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-setrangetext"/>
    [IdlMember("setRangeText", "https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-setrangetext")]
    public void SetRangeText(string replacement)
    {
        if (!SelectionApplies(_type))
            throw DomException.InvalidState("The selection does not apply to this input type");

        Selection.SetRangeText(replacement, null, null, "preserve");
    }

    /// <summary>
    /// Replaces the text between the start and end indexes with the given text and updates the selection according to
    /// the selection mode.
    /// </summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-setrangetext"/>
    [IdlMember("setRangeText", "https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-setrangetext")]
    public void SetRangeText(string replacement, uint start, uint end, string selectionMode = "preserve")
    {
        if (!SelectionApplies(_type))
            throw DomException.InvalidState("The selection does not apply to this input type");

        Selection.SetRangeText(replacement, start, end, selectionMode);
    }

    /// <summary>Selects the text between the start and end indexes, with the given direction.</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-setselectionrange"/>
    [IdlMember("setSelectionRange", "https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-setselectionrange")]
    public void SetSelectionRange(uint start, uint end, string? direction = null)
    {
        if (!SelectionApplies(_type))
            throw DomException.InvalidState("The selection does not apply to this input type");

        Selection.SetRange(start, end, direction);
        Css.Layout.TextControlLayout.RevealFocusedCaret(this, direction == "backward" ? Math.Min(start, end) : end);
    }

    /// <summary>The selection state of the text control, shared with the textarea element.</summary>
    private readonly struct TextSelection(HtmlInputElement input) : ITextControl
    {
        public string Text
        {
            get => input._value;
            set
            {
                input._value = value;
                input._dirtyValue = true;
                input._valueEditedByUser = false;
                input._userInput = null;
                input.SanitizeValue();
                input.NodeDocument.OnFormControlStateChangedForStyles(input);
                TextControlEditing.ClearHistory(input);
            }
        }

        public HtmlElement Element => input;

        public int Start { get => input._selectionStart; set => input._selectionStart = value; }

        public int End { get => input._selectionEnd; set => input._selectionEnd = value; }

        public string Direction { get => input._selectionDirection; set => input._selectionDirection = value; }

        public void SetRange(long start, long end, string? direction) => TextControlSelection.SetSelectionRange(this, start, end, direction);

        public void SetStart(long start) => TextControlSelection.SetSelectionRange(this, start, Math.Max(start, End), Direction);

        public void SetEnd(long end) => TextControlSelection.SetSelectionRange(this, Start, end, Direction);

        public void SetRangeText(string replacement, long? start, long? end, string mode) => TextControlSelection.SetRangeText(this, replacement, start, end, mode);
    }
}

/// <summary>A text control whose selection can be changed (input and textarea elements).</summary>
internal interface ITextControl
{
    string Text { get; set; }

    HtmlElement Element { get; }

    int Start { get; set; }

    int End { get; set; }

    string Direction { get; set; }
}

/// <summary>The selection APIs of text controls (https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#textFieldSelection).</summary>
internal static class TextControlSelection
{
    /// <summary>https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#set-the-selection-range</summary>
    public static void SetSelectionRange<T>(T control, long start, long end, string? direction)
        where T : ITextControl
    {
        var length = control.Text.Length;
        var newEnd = (int)Math.Clamp(end, 0, length);
        var newStart = (int)Math.Clamp(start, 0, newEnd);
        var newDirection = direction is "forward" or "backward" ? direction : "none";
        var changed = newStart != control.Start || newEnd != control.End || newDirection != control.Direction;
        control.Start = newStart;
        control.End = newEnd;
        control.Direction = newDirection;
        if (changed)
        {
            // The selection is highlighted in the inner editor of the control, where its caret is painted
            control.Element.NodeDocument.OnCaretChanged();
            QueueSelectEvent(control.Element);

            // https://w3c.github.io/selection-api/#selectionchange-event
            Selection.ScheduleSelectionChangeEvent(control.Element);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-textarea/input-setrangetext</summary>
    public static void SetRangeText<T>(T control, string replacement, long? start, long? end, string mode)
        where T : ITextControl
    {
        ArgumentNullException.ThrowIfNull(replacement);
        var selectionStart = start ?? control.Start;
        var selectionEnd = end ?? control.End;
        if (selectionStart > selectionEnd)
            throw DomException.IndexSize("The start is greater than the end");

        var length = control.Text.Length;
        selectionStart = Math.Min(selectionStart, length);
        selectionEnd = Math.Min(selectionEnd, length);
        var oldStart = control.Start;
        var oldEnd = control.End;

        control.Text = control.Text[..(int)selectionStart] + replacement + control.Text[(int)selectionEnd..];

        var newLength = replacement.Length;
        var newEnd = selectionStart + newLength;
        long resultStart;
        long resultEnd;
        switch (mode)
        {
            case "select":
                resultStart = selectionStart;
                resultEnd = newEnd;
                break;
            case "start":
                resultStart = resultEnd = selectionStart;
                break;
            case "end":
                resultStart = resultEnd = newEnd;
                break;
            default:
            {
                // preserve
                var oldLength = selectionEnd - selectionStart;
                var delta = newLength - oldLength;
                resultStart = oldStart;
                resultEnd = oldEnd;
                if (oldStart > selectionEnd)
                {
                    resultStart += delta;
                }
                else if (oldStart > selectionStart)
                {
                    resultStart = selectionStart;
                }

                if (oldEnd > selectionEnd)
                {
                    resultEnd += delta;
                }
                else if (oldEnd > selectionStart)
                {
                    resultEnd = newEnd;
                }

                break;
            }
        }

        SetSelectionRange(control, resultStart, resultEnd, null);
    }

    /// <summary>
    /// Sets the selection of a control after an edit of the user: as in the browsers, the caret that an edit moves fires
    /// selectionchange but no select event (https://w3c.github.io/selection-api/#selectionchange-event).
    /// </summary>
    public static void SetUserSelection<T>(T control, int start, int end, string direction, bool changed = false)
        where T : ITextControl
    {
        changed |= start != control.Start || end != control.End || direction != control.Direction;
        control.Start = start;
        control.End = end;
        control.Direction = direction;
        if (changed)
        {
            // The selection is highlighted in the inner editor of the control, where its caret is painted
            control.Element.NodeDocument.OnCaretChanged();
            Selection.ScheduleSelectionChangeEvent(control.Element);
        }
    }

    private static void QueueSelectEvent(HtmlElement element)
    {
        element.NodeDocument.QueueElementTask(() => element.FireEvent(new Event("select", new EventInit { Bubbles = true })));
    }
}

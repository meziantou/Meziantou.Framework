using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Dom;

public partial class HtmlLabelElement
{
    /// <summary>https://html.spec.whatwg.org/multipage/forms.html#labeled-control</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/forms.html#dom-label-control"/>
    [IdlMember("control", "https://html.spec.whatwg.org/multipage/forms.html#dom-label-control")]
    public HtmlElement? Control
    {
        get
        {
            if (GetAttributeValue("for") is { } id)
            {
                var root = GetRoot();
                for (var node = root is Element ? root : root.FirstChild; node is not null; node = node.GetNextInTreeOrder(root))
                {
                    if (node is Element element && element.IdValue == id)
                        return element is HtmlElement { IsLabelable: true } labelable ? labelable : null;
                }

                return null;
            }

            for (var node = FirstChild; node is not null; node = node.GetNextInTreeOrder(this))
            {
                if (node is HtmlElement { IsLabelable: true } labelable)
                    return labelable;
            }

            return null;
        }
    }

    // A label without labeled control does nothing when activated: it has no activation behavior, so that the activation
    // behavior of an ancestor runs (e.g. a label in a button with a popovertarget attribute), as in the browsers
    internal override bool HasActivationBehavior => Control is not null;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/forms.html#the-label-element:activation-behaviour: activating the label (or
    /// a descendant that is not interactive content) runs the synthetic click activation steps on the labeled control.
    /// </summary>
    internal override void ActivationBehavior(Event @event)
    {
        for (var node = @event.Target as Node; node is not null && !ReferenceEquals(node, this); node = node.ParentNode)
        {
            if (node is HtmlElement element && IsInteractiveContent(element))
                return;
        }

        if (Control is not { } control)
            return;

        // As in browsers, the click forwarded for a click of the user is trusted and keeps the properties of the pointer
        if (@event.IsTrusted && @event is MouseEvent mouseEvent)
        {
            // As in the browsers, a click of the user on the label focuses its labeled control, or the focus delegate of a
            // labeled control whose shadow root delegates the focus (https://html.spec.whatwg.org/multipage/interaction.html#focus-delegate)
            if (!mouseEvent.IsPositionless && NodeDocument.BrowsingContext?.Top.Document is { } topDocument
                && (FocusModel.IsClickFocusable(control) ? control : control.AttachedShadowRoot is { DelegatesFocus: true } ? FocusModel.GetFocusableArea(control, FocusTrigger.Click) : null) is { } focusTarget)
            {
                topDocument.LastFocusWasPointer = true;
                topDocument.LastPointerFocusDocument = control.NodeDocument;
                FocusModel.Focus(focusTarget, focusVisible: null, FocusTrigger.Click);
            }

            control.ForwardTrustedClick(mouseEvent);
        }
        else
        {
            control.Click();
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/dom.html#interactive-content-2</summary>
    internal static bool IsInteractiveContent(HtmlElement element) => element.TagId switch
    {
        TagId.A => element.HasAttributeWithLocalName("href"),
        TagId.Audio or TagId.Video => element.HasAttributeWithLocalName("controls"),
        TagId.Img => element.HasAttributeWithLocalName("usemap"),
        TagId.Input => element is not HtmlInputElement { InputType: InputType.Hidden },
        TagId.Button or TagId.Details or TagId.Embed or TagId.Iframe or TagId.Label or TagId.Select or TagId.Textarea => true,
        _ => false,
    };

    /// <summary>https://html.spec.whatwg.org/multipage/forms.html#dom-label-form</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/forms.html#dom-label-form"/>
    [IdlMember("form", "https://html.spec.whatwg.org/multipage/forms.html#dom-label-form")]
    public HtmlFormElement? Form => Control?.FormOwner;
}

public partial class HtmlLegendElement
{
    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#dom-legend-form</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-elements.html#dom-legend-form"/>
    [IdlMember("form", "https://html.spec.whatwg.org/multipage/form-elements.html#dom-legend-form")]
    public HtmlFormElement? Form => ParentNode is HtmlFieldSetElement fieldset ? fieldset.FormOwner : null;
}

public partial class HtmlFieldSetElement
{
    private HtmlCollection? _elements;

    /// <summary>Gets the type of the control, always <c>fieldset</c>.</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-elements.html#dom-fieldset-type"/>
    [IdlMember("type", "https://html.spec.whatwg.org/multipage/form-elements.html#dom-fieldset-type")]
    public string Type => "fieldset";

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#dom-fieldset-elements: the listed elements that are descendants.</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-elements.html#dom-fieldset-elements"/>
    [IdlMember("elements", "https://html.spec.whatwg.org/multipage/form-elements.html#dom-fieldset-elements")]
    public HtmlCollection Elements => _elements ??= new HtmlCollection(this, static e => e is HtmlElement { IsListed: true });

    private Element? _firstLegendChild;
    private int _firstLegendChildStamp;

    /// <summary>
    /// Returns the first legend child of the fieldset, whose descendants are not disabled by the fieldset: it is cached until
    /// the children of the fieldset change, so the children are not walked again for each of the descendants of the legend.
    /// </summary>
    internal Element? GetFirstLegendChild()
    {
        var stamp = unchecked(ChildrenVersion + 1);
        if (stamp != 0 && _firstLegendChildStamp == stamp)
            return _firstLegendChild;

        Element? legend = null;
        for (var child = FirstChild; child is not null; child = child.NextSibling)
        {
            if (child.AsElement is { } element && element.IsHtml(TagId.Legend))
            {
                legend = element;
                break;
            }
        }

        _firstLegendChild = legend;
        _firstLegendChildStamp = stamp;
        return legend;
    }
}

public partial class HtmlObjectElement
{
}

public partial class HtmlOutputElement
{
    private string? _defaultValueOverride;

    /// <summary>Gets the type of the control, always <c>output</c>.</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-elements.html#dom-output-type"/>
    [IdlMember("type", "https://html.spec.whatwg.org/multipage/form-elements.html#dom-output-type")]
    public string Type => "output";

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#dom-output-defaultvalue</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-elements.html#dom-output-defaultvalue"/>
    [IdlMember("defaultValue", "https://html.spec.whatwg.org/multipage/form-elements.html#dom-output-defaultvalue")]
    public string DefaultValue
    {
        get => _defaultValueOverride ?? GetDescendantTextContent();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_defaultValueOverride is null)
            {
                StringReplaceAll(value);
            }
            else
            {
                _defaultValueOverride = value;
            }
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#dom-output-value</summary>
    /// <seealso href="https://html.spec.whatwg.org/multipage/form-elements.html#dom-output-value"/>
    [IdlMember("value", "https://html.spec.whatwg.org/multipage/form-elements.html#dom-output-value")]
    public string Value
    {
        get => GetDescendantTextContent();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _defaultValueOverride = DefaultValue;
            StringReplaceAll(value);
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#the-output-element:concept-form-reset-control</summary>
    internal override void ResetAlgorithm()
    {
        StringReplaceAll(DefaultValue);
        _defaultValueOverride = null;
    }
}

public partial class HtmlButtonElement
{
    private protected override bool IsBarredFromConstraintValidation => !IsButtonSubmitButton;

    internal override bool HasActivationBehavior => true;

    // As in the browsers, only the submission and the reset of a form handle the click, not a popover or a command
    internal override bool HandlesActivation => Css.Selectors.HtmlElementStates.IsActuallyDisabled(this)
        || (FormOwner is not null && (IsButtonSubmitButton || EnumeratedAttributes.ButtonType is var type && type.GetState(GetAttributeValue("type")) == type.Keywords["reset"]));

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#the-button-element:activation-behaviour</summary>
    internal override void ActivationBehavior(Event @event)
    {
        if (Css.Selectors.HtmlElementStates.IsActuallyDisabled(this) || !NodeDocument.IsFullyActive)
            return;

        if (FormOwner is { } form)
        {
            if (IsButtonSubmitButton)
            {
                form.SubmitForm(this, submittedFromSubmitMethod: false);
                return;
            }

            var type = EnumeratedAttributes.ButtonType;
            var state = type.GetState(GetAttributeValue("type"));
            if (state == type.Keywords["reset"])
            {
                form.ResetForm();
                return;
            }

            // The Auto state
            if (state == type.MissingValueDefault)
                return;
        }

        var target = CommandForElement;
        if (target is null)
        {
            RunPopoverTargetAttributeActivationBehavior(this, @event.Target);
            return;
        }

        var command = CommandState;
        if (!IsValidCommand(command, target))
            return;

        var commandEvent = new CommandEvent("command", new CommandEventInit { Command = GetScrollCommandKeyword(command) ?? Command, Source = this, Cancelable = true });
        if (!target.FireEvent(commandEvent) || !target.IsConnected || command == ButtonCommand.Custom)
            return;

        if (GetScrollCommandKeyword(command) is not null)
        {
            UserInput.ScrollByCommand(target, command);
            return;
        }

        var popover = (HtmlElement)target;
        switch (command)
        {
            case ButtonCommand.HidePopover:
                if (popover.CheckPopoverValidity(expectedToBeShowing: true, expectedDocument: null, forceHide: false, out _))
                {
                    popover.HidePopover(focusPreviousElement: true, fireEvents: true, throwExceptions: false, this);
                }

                break;

            case ButtonCommand.TogglePopover:
                if (popover.CheckPopoverValidity(expectedToBeShowing: false, expectedDocument: null, forceHide: false, out _))
                {
                    popover.ShowPopover(throwExceptions: false, this);
                }
                else if (popover.CheckPopoverValidity(expectedToBeShowing: true, expectedDocument: null, forceHide: false, out _))
                {
                    popover.HidePopover(focusPreviousElement: true, fireEvents: true, throwExceptions: false, this);
                }

                break;

            case ButtonCommand.ShowPopover:
                if (popover.CheckPopoverValidity(expectedToBeShowing: false, expectedDocument: null, forceHide: false, out _))
                {
                    popover.ShowPopover(throwExceptions: false, this);
                }

                break;

            default:
                // The command steps of the target element
                if (target is HtmlDialogElement dialog)
                {
                    dialog.RunCommandSteps(this, command);
                }

                break;
        }
    }

    /// <summary>The state of the command attribute (https://html.spec.whatwg.org/multipage/form-elements.html#attr-button-command).</summary>
    internal ButtonCommand CommandState
    {
        get
        {
            var value = GetAttributeValue("command");
            if (value is null)
                return ButtonCommand.Unknown;

            if (value.StartsWith("--", StringComparison.Ordinal))
                return ButtonCommand.Custom;

            // The scroll commands of the open-ui proposal (https://open-ui.org/components/invokers.explainer/), as in Chromium:
            // they are not keywords of the attribute in the HTML Standard, so the command IDL attribute does not reflect them
            var scrollCommand = Infra.InfraAscii.ToAsciiLowercase(value) switch
            {
                "page-up" => ButtonCommand.PageUp,
                "page-down" => ButtonCommand.PageDown,
                "page-left" => ButtonCommand.PageLeft,
                "page-right" => ButtonCommand.PageRight,
                "page-block-start" => ButtonCommand.PageBlockStart,
                "page-block-end" => ButtonCommand.PageBlockEnd,
                "page-inline-start" => ButtonCommand.PageInlineStart,
                "page-inline-end" => ButtonCommand.PageInlineEnd,
                _ => ButtonCommand.Unknown,
            };
            if (scrollCommand != ButtonCommand.Unknown)
                return scrollCommand;

            var table = EnumeratedAttributes.Command;
            var state = table.GetState(value);
            return table.CanonicalKeywords[state] switch
            {
                "toggle-popover" => ButtonCommand.TogglePopover,
                "show-popover" => ButtonCommand.ShowPopover,
                "hide-popover" => ButtonCommand.HidePopover,
                "close" => ButtonCommand.Close,
                "request-close" => ButtonCommand.RequestClose,
                "show-modal" => ButtonCommand.ShowModal,
                _ => ButtonCommand.Unknown,
            };
        }
    }

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#determine-if-a-command-is-valid</summary>
    private static bool IsValidCommand(ButtonCommand command, Element target)
    {
        if (command == ButtonCommand.Unknown)
            return false;

        if (command == ButtonCommand.Custom)
            return true;

        if (target is not HtmlElement)
            return false;

        // The scroll commands are valid for every element: they do nothing on an element that is not a scroll container
        if (GetScrollCommandKeyword(command) is not null)
            return true;

        if (command is ButtonCommand.TogglePopover or ButtonCommand.ShowPopover or ButtonCommand.HidePopover)
            return true;

        // The is valid command steps of the dialog element
        return target is HtmlDialogElement && command is ButtonCommand.Close or ButtonCommand.RequestClose or ButtonCommand.ShowModal;
    }

    /// <summary>Returns the keyword of a scroll command (the <c>command</c> of its command event), or null when the command does not scroll.</summary>
    private static string? GetScrollCommandKeyword(ButtonCommand command) => command switch
    {
        ButtonCommand.PageUp => "page-up",
        ButtonCommand.PageDown => "page-down",
        ButtonCommand.PageLeft => "page-left",
        ButtonCommand.PageRight => "page-right",
        ButtonCommand.PageBlockStart => "page-block-start",
        ButtonCommand.PageBlockEnd => "page-block-end",
        ButtonCommand.PageInlineStart => "page-inline-start",
        ButtonCommand.PageInlineEnd => "page-inline-end",
        _ => null,
    };

    /// <summary>https://html.spec.whatwg.org/multipage/form-elements.html#concept-button-optional-value</summary>
    internal string? OptionalValue => GetAttributeValue("value");
}

/// <summary>The states of the command attribute of button elements (https://html.spec.whatwg.org/multipage/form-elements.html#attr-button-command).</summary>
internal enum ButtonCommand
{
    Unknown,
    Custom,
    TogglePopover,
    ShowPopover,
    HidePopover,
    Close,
    RequestClose,
    ShowModal,

    /// <summary>Scrolls the target up by a page (the scroll commands are a proposal of open-ui, not in the HTML Standard).</summary>
    PageUp,

    /// <summary>Scrolls the target down by a page.</summary>
    PageDown,

    /// <summary>Scrolls the target left by a page.</summary>
    PageLeft,

    /// <summary>Scrolls the target right by a page.</summary>
    PageRight,

    /// <summary>Scrolls the target by a page towards the block-start side of its writing mode.</summary>
    PageBlockStart,

    /// <summary>Scrolls the target by a page towards the block-end side of its writing mode.</summary>
    PageBlockEnd,

    /// <summary>Scrolls the target by a page towards the inline-start side of its writing mode and direction.</summary>
    PageInlineStart,

    /// <summary>Scrolls the target by a page towards the inline-end side of its writing mode and direction.</summary>
    PageInlineEnd,
}

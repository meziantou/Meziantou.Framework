---
title: Input components
description: Edit dates with a time, enums, GUIDs and URLs in a Blazor EditForm, with validation of what the user types.
---

The input components derive from `InputBase<TValue>`: use them in an `EditForm` with `@bind-Value`, like the inputs of Blazor. A value that cannot be parsed shows a validation message. With static server-side rendering, the inputs have the `name` that `[SupplyParameterFromForm]` reads, as the ones of Blazor do.

<!-- ref:../../../samples/BlazorAppSample/Documentation/InputComponentsExample.razor;format=md-fenced-code-block -->
```razor
<EditForm Model="model">
    <DataAnnotationsValidator />

    <InputDateTime @bind-Value="model.MeetingStart" />
    <InputEnumSelect @bind-Value="model.Priority" EmptyOptionText="(none)" />
    <InputGuid @bind-Value="model.ExternalId" ParsingErrorMessage="{0} must be a GUID such as 3f2504e0-4f89-11d3-9a0c-0305e82c3301." />
    <InputUrl @bind-Value="model.Website" />

    <ValidationSummary />
</EditForm>

@code {
    private readonly Meeting model = new();

    public sealed class Meeting
    {
        public DateTime MeetingStart { get; set; } = new(2025, 3, 14, 9, 30, 0);
        public Priority? Priority { get; set; }
        public Guid ExternalId { get; set; }
        public Uri? Website { get; set; }
    }

    public enum Priority
    {
        Low,
        Normal,
        High,
    }
}
```
<!-- endref -->

## Dates with a time

[InputDateTime\<TValue\>](cref:Meziantou.AspNetCore.Components.InputDateTime{TValue}) renders `<input type="datetime-local">` for a `DateTime`, a `DateTimeOffset`, or their nullable versions. The browser edits the minutes by default, so the displayed value is truncated to the minute. Set the `step` attribute, in seconds, to edit more: `step="1"` for the seconds, `step="0.001"` for the milliseconds, or `step="any"`.

A value that is not a date and time shows `ParsingErrorMessage`, `The {0} field must be a date and time.` by default, where `{0}` is the display name of the input, or the name of the field.

A `datetime-local` input has no time zone. For a `DateTimeOffset`, set [Offset](cref:Meziantou.AspNetCore.Components.InputDateTime{TValue}.Offset) to say in which offset the value is displayed and the user types; without it, the offset of the machine that runs the component is used, which is the offset of the **server** with Blazor Server. Get the user's offset with [`TimeZoneService`](09-TimeZones.md):

<!-- ref:../../../samples/BlazorAppSample/Documentation/InputDateTimeOffsetExample.razor;format=md-fenced-code-block -->
```razor
@inject TimeZoneService TimeZoneService

<EditForm Model="model">
    <InputDateTime @bind-Value="model.StartsAt" Offset="userOffset" />
</EditForm>

@code {
    private readonly Appointment model = new();
    private TimeSpan? userOffset;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            // Interpret the value the user types in their own time zone, not in the time zone of the server
            userOffset = await TimeZoneService.GetOffsetAsync();
            StateHasChanged();
        }
    }

    public sealed class Appointment
    {
        public DateTimeOffset? StartsAt { get; set; }
    }
}
```
<!-- endref -->

Displaying a value and reading it back gives the same instant, whatever its original offset: `2025-03-14T09:30+01:00` is displayed as `08:30` when [Offset](cref:Meziantou.AspNetCore.Components.InputDateTime{TValue}.Offset) is zero. [Offset](cref:Meziantou.AspNetCore.Components.InputDateTime{TValue}.Offset) has no effect on a `DateTime`.

[Offset](cref:Meziantou.AspNetCore.Components.InputDateTime{TValue}.Offset) must be a whole number of minutes, from -14 to +14 hours, as the offset of a `DateTimeOffset`. Another value throws an `ArgumentOutOfRangeException` when the component renders, unless the input edits a `DateTime`.

Without [Offset](cref:Meziantou.AspNetCore.Components.InputDateTime{TValue}.Offset), the times of the hour that is repeated at the end of the daylight saving time are ambiguous. The input keeps the offset of the current value for them, so that changing the minutes does not move the value by an hour. When there is no current value, it uses the standard time.

The times of the hour that is skipped at the start of the daylight saving time do not exist. Without [Offset](cref:Meziantou.AspNetCore.Components.InputDateTime{TValue}.Offset), the input rejects them for a `DateTimeOffset`, with the same message as a value that is not a date and time. It accepts them when [Offset](cref:Meziantou.AspNetCore.Components.InputDateTime{TValue}.Offset) is set, and for a `DateTime`, which has no offset.

In a statically rendered form, Blazor reads the posted value, not the component: it reads a `DateTimeOffset` in the offset of the server. Use a `DateTime` in these forms, and convert it.

## Enums

[InputEnumSelect\<TEnum\>](cref:Meziantou.AspNetCore.Components.InputEnumSelect{TEnum}) renders a `<select>` with an option per enum value. The text of an option is the `[Display(Name = "...")]` of the member, or its name. With `ResourceType`, the text is read in the current UI culture each time the component renders. Members with the same value have a single option.

For a nullable enum, an empty option comes first, so `null` can be selected; its text is [EmptyOptionText](cref:Meziantou.AspNetCore.Components.InputEnumSelect{TEnum}.EmptyOptionText) (empty by default).

## GUIDs

[InputGuid\<TValue\>](cref:Meziantou.AspNetCore.Components.InputGuid{TValue}) renders a text input for a `Guid` or a `Guid?`. A value that is not a GUID shows [ParsingErrorMessage](cref:Meziantou.AspNetCore.Components.InputGuid{TValue}.ParsingErrorMessage), `The {0} field must be a valid GUID.` by default, where `{0}` is the field name.

## URLs

[InputUrl\<TValue\>](cref:Meziantou.AspNetCore.Components.InputUrl{TValue}) renders `<input type="url">` for a `string` or a `Uri`. A `Uri` accepts absolute and relative URLs. A value that cannot be parsed shows [ParsingErrorMessage](cref:Meziantou.AspNetCore.Components.InputUrl{TValue}.ParsingErrorMessage), `The {0} field must be a valid URL.` by default. On .NET 10, a `Uri` also rejects a UNC path whose host is made only of bidirectional control characters, such as `\\` followed by U+202E: `Uri` throws on these values ([dotnet/runtime#1487](https://github.com/dotnet/runtime/issues/1487)). .NET 11 parses them, and the input accepts them there.

URLs with the `javascript:`, `vbscript:` or `data:` scheme are always rejected, even when the value is set without the browser's validation. The scheme is read as a browser reads it: the spaces and control characters at the start are ignored, and tabs and line breaks are ignored anywhere, so a `javascript:` URL with a tab inside its scheme is rejected too. A value from this input can be rendered in an `href` without becoming a script.

[InputGuid](cref:Meziantou.AspNetCore.Components.InputGuid{TValue}) and [InputUrl](cref:Meziantou.AspNetCore.Components.InputUrl{TValue}) expose the rendered `<input>` as [Element](cref:Meziantou.AspNetCore.Components.InputGuid{TValue}.Element), for instance to give it the focus.

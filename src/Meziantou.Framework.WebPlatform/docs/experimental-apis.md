# Experimental APIs

Some public APIs implement tentative features of the web platform: proposals that no specification defines yet (a pull
request of a specification, an explainer, an issue), which the browsers implement behind flags or ship before the
standardization, and whose web-platform-tests are tentative (`*.tentative.*`), and features that the browsers implement but
no specification defines. They may change or be removed when the proposal changes, is merged into a specification, or is
abandoned.

These APIs have the [`[Experimental]`](https://learn.microsoft.com/dotnet/api/system.diagnostics.codeanalysis.experimentalattribute)
attribute: using them from your code reports an error, with one diagnostic identifier per feature. Suppress the
identifier to use the feature:

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);WEBPLATEXP0005</NoWarn>
</PropertyGroup>
```

or locally:

```csharp
var query = element.MatchContainer("(width > 400px)");
#pragma warning disable WEBPLATEXP0005
query.OnChange = e => Console.WriteLine(query.Matches);
#pragma warning restore WEBPLATEXP0005
```

The attribute only concerns the .NET API: the scripts use these features as any other one (some of them can be hidden from
the scripts with [`BrowsingContextOptions.Features`](browsing-context.md#disabling-features)).

The identifiers are defined in `src/Meziantou.Framework.WebPlatform/Specification/ExperimentalApis.cs`. The proposals
that add IDL to the IDL of webref (`tools/Meziantou.Framework.WebPlatform.SpecGen/IdlModel.cs`) set `ExperimentalApi` on the IDL they add, and
`SpecGen --check` fails when a .NET type or member that maps this IDL does not have the matching attribute, or when a
type or member still has the attribute after webref defines its IDL (the feature is then standard: remove the attribute and
its section below). It also fails when a property of `CssStyleProperties` maps a CSS property that the CSS definitions of
webref do not define and does not have the attribute, when such a property still has the attribute after webref defines
it, and when an `[IdlMember]` names an IDL member that does not exist.

<a id="WEBPLATEXP0001"></a>

## WEBPLATEXP0001: HTML insertion methods (retired)

The HTML insertion methods (`Element.AppendHtml()`, `PrependHtml()`, `BeforeHtml()`, `AfterHtml()`, `ReplaceWithHtml()`
and their `*Unsafe` variants) are defined by the
[HTML Standard](https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#html-insertion-methods) since
[whatwg/html#12753](https://github.com/whatwg/html/pull/12753) was merged: they are not experimental anymore.

<a id="WEBPLATEXP0002"></a>

## WEBPLATEXP0002: Streaming HTML insertion (retired)

The streaming HTML insertion methods (`HtmlStreamWriter`, and `StreamHtml()`, `StreamAppendHtml()`, `StreamPrependHtml()`,
`StreamBeforeHtml()`, `StreamAfterHtml()`, `StreamReplaceWithHtml()` and their `*Unsafe` variants on `Element`,
`ShadowRoot` and `CharacterData`) are defined by the
[HTML Standard](https://html.spec.whatwg.org/multipage/dynamic-markup-insertion.html#html-insertion-methods) since
[whatwg/html#12758](https://github.com/whatwg/html/pull/12758) was merged: they are not experimental anymore.

<a id="WEBPLATEXP0003"></a>

## WEBPLATEXP0003: Declarative partial updates

`WebPlatformFeatures.DeclarativePartialUpdatesEnabled`: the `buffer`, `sanitize` and `src` attributes of the template
elements ([explainer](https://github.com/WICG/declarative-partial-updates/blob/main/fragment-include-explainer.md)). The
patching of the content (`HtmlTemplateElement.HtmlFor`) is standard. `MutationObserverInit.ActiveTemplateAttributeFilter`,
`MutationRecord.ActiveTemplateStatus` and `MutationRecord.ActiveTemplateAttributes` attribute the mutations of the parser to
the template that patches the content, as tested by the tentative web-platform-tests of `html/dom/partial-updates`.

<a id="WEBPLATEXP0004"></a>

## WEBPLATEXP0004: CSS Mixins @private rule

`CssPrivateRule`, the `@private` rule that declares the private properties of a style rule or of a mixin body
([w3c/csswg-drafts#14243](https://github.com/w3c/csswg-drafts/issues/14243#issuecomment-5180782117)). The other rules of
[CSS Mixins](https://drafts.csswg.org/css-mixins-1/) (`@mixin`, `@apply`, `@contents`, `@function`) are not experimental.

<a id="WEBPLATEXP0005"></a>

## WEBPLATEXP0005: ContainerQueryList change events

`ContainerQueryList.OnChange`: the `change` events of `ContainerQueryList`, proposed by
[w3c/csswg-drafts#13551](https://github.com/w3c/csswg-drafts/pull/13551). `Element.MatchContainer()` and the other members
of `ContainerQueryList` are defined by [CSS Conditional 5](https://drafts.csswg.org/css-conditional-5/#containerquerylist)
and are not experimental.

<a id="WEBPLATEXP0006"></a>

## WEBPLATEXP0006: Class prefix selector

`ClassPrefixSelector`: the tentative class prefix selectors of [Selectors 5](https://drafts.csswg.org/selectors-5/#class-prefix)
(`.foo-*`).

<a id="WEBPLATEXP0007"></a>

## WEBPLATEXP0007: File System proposals

The members of the File System Standard that the browsers implement before the specification:
`FileSystemHandle.Remove()` ([whatwg/fs#9](https://github.com/whatwg/fs/pull/9)), `FileSystemFileHandle.Move()`
([whatwg/fs#10](https://github.com/whatwg/fs/pull/10)), and the locking modes
([proposal](https://github.com/whatwg/fs/blob/main/proposals/MultipleReadersWriters.md)):
`FileSystemCreateWritableOptions.Mode`, `FileSystemCreateSyncAccessHandleOptions`, the
`FileSystemFileHandle.CreateSyncAccessHandle(FileSystemCreateSyncAccessHandleOptions?)` overload,
`FileSystemWritableFileStream.Mode` and `FileSystemSyncAccessHandle.Mode`.

<a id="WEBPLATEXP0008"></a>

## WEBPLATEXP0008: UI event pseudoTarget

`UIEvent.PseudoTarget` and `UIEventInit.PseudoTarget`, proposed by [w3c/uievents#413](https://github.com/w3c/uievents/pull/413).

<a id="WEBPLATEXP0009"></a>

## WEBPLATEXP0009: ShadowRoot selection and hit testing

`ShadowRoot.GetSelection()`, `ShadowRoot.ElementFromPoint()` and `ShadowRoot.ElementsFromPoint()`: defined by the obsolete
Shadow DOM specification and implemented by the browsers, but CSSOM View and the Selection API only define them for the
documents ([w3c/csswg-drafts#556](https://github.com/w3c/csswg-drafts/issues/556)).

<a id="WEBPLATEXP0010"></a>

## WEBPLATEXP0010: oncontentvisibilityautostatechange

The `OnContentVisibilityAutoStateChange` event handler of `Document`, `Window`, `HtmlElement`, `SvgElement` and
`MathMLElement`: CSS Containment defines the [`contentvisibilityautostatechange` event](https://drafts.csswg.org/css-contain-2/#content-visibility-auto-state-change),
but no specification defines its event handler, which the browsers implement.

<a id="WEBPLATEXP0011"></a>

## WEBPLATEXP0011: Error stack accessor

`IJsAdapter<TValue>.TrySetErrorStack()`, the [[Stack]] internal slot of the errors of the
[error stack accessor proposal](https://github.com/tc39/proposal-error-stack-accessor) (TC39): only the script engine
adapters implement or call it.

<a id="WEBPLATEXP0012"></a>

## WEBPLATEXP0012: Grid lanes orientation

`CssStyleProperties.GridLanes`, `GridLanesDirection` and `GridLanesPack`: the `grid-lanes`, `grid-lanes-direction` and
`grid-lanes-pack` properties of the tentative web-platform-tests (`css/css-grid/grid-lanes`).
[CSS Grid 3](https://drafts.csswg.org/css-grid-3/#grid-lanes-orientation) leaves the orientation of a grid lanes container
to a "TBD property" ([w3c/csswg-drafts#12803](https://github.com/w3c/csswg-drafts/issues/12803)).

<a id="WEBPLATEXP0013"></a>

## WEBPLATEXP0013: Non-standard CSS properties

The properties of `CssStyleProperties` that the browsers implement but no specification defines:

- `FlowTolerance`: `flow-tolerance`, the former name of `fit-tolerance`
  ([w3c/csswg-drafts#10884](https://github.com/w3c/csswg-drafts/issues/10884)), kept as a legacy name alias as in WebKit
  because the web-platform-tests still use it. Use `FitTolerance`.
- `WebkitBoxDirection`: `-webkit-box-direction`, a property of the legacy `-webkit-box` layout that the
  [Compatibility Standard](https://compat.spec.whatwg.org/) does not define.
- `WebkitBoxDecorationBreak` and `WebkitTextEmphasisColor`: `-webkit-box-decoration-break` and `-webkit-text-emphasis-color`,
  legacy name aliases of `box-decoration-break` and `text-emphasis-color` that the Compatibility Standard does not define.
- `WebkitTapHighlightColor`: `-webkit-tap-highlight-color`, the color of the highlight of a tapped link. The library has no tap
  highlight: the property only has a computed value.

<a id="WEBPLATEXP0014"></a>

## WEBPLATEXP0014: Source phase imports

`IJsAdapter<TValue>.GetAbstractModuleSource()` and `SetModuleSourceClassName()`: `WebAssembly.Module` extends the
`%AbstractModuleSource%` intrinsic of the [source phase imports proposal](https://github.com/tc39/proposal-source-phase-imports)
(TC39), as the [ESM integration of WebAssembly](https://github.com/WebAssembly/esm-integration) defines, and its instances
are module source objects. `IJsAdapter<TValue>.GetModuleOfNamespace()` returns the module record of a module namespace
object, for `WebAssembly.namespaceInstance()` of the ESM integration. Only the script engine adapters implement or call
them.

<a id="WEBPLATEXP0015"></a>

## WEBPLATEXP0015: URLPattern compareComponent() and generate()

`UrlPattern.CompareComponent()` and `UrlPattern.Generate()` implement the tentative
`URLPattern.compareComponent()` and `URLPattern.prototype.generate()` methods, as tested by the pinned
[web-platform-tests](https://github.com/web-platform-tests/wpt/tree/3d98b9b722ca38685e04dea4e5208d45ce7fd55f/urlpattern).
Their APIs and behavior may change while the proposals are under discussion.

## WEBPLATEXP0016: iframe policy attribute

`HtmlIFrameElement.Policy` implements the `policy` attribute of the `iframe` elements of the
[Document Policy](https://wicg.github.io/document-policy/#iframe-policy-attribute) draft: the required document policy of
the iframe, sent in the `Sec-Required-Document-Policy` header of its navigations. Only Chromium implements it, behind a
flag. Its API and behavior may change while the proposal is under discussion.

<a id="WEBPLATEXP0017"></a>

## WEBPLATEXP0017: canvas layers

`CanvasRenderingContext2DBase.BeginLayer()` and `CanvasRenderingContext2DBase.EndLayer()` implement the canvas layers of
the [proposal](https://github.com/whatwg/html/pull/9537) (see the
[explainer](https://github.com/fserb/canvas2D/blob/master/spec/layers.md)), as tested by the tentative web-platform-tests
of `html/canvas/element/layers`. Chromium implements them behind a flag. Their API and behavior may change while the
proposal is under discussion.

<a id="WEBPLATEXP0018"></a>

## WEBPLATEXP0018: readiness of the WebMCP tools

`ModelContext.ToolsReady` implements the `toolsReady` attribute of the
[proposal](https://github.com/webmachinelearning/webmcp/pull/373) of WebMCP: it is false while a promise that the page gave to
`ModelContext.WaitForToolsUntil()` ([WEBPLATEXP0039](#WEBPLATEXP0039)) is pending. `BrowsingContext.ModelContextToolsReady`
reads the state of a frame tree. Chromium implements it, and the web-platform-tests of `webmcp` test it. Its API and behavior
may change while the proposal is under discussion.

<a id="WEBPLATEXP0019"></a>

## WEBPLATEXP0019: canvas gradient interpolation methods

`CanvasGradient.ColorInterpolationMethod` and `CanvasGradient.HueInterpolationMethod` implement the
`colorInterpolationMethod` and `hueInterpolationMethod` attributes of the
[proposal](https://github.com/whatwg/html/pull/10986), as tested by the web-platform-tests of
`html/canvas/element/fill-and-stroke-styles`: the color space the colors of a gradient are interpolated in, and how the hues
of the polar color spaces are interpolated. When `colorInterpolationMethod` is not set, the colors are interpolated as in
the CSS gradients and in the browsers: in sRGB when all the stops are legacy sRGB colors, else in Oklab. Their API and
behavior may change while the proposal is under discussion.

<a id="WEBPLATEXP0020"></a>

## WEBPLATEXP0020: async attribute of the SVG script elements

`SvgScriptElement.Async` implements an `async` IDL attribute on the SVG `script` elements, as the one of the HTML `script`
elements, as tested by the web-platform-tests of `svg/interact/scripted`: it reflects the `async` content attribute, and is
true for a script created by a script until it is set. SVG 2 does not define it (the `async` and `defer` content attributes
of the SVG scripts are processed as the ones of the HTML scripts). Its API and behavior may change.

<a id="WEBPLATEXP0021"></a>

## WEBPLATEXP0021: CanvasFilter objects

`CanvasFilter` implements the `CanvasFilter` objects of the [proposal](https://github.com/whatwg/html/issues/5621) (see the
[explainer](https://github.com/fserb/canvas2D/blob/master/spec/filters.md)), as tested by the tentative web-platform-tests of
`html/canvas/element/filters`: a filter described by a list of filter primitives (`gaussianBlur`, `dropShadow`,
`colorMatrix`, `componentTransfer`, `convolveMatrix` and `turbulence`), which is the `filter` of a 2D context or of a
canvas layer. Chromium implements them behind a flag. Their API and behavior may change while the proposal is under
discussion.

<a id="WEBPLATEXP0022"></a>

## WEBPLATEXP0022: scroll performance timing

`PerformanceScrollTiming` and `WebPlatformFeatures.ScrollTimingEnabled` implement the scroll performance timing of the
[proposal](https://github.com/MicrosoftEdge/MSEdgeExplainers/blob/main/PerformanceScrollTiming/explainer.md) of Microsoft
Edge: the `scroll` entries of the performance timeline report the frames of the scrolls of the user. No specification
defines it, and the web-platform-tests of `scroll-performance-timing` are tentative. Its API and behavior may change while
the proposal is under discussion.

<a id="WEBPLATEXP0023"></a>

## WEBPLATEXP0023: HTML-in-canvas

`HtmlCanvasElement.Content`, `HtmlCanvasElement.RequestPaint()`, the `paint` events (`CanvasPaintEvent`),
`CanvasRenderingContext2DBase.DrawElementImage()`, `HtmlCanvasElement.CaptureElementImage()` (`ElementImage`) and the
element geometries (`UpdateElementGeometry()`, `ClearElementGeometry()`, `GetElementTransform()`,
`GetElementImageDefaultSize()`, also on `OffscreenCanvas`) implement the [HTML-in-canvas
proposal](https://github.com/WICG/html-in-canvas), as tested by the tentative web-platform-tests of
`html/canvas/element/manual/draw-element-image`: the children of a canvas whose `content` attribute is `drawable` are laid
out but not painted, and its `drawable` descendants are drawn into the canvas. Chromium implements it behind a flag. Its
API and behavior may change while the proposal is under discussion.

<a id="WEBPLATEXP0024"></a>

## WEBPLATEXP0024: canvas text clusters

`TextMetrics.GetTextClusters()`, `TextMetrics.GetSelectionRects()`, `TextMetrics.GetActualBoundingBox()`,
`TextMetrics.GetIndexFromOffset()`, `TextCluster`, `FillTextCluster()` and `StrokeTextCluster()` of the 2D contexts implement
the text clusters and the selection APIs of the [proposal](https://github.com/whatwg/html/pull/11000) (see the
[explainer](https://github.com/Igalia/explainers/blob/main/canvas-formatted-text/text-metrics-additions.md)), as tested by
the tentative web-platform-tests of `html/canvas/element/text`: the grapheme clusters of a measured text with their
positions, drawn one by one with the font and the text styles of the measurement, the rectangles of a selection, the
bounding box of a range of characters and the character at an offset. Chromium implements them behind a flag. Their API and
behavior may change while the proposal is under discussion.

<a id="WEBPLATEXP0025"></a>

## WEBPLATEXP0025: canvas shaped text

`ShapeText()`, `CanvasShapedText`, `CanvasGlyphRun`, `FillGlyphRun()`, `FillGlyphRuns()`, `StrokeGlyphRun()` and
`StrokeGlyphRuns()` of the 2D contexts implement the shaped text API that Chromium implements behind a flag, as tested by the
tentative web-platform-tests of `html/canvas/element/text` (`2d.text.shape.*`): a text shaped once with the font and the
text styles of the context, whose glyph runs and clusters are drawn later, with the positions and selection APIs of the text
clusters of `TextMetrics`, which it is meant to replace. No specification or explainer describes it yet. Its API and behavior
may change.

<a id="WEBPLATEXP0026"></a>

## WEBPLATEXP0026: resource timing initiator URL

`PerformanceResourceTiming.InitiatorUrl` implements the `initiatorUrl` attribute that Chromium implements behind a flag
([w3c/resource-timing#263](https://github.com/w3c/resource-timing/issues/263)), as tested by the tentative
web-platform-tests of `resource-timing/tentative/initiator-url`: the URL of the style sheet that fetched a resource, else
the URL of the script to which the task that started the fetch is attributed (the script that runs, or the script that
scheduled the timer, the task, the callback or the asynchronous operation that runs), else the URL of the document or of
the worker. No specification defines it yet. Its API and behavior may change.

<a id="WEBPLATEXP0027"></a>

## WEBPLATEXP0027: WebSocketStream

`WebSocketStream`, `WebSocketError`, `WebSocketOpenInfo`, `WebSocketCloseInfo` and `WebSocketStreamOptions` implement the
[proposal](https://github.com/whatwg/websockets/pull/48) of the WebSockets Standard, as tested by the tentative
web-platform-tests of `websockets/stream`: a WebSocket connection whose messages are read from a `ReadableStream` and written
to a `WritableStream`, with backpressure, and whose failures are `WebSocketError` exceptions. Chromium ships it. Its API and
behavior may change while the proposal is under discussion.

<a id="WEBPLATEXP0028"></a>

## WEBPLATEXP0028: window.find()

`Window.Find()` implements [`window.find()`](https://developer.mozilla.org/docs/Web/API/Window/find), the find-in-page API
that the browsers implement but no specification defines: it searches a text in the rendered text of the document that is
not [inert](https://html.spec.whatwg.org/multipage/interaction.html#inert-subtrees), from the selection, and selects the
match. The white space is collapsed and a match does not span blocks. The `searchInFrames` and `showDialog` arguments are
ignored.

<a id="WEBPLATEXP0029"></a>

## WEBPLATEXP0029: MouseEvent.fromElement and toElement

`MouseEvent.FromElement` and `MouseEvent.ToElement` implement the legacy attributes that Blink and WebKit implement but no
specification defines: the node that the pointer leaves and the node that it enters (the target or the related target of
the event, depending on its type). They are null for the pointer events, as
[Pointer Events](https://w3c.github.io/pointerevents/#attributes-and-default-actions) recommends.

<a id="WEBPLATEXP0030"></a>

## WEBPLATEXP0030: WorkerOptions.allow

`WorkerOptions.Allow` is the permissions policy of a dedicated worker
([w3c/webappsec-permissions-policy#207](https://github.com/w3c/webappsec-permissions-policy/issues/207)), as tested by the
tentative web-platform-tests of `permissions-policy`: an `error` event is fired at the worker when it delegates a feature that is
disabled in the document of its owner. Its API and behavior may change.

<a id="WEBPLATEXP0031"></a>

## WEBPLATEXP0031: WebGL drawingBufferToneMapping()

`WebGLRenderingContextBase.DrawingBufferToneMapping()` implements the `drawingBufferToneMapping()` method that Chromium
implements ([explainer](https://github.com/ccameron-chromium/webgpu-hdr/blob/main/EXPLAINER.md)) and the
web-platform-test `webgl/drawingBufferToneMapping.html` tests: it returns the tone mapping of the drawing buffer, after
setting it when a value is given. Its API and behavior may change.

<a id="WEBPLATEXP0032"></a>

## WEBPLATEXP0032: MathMLAnchorElement.rel, relList and referrerPolicy

`MathMLAnchorElement.Rel`, `MathMLAnchorElement.RelList` and `MathMLAnchorElement.ReferrerPolicy` reflect the `rel` and
`referrerpolicy` attributes of the MathML `a` element, as the members of `HtmlAnchorElement`. The browsers implement them, and
they are proposed for MathML Core ([w3c/mathml-core#325](https://github.com/w3c/mathml-core/pull/325)).

<a id="WEBPLATEXP0033"></a>

## WEBPLATEXP0033: document.caretRangeFromPoint()

`Document.CaretRangeFromPoint()` implements
[`document.caretRangeFromPoint()`](https://developer.mozilla.org/docs/Web/API/Document/caretRangeFromPoint), which the browsers
implement but no specification defines: the caret position at a point of the viewport, as a collapsed range. The position at a
point of a replaced element or of a text control is the start of the element. Use the standard
`Document.CaretPositionFromPoint()`, which also returns the positions in the text controls and in the shadow trees.

<a id="WEBPLATEXP0034"></a>

## WEBPLATEXP0034: Element.scrollIntoViewIfNeeded()

`Element.ScrollIntoViewIfNeeded()` implements
[`scrollIntoViewIfNeeded()`](https://developer.mozilla.org/docs/Web/API/Element/scrollIntoViewIfNeeded), which Blink and WebKit
implement but no specification defines: it scrolls the element to the center of its scrolling boxes (to their nearest edge when
`centerIfNeeded` is false), unless it is already visible. Use the standard `Element.ScrollIntoView()`.

<a id="WEBPLATEXP0036"></a>

## WEBPLATEXP0036: SVGImageElement.decode()

`SvgImageElement.Decode()` implements the `decode()` method of the SVG `image` elements, which the browsers implement but no
specification defines: as the one of the `img` elements (`HtmlImageElement.Decode()`), the task completes when the image is
loaded and decoded, and fails with an `EncodingError` when it cannot be, or when the image of the element changes.

<a id="WEBPLATEXP0037"></a>

## WEBPLATEXP0037: RTCRtpTransceiver.stopped

`RtcRtpTransceiver.Stopped` implements the `stopped` attribute of the WebRTC transceivers, which was removed from the
specification but that the browsers still implement: whether the transceiver is stopped, once `Stop()` is negotiated or the
connection is closed. `CurrentDirection` is then `RtcRtpTransceiverDirection.Stopped`, which is the standard equivalent.

<a id="WEBPLATEXP0038"></a>

## WEBPLATEXP0038: the painted region of PerformanceContainerTiming

`PerformanceContainerTiming.IntersectionRect`, `PerformanceContainerTiming.FirstRenderTime` and
`PerformanceContainerTiming.LastPaintedElement` implement the `intersectionRect`, `firstRenderTime` and `lastPaintedElement`
attributes, which were removed from [Container Timing](https://w3c.github.io/container-timing/) but that Chromium still implements
and the web-platform-tests of `container-timing` test. The specification replaced them with the entries of the paints
(`largestNewElementPaint`, `largestContentfulPaint` and `firstContentfulPaint`), which are not implemented.

<a id="WEBPLATEXP0039"></a>

## WEBPLATEXP0039: the tools of ModelContext

`ModelContext.RegisterTool()`, `ModelContext.WaitForToolsUntil()`, `ModelContext.ExecuteTool()`, `ModelContext.OnToolActivated`,
`ModelContext.OnToolCancel` and their dictionaries (`ModelContextTool`, `ModelContextRegisterToolOptions`,
`ModelContextExecuteToolOptions`) register and execute the [WebMCP](https://webmachinelearning.github.io/webmcp/) tools with
`document.modelContext`, as Chromium does and as the web-platform-tests of `webmcp` test. The specification moved them to
`window.toolManager` and `Tool.execute()`, which are not implemented. `BrowsingContext.GetModelContextTools()` and
`BrowsingContext.ExecuteModelContextToolAsync()`, which the applications use, are not experimental.

<a id="WEBPLATEXP0040"></a>

## WEBPLATEXP0040: the router sources of PerformanceResourceTiming

`PerformanceResourceTiming.WorkerMatchedRouterSource` and `PerformanceResourceTiming.WorkerFinalRouterSource` implement the
`workerMatchedRouterSource` and `workerFinalRouterSource` attributes, the former names of `workerMatchedSourceType` and
`workerFinalSourceType` in [Resource Timing](https://w3c.github.io/resource-timing/), which Chromium still implements and the
web-platform-tests test. Use the standard `WorkerMatchedSourceType` and `WorkerFinalSourceType`, which have the same values.

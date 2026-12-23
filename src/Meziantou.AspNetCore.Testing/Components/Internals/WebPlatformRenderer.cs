using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.Logging;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>An interactive renderer whose output is the DOM of a WebPlatform document.</summary>
internal sealed class WebPlatformRenderer : Renderer
{
    private readonly EventLoopDispatcher _dispatcher;
    private readonly PendingWork _pendingWork;
    private readonly IReadOnlyDictionary<string, Func<Event, EventArgs>> _customEventArgs;
    private readonly Func<IComponent, bool>? _isLongRunningComponent;
    private readonly Dictionary<int, int> _renderCounts = [];
    private bool _isApplyingBatch;

    public WebPlatformRenderer(IServiceProvider serviceProvider, ILoggerFactory loggerFactory, EventLoopDispatcher dispatcher, PendingWork pendingWork, Document document, ComponentTestHostOptions options)
        : base(serviceProvider, loggerFactory)
    {
        _dispatcher = dispatcher;
        _pendingWork = pendingWork;
        _customEventArgs = options.CustomEventArgs.AsReadOnly();
        _isLongRunningComponent = options.IsLongRunningComponent;
        EventDelegator = new EventDelegator(document, DispatchDomEvent);
        Applier = new DomBatchApplier(document, EventDelegator);
    }

    public override Dispatcher Dispatcher => _dispatcher;

    public EventDelegator EventDelegator { get; }

    public DomBatchApplier Applier { get; }

    protected override RendererInfo RendererInfo { get; } = new RendererInfo("WebPlatform", isInteractive: true);

    public int GetRenderCount(int componentId) => _renderCounts.GetValueOrDefault(componentId);

    public new int AssignRootComponentId(IComponent component) => base.AssignRootComponentId(component);

    public IComponent CreateComponent(Type componentType) => InstantiateComponent(componentType);

    public void SetElementReferenceContext(ElementReferenceContext context) => ElementReferenceContext = context;

    // The task completes with the lifecycle methods of the component and of its descendants: they are tracked one by one
    // (see AddPendingTask), as some of them may never complete
    public void RenderRoot(int componentId, ParameterView parameters) => _ = _pendingWork.Observe(RenderRootComponentAsync(componentId, parameters));

    public new void RemoveRootComponent(int componentId)
    {
        base.RemoveRootComponent(componentId);
        Applier.DetachRootComponent(componentId);
    }

    public new ArrayRange<RenderTreeFrame> GetCurrentRenderTreeFrames(int componentId) => base.GetCurrentRenderTreeFrames(componentId);

    protected override void HandleException(Exception exception) => _pendingWork.ReportException(exception);

    protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
    {
        var updatedComponents = renderBatch.UpdatedComponents;
        for (var i = 0; i < updatedComponents.Count; i++)
        {
            var componentId = updatedComponents.Array[i].ComponentId;
            _renderCounts[componentId] = _renderCounts.GetValueOrDefault(componentId) + 1;
        }

        _isApplyingBatch = true;
        try
        {
            Applier.ApplyBatch(renderBatch);
        }
        finally
        {
            _isApplyingBatch = false;
        }

        return Task.CompletedTask;
    }

    // The components with a render mode are interactive: they are rendered by this renderer
    protected override IComponent ResolveComponentForRenderMode(Type componentType, int? parentComponentId, IComponentActivator componentActivator, IComponentRenderMode renderMode)
        => componentActivator.CreateInstance(componentType);

    protected override void AddPendingTask(ComponentState? componentState, Task task)
    {
        // The tasks of the event handlers are also tracked by DispatchDomEvent: an action waits for its event handlers, even
        // when the lifecycle methods of the component never complete
        if (componentState is null)
        {
            _pendingWork.Track(task, "a component");
        }
        else if (_isLongRunningComponent?.Invoke(componentState.Component) != true)
        {
            _pendingWork.Track(task, $"the component '{componentState.Component.GetType().Name}'");
        }

        base.AddPendingTask(componentState, task);
    }

    private void DispatchDomEvent(ulong eventHandlerId, EventFieldInfo? fieldInfo, Event domEvent, Element element)
    {
        // The DOM events are dispatched synchronously by the input of the test or by the scripts: the handler runs on
        // the event loop, and its render batch is applied before the default action of the event
        using var scope = _dispatcher.Enter();
        Type eventArgsType;
        try
        {
            eventArgsType = GetEventArgsType(eventHandlerId);
        }
        catch (ArgumentException)
        {
            // The handler was removed by a previous handler of the same event
            return;
        }

        EventArgs eventArgs;
        try
        {
            eventArgs = EventArgsFactory.Create(domEvent, eventArgsType, _customEventArgs);
        }
        catch (Exception ex)
        {
            _pendingWork.ReportException(ex);
            return;
        }

        // The changes of the DOM raise events too (an element that is removed loses the focus): the renderer cannot run a
        // handler before the end of the batch
        if (_isApplyingBatch)
        {
            _dispatcher.Post(() =>
            {
                try
                {
                    _ = GetEventArgsType(eventHandlerId);
                }
                catch (ArgumentException)
                {
                    // The handler was removed by the batch
                    return;
                }

                Dispatch();
            });
            return;
        }

        Dispatch();

        void Dispatch() => _pendingWork.Track(DispatchEventAsync(eventHandlerId, fieldInfo, eventArgs), $"a handler of the event '{domEvent.Type}'");
    }
}

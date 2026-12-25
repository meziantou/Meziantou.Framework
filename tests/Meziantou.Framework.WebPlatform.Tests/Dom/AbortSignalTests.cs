using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

/// <summary>https://dom.spec.whatwg.org/#abort-signal-garbage-collection: source signals and dependent signals are weak sets.</summary>
public sealed class AbortSignalTests
{
    [Fact]
    public void Any_DependentSignalDoesNotKeepItsSourceSignalAlive()
    {
        var (dependentSignal, sourceSignal) = CreateDependentSignalOfCollectableSource();
        CollectGarbage();

        Assert.False(sourceSignal.TryGetTarget(out _));
        Assert.False(dependentSignal.Aborted);
        GC.KeepAlive(dependentSignal);
    }

    [Fact]
    public void Any_SourceSignalDoesNotKeepADependentSignalWithoutListenersAlive()
    {
        var controller = new AbortController();
        var dependentSignal = CreateDependentSignal(controller.Signal, onAbort: null);
        CollectGarbage();

        Assert.False(dependentSignal.TryGetTarget(out _));
        controller.Abort();
    }

    [Fact]
    public void Any_SourceSignalKeepsADependentSignalWithAbortListenersAlive()
    {
        var log = new List<string>();
        var controller = new AbortController();
        var dependentSignal = CreateDependentSignal(controller.Signal, _ => log.Add("abort"));
        CollectGarbage();

        Assert.True(dependentSignal.TryGetTarget(out _));
        controller.Abort("reason");
        Assert.Equal(["abort"], log);
    }

    [Fact]
    public void Any_SourceSignalKeepsADependentSignalWithAbortAlgorithmsAlive()
    {
        var log = new List<string>();
        var controller = new AbortController();
        var dependentSignal = CreateDependentSignalWithAbortAlgorithm(controller.Signal, () => log.Add("algorithm"));
        CollectGarbage();

        Assert.True(dependentSignal.TryGetTarget(out _));
        controller.Abort();
        Assert.Equal(["algorithm"], log);
    }

    [Fact]
    public void Any_DependentSignalIsCollectableOnceItsAbortListenerIsRemoved()
    {
        var controller = new AbortController();
        var dependentSignal = CreateDependentSignalWithRemovedListener(controller.Signal);
        CollectGarbage();

        Assert.False(dependentSignal.TryGetTarget(out _));
        GC.KeepAlive(controller);
    }

    [Fact]
    public void Any_AbortedDependentSignalIsReleasedByItsOtherSourceSignals()
    {
        var controller1 = new AbortController();
        var controller2 = new AbortController();
        var dependentSignal = CreateDependentSignal([controller1.Signal, controller2.Signal], _ => { });
        controller1.Abort();
        CollectGarbage();

        Assert.False(dependentSignal.TryGetTarget(out _));
        GC.KeepAlive(controller2);
    }

    [Fact]
    public void Any_DependentOfADependentSignalUsesTheLiveSourceSignals()
    {
        var log = new List<string>();
        var controller = new AbortController();
        var dependentSignal = AbortSignal.Any([controller.Signal]);
        var signal = AbortSignal.Any([dependentSignal]);
        signal.AddEventListener("abort", _ => log.Add("abort"));

        controller.Abort("reason");
        Assert.True(dependentSignal.Aborted);
        Assert.Equal("reason", signal.Reason);
        Assert.Equal(["abort"], log);
    }

    [Fact]
    public void Any_ManyCollectedDependentSignalsStillAbortTheLiveOnes()
    {
        var log = new List<string>();
        var controller = new AbortController();
        for (var i = 0; i < 1000; i++)
        {
            _ = AbortSignal.Any([controller.Signal]);
        }

        var signal = AbortSignal.Any([controller.Signal]);
        signal.AddEventListener("abort", _ => log.Add("abort"));
        CollectGarbage();
        for (var i = 0; i < 1000; i++)
        {
            _ = AbortSignal.Any([controller.Signal]);
        }

        controller.Abort();
        Assert.Equal(["abort"], log);
    }

    private static void CollectGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    [Fact]
    public void RemovedListener_IsNotKeptByItsSignal()
    {
        var document = HtmlDocumentParser.ParseDocument("");
        var controller = new AbortController();
        var element = CreateElementWithRemovedListener(document, controller.Signal);
        CollectGarbage();
        Assert.False(element.TryGetTarget(out _));
        controller.Abort();
    }

    [Fact]
    public void AbortAlgorithms_RemovedAlgorithmsDoNotRun()
    {
        var controller = new AbortController();
        var log = new List<int>();
        var algorithms = new List<AbortSignal.AbortAlgorithm>();
        for (var i = 0; i < 6; i++)
        {
            var id = i;
            algorithms.Add(controller.Signal.AddAbortAlgorithm(() =>
            {
                log.Add(id);

                // An algorithm that already runs, or that another one removes
                algorithms[id].Remove();
            })!);
        }

        algorithms[0].Remove();
        algorithms[3].Remove();
        algorithms[3].Remove();
        algorithms[5].Remove();
        controller.Abort();
        Assert.Equal([1, 2, 4], log);
        Assert.Null(controller.Signal.AddAbortAlgorithm(() => log.Add(6)));
        Assert.Equal([1, 2, 4], log);
    }

    [Fact]
    public void ManyListeners_AddedRemovedAndDispatched()
    {
        // The list of the listeners is not copied for each listener
        const int Count = 16_000;
        var target = new EventTarget();
        var log = new List<int>();
        var listeners = Enumerable.Range(0, Count).Select(i => (Action<Event>)(_ => log.Add(i))).ToArray();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        foreach (var listener in listeners)
        {
            target.AddEventListener("x", listener);
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 10_000_000);
        target.DispatchEvent(new Event("x"));
        Assert.Equal(Enumerable.Range(0, Count), log);

        allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Count; i++)
        {
            if (i % 1000 != 1)
            {
                target.RemoveEventListener("x", listeners[i]);
            }
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 10_000_000);
        log.Clear();
        target.DispatchEvent(new Event("x"));
        Assert.Equal(Enumerable.Range(0, Count / 1000).Select(i => (i * 1000) + 1), log);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(17)]
    [InlineData(40)]
    public void Listeners_AddedAndRemovedDuringADispatch(int count)
    {
        // The listeners added during a dispatch are not called, and the removed ones neither
        var target = new EventTarget();
        var log = new List<int>();
        var listeners = new Action<Event>[count];
        var addedCount = 0;
        for (var i = 0; i < count; i++)
        {
            var id = i;
            listeners[i] = _ =>
            {
                log.Add(id);
                for (var j = 0; j < 3; j++)
                {
                    var added = 1000 + addedCount++;
                    target.AddEventListener("x", _ => log.Add(added));
                }

                if (id + 1 < count)
                {
                    target.RemoveEventListener("x", listeners[id + 1]);
                }
            };
            target.AddEventListener("x", listeners[i]);
        }

        target.DispatchEvent(new Event("x"));
        var remaining = Enumerable.Range(0, count).Where(i => i % 2 == 0).ToArray();
        Assert.Equal(remaining, log);

        log.Clear();
        var expectedAdded = Enumerable.Range(1000, addedCount).ToArray();
        target.DispatchEvent(new Event("x"));
        Assert.Equal([.. remaining, .. expectedAdded], log);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> CreateElementWithRemovedListener(Document document, AbortSignal signal)
    {
        var element = document.CreateElement("div");
        Action<Event> listener = _ => { };
        element.AddEventListener("x", listener, new AddEventListenerOptions { Signal = signal });
        element.RemoveEventListener("x", listener);
        element.AddEventListener("x", listener, new AddEventListenerOptions { Signal = signal, Once = true });
        element.DispatchEvent(new Event("x"));
        return new WeakReference<Element>(element);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (AbortSignal DependentSignal, WeakReference<AbortSignal> SourceSignal) CreateDependentSignalOfCollectableSource()
    {
        var controller = new AbortController();
        return (AbortSignal.Any([controller.Signal]), new WeakReference<AbortSignal>(controller.Signal));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<AbortSignal> CreateDependentSignal(AbortSignal sourceSignal, Action<Event>? onAbort) => CreateDependentSignal([sourceSignal], onAbort);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<AbortSignal> CreateDependentSignal(AbortSignal[] sourceSignals, Action<Event>? onAbort)
    {
        var signal = AbortSignal.Any(sourceSignals);
        if (onAbort is not null)
        {
            signal.AddEventListener("abort", onAbort);
        }

        return new WeakReference<AbortSignal>(signal);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<AbortSignal> CreateDependentSignalWithAbortAlgorithm(AbortSignal sourceSignal, Action algorithm)
    {
        var signal = AbortSignal.Any([sourceSignal]);
        signal.AddAbortAlgorithm(algorithm);
        return new WeakReference<AbortSignal>(signal);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<AbortSignal> CreateDependentSignalWithRemovedListener(AbortSignal sourceSignal)
    {
        var signal = AbortSignal.Any([sourceSignal]);
        Action<Event> listener = _ => { };
        signal.AddEventListener("abort", listener);
        signal.RemoveEventListener("abort", listener);
        return new WeakReference<AbortSignal>(signal);
    }
}

using Meziantou.Framework.Collections;

namespace Meziantou.Framework.Tests.Collections;

public sealed class DoubleEndedQueueTests
{
    [Fact]
    public void DoesNotAllocateBeforeFirstAdd()
    {
        var list = new DoubleEndedQueue<int>(3);
        var field = typeof(DoubleEndedQueue<int>).GetField("_items", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.Null(field.GetValue(list));

        list.AddLast(1);
        Assert.NotNull(field.GetValue(list));
    }

    [Fact]
    public void AddFirstAndAddLast()
    {
        var list = new DoubleEndedQueue<int>(3);
        list.AddFirst(2);
        list.AddFirst(1);
        list.AddLast(3);

        Assert.Equal([1, 2, 3], list);
        Assert.HasCount(3, list);
    }

    [Fact]
    public void RemoveFromBothEnds()
    {
        var list = new DoubleEndedQueue<int>(3);
        list.AddLast(1);
        list.AddLast(2);
        list.AddLast(3);

        Assert.Equal(1, list.RemoveFirst());
        Assert.Equal(3, list.RemoveLast());
        Assert.Equal([2], list);
    }

    [Fact]
    public void ResizeOnAddLast()
    {
        var list = new DoubleEndedQueue<int>(2);
        list.AddLast(1);
        list.AddLast(2);
        list.AddLast(3);
        list.AddLast(4);

        Assert.Equal([1, 2, 3, 4], list);
    }

    [Fact]
    public void ResizeOnAddFirst()
    {
        var list = new DoubleEndedQueue<int>(2);
        list.AddLast(1);
        list.AddLast(2);
        list.AddFirst(0);
        list.AddFirst(-1);

        Assert.Equal([-1, 0, 1, 2], list);
    }

    [Fact]
    public void IndexerWithWrappedStorage()
    {
        var list = new DoubleEndedQueue<int>(3);
        list.AddLast(1);
        list.AddLast(2);
        list.AddLast(3);
        list.RemoveFirst();
        list.AddLast(4);

        Assert.Equal(2, list[0]);
        Assert.Equal(3, list[1]);
        Assert.Equal(4, list[2]);
    }

    [Fact]
    public void ContainsAndIndexOf()
    {
        var list = new DoubleEndedQueue<int>(3);
        list.AddLast(10);
        list.AddLast(20);
        list.AddLast(30);
        list.RemoveFirst();
        list.AddLast(40);

        Assert.Contains(30, list);
        Assert.Equal(1, list.IndexOf(30));
        Assert.DoesNotContain(10, list);
        Assert.Equal(-1, list.IndexOf(10));
    }

    [Fact]
    public void CopyToWithOffset()
    {
        var list = new DoubleEndedQueue<int>(3);
        list.AddLast(1);
        list.AddLast(2);
        list.AddLast(3);
        list.RemoveFirst();
        list.AddLast(4);

        var array = new[] { -1, -1, -1, -1, -1, -1, };
        list.CopyTo(array, 2);

        Assert.Equal([-1, -1, 2, 3, 4, -1], array);
    }

    [Fact]
    public void CopyToThrowsWhenArrayTooSmall()
    {
        var list = new DoubleEndedQueue<int>(2);
        list.AddLast(1);
        list.AddLast(2);

        Assert.Throws<ArgumentException>(() => list.CopyTo(new int[1], 0));
    }

    [Fact]
    public void ClearRemovesItems()
    {
        var list = new DoubleEndedQueue<int>(3);
        list.AddLast(1);
        list.AddLast(2);
        list.Clear();

        Assert.Empty(list);

        list.AddFirst(3);
        Assert.Equal([3], list);
    }

    [Fact]
    public void RemoveFirstThrowsWhenEmpty()
    {
        var list = new DoubleEndedQueue<int>(1);
        Assert.Throws<InvalidOperationException>(() => list.RemoveFirst());
    }

    [Fact]
    public void RemoveLastThrowsWhenEmpty()
    {
        var list = new DoubleEndedQueue<int>(1);
        Assert.Throws<InvalidOperationException>(() => list.RemoveLast());
    }

    [Fact]
    public void ICollectionRemoveThrowsNotSupportedException()
    {
        ICollection<int> list = new DoubleEndedQueue<int>(1);
        list.Add(1);

        Assert.Throws<NotSupportedException>(() => list.Remove(1));
    }

    [Fact]
    public void EnumeratorIteratesInOrder()
    {
        var list = new DoubleEndedQueue<int>(3);
        list.AddLast(1);
        list.AddLast(2);
        list.AddLast(3);
        list.RemoveFirst();
        list.AddLast(4);

        Assert.Equal([2, 3, 4], list.ToArray());
    }

    [Fact]
    public void EnumeratorModificationThrowsException()
    {
        var list = new DoubleEndedQueue<int>(3);
        list.AddLast(1);
        list.AddLast(2);

        var enumerator = list.GetEnumerator();
        enumerator.MoveNext();
        list.AddLast(3);

        Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
    }

    [Fact]
    public void EnumeratorCurrentBeforeMoveNextThrowsException()
    {
        var list = new DoubleEndedQueue<int>(1);
        list.AddLast(1);

        var enumerator = (System.Collections.IEnumerator)list.GetEnumerator();

        Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);
    }

    [Fact]
    public void EnumeratorCurrentAfterEndThrowsException()
    {
        var list = new DoubleEndedQueue<int>(1);
        list.AddLast(1);

        var enumerator = (System.Collections.IEnumerator)list.GetEnumerator();
        while (enumerator.MoveNext()) { }

        Assert.Throws<InvalidOperationException>(() => _ = enumerator.Current);
    }

    [Fact]
    public void Documentation_Usage()
    {
        #region DoubleEndedQueue_Usage
        var queue = new DoubleEndedQueue<string>(capacity: 4); // Grows when needed
        queue.AddLast("b");
        queue.AddLast("c");
        queue.AddFirst("a");

        Assert.Equal(["a", "b", "c"], queue);
        Assert.Equal("c", queue[2]);
        Assert.Equal("a", queue.RemoveFirst());
        Assert.Equal("c", queue.RemoveLast());
        #endregion
    }

    [Fact]
    public void AgreesWithALinkedList()
    {
        var queue = new DoubleEndedQueue<string?>(capacity: 1);
        var expected = new LinkedList<string?>();
        var state = 42u;
        for (var i = 0; i < 5_000; i++)
        {
            state = (state * 1_664_525u) + 1_013_904_223u;
            var operation = (state >> 8) % 8;
            var value = ((state >> 16) % 10) switch { 0 => null, var number => number.ToString(CultureInfo.InvariantCulture) };
            switch (operation)
            {
                case 0 or 1 or 2:
                    queue.AddFirst(value);
                    expected.AddFirst(value);
                    break;
                case 3 or 4:
                    queue.AddLast(value);
                    expected.AddLast(value);
                    break;
                case 5 when expected.Count > 0:
                    Assert.Equal(expected.First!.Value, queue.RemoveFirst());
                    expected.RemoveFirst();
                    break;
                case 6 when expected.Count > 0:
                    Assert.Equal(expected.Last!.Value, queue.RemoveLast());
                    expected.RemoveLast();
                    break;
                case 7 when i % 500 < 10:
                    queue.Clear();
                    expected.Clear();
                    break;
            }

            var items = expected.ToList();
            Assert.HasCount(items.Count, queue);
            Assert.Equal(items.IndexOf(value), queue.IndexOf(value));
            if (i % 50 is 0)
            {
                Assert.Equal(items, queue);
                var copy = new string?[items.Count + 1];
                queue.CopyTo(copy, 1);
                Assert.Equal(items, copy.Skip(1));
                Assert.Equal(items, Enumerable.Range(0, items.Count).Select(index => queue[index]));
            }
        }
    }
}

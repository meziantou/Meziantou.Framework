using System.Collections;
using System.Collections.Immutable;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

/// <summary>Visits an object, the values of its public properties, and the items of its collections, recursively. Each object is visited once.</summary>
public abstract class ObjectGraphVisitor
{
    private static readonly ConditionalWeakTable<Type, PropertyInfo[]> PropertiesCache = new();

    /// <summary>
    /// Gets the maximum number of nested objects. The default value is 2,000,000.
    /// </summary>
    /// <remarks>A property that returns a new object each time, whose type has the same property, makes a graph without end: the limit stops the visit with an exception.</remarks>
    protected virtual int MaxDepth => 2_000_000;

    /// <summary>Visits an object and all the objects it references.</summary>
    /// <param name="obj">The root of the graph.</param>
    /// <exception cref="InvalidOperationException">The graph has more than <see cref="MaxDepth"/> nested objects.</exception>
    [RequiresUnreferencedCode("ObjectGraphVisitor uses reflection")]
    public void Visit(object? obj)
    {
        // An explicit stack instead of recursive calls: a deep graph, such as a linked list, would end the process with a stack overflow
        var stack = new Stack<Frame>();
        var maxDepth = MaxDepth;

        // Reference identity is what breaks cycles. The default comparer uses the objects' own
        // Equals/GetHashCode, which makes distinct but equal instances look already visited.
        var visitedObjects = new HashSet<object>(ReferenceEqualityComparer.Instance);

        // The value types being visited
        var valueTypePath = new HashSet<object>();

        try
        {
            VisitObject(obj);
            while (stack.Count > 0)
            {
                var frame = stack.Peek();
                if (frame.TryGetNextValue(this, out var value))
                {
                    VisitObject(value);
                }
                else
                {
                    stack.Pop();
                    frame.DisposeEnumerator();
                    if (frame.IsValueType)
                    {
                        valueTypePath.Remove(frame.Instance);
                    }
                }
            }
        }
        finally
        {
            // An exception stopped the visit
            while (stack.TryPop(out var frame))
            {
                frame.DisposeEnumerator();
            }
        }

        void VisitObject(object? instance)
        {
            if (instance is null)
                return;

            var type = instance.GetType();
            var isValueType = type.IsValueType;
            if (isValueType)
            {
                // Value types are boxed into a new object every time they are read, so the reference set cannot detect a
                // repeat. Stop when the same value is already being visited, such as a property that returns its own instance.
                if (valueTypePath.Contains(instance))
                    return;
            }
            else if (!visitedObjects.Add(instance))
            {
                return;
            }

            VisitValue(instance);

            if (IsLeafType(type) || IsDefaultImmutableArray(type, instance))
                return;

            if (stack.Count >= maxDepth)
                throw new InvalidOperationException($"The graph has more than {maxDepth.ToString(CultureInfo.InvariantCulture)} nested objects. A property may return a new object each time, such as '{type}'.");

            if (isValueType)
            {
                valueTypePath.Add(instance);
            }

            stack.Push(new Frame(instance, GetReadableProperties(type), isValueType));
        }
    }

    // Values whose properties only describe the value itself, such as DateTime.Date that returns another DateTime
    private static bool IsLeafType(Type type)
    {
        return type.IsPrimitive
            || type.IsEnum
            || type == typeof(decimal)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(TimeSpan)
            || type == typeof(DateOnly)
            || type == typeof(TimeOnly)
            || type == typeof(Guid)
            || typeof(Uri).IsAssignableFrom(type)
            || typeof(IPAddress).IsAssignableFrom(type)
            || typeof(Type).IsAssignableFrom(type)
            || typeof(FileSystemInfo).IsAssignableFrom(type);
    }

    // The properties and the enumerator of a default ImmutableArray<T> throw
    [RequiresUnreferencedCode("ObjectGraphVisitor uses reflection")]
    private static bool IsDefaultImmutableArray(Type type, object instance)
    {
        return type.IsGenericType
            && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>)
            && type.GetProperty(nameof(ImmutableArray<>.IsDefault))!.GetValue(instance) is true;
    }

    [RequiresUnreferencedCode("ObjectGraphVisitor uses reflection")]
    private static PropertyInfo[] GetReadableProperties(Type type)
    {
        return PropertiesCache.GetValue(type, visitedType => visitedType
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(prop => prop.CanRead && prop.GetIndexParameters().Length is 0 && CanBeBoxed(prop.PropertyType))
            .ToArray());

        // Reflection cannot return a ref struct nor a pointer. For a property that returns by reference, it returns the referenced value.
        static bool CanBeBoxed(Type type)
        {
            if (type.IsByRef)
            {
                type = type.GetElementType()!;
            }

            return !type.IsByRefLike && !type.IsPointer && !type.IsFunctionPointer;
        }
    }

    /// <summary>Called for each property, before its value is visited.</summary>
    /// <param name="parentInstance">The object that has the property.</param>
    /// <param name="property">The property.</param>
    /// <param name="propertyValue">The value of the property.</param>
    protected virtual void VisitProperty(object parentInstance, PropertyInfo property, object? propertyValue)
    {
    }

    /// <summary>Called for each object of the graph: the root, the values of the properties, and the items of the collections.</summary>
    /// <param name="value">The object.</param>
    protected virtual void VisitValue(object value)
    {
    }

    /// <summary>
    /// Called when a property throws. The default implementation does nothing: the property is skipped, and the visit continues.
    /// Throw an exception to stop the visit.
    /// </summary>
    /// <param name="parentInstance">The object that has the property.</param>
    /// <param name="property">The property that throws.</param>
    /// <param name="exception">The exception thrown by the property.</param>
    protected virtual void OnPropertyError(object parentInstance, PropertyInfo property, Exception exception)
    {
    }

    /// <summary>An object being visited: the values of its properties, then its items.</summary>
    private sealed class Frame(object instance, PropertyInfo[] properties, bool isValueType)
    {
        private int _propertyIndex;
        private IEnumerator? _enumerator;

        public object Instance { get; } = instance;

        public bool IsValueType { get; } = isValueType;

        public bool TryGetNextValue(ObjectGraphVisitor visitor, out object? value)
        {
            while (_propertyIndex < properties.Length)
            {
                var property = properties[_propertyIndex];
                _propertyIndex++;
                try
                {
                    value = property.GetValue(Instance, BindingFlags.DoNotWrapExceptions, binder: null, index: null, culture: null);
                }
                catch (Exception ex)
                {
                    visitor.OnPropertyError(Instance, property, ex);
                    continue;
                }

                visitor.VisitProperty(Instance, property, value);
                return true;
            }

            if (Instance is not string and IEnumerable enumerable)
            {
                _enumerator ??= enumerable.GetEnumerator();
                if (_enumerator.MoveNext())
                {
                    value = _enumerator.Current;
                    return true;
                }
            }

            value = null;
            return false;
        }

        public void DisposeEnumerator() => (_enumerator as IDisposable)?.Dispose();
    }
}

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>
/// The binary form of a value serialized for storage (https://html.spec.whatwg.org/multipage/structured-data.html#structuredserializeforstorage),
/// e.g. the value of an IndexedDB record: the engine-independent records of <see cref="AgentSerializedValue"/> (the
/// serialized platform objects included, e.g. the bytes of a <see cref="Blob"/>), so that the value can be stored by a
/// backend and deserialized by any realm later.
/// </summary>
/// <remarks>
/// The format starts with a version byte. A value is a tag followed by its data; the objects (records, arrays, byte arrays
/// and platform objects) are numbered in the order of their first occurrence, and the next occurrences are references to
/// their number, so that the shared and the cyclic references are kept.
/// <para>
/// The version 1 holds the records of the structured clone helper, or a primitive. The version 2 holds a common value (see
/// <see cref="SerializedCommonObject"/>): its objects are the dates, the ordinary objects and the arrays.
/// </para>
/// </remarks>
internal static class StructuredValueEncoding
{
    private const byte RecordVersion = 1;
    private const byte CommonValueVersion = 2;

    /// <summary>
    /// The number of arrays that can be nested in each other without a record between them, in the values that are decoded. The
    /// values of the pages have a few of them: each array of the page is in a record.
    /// </summary>
    private const int MaxArrayDepth = 10_000;

    private enum Tag : byte
    {
        Undefined,
        Null,
        False,
        True,
        Number,
        String,
        BigInt,
        Bytes,
        Array,
        Record,
        Platform,
        Reference,
    }

    /// <summary>The tags of the version 2. No tag is 0.</summary>
    private enum CommonTag : byte
    {
        Undefined = 1,
        Null,
        False,
        True,
        Number,
        String,
        BigInt,
        Date,

        /// <summary>The number of properties, then the name and the value of each one.</summary>
        Object,

        /// <summary>An array that has no hole and no other property: its length, then its elements.</summary>
        Elements,

        /// <summary>Another array: its length, then its properties as the ones of an object.</summary>
        Array,

        /// <summary>The number of an object that precedes.</summary>
        Reference,
    }

    private enum PlatformTag : byte
    {
        Blob,
        File,
        FileList,
        DomException,
        QuotaExceededError,
        DomPointReadOnly,
        DomPoint,
        DomRectReadOnly,
        DomRect,
        DomQuad,
        DomMatrixReadOnly,
        DomMatrix,
        ImageData,
        FileSystemHandle,
    }

    /// <summary>Encodes a value serialized for storage by a script engine (an <see cref="AgentSerializedValue"/>).</summary>
    /// <exception cref="DomException">A <c>DataCloneError</c> when the value has a platform object that cannot be stored.</exception>
    public static byte[] Encode(AgentSerializedValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var writer = new Writer();
        if (value.Root is SerializedCommonObject commonObject)
        {
            writer.Buffer.WriteByte(CommonValueVersion);
            writer.WriteCommonValue(commonObject);
        }
        else
        {
            writer.Buffer.WriteByte(RecordVersion);
            writer.Write(value.Root);
        }

        return writer.Buffer.ToArray();
    }

    /// <summary>Decodes a value encoded by <see cref="Encode"/>.</summary>
    /// <exception cref="FormatException">The bytes are not an encoded value.</exception>
    public static AgentSerializedValue Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || bytes[0] is not (RecordVersion or CommonValueVersion))
            throw new FormatException("The value has an unsupported format");

        var reader = new Reader(bytes[1..].ToArray());
        var root = bytes[0] == CommonValueVersion ? reader.ReadCommonValue() : reader.Read();
        if (reader.Position != reader.Length)
            throw new FormatException("The value has trailing bytes");

        return new AgentSerializedValue(root);
    }

    private sealed class Writer
    {
        private Dictionary<object, int>? _objects;

        public MemoryStream Buffer { get; } = new();

        // The arrays and the records being written, the innermost last: a value nested deeply does not need a deep call stack
        private Stack<IEnumerator<KeyValuePair<string?, object?>>>? _containers;

        /// <summary>
        /// Writes a common value. The objects are numbered as the other version does, but only the shared ones are remembered.
        /// </summary>
        public void WriteCommonValue(SerializedCommonObject root)
        {
            var containers = new Stack<(SerializedProperties Node, int Index)>();
            var objectCount = 0;
            WriteCommonItem(root, containers, ref objectCount);
            while (containers.TryPop(out var item))
            {
                var (node, index) = item;
                while (index < node.Values.Length)
                {
                    if (node.Names is { } names)
                    {
                        WriteString(names[index]);
                    }

                    var value = node.Values[index];
                    index++;
                    if (value is SerializedProperties)
                    {
                        // The properties of the value are written before the next ones of the node
                        containers.Push((node, index));
                        var depth = containers.Count;
                        WriteCommonItem(value, containers, ref objectCount);
                        if (containers.Count > depth)
                            break;

                        containers.Pop();
                    }
                    else
                    {
                        WriteCommonItem(value, containers, ref objectCount);
                    }
                }
            }
        }

        private void WriteCommonItem(object? value, Stack<(SerializedProperties Node, int Index)> containers, ref int objectCount)
        {
            switch (value)
            {
                case null:
                    WriteTag(CommonTag.Null);
                    return;
                case UndefinedValue:
                    WriteTag(CommonTag.Undefined);
                    return;
                case bool boolean:
                    WriteTag(boolean ? CommonTag.True : CommonTag.False);
                    return;
                case double number:
                    WriteTag(CommonTag.Number);
                    WriteDouble(number);
                    return;
                case string text:
                    WriteTag(CommonTag.String);
                    WriteString(text);
                    return;
                case BigInteger bigInt:
                    WriteTag(CommonTag.BigInt);
                    WriteBytes(bigInt.ToByteArray());
                    return;
            }

            if (value is not SerializedCommonObject node)
                throw new DomException($"An object of type '{value.GetType().Name}' could not be stored", "DataCloneError");

            if (node.IsShared)
            {
                _objects ??= new(ReferenceEqualityComparer.Instance);
                if (!_objects.TryAdd(node, objectCount))
                {
                    WriteTag(CommonTag.Reference);
                    WriteLength(_objects[node]);
                    return;
                }
            }

            objectCount++;
            switch (node)
            {
                case SerializedDate date:
                    WriteTag(CommonTag.Date);
                    WriteDouble(date.TimeValue);
                    return;
                case SerializedProperties { IsArray: false } properties:
                    WriteTag(CommonTag.Object);
                    WriteLength(properties.Values.Length);
                    containers.Push((properties, 0));
                    return;
                case SerializedProperties { Names: null } elements:
                    WriteTag(CommonTag.Elements);
                    WriteLength(elements.Values.Length);
                    containers.Push((elements, 0));
                    return;
                default:
                    var array = (SerializedProperties)node;
                    WriteTag(CommonTag.Array);
                    WriteDouble(array.Length);
                    WriteLength(array.Values.Length);
                    containers.Push((array, 0));
                    return;
            }
        }

        public void Write(object? root)
        {
            _containers = new();
            WriteItem(root);
            while (_containers.TryPeek(out var container))
            {
                if (!container.MoveNext())
                {
                    _containers.Pop();
                    continue;
                }

                var (key, value) = container.Current;
                if (key is not null)
                {
                    WriteString(key);
                }

                WriteItem(value);
            }
        }

        private void WriteItem(object? value)
        {
            switch (value)
            {
                case null:
                    WriteTag(Tag.Null);
                    return;
                case UndefinedValue:
                    WriteTag(Tag.Undefined);
                    return;
                case bool boolean:
                    WriteTag(boolean ? Tag.True : Tag.False);
                    return;
                case double number:
                    WriteTag(Tag.Number);
                    WriteDouble(number);
                    return;
                case string text:
                    WriteTag(Tag.String);
                    WriteString(text);
                    return;
                case BigInteger bigInt:
                    WriteTag(Tag.BigInt);
                    WriteBytes(bigInt.ToByteArray());
                    return;
            }

            _objects ??= new(ReferenceEqualityComparer.Instance);
            if (_objects.TryGetValue(value, out var index))
            {
                WriteTag(Tag.Reference);
                WriteLength(index);
                return;
            }

            _objects.Add(value, _objects.Count);
            switch (value)
            {
                case byte[] bytes:
                    WriteTag(Tag.Bytes);
                    WriteBytes(bytes);
                    break;
                case object?[] items:
                    WriteTag(Tag.Array);
                    WriteLength(items.Length);
                    _containers!.Push(items.Select(item => new KeyValuePair<string?, object?>(null, item)).GetEnumerator());
                    break;
                case ExportedRecord record:
                    WriteTag(Tag.Record);
                    WriteLength(record.Fields.Count);
                    _containers!.Push(record.Fields.Select(field => new KeyValuePair<string?, object?>(field.Key, field.Value)).GetEnumerator());
                    break;
                case ExportedPlatformObject platformObject:
                    WriteTag(Tag.Platform);
                    WritePlatformObject(platformObject.Value);
                    break;
                default:
                    throw new DomException($"An object of type '{value.GetType().Name}' could not be stored", "DataCloneError");
            }
        }

        private void WritePlatformObject(object? value)
        {
            switch (value)
            {
                case SerializedFileSystemHandle fileSystemHandle:
                    // https://fs.spec.whatwg.org/#filesystemhandle-serialization-steps: the origin and the locator
                    WritePlatformTag(PlatformTag.FileSystemHandle);
                    WriteString(fileSystemHandle.SettingsOrigin);
                    WriteString(fileSystemHandle.Origin);
                    Buffer.WriteByte((byte)fileSystemHandle.Kind);
                    WriteDouble(fileSystemHandle.Path.Count);
                    foreach (var name in fileSystemHandle.Path)
                    {
                        WriteString(name);
                    }

                    break;
                case Dom.FileApi.File file:
                    WritePlatformTag(PlatformTag.File);
                    WriteBytes(file.Data.Span);
                    WriteString(file.Type);
                    WriteString(file.Name);
                    WriteDouble(file.LastModified);
                    break;
                case Blob blob:
                    WritePlatformTag(PlatformTag.Blob);
                    WriteBytes(blob.Data.Span);
                    WriteString(blob.Type);
                    break;
                case FileList files:
                    WritePlatformTag(PlatformTag.FileList);
                    WriteLength((int)files.Length);
                    for (var i = 0u; i < files.Length; i++)
                    {
                        WritePlatformObject(files.Item(i));
                    }

                    break;
                case QuotaExceededError quotaExceededError:
                    WritePlatformTag(PlatformTag.QuotaExceededError);
                    WriteString(quotaExceededError.Message);
                    WriteNullableDouble(quotaExceededError.Quota);
                    WriteNullableDouble(quotaExceededError.Requested);
                    break;
                case DomException exception:
                    WritePlatformTag(PlatformTag.DomException);
                    WriteString(exception.Message);
                    WriteString(exception.Name);
                    break;
                case DomPointReadOnly point:
                    WritePlatformTag(point is DomPoint ? PlatformTag.DomPoint : PlatformTag.DomPointReadOnly);
                    WritePoint(point);
                    break;
                case DomRectReadOnly rect:
                    WritePlatformTag(rect is DomRect ? PlatformTag.DomRect : PlatformTag.DomRectReadOnly);
                    WriteDouble(rect.X);
                    WriteDouble(rect.Y);
                    WriteDouble(rect.Width);
                    WriteDouble(rect.Height);
                    break;
                case DomQuad quad:
                    WritePlatformTag(PlatformTag.DomQuad);
                    WritePoint(quad.P1);
                    WritePoint(quad.P2);
                    WritePoint(quad.P3);
                    WritePoint(quad.P4);
                    break;
                case DomMatrixReadOnly matrix:
                    WritePlatformTag(matrix is DomMatrix ? PlatformTag.DomMatrix : PlatformTag.DomMatrixReadOnly);
                    Buffer.WriteByte(matrix.Is2D ? (byte)1 : (byte)0);
                    foreach (var component in matrix.Is2D ? [matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F] : matrix.ToFloat64Array())
                    {
                        WriteDouble(component);
                    }

                    break;
                case ImageData imageData:
                    // https://html.spec.whatwg.org/multipage/imagebitmap-and-animations.html#the-imagedata-interface: the serialization
                    // steps store the width, the height, the color space, the pixel format and the pixels
                    WritePlatformTag(PlatformTag.ImageData);
                    WriteDouble(imageData.Width);
                    WriteDouble(imageData.Height);
                    Buffer.WriteByte((byte)imageData.ColorSpace);
                    Buffer.WriteByte((byte)imageData.PixelFormat);
                    WriteBytes(imageData.Data.Span);
                    break;
                default:
                    throw new DomException($"An object of type '{value?.GetType().Name}' could not be stored", "DataCloneError");
            }
        }

        private void WritePoint(DomPointReadOnly point)
        {
            WriteDouble(point.X);
            WriteDouble(point.Y);
            WriteDouble(point.Z);
            WriteDouble(point.W);
        }

        private void WriteTag(Tag tag) => Buffer.WriteByte((byte)tag);

        private void WriteTag(CommonTag tag) => Buffer.WriteByte((byte)tag);

        private void WritePlatformTag(PlatformTag tag) => Buffer.WriteByte((byte)tag);

        private void WriteLength(int value)
        {
            var remaining = (uint)value;
            while (remaining >= 0x80)
            {
                Buffer.WriteByte((byte)(remaining | 0x80));
                remaining >>= 7;
            }

            Buffer.WriteByte((byte)remaining);
        }

        private void WriteDouble(double value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);
            Buffer.Write(bytes);
        }

        private void WriteNullableDouble(double? value)
        {
            Buffer.WriteByte(value.HasValue ? (byte)1 : (byte)0);
            if (value is { } number)
            {
                WriteDouble(number);
            }
        }

        private void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            WriteLength(bytes.Length);
            Buffer.Write(bytes);
        }

        // The strings are sequences of UTF-16 code units, possibly with lone surrogates
        private void WriteString(string value)
        {
            WriteLength(checked(value.Length * 2));
            if (BitConverter.IsLittleEndian)
            {
                Buffer.Write(unsafe(MemoryMarshal.AsBytes(value.AsSpan())));
                return;
            }

            Span<byte> bytes = stackalloc byte[2];
            foreach (var c in value)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes, c);
                Buffer.Write(bytes);
            }
        }
    }

    private sealed class Reader(byte[] bytes)
    {
        private readonly List<object> _objects = [];

        public int Position { get; private set; }

        public int Length => bytes.Length;

        // The arrays and the records being read, the innermost last, with the number of items that remain
        private readonly Stack<(object Container, int Count, int ArrayDepth)> _containers = new();

        public object? Read()
        {
            var root = ReadItem();
            while (_containers.TryPop(out var item))
            {
                var (container, count, arrayDepth) = item;
                if (count == 0)
                    continue;

                _containers.Push((container, count - 1, arrayDepth));
                if (container is object?[] items)
                {
                    items[^count] = ReadItem();
                }
                else
                {
                    var key = ReadString();
                    ((ExportedRecord)container).Fields.Add(new(key, ReadItem()));
                }
            }

            return root;
        }

        /// <summary>Reads a common value, whose root is an object.</summary>
        public SerializedCommonObject ReadCommonValue()
        {
            var containers = new Stack<(SerializedProperties Node, int Index)>();
            if (ReadCommonItem(containers) is not SerializedCommonObject root)
                throw new FormatException("The value has an invalid root");

            while (containers.TryPop(out var item))
            {
                var (node, index) = item;
                while (index < node.Values.Length)
                {
                    if (node.Names is { } names)
                    {
                        names[index] = ReadString();
                    }

                    var depth = containers.Count;
                    var value = ReadCommonItem(containers);
                    node.Values[index] = value;
                    index++;
                    if (containers.Count > depth)
                    {
                        // The properties of the value precede the next ones of the node
                        var child = containers.Pop();
                        containers.Push((node, index));
                        containers.Push(child);
                        break;
                    }
                }
            }

            return root;
        }

        private object? ReadCommonItem(Stack<(SerializedProperties Node, int Index)> containers)
        {
            switch ((CommonTag)ReadByte())
            {
                case CommonTag.Undefined:
                    return UndefinedValue.Instance;
                case CommonTag.Null:
                    return null;
                case CommonTag.False:
                    return false;
                case CommonTag.True:
                    return true;
                case CommonTag.Number:
                    return ReadDouble();
                case CommonTag.String:
                    return ReadString();
                case CommonTag.BigInt:
                    return new BigInteger(ReadBytes());
                case CommonTag.Reference:
                {
                    var index = ReadLength();
                    var node = index < _objects.Count ? (SerializedCommonObject)_objects[index] : throw new FormatException("The value has an invalid reference");
                    node.IsShared = true;
                    return node;
                }

                case CommonTag.Date:
                {
                    var date = new SerializedDate(ReadDouble());
                    _objects.Add(date);
                    return date;
                }

                case CommonTag.Object:
                {
                    var count = ReadCount();
                    return Add(new SerializedProperties(isArray: false) { Names = count == 0 ? [] : new string[count], Values = count == 0 ? [] : new object?[count] });
                }

                case CommonTag.Elements:
                {
                    var count = ReadCount();
                    return Add(new SerializedProperties(isArray: true) { Length = (uint)count, Values = count == 0 ? [] : new object?[count] });
                }

                case CommonTag.Array:
                {
                    var length = ReadDouble();
                    if (!(length is >= 0 and <= uint.MaxValue) || length != Math.Floor(length))
                        throw new FormatException("The value has an invalid length");

                    var count = ReadCount();
                    return Add(new SerializedProperties(isArray: true) { Length = (uint)length, Names = count == 0 ? [] : new string[count], Values = count == 0 ? [] : new object?[count] });
                }

                default:
                    throw new FormatException("The value has an invalid tag");
            }

            SerializedProperties Add(SerializedProperties node)
            {
                _objects.Add(node);
                containers.Push((node, 0));
                return node;
            }
        }

        private object? ReadItem()
        {
            switch ((Tag)ReadByte())
            {
                case Tag.Undefined:
                    return UndefinedValue.Instance;
                case Tag.Null:
                    return null;
                case Tag.False:
                    return false;
                case Tag.True:
                    return true;
                case Tag.Number:
                    return ReadDouble();
                case Tag.String:
                    return ReadString();
                case Tag.BigInt:
                    return new BigInteger(ReadBytes());
                case Tag.Reference:
                {
                    var index = ReadLength();
                    return index < _objects.Count ? _objects[index] : throw new FormatException("The value has an invalid reference");
                }

                case Tag.Bytes:
                {
                    var data = ReadBytes();
                    _objects.Add(data);
                    return data;
                }

                case Tag.Array:
                {
                    var arrayDepth = _containers.TryPeek(out var parent) ? parent.ArrayDepth + 1 : 1;
                    if (arrayDepth > MaxArrayDepth)
                        throw new FormatException("The value is nested too deeply");

                    var items = new object?[ReadCount()];
                    _objects.Add(items);
                    _containers.Push((items, items.Length, arrayDepth));
                    return items;
                }

                case Tag.Record:
                {
                    var record = new ExportedRecord();
                    _objects.Add(record);
                    _containers.Push((record, ReadCount(), 0));
                    return record;
                }

                case Tag.Platform:
                {
                    // The platform object has no reference to the other objects: it is numbered before it is read
                    var index = _objects.Count;
                    _objects.Add(null!);
                    var platformObject = new ExportedPlatformObject(ReadPlatformObject());
                    _objects[index] = platformObject;
                    return platformObject;
                }

                default:
                    throw new FormatException("The value has an invalid tag");
            }
        }

        private object ReadPlatformObject()
        {
            EnsureSufficientExecutionStack();
            switch ((PlatformTag)ReadByte())
            {
                case PlatformTag.FileSystemHandle:
                {
                    var settingsOrigin = ReadString();
                    var origin = ReadString();
                    var kind = (FileSystemHandleKind)ReadByte();
                    var pathLength = ReadDouble();
                    if (!(pathLength >= 0 && pathLength <= Length - Position) || pathLength != Math.Floor(pathLength))
                        throw new FormatException("The file system handle has an invalid path");

                    var path = new string[(int)pathLength];
                    for (var i = 0; i < path.Length; i++)
                    {
                        path[i] = ReadString();
                    }

                    return new SerializedFileSystemHandle(settingsOrigin, backend: null, origin, path, kind);
                }

                case PlatformTag.Blob:
                {
                    var data = ReadBytes();
                    return Blob.Create(data, ReadString());
                }

                case PlatformTag.File:
                {
                    var data = ReadBytes();
                    var type = ReadString();
                    var name = ReadString();
                    return Dom.FileApi.File.Create(data, type, name, (long)ReadDouble());
                }

                case PlatformTag.FileList:
                {
                    var files = new List<Dom.FileApi.File>();
                    var count = ReadLength();
                    for (var i = 0; i < count; i++)
                    {
                        files.Add(ReadPlatformObject() as Dom.FileApi.File ?? throw new FormatException("The file list has an invalid file"));
                    }

                    return new FileList(files);
                }

                case PlatformTag.QuotaExceededError:
                {
                    var message = ReadString();
                    var quota = ReadNullableDouble();
                    return new QuotaExceededError(message, quota, ReadNullableDouble());
                }

                case PlatformTag.DomException:
                {
                    var message = ReadString();
                    return new DomException(message, ReadString());
                }

                case PlatformTag.DomPointReadOnly:
                    return new DomPointReadOnly(ReadDouble(), ReadDouble(), ReadDouble(), ReadDouble());
                case PlatformTag.DomPoint:
                    return new DomPoint(ReadDouble(), ReadDouble(), ReadDouble(), ReadDouble());
                case PlatformTag.DomRectReadOnly:
                    return new DomRectReadOnly(ReadDouble(), ReadDouble(), ReadDouble(), ReadDouble());
                case PlatformTag.DomRect:
                    return new DomRect(ReadDouble(), ReadDouble(), ReadDouble(), ReadDouble());
                case PlatformTag.DomQuad:
                    return new DomQuad(ReadPoint(), ReadPoint(), ReadPoint(), ReadPoint());
                case PlatformTag.DomMatrixReadOnly:
                    return new DomMatrixReadOnly(ReadMatrixComponents());
                case PlatformTag.DomMatrix:
                    return new DomMatrix(ReadMatrixComponents());
                case PlatformTag.ImageData:
                {
                    var width = (uint)ReadDouble();
                    var height = (uint)ReadDouble();
                    var colorSpace = (PredefinedColorSpace)ReadByte();
                    var pixelFormat = (ImageDataPixelFormat)ReadByte();
                    try
                    {
                        return new ImageData(ReadBytes(), width, height, new ImageDataSettings { ColorSpace = colorSpace, PixelFormat = pixelFormat });
                    }
                    catch (DomException exception)
                    {
                        throw new FormatException("The value has an invalid image data", exception);
                    }
                }

                default:
                    throw new FormatException("The value has an invalid platform object");
            }
        }

        private DomPointInit ReadPoint() => new() { X = ReadDouble(), Y = ReadDouble(), Z = ReadDouble(), W = ReadDouble() };

        private double[] ReadMatrixComponents()
        {
            var components = new double[ReadByte() == 1 ? 6 : 16];
            for (var i = 0; i < components.Length; i++)
            {
                components[i] = ReadDouble();
            }

            return components;
        }

        // Only a FileList contains platform objects: a list of lists is not valid, but it is read before it is rejected
        private static void EnsureSufficientExecutionStack()
        {
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw new FormatException("The value is nested too deeply");
        }

        // The number of the items of an array or of the fields of a record: each one takes at least one byte, so a count
        // larger than the remaining bytes is invalid (and is not allocated)
        private int ReadCount()
        {
            var count = ReadLength();
            return count <= Length - Position ? count : throw new FormatException("The value is truncated");
        }

        private byte ReadByte() => Position < bytes.Length ? bytes[Position++] : throw new FormatException("The value is truncated");

        private int ReadLength()
        {
            var value = 0u;
            for (var shift = 0; shift < 35; shift += 7)
            {
                var b = ReadByte();
                value |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return value <= int.MaxValue ? (int)value : throw new FormatException("The value has an invalid length");
            }

            throw new FormatException("The value has an invalid length");
        }

        private double ReadDouble()
        {
            if (Position + 8 > bytes.Length)
                throw new FormatException("The value is truncated");

            var value = BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(Position));
            Position += 8;
            return value;
        }

        private double? ReadNullableDouble() => ReadByte() == 1 ? ReadDouble() : null;

        private byte[] ReadBytes()
        {
            var length = ReadLength();
            if (length > bytes.Length - Position)
                throw new FormatException("The value is truncated");

            var result = bytes.AsSpan(Position, length).ToArray();
            Position += length;
            return result;
        }

        private string ReadString()
        {
            var length = ReadLength();
            if (length > bytes.Length - Position)
                throw new FormatException("The value is truncated");

            if (length % 2 != 0)
                throw new FormatException("The value has an invalid string");

            var data = bytes.AsSpan(Position, length);
            Position += length;
            if (BitConverter.IsLittleEndian)
                return new string(unsafe(MemoryMarshal.Cast<byte, char>(data)));

            var chars = new char[length / 2];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]);
            }

            return new string(chars);
        }
    }
}

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Scripting;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

// The images of the textures: their specification, the upload of the pixels and the copies from the framebuffer
public abstract partial class WebGLRenderingContextBase
{
    /// <summary>The textures and the renderbuffers of the context that have images, for the budget of their storage (a collected object leaves the table).</summary>
    private readonly ConditionalWeakTable<WebGLObject, object?> _objectsWithImages = new();

    /// <summary>
    /// An upper bound of the storage of the images of the textures and of the renderbuffers of the context: the images that are
    /// replaced and the objects that are deleted or collected are subtracted when the bound exceeds the budget.
    /// </summary>
    private long _textureStorageBytes;

    /// <summary>Releases the images of the context, whose textures and renderbuffers are invalid after the context was lost.</summary>
    private void ResetTextureStorage()
    {
        foreach (var (value, _) in _objectsWithImages)
        {
            foreach (var image in GetImages(value))
            {
                image.ReleaseStorage();
            }
        }

        _objectsWithImages.Clear();
        _textureStorageBytes = 0;
    }

    /// <summary>Returns the images of a texture or of a renderbuffer.</summary>
    private static IEnumerable<WebGLImage> GetImages(WebGLObject value) => value switch
    {
        WebGLTexture texture => texture.Images.Values,
        WebGLRenderbuffer { Image: { } image } => [image],
        _ => [],
    };

    /// <summary>Releases the texels of a texture or of a renderbuffer once it is deleted and no framebuffer references it.</summary>
    private void ReleaseImagesOfUnusedObject(WebGLObject value)
    {
        if (!value.IsDeleted || value.AttachmentCount > 0)
            return;

        foreach (var image in GetImages(value))
        {
            image.ReleaseStorage();
        }

        _objectsWithImages.Remove(value);
    }

    /// <summary>The texels decoded from the data of an upload, in the order of the data (first row first).</summary>
    private protected sealed class DecodedPixels
    {
        public DecodedPixels(int width, int height, int depth, bool hasIntegers = false)
        {
            Width = width;
            Height = height;
            Depth = depth;
            var count = (long)width * height * depth;
            RunningScript.EnsureCanAllocate(count * (hasIntegers ? 32 : 16));
            Colors = new Vector4[count];
            Integers = hasIntegers ? new int[count * 4] : null;
        }

        public int Width { get; }

        public int Height { get; }

        public int Depth { get; }

        public Vector4[] Colors { get; }

        public int[]? Integers { get; }

        public int Index(int x, int y, int z) => (((z * Height) + y) * Width) + x;
    }

    private static bool IsCubeFace(uint target) => target is >= TEXTURE_CUBE_MAP_POSITIVE_X and <= TEXTURE_CUBE_MAP_NEGATIVE_Z;

    private static int GetFace(uint target) => IsCubeFace(target) ? (int)(target - TEXTURE_CUBE_MAP_POSITIVE_X) : 0;

    /// <summary>The largest size of a texture of a target at level 0.</summary>
    private static int GetMaxTextureSize(uint target) => target switch
    {
        TEXTURE_CUBE_MAP or >= TEXTURE_CUBE_MAP_POSITIVE_X and <= TEXTURE_CUBE_MAP_NEGATIVE_Z => WebGLLimits.MaxCubeMapTextureSize,
        TEXTURE_3D => WebGLLimits.Max3DTextureSize,
        _ => WebGLLimits.MaxTextureSize,
    };

    /// <summary>Returns the texture of a target of <c>texImage2D</c> (<c>TEXTURE_2D</c> or a face of a cube map), with the errors.</summary>
    private WebGLTexture? GetTexture2DTarget(uint target)
    {
        if (target != TEXTURE_2D && !IsCubeFace(target))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        if (GetBoundTexture(target) is not { } texture)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        return texture;
    }

    /// <summary>Returns the texture of a target of <c>texImage3D</c> (<c>TEXTURE_3D</c> or <c>TEXTURE_2D_ARRAY</c>), with the errors.</summary>
    private protected WebGLTexture? GetTexture3DTarget(uint target)
    {
        if (target is not (TEXTURE_3D or TEXTURE_2D_ARRAY))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        if (GetBoundTexture(target) is not { } texture)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        return texture;
    }

    /// <summary>Validates the level and the size of an image: <c>INVALID_VALUE</c> when they exceed the limits.</summary>
    private bool ValidateLevelAndSize(uint target, int level, int width, int height, int depth, int border)
    {
        var max = GetMaxTextureSize(target);
        var maxLevel = BitOperations.Log2((uint)max);
        if (level < 0 || level > maxLevel || width < 0 || height < 0 || depth < 0 || border != 0)
        {
            SynthesizeError(INVALID_VALUE);
            return false;
        }

        var levelMax = max >> level;
        if (width > levelMax || height > levelMax || (target == TEXTURE_3D && depth > levelMax) || (target == TEXTURE_2D_ARRAY && depth > WebGLLimits.MaxArrayTextureLayers))
        {
            SynthesizeError(INVALID_VALUE);
            return false;
        }

        if (IsCubeFace(target) && width != height)
        {
            SynthesizeError(INVALID_VALUE);
            return false;
        }

        // WebGL 1: the levels above 0 of a texture whose size is not a power of two cannot be specified
        if (!IsWebGL2 && level > 0 && (!IsPowerOfTwoOrZero(width) || !IsPowerOfTwoOrZero(height)))
        {
            SynthesizeError(INVALID_VALUE);
            return false;
        }

        return true;

        static bool IsPowerOfTwoOrZero(int value) => value == 0 || BitOperations.IsPow2(value);
    }

    /// <summary>Returns the format of an upload, after the validation of its enumerations and of their combination.</summary>
    private WebGLFormat? ValidateTextureFormat(uint target, int internalformat, uint format, uint type)
    {
        if (!WebGLFormats.IsValidFormat(format, IsWebGL2, _extensions) || !WebGLFormats.IsValidType(type, IsWebGL2, _extensions))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        var description = WebGLFormats.Get((uint)internalformat);
        if (description is null || description.IsCompressed || (!IsWebGL2 && !description.IsUnsized) || (!IsWebGL2 && description.IsDepthOrStencil && !_extensions.DepthTexture) || internalformat == STENCIL_INDEX8)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var result = WebGLFormats.GetTextureFormat((uint)internalformat, format, type, IsWebGL2, _extensions);
        if (result is null)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        // The depth textures: 2D textures and arrays only, and not the cube maps of WebGL 1 (WEBGL_depth_texture)
        if (result.IsDepthOrStencil && (target == TEXTURE_3D || (!IsWebGL2 && target != TEXTURE_2D)))
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        return result;
    }

    /// <summary>Validates that the image of a texture can be replaced: an immutable texture cannot be specified again.</summary>
    private bool ValidateMutable(WebGLTexture texture)
    {
        if (texture.ImmutableLevels > 0)
        {
            SynthesizeError(INVALID_OPERATION);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Validates the storage of an image that replaces the image of a face (given by the target) and a level of a texture: see
    /// <see cref="ReserveTextureStorage(WebGLObject, long, long, long)"/>.
    /// </summary>
    private bool ReserveTextureImage(WebGLTexture texture, uint target, int level, int width, int height, int depth)
    {
        var bytes = (long)width * height * depth * WebGLImage.BytesPerTexel;
        var replacedBytes = texture.Images.GetValueOrDefault((GetFace(target), level))?.StorageBytes ?? 0;
        return ReserveTextureStorage(texture, bytes, bytes, replacedBytes);
    }

    /// <summary>
    /// Validates that new images can be stored in a texture or in a renderbuffer, before they are created: <c>OUT_OF_MEMORY</c> when
    /// the largest one exceeds <see cref="WebGLLimits.MaxTextureImageBytes"/>, or when the images of the context would
    /// exceed <see cref="WebGLLimits.MaxTextureStorageBytes"/>. The texels of an image are allocated when they are first
    /// written, so a small upload must not allocate a storage larger than the budget.
    /// </summary>
    /// <param name="owner">The texture or the renderbuffer of the new images.</param>
    /// <param name="largestImageBytes">The storage of the largest new image.</param>
    /// <param name="bytes">The storage of all the new images.</param>
    /// <param name="replacedBytes">The storage of the images of the object that the new images replace.</param>
    private protected bool ReserveTextureStorage(WebGLObject owner, long largestImageBytes, long bytes, long replacedBytes)
    {
        if (largestImageBytes > WebGLLimits.MaxTextureImageBytes)
        {
            SynthesizeError(OUT_OF_MEMORY);
            return false;
        }

        if (_textureStorageBytes + bytes > WebGLLimits.MaxTextureStorageBytes)
        {
            // The bound is over the budget: count the images of the live objects again, without the replaced images
            var total = 0L;
            foreach (var (other, _) in _objectsWithImages)
            {
                foreach (var image in GetImages(other))
                {
                    total += image.StorageBytes;
                }
            }

            _textureStorageBytes = total;
            if (total - replacedBytes + bytes > WebGLLimits.MaxTextureStorageBytes)
            {
                SynthesizeError(OUT_OF_MEMORY);
                return false;
            }
        }

        _textureStorageBytes += bytes;
        _objectsWithImages.AddOrUpdate(owner, value: null);
        return true;
    }

    /// <summary>
    /// Specifies a level of a 2D texture or of a face of a cube map from an <c>ArrayBufferView</c> of pixels, or with transparent
    /// black pixels when it is null (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("texImage2D", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void TexImage2D(uint target, int level, int internalformat, int width, int height, int border, uint format, uint type, object? pixels)
    {
        if (!Begin())
            return;

        if (pixels is not (null or JsBufferSource) && !WebGLData.TryGetBytes(pixels, out _, out _))
        {
            // The overload of the TexImageSource with a size (WebGL 2)
            TexImage2DFromSource(target, level, internalformat, width, height, border, format, type, pixels);
            return;
        }

        TexImage(target, level, internalformat, width, height, 1, border, format, type, pixels, 0, is3D: false);
    }

    /// <summary>Specifies a level of a 2D texture or of a face of a cube map from an image source: an image, a canvas, a video, an <see cref="ImageData"/>, an <see cref="ImageBitmap"/> or a video frame (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("texImage2D", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void TexImage2D(uint target, int level, int internalformat, uint format, uint type, object? source)
    {
        if (!Begin())
            return;

        TexImage2DFromSource(target, level, internalformat, -1, -1, 0, format, type, source);
    }

    private protected void TexImage(uint target, int level, int internalformat, int width, int height, int depth, int border, uint format, uint type, object? pixels, long srcOffset, bool is3D)
    {
        var texture = is3D ? GetTexture3DTarget(target) : GetTexture2DTarget(target);
        if (texture is null)
            return;

        var description = ValidateTextureFormat(target, internalformat, format, type);
        if (description is null || !ValidateLevelAndSize(target, level, width, height, depth, border) || !ValidateMutable(texture))
            return;

        if (PixelUnpackBufferBinding is not null)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (!ReserveTextureImage(texture, target, level, width, height, depth))
            return;

        DecodedPixels? decoded = null;
        if (pixels is not null)
        {
            decoded = DecodePixels(pixels, srcOffset, format, type, width, height, depth, is3D);
            if (decoded is null)
                return;
        }

        var image = new WebGLImage(width, height, depth, description, type);
        if (decoded is not null)
        {
            WriteDecoded(image, decoded, 0, 0, 0);
        }

        texture.Images[(GetFace(target), level)] = image;
    }

    /// <summary>Specifies a level of a texture from a pixel unpack buffer (WebGL 2).</summary>
    private protected void TexImageFromUnpackBuffer(uint target, int level, int internalformat, int width, int height, int depth, int border, uint format, uint type, long offset, bool is3D)
    {
        if (PixelUnpackBufferBinding is not { } buffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (offset < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (offset > buffer.Data.Length)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        PixelUnpackBufferBinding = null;
        try
        {
            TexImage(target, level, internalformat, width, height, depth, border, format, type, buffer.Data.AsMemory((int)offset), 0, is3D);
        }
        finally
        {
            PixelUnpackBufferBinding = buffer;
        }
    }

    /// <summary>Specifies a level of a 3D texture from decoded pixels (the rows of the slices of an image source).</summary>
    private protected void TexImageFromDecoded(uint target, int level, int internalformat, int width, int height, int depth, int border, uint format, uint type, DecodedPixels decoded)
    {
        var texture = GetTexture3DTarget(target);
        if (texture is null)
            return;

        var description = ValidateTextureFormat(target, internalformat, format, type);
        if (description is null || !ValidateLevelAndSize(target, level, width, height, depth, border) || !ValidateMutable(texture) || !ReserveTextureImage(texture, target, level, width, height, depth))
            return;

        var reshaped = new DecodedPixels(width, height, depth);
        decoded.Colors.AsSpan(0, Math.Min(decoded.Colors.Length, reshaped.Colors.Length)).CopyTo(reshaped.Colors);
        var image = new WebGLImage(width, height, depth, description, type);
        WriteDecoded(image, reshaped, 0, 0, 0);
        texture.Images[(0, level)] = image;
    }

    private void TexImage2DFromSource(uint target, int level, int internalformat, int width, int height, int border, uint format, uint type, object? source)
    {
        var texture = GetTexture2DTarget(target);
        if (texture is null)
            return;

        var description = ValidateTextureFormat(target, internalformat, format, type);
        if (description is null || !ValidateMutable(texture))
            return;

        if (PixelUnpackBufferBinding is not null)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var bitmap = GetSourceBitmap(source);
        if (bitmap is null)
        {
            // An image that is not loaded yet: the level is empty (as in the browsers, without error)
            if (ValidateLevelAndSize(target, level, 0, 0, 1, border))
            {
                texture.Images[(GetFace(target), level)] = new WebGLImage(0, 0, 1, description, type);
            }

            return;
        }

        if (width < 0)
        {
            (width, height) = (bitmap.Width, bitmap.Height);
        }

        if (!ValidateLevelAndSize(target, level, width, height, 1, border) || !ReserveTextureImage(texture, target, level, width, height, 1))
            return;

        var image = new WebGLImage(width, height, 1, description, type);
        WriteDecoded(image, DecodeSourceBitmap(bitmap, width, height, format), 0, 0, 0);
        texture.Images[(GetFace(target), level)] = image;
    }

    /// <summary>
    /// Returns the pixels of an image source, or null when it is an image that is not loaded yet; throws a <see cref="TypeErrorException"/>
    /// for a value that is not an image source, a <c>SecurityError</c> for a cross-origin image.
    /// </summary>
    private protected BitmapPixels? GetSourceBitmap(object? source)
    {
        if (source is not (ImageBitmap or ImageData or HtmlImageElement or HtmlCanvasElement or HtmlVideoElement or OffscreenCanvas or WebCodecs.VideoFrame))
            throw new TypeErrorException("The value is not a TexImageSource");

        var global = Global ?? GlobalScope.Current ?? throw new DomException("The context has no global", "InvalidStateError");
        BitmapPixels pixels;
        try
        {
            var options = new ImageBitmapOptions { ColorSpaceConversion = UnpackColorspaceConversion == NONE ? ColorSpaceConversion.None : ColorSpaceConversion.Default };
            pixels = ImageBitmapFactory.GetSourceBitmap(global, source, options);
        }
        catch (DomException) when (source is HtmlImageElement or HtmlVideoElement)
        {
            return null;
        }

        // https://registry.khronos.org/webgl/specs/latest/1.0/#4.2: the images that are not origin-clean cannot be uploaded
        if (!pixels.IsOriginClean)
            throw new DomException("The image is cross-origin", "SecurityError");

        return pixels;
    }

    /// <summary>Converts the pixels of an image source to the texels of an upload: the rows are packed (the unpack alignment does not apply).</summary>
    private protected DecodedPixels DecodeSourceBitmap(BitmapPixels bitmap, int width, int height, uint format)
    {
        var decoded = new DecodedPixels(width, height, 1, hasIntegers: format is RED_INTEGER or RG_INTEGER or RGB_INTEGER or RGBA_INTEGER);
        var rgba = bitmap.Rgba;
        var skipX = IsWebGL2 ? UnpackSkipPixels : 0;
        var skipY = IsWebGL2 ? UnpackSkipRows : 0;
        for (var y = 0; y < height; y++)
        {
            // The first row of the data is the top row of the image, or its bottom row with UNPACK_FLIP_Y_WEBGL
            var sourceY = (UnpackFlipY ? height - 1 - y : y) + skipY;
            for (var x = 0; x < width; x++)
            {
                var sourceX = x + skipX;
                var color = Vector4.Zero;
                if (sourceX < bitmap.Width && sourceY < bitmap.Height)
                {
                    var i = (((long)sourceY * bitmap.Width) + sourceX) * 4;
                    color = new Vector4(rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) / 255f;
                }

                if (UnpackPremultiplyAlpha)
                {
                    color = new Vector4(color.X * color.W, color.Y * color.W, color.Z * color.W, color.W);
                }

                var index = decoded.Index(x, y, 0);
                decoded.Colors[index] = ApplyFormat(color, format);
                if (decoded.Integers is { } integers)
                {
                    var c = decoded.Colors[index] * 255;
                    integers[index * 4] = (int)c.X;
                    integers[(index * 4) + 1] = (int)c.Y;
                    integers[(index * 4) + 2] = (int)c.Z;
                    integers[(index * 4) + 3] = (int)c.W;
                }
            }
        }

        return decoded;
    }

    /// <summary>Keeps the components of a format (e.g. the luminance of <c>LUMINANCE</c>), as the conversion of an image source to the format does.</summary>
    private static Vector4 ApplyFormat(Vector4 color, uint format) => format switch
    {
        RED or RED_INTEGER => new Vector4(color.X, 0, 0, 1),
        RG or RG_INTEGER => new Vector4(color.X, color.Y, 0, 1),
        RGB or RGB_INTEGER => color with { W = 1 },
        LUMINANCE => new Vector4(color.X, color.X, color.X, 1),
        LUMINANCE_ALPHA => new Vector4(color.X, color.X, color.X, color.W),
        ALPHA => new Vector4(0, 0, 0, color.W),
        _ => color,
    };

    /// <summary>
    /// Decodes the pixels of an <c>ArrayBufferView</c> with the unpack parameters, or returns null with an error: an
    /// <c>INVALID_OPERATION</c> when the type of the array does not match the type, or when the array is too small.
    /// </summary>
    private protected DecodedPixels? DecodePixels(object pixels, long srcOffset, uint format, uint type, int width, int height, int depth, bool is3D)
    {
        if (!WebGLData.TryGetBytes(pixels, out var bytes, out var kind))
            throw new TypeErrorException("The pixels are not an ArrayBufferView");

        var expectedKind = WebGLFormats.GetArrayKind(type);
        var isMemory = pixels is Memory<byte> && PixelUnpackBufferBinding is null;
        if (!isMemory && pixels is not byte[] && kind != expectedKind && !(kind == JsBufferKind.Uint8ClampedArray && expectedKind == JsBufferKind.Uint8Array))
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        var elementSize = pixels is JsBufferSource ? JsBufferSource.GetElementSize(kind) : 1;
        var start = srcOffset * elementSize;
        if (start > bytes.Length)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        var rowLength = IsWebGL2 && UnpackRowLength > 0 ? UnpackRowLength : width;
        var imageHeight = IsWebGL2 && UnpackImageHeight > 0 && is3D ? UnpackImageHeight : height;
        var skipPixels = IsWebGL2 ? UnpackSkipPixels : 0;
        var skipRows = IsWebGL2 ? UnpackSkipRows : 0;
        var skipImages = IsWebGL2 && is3D ? UnpackSkipImages : 0;

        // https://registry.khronos.org/webgl/specs/latest/2.0/#PIXEL_STORE_PARAM_CONSTRAINTS: the rows of the data (and the
        // images of the data of a 3D upload) do not overlap
        if ((long)skipPixels + width > rowLength || (is3D && (long)skipRows + height > imageHeight))
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        var data = bytes.Span[(int)start..];
        var pixelSize = WebGLFormats.GetPixelSize(format, type);
        var alignment = UnpackAlignment;
        long rowStride = ((((long)rowLength * pixelSize) + alignment - 1) / alignment) * alignment;
        var imageStride = rowStride * imageHeight;
        long offset = (skipImages * imageStride) + (skipRows * rowStride) + ((long)skipPixels * pixelSize);
        if (width > 0 && height > 0 && depth > 0)
        {
            var required = offset + ((depth - 1) * imageStride) + ((height - 1) * rowStride) + ((long)width * pixelSize);
            if (required > data.Length)
            {
                SynthesizeError(INVALID_OPERATION);
                return null;
            }
        }

        var integer = format is RED_INTEGER or RG_INTEGER or RGB_INTEGER or RGBA_INTEGER || format == DEPTH_STENCIL;
        var decoded = new DecodedPixels(width, height, depth, hasIntegers: integer);
        Span<int> ints = stackalloc int[4];
        for (var z = 0; z < depth; z++)
        {
            for (var y = 0; y < height; y++)
            {
                var row = offset + (z * imageStride) + (y * rowStride);
                var destinationY = UnpackFlipY && !is3D ? height - 1 - y : y;
                for (var x = 0; x < width; x++)
                {
                    var pixel = data.Slice((int)(row + ((long)x * pixelSize)), pixelSize);
                    var color = DecodePixel(pixel, format, type, ints);
                    if (UnpackPremultiplyAlpha && !integer && !is3D)
                    {
                        color = new Vector4(color.X * color.W, color.Y * color.W, color.Z * color.W, color.W);
                    }

                    var index = decoded.Index(x, destinationY, z);
                    decoded.Colors[index] = color;
                    if (decoded.Integers is { } integers)
                    {
                        ints.CopyTo(integers.AsSpan(index * 4, 4));
                    }
                }
            }
        }

        return decoded;
    }

    /// <summary>Decodes a pixel to its color (the components of the format, with the default ones) and its integer components.</summary>
    private static Vector4 DecodePixel(ReadOnlySpan<byte> pixel, uint format, uint type, Span<int> ints)
    {
        Span<float> c = stackalloc float[4];
        ints.Clear();
        switch (type)
        {
            case UNSIGNED_SHORT_5_6_5:
            {
                var v = BinaryPrimitives.ReadUInt16LittleEndian(pixel);
                return new Vector4(((v >> 11) & 31) / 31f, ((v >> 5) & 63) / 63f, (v & 31) / 31f, 1);
            }

            case UNSIGNED_SHORT_4_4_4_4:
            {
                var v = BinaryPrimitives.ReadUInt16LittleEndian(pixel);
                return new Vector4(((v >> 12) & 15) / 15f, ((v >> 8) & 15) / 15f, ((v >> 4) & 15) / 15f, (v & 15) / 15f);
            }

            case UNSIGNED_SHORT_5_5_5_1:
            {
                var v = BinaryPrimitives.ReadUInt16LittleEndian(pixel);
                return new Vector4(((v >> 11) & 31) / 31f, ((v >> 6) & 31) / 31f, ((v >> 1) & 31) / 31f, v & 1);
            }

            case UNSIGNED_INT_2_10_10_10_REV:
            {
                var v = BinaryPrimitives.ReadUInt32LittleEndian(pixel);
                (ints[0], ints[1], ints[2], ints[3]) = ((int)(v & 1023), (int)((v >> 10) & 1023), (int)((v >> 20) & 1023), (int)(v >> 30));
                return new Vector4(ints[0] / 1023f, ints[1] / 1023f, ints[2] / 1023f, ints[3] / 3f);
            }

            case UNSIGNED_INT_10F_11F_11F_REV:
            {
                var v = BinaryPrimitives.ReadUInt32LittleEndian(pixel);
                return new Vector4(UnpackSmallFloat(v & 2047, 6), UnpackSmallFloat((v >> 11) & 2047, 6), UnpackSmallFloat((v >> 22) & 1023, 5), 1);
            }

            case UNSIGNED_INT_5_9_9_9_REV:
            {
                var v = BinaryPrimitives.ReadUInt32LittleEndian(pixel);
                var scale = MathF.Pow(2, (int)(v >> 27) - 15 - 9);
                return new Vector4((v & 511) * scale, ((v >> 9) & 511) * scale, ((v >> 18) & 511) * scale, 1);
            }

            case UNSIGNED_INT_24_8:
            {
                var v = BinaryPrimitives.ReadUInt32LittleEndian(pixel);
                ints[1] = (int)(v & 255);
                return new Vector4((v >> 8) / 16777215f, ints[1], 0, 1);
            }

            case FLOAT_32_UNSIGNED_INT_24_8_REV:
                ints[1] = pixel[4];
                return new Vector4(BinaryPrimitives.ReadSingleLittleEndian(pixel), ints[1], 0, 1);
        }

        var size = WebGLFormats.GetTypeSize(type);
        var count = pixel.Length / size;
        var normalized = format is not (RED_INTEGER or RG_INTEGER or RGB_INTEGER or RGBA_INTEGER);
        for (var i = 0; i < count && i < 4; i++)
        {
            var component = pixel.Slice(i * size, size);
            (c[i], ints[i]) = type switch
            {
                UNSIGNED_BYTE => (component[0] / 255f, component[0]),
                BYTE => (Math.Max((sbyte)component[0] / 127f, -1), (sbyte)component[0]),
                UNSIGNED_SHORT => (BinaryPrimitives.ReadUInt16LittleEndian(component) / 65535f, BinaryPrimitives.ReadUInt16LittleEndian(component)),
                SHORT => (Math.Max(BinaryPrimitives.ReadInt16LittleEndian(component) / 32767f, -1), BinaryPrimitives.ReadInt16LittleEndian(component)),
                UNSIGNED_INT => ((float)(BinaryPrimitives.ReadUInt32LittleEndian(component) / 4294967295.0), (int)BinaryPrimitives.ReadUInt32LittleEndian(component)),
                INT => (Math.Max(BinaryPrimitives.ReadInt32LittleEndian(component) / 2147483647f, -1), BinaryPrimitives.ReadInt32LittleEndian(component)),
                HALF_FLOAT or HALF_FLOAT_OES => ((float)BinaryPrimitives.ReadHalfLittleEndian(component), 0),
                FLOAT => (BinaryPrimitives.ReadSingleLittleEndian(component), 0),
                _ => (0f, 0),
            };

            if (!normalized)
            {
                c[i] = ints[i];
            }
        }

        var result = format switch
        {
            RED or RED_INTEGER or DEPTH_COMPONENT => new Vector4(c[0], 0, 0, 1),
            RG or RG_INTEGER => new Vector4(c[0], c[1], 0, 1),
            RGB or RGB_INTEGER => new Vector4(c[0], c[1], c[2], 1),
            LUMINANCE => new Vector4(c[0], c[0], c[0], 1),
            LUMINANCE_ALPHA => new Vector4(c[0], c[0], c[0], c[1]),
            ALPHA => new Vector4(0, 0, 0, c[0]),
            _ => new Vector4(c[0], c[1], c[2], c[3]),
        };

        if (format is RED_INTEGER or RG_INTEGER or RGB_INTEGER)
        {
            ints[3] = 1;
        }

        return result;
    }

    /// <summary>Decodes an unsigned float of 11 or 10 bits (5 bits of exponent).</summary>
    private static float UnpackSmallFloat(uint value, int mantissaBits)
    {
        var exponent = (int)(value >> mantissaBits);
        var mantissa = value & ((1u << mantissaBits) - 1);
        return exponent switch
        {
            0 => mantissa / (float)(1 << mantissaBits) * MathF.Pow(2, -14),
            31 => mantissa == 0 ? float.PositiveInfinity : float.NaN,
            _ => (1 + (mantissa / (float)(1 << mantissaBits))) * MathF.Pow(2, exponent - 15),
        };
    }

    /// <summary>Writes decoded texels in an image at an offset.</summary>
    private protected static void WriteDecoded(WebGLImage image, DecodedPixels decoded, int xoffset, int yoffset, int zoffset)
    {
        var format = image.Format;
        for (var z = 0; z < decoded.Depth; z++)
        {
            for (var y = 0; y < decoded.Height; y++)
            {
                for (var x = 0; x < decoded.Width; x++)
                {
                    var index = decoded.Index(x, y, z);
                    var color = decoded.Colors[index];
                    if (format.IsDepthOrStencil)
                    {
                        if (format.HasDepth)
                        {
                            image.SetDepth(x + xoffset, y + yoffset, z + zoffset, color.X);
                        }

                        if (format.HasStencil && decoded.Integers is { } stencil)
                        {
                            image.SetStencil(x + xoffset, y + yoffset, z + zoffset, (byte)stencil[(index * 4) + 1]);
                        }
                    }
                    else if (format.IsInteger)
                    {
                        var ints = decoded.Integers;
                        image.SetInteger(x + xoffset, y + yoffset, z + zoffset, ints?[index * 4] ?? 0, ints?[(index * 4) + 1] ?? 0, ints?[(index * 4) + 2] ?? 0, ints?[(index * 4) + 3] ?? 1);
                    }
                    else
                    {
                        image.SetColor(x + xoffset, y + yoffset, z + zoffset, color);
                    }
                }
            }
        }
    }

    /// <summary>Replaces a region of a level of a 2D texture or of a face of a cube map with the pixels of an <c>ArrayBufferView</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("texSubImage2D", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void TexSubImage2D(uint target, int level, int xoffset, int yoffset, int width, int height, uint format, uint type, object? pixels)
    {
        if (!Begin())
            return;

        if (pixels is not (null or JsBufferSource) && !WebGLData.TryGetBytes(pixels, out _, out _))
        {
            TexSubImageFromSource(target, level, xoffset, yoffset, 0, width, height, format, type, pixels, is3D: false);
            return;
        }

        TexSubImage(target, level, xoffset, yoffset, 0, width, height, 1, format, type, pixels, 0, is3D: false);
    }

    /// <summary>Replaces a region of a level of a 2D texture or of a face of a cube map with the pixels of an image source (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("texSubImage2D", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void TexSubImage2D(uint target, int level, int xoffset, int yoffset, uint format, uint type, object? source)
    {
        if (!Begin())
            return;

        TexSubImageFromSource(target, level, xoffset, yoffset, 0, -1, -1, format, type, source, is3D: false);
    }

    /// <summary>Returns the image of a level of the texture bound to a target, after the validation of the target and of the level.</summary>
    private WebGLImage? GetSubImageTarget(uint target, int level, bool is3D, out WebGLTexture? texture)
    {
        texture = is3D ? GetTexture3DTarget(target) : GetTexture2DTarget(target);
        if (texture is null)
            return null;

        if (level < 0 || level > BitOperations.Log2((uint)GetMaxTextureSize(target)))
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        if (!texture.Images.TryGetValue((GetFace(target), level), out var image))
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        return image;
    }

    /// <summary>Validates the format and the type of an update of an image: they must be a valid combination for its internal format.</summary>
    private bool ValidateSubImageFormat(WebGLImage image, uint format, uint type)
    {
        if (!WebGLFormats.IsValidFormat(format, IsWebGL2, _extensions) || !WebGLFormats.IsValidType(type, IsWebGL2, _extensions))
        {
            SynthesizeError(INVALID_ENUM);
            return false;
        }

        if (image.Format.IsCompressed)
        {
            SynthesizeError(INVALID_OPERATION);
            return false;
        }

        var valid = image.Format.IsUnsized
            ? format == image.Format.Format && (type == image.Type || (IsWebGL2 && WebGLFormats.GetTextureFormat(image.Format.InternalFormat, format, type, IsWebGL2, _extensions) is not null))
            : WebGLFormats.GetTextureFormat(image.Format.InternalFormat, format, type, IsWebGL2, _extensions) is not null;
        if (!valid)
        {
            SynthesizeError(INVALID_OPERATION);
            return false;
        }

        return true;
    }

    private static bool IsInImage(WebGLImage image, int x, int y, int z, int width, int height, int depth)
        => x >= 0 && y >= 0 && z >= 0 && width >= 0 && height >= 0 && depth >= 0 && (long)x + width <= image.Width && (long)y + height <= image.Height && (long)z + depth <= image.Depth;

    private protected void TexSubImage(uint target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, uint format, uint type, object? pixels, long srcOffset, bool is3D)
    {
        var image = GetSubImageTarget(target, level, is3D, out _);
        if (image is null || !ValidateSubImageFormat(image, format, type))
            return;

        if (!IsInImage(image, xoffset, yoffset, zoffset, width, height, depth))
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (pixels is null || PixelUnpackBufferBinding is not null)
        {
            SynthesizeError(PixelUnpackBufferBinding is null ? INVALID_VALUE : INVALID_OPERATION);
            return;
        }

        var decoded = DecodePixels(pixels, srcOffset, format, type, width, height, depth, is3D);
        if (decoded is not null)
        {
            WriteDecoded(image, decoded, xoffset, yoffset, zoffset);
        }
    }

    private protected void TexSubImageFromSource(uint target, int level, int xoffset, int yoffset, int zoffset, int width, int height, uint format, uint type, object? source, bool is3D, int depth = 1)
    {
        var image = GetSubImageTarget(target, level, is3D, out _);
        if (image is null || !ValidateSubImageFormat(image, format, type))
            return;

        if (PixelUnpackBufferBinding is not null)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var bitmap = GetSourceBitmap(source);
        if (bitmap is null)
            return;

        if (width < 0)
        {
            (width, height) = (bitmap.Width, bitmap.Height);
        }

        // The layers are validated together, before the source is decoded (once, for all the layers)
        if (!IsInImage(image, xoffset, yoffset, zoffset, width, height, depth))
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (depth == 0)
            return;

        var decoded = DecodeSourceBitmap(bitmap, width, height, format);
        for (var z = 0; z < depth; z++)
        {
            WriteDecoded(image, decoded, xoffset, yoffset, zoffset + z);
        }
    }

    // ---- Compressed textures

    /// <summary>Returns the format of a compressed upload, with an <c>INVALID_ENUM</c> when the format is not one of an enabled extension.</summary>
    private WebGLFormat? ValidateCompressedFormat(uint internalformat)
    {
        var format = WebGLFormats.Get(internalformat);
        if (format is not { IsCompressed: true } || (format.Extension is { } extension && !_extensions.Enabled.Contains(extension)))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        return format;
    }

    /// <summary>Validates the upload of an <c>ArrayBufferView</c>: an <c>INVALID_OPERATION</c> when a pixel unpack buffer is bound.</summary>
    private protected bool ValidateUploadOfView()
    {
        if (PixelUnpackBufferBinding is null)
            return true;

        SynthesizeError(INVALID_OPERATION);
        return false;
    }

    private static long GetCompressedSize(WebGLFormat format, int width, int height, int depth) => (long)((width + 3) / 4) * ((height + 3) / 4) * depth * format.BlockBytes;

    /// <summary>Specifies a level of a 2D texture or of a face of a cube map with compressed data (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("compressedTexImage2D", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void CompressedTexImage2D(uint target, int level, uint internalformat, int width, int height, int border, object data)
    {
        if (Begin() && ValidateUploadOfView())
        {
            CompressedTexImage(target, level, internalformat, width, height, 1, border, data, 0, 0, is3D: false);
        }
    }

    private protected void CompressedTexImage(uint target, int level, uint internalformat, int width, int height, int depth, int border, object data, long srcOffset, int srcLengthOverride, bool is3D)
    {
        var texture = is3D ? GetTexture3DTarget(target) : GetTexture2DTarget(target);
        if (texture is null)
            return;

        var format = ValidateCompressedFormat(internalformat);
        if (format is null || !ValidateLevelAndSize(target, level, width, height, depth, border) || !ValidateMutable(texture))
            return;

        if (target == TEXTURE_3D)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var bytes = GetCompressedData(data, srcOffset, srcLengthOverride);
        if (bytes is null)
            return;

        if (bytes.Length != GetCompressedSize(format, width, height, depth))
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        // WEBGL_compressed_texture_s3tc: the size of level 0 is a multiple of 4, and the size of a level is the one of level 0
        if (level == 0 && (width % 4 != 0 || height % 4 != 0))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (!ReserveTextureImage(texture, target, level, width, height, depth))
            return;

        var image = new WebGLImage(width, height, depth, format, 0) { CompressedData = bytes };
        S3tc.Decode(image, bytes);
        texture.Images[(GetFace(target), level)] = image;
    }

    private byte[]? GetCompressedData(object data, long srcOffset, int srcLengthOverride)
    {
        if (!WebGLData.TryGetBytes(data, out var bytes, out var kind))
            throw new TypeErrorException("The data is not an ArrayBufferView");

        var elementSize = data is JsBufferSource ? JsBufferSource.GetElementSize(kind) : 1;
        var start = srcOffset * elementSize;
        var length = srcLengthOverride > 0 ? (long)srcLengthOverride * elementSize : bytes.Length - start;
        if (start > bytes.Length || start + length > bytes.Length)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        return bytes.Span.Slice((int)start, (int)length).ToArray();
    }

    /// <summary>Replaces a region of a level of a compressed 2D texture or face of a cube map (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("compressedTexSubImage2D", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void CompressedTexSubImage2D(uint target, int level, int xoffset, int yoffset, int width, int height, uint format, object data)
    {
        if (Begin() && ValidateUploadOfView())
        {
            CompressedTexSubImage(target, level, xoffset, yoffset, 0, width, height, 1, format, data, 0, 0, is3D: false);
        }
    }

    private protected void CompressedTexSubImage(uint target, int level, int xoffset, int yoffset, int zoffset, int width, int height, int depth, uint format, object data, long srcOffset, int srcLengthOverride, bool is3D)
    {
        var texture = is3D ? GetTexture3DTarget(target) : GetTexture2DTarget(target);
        if (texture is null)
            return;

        var description = ValidateCompressedFormat(format);
        if (description is null)
            return;

        if (level < 0 || width < 0 || height < 0 || depth < 0 || xoffset < 0 || yoffset < 0 || zoffset < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (!texture.Images.TryGetValue((GetFace(target), level), out var image) || image.Format.InternalFormat != format)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var bytes = GetCompressedData(data, srcOffset, srcLengthOverride);
        if (bytes is null)
            return;

        if (bytes.Length != GetCompressedSize(description, width, height, depth))
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        // The region is made of whole blocks, except at the right and bottom edges of the image
        if (xoffset % 4 != 0 || yoffset % 4 != 0 || (width % 4 != 0 && xoffset + width != image.Width) || (height % 4 != 0 && yoffset + height != image.Height) || !IsInImage(image, xoffset, yoffset, zoffset, width, height, depth))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var region = new WebGLImage(width, height, depth, description, 0);
        S3tc.Decode(region, bytes);
        for (var z = 0; z < depth; z++)
        {
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    image.SetColor(x + xoffset, y + yoffset, z + zoffset, region.GetColor(x, y, z));
                }
            }
        }
    }

    // ---- Copies from the framebuffer

    /// <summary>
    /// Specifies a level of a 2D texture or of a face of a cube map with a copy of a rectangle of the read framebuffer; the
    /// pixels outside the framebuffer are transparent black (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).
    /// </summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("copyTexImage2D", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void CopyTexImage2D(uint target, int level, uint internalformat, int x, int y, int width, int height, int border)
    {
        if (!Begin())
            return;

        var texture = GetTexture2DTarget(target);
        if (texture is null)
            return;

        var destination = WebGLFormats.Get(internalformat);
        if (destination is null || destination.IsCompressed || destination.IsDepthOrStencil || (!IsWebGL2 && !destination.IsUnsized))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (!ValidateLevelAndSize(target, level, width, height, 1, border) || !ValidateMutable(texture))
            return;

        if (!TryGetReadSource(out var source))
            return;

        var sourceFormat = source.Format;
        WebGLFormat format;
        if (destination.IsUnsized)
        {
            if (!HasComponents(sourceFormat, destination) || sourceFormat.IsInteger || sourceFormat.Kind != WebGLComponentKind.UnsignedNormalized && !IsWebGL2)
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            format = IsWebGL2 ? WebGLFormats.GetEffectiveCopyFormat(internalformat, EffectiveFormat(sourceFormat)) : destination;
        }
        else
        {
            if (!IsSizedCopyCompatible(EffectiveFormat(sourceFormat), destination))
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }

            format = destination;
        }

        if (texture == GetAttachedTexture(source))
        {
            // https://registry.khronos.org/webgl/specs/latest/1.0/#6.26: a feedback loop
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (!ReserveTextureImage(texture, target, level, width, height, 1))
            return;

        var image = new WebGLImage(width, height, 1, format, UNSIGNED_BYTE);
        CopyFromReadSource(source, image, x, y, 0, 0, 0, width, height);
        texture.Images[(GetFace(target), level)] = image;
    }

    /// <summary>The effective internal format of a source: the sized format of an unsized image (e.g. <c>RGBA8</c> for <c>RGBA</c>/<c>UNSIGNED_BYTE</c>).</summary>
    private static WebGLFormat EffectiveFormat(WebGLFormat format) => format.IsUnsized ? format.InternalFormat switch
    {
        RGBA => WebGLFormats.Get(RGBA8)!,
        RGB => WebGLFormats.Get(RGB8)!,
        _ => format,
    } : format;

    /// <summary>Whether a source has the components of a destination format (e.g. an RGB source has no alpha for an RGBA copy).</summary>
    private static bool HasComponents(WebGLFormat source, WebGLFormat destination)
    {
        for (var i = 0; i < 4; i++)
        {
            // The luminance formats copy the red component
            var needed = destination.InternalFormat switch
            {
                LUMINANCE => i == 0,
                LUMINANCE_ALPHA => i is 0 or 3,
                ALPHA => i == 3,
                _ => destination.ColorBits[i] > 0,
            };
            if (needed && source.ColorBits[i] == 0)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Whether a sized format can be the destination of a copy of a source (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf,
    /// 3.8.5): the same kind of components, and the components of the destination exist in the source with the same size.
    /// </summary>
    private static bool IsSizedCopyCompatible(WebGLFormat source, WebGLFormat destination)
    {
        if (source.Kind != destination.Kind || source.IsDepthOrStencil || source.IsSrgb != destination.IsSrgb)
            return false;

        for (var i = 0; i < 4; i++)
        {
            if (destination.ColorBits[i] > 0 && source.ColorBits[i] != destination.ColorBits[i])
                return false;
        }

        return true;
    }

    /// <summary>Replaces a region of a level of a 2D texture or of a face of a cube map with a copy of a rectangle of the read framebuffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("copyTexSubImage2D", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void CopyTexSubImage2D(uint target, int level, int xoffset, int yoffset, int x, int y, int width, int height)
    {
        if (Begin())
        {
            CopyTexSubImage(target, level, xoffset, yoffset, 0, x, y, width, height, is3D: false);
        }
    }

    private protected void CopyTexSubImage(uint target, int level, int xoffset, int yoffset, int zoffset, int x, int y, int width, int height, bool is3D)
    {
        var image = GetSubImageTarget(target, level, is3D, out var texture);
        if (image is null)
            return;

        if (!IsInImage(image, xoffset, yoffset, zoffset, width, height, 1))
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (!TryGetReadSource(out var source))
            return;

        if (image.Format.IsCompressed || image.Format.IsDepthOrStencil || source.Format.IsInteger != image.Format.IsInteger || source.Format.IsSrgb != image.Format.IsSrgb || !HasComponents(source.Format, image.Format))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (texture == GetAttachedTexture(source))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        CopyFromReadSource(source, image, x, y, xoffset, yoffset, zoffset, width, height);
    }

    // ---- Parameters and mipmaps

    /// <summary>Sets a parameter of the texture bound to a target (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("texParameterf", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void TexParameterf(uint target, uint pname, float param) => SetTexParameter(target, pname, param);

    /// <summary>Sets a parameter of the texture bound to a target (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("texParameteri", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void TexParameteri(uint target, uint pname, int param) => SetTexParameter(target, pname, param);

    private void SetTexParameter(uint target, uint pname, float value)
    {
        if (!Begin())
            return;

        if (!IsValidTextureTarget(target))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (GetBoundTexture(target) is not { } texture)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        SetSamplerParameter(texture.Parameters, pname, value, isTexture: true);
    }

    /// <summary>Sets a parameter of a texture or of a sampler, with the errors.</summary>
    private protected void SetSamplerParameter(WebGLSamplerState state, uint pname, float value, bool isTexture)
    {
        var enumValue = (uint)(int)value;
        switch (pname)
        {
            case TEXTURE_MIN_FILTER when enumValue is NEAREST or LINEAR or NEAREST_MIPMAP_NEAREST or LINEAR_MIPMAP_NEAREST or NEAREST_MIPMAP_LINEAR or LINEAR_MIPMAP_LINEAR:
                state.MinFilter = enumValue;
                return;
            case TEXTURE_MAG_FILTER when enumValue is NEAREST or LINEAR:
                state.MagFilter = enumValue;
                return;
            case TEXTURE_WRAP_S or TEXTURE_WRAP_T when enumValue is REPEAT or CLAMP_TO_EDGE or MIRRORED_REPEAT:
            case TEXTURE_WRAP_R when IsWebGL2 && enumValue is REPEAT or CLAMP_TO_EDGE or MIRRORED_REPEAT:
                switch (pname)
                {
                    case TEXTURE_WRAP_S: state.WrapS = enumValue; break;
                    case TEXTURE_WRAP_T: state.WrapT = enumValue; break;
                    default: state.WrapR = enumValue; break;
                }

                return;
            case TEXTURE_MIN_LOD when IsWebGL2:
                state.MinLod = value;
                return;
            case TEXTURE_MAX_LOD when IsWebGL2:
                state.MaxLod = value;
                return;
            case TEXTURE_COMPARE_MODE when IsWebGL2 && enumValue is NONE or COMPARE_REF_TO_TEXTURE:
                state.CompareMode = enumValue;
                return;
            case TEXTURE_COMPARE_FUNC when IsWebGL2 && IsComparisonFunction(enumValue):
                state.CompareFunc = enumValue;
                return;
            case TEXTURE_BASE_LEVEL or TEXTURE_MAX_LEVEL when IsWebGL2 && isTexture:
                if (value < 0)
                {
                    SynthesizeError(INVALID_VALUE);
                    return;
                }

                if (pname == TEXTURE_BASE_LEVEL)
                {
                    state.BaseLevel = (int)value;
                }
                else
                {
                    state.MaxLevel = (int)value;
                }

                return;
            case TEXTURE_MAX_ANISOTROPY_EXT when _extensions.TextureFilterAnisotropic:
                if (value < 1)
                {
                    SynthesizeError(INVALID_VALUE);
                    return;
                }

                state.MaxAnisotropy = value;
                return;
            default:
                SynthesizeError(INVALID_ENUM);
                return;
        }
    }

    /// <summary>Returns a parameter of the texture bound to a target (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("getTexParameter", WebGLSpecs.WebGL1 + "#5.14.8")]
    public object? GetTexParameter(uint target, uint pname)
    {
        if (_contextLost)
            return null;

        if (!IsValidTextureTarget(target))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        if (GetBoundTexture(target) is not { } texture)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        var state = texture.Parameters;
        switch (pname)
        {
            case TEXTURE_IMMUTABLE_FORMAT when IsWebGL2: return texture.ImmutableLevels > 0;
            case TEXTURE_IMMUTABLE_LEVELS when IsWebGL2: return texture.ImmutableLevels;
            case TEXTURE_BASE_LEVEL when IsWebGL2: return state.BaseLevel;
            case TEXTURE_MAX_LEVEL when IsWebGL2: return state.MaxLevel;
            default: return GetSamplerParameterValue(state, pname);
        }
    }

    /// <summary>Returns a parameter of a texture or a sampler, or null with an <c>INVALID_ENUM</c>.</summary>
    private protected object? GetSamplerParameterValue(WebGLSamplerState state, uint pname)
    {
        switch (pname)
        {
            case TEXTURE_MIN_FILTER: return state.MinFilter;
            case TEXTURE_MAG_FILTER: return state.MagFilter;
            case TEXTURE_WRAP_S: return state.WrapS;
            case TEXTURE_WRAP_T: return state.WrapT;
            case TEXTURE_WRAP_R when IsWebGL2: return state.WrapR;
            case TEXTURE_MIN_LOD when IsWebGL2: return state.MinLod;
            case TEXTURE_MAX_LOD when IsWebGL2: return state.MaxLod;
            case TEXTURE_COMPARE_MODE when IsWebGL2: return state.CompareMode;
            case TEXTURE_COMPARE_FUNC when IsWebGL2: return state.CompareFunc;
            case TEXTURE_MAX_ANISOTROPY_EXT when _extensions.TextureFilterAnisotropic: return state.MaxAnisotropy;
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }
    }

    /// <summary>Generates the levels of the mipmap of the texture bound to a target from its base level (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.8"/>
    [IdlMember("generateMipmap", WebGLSpecs.WebGL1 + "#5.14.8")]
    public void GenerateMipmap(uint target)
    {
        if (!Begin())
            return;

        if (!IsValidTextureTarget(target))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (GetBoundTexture(target) is not { } texture)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var baseLevel = texture.Parameters.BaseLevel;
        var faces = target == TEXTURE_CUBE_MAP ? 6 : 1;
        for (var face = 0; face < faces; face++)
        {
            if (!texture.Images.TryGetValue((face, baseLevel), out var image) || image.Format.IsCompressed || image.Format.IsDepthOrStencil || image.Format.IsInteger
                || (!IsWebGL2 && (!BitOperations.IsPow2(Math.Max(1, image.Width)) || !BitOperations.IsPow2(Math.Max(1, image.Height))))
                || (target == TEXTURE_CUBE_MAP && image.Width != image.Height)
                || (!image.Format.Filterable && !image.Format.IsUnsized))
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }
        }

        // The storage of the generated levels, and of the levels they replace
        long bytes = 0, largestBytes = 0, replacedBytes = 0;
        for (var face = 0; face < faces; face++)
        {
            var image = texture.Images[(face, baseLevel)];
            var (width, height, depth, level) = (image.Width, image.Height, image.Depth, baseLevel);
            while (width > 1 || height > 1 || (target == TEXTURE_3D && depth > 1))
            {
                (width, height, depth, level) = (Math.Max(1, width / 2), Math.Max(1, height / 2), target == TEXTURE_3D ? Math.Max(1, depth / 2) : depth, level + 1);
                var levelBytes = (long)width * height * depth * WebGLImage.BytesPerTexel;
                bytes += levelBytes;
                largestBytes = Math.Max(largestBytes, levelBytes);
                replacedBytes += texture.Images.GetValueOrDefault((face, level))?.StorageBytes ?? 0;
            }
        }

        if (!ReserveTextureStorage(texture, largestBytes, bytes, replacedBytes))
            return;

        var checkInterrupt = RunningScript.InterruptCheck;

        // Only the levels of a 3D texture have fewer slices than the previous one
        var slices = target == TEXTURE_3D ? 2 : 1;
        for (var face = 0; face < faces; face++)
        {
            var level = baseLevel;
            var current = texture.Images[(face, baseLevel)];
            while (current.Width > 1 || current.Height > 1 || (target == TEXTURE_3D && current.Depth > 1))
            {
                level++;
                var next = new WebGLImage(Math.Max(1, current.Width / 2), Math.Max(1, current.Height / 2), target == TEXTURE_3D ? Math.Max(1, current.Depth / 2) : current.Depth, current.Format, current.Type);
                for (var z = 0; z < next.Depth; z++)
                {
                    for (var y = 0; y < next.Height; y++)
                    {
                        for (var x = 0; x < next.Width; x++)
                        {
                            // A box filter of the texels of the previous level
                            var sum = Vector4.Zero;
                            var count = 0;
                            for (var dz = 0; dz < slices; dz++)
                            {
                                var sz = target == TEXTURE_3D ? Math.Min(current.Depth - 1, (z * 2) + dz) : z;
                                for (var dy = 0; dy < 2; dy++)
                                {
                                    for (var dx = 0; dx < 2; dx++)
                                    {
                                        var sx = Math.Min(current.Width - 1, (x * 2) + dx);
                                        var sy = Math.Min(current.Height - 1, (y * 2) + dy);
                                        sum += current.GetLinearColor(sx, sy, sz);
                                        count++;
                                    }
                                }
                            }

                            next.SetLinearColor(x, y, z, sum / count);
                        }
                    }
                }

                texture.Images[(face, level)] = next;
                current = next;
                checkInterrupt?.Invoke();
            }
        }
    }
}

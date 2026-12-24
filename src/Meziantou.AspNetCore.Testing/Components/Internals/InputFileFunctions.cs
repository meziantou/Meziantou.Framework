using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Microsoft.JSInterop;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>The functions that <c>InputFile</c> calls: they give the selected files, and their content, to the component.</summary>
internal sealed class InputFileFunctions(PageJSRuntime runtime)
{
    private readonly ConditionalWeakTable<HtmlInputElement, SelectedFiles> _selectedFiles = [];

    public void Initialize(object callback, Element? element)
    {
        // The component can be removed before the call
        if (element is not HtmlInputElement input)
            return;

        // Selecting the same file again raises the event again
        input.AddEventListener("click", _ => input.Value = "");
        input.AddEventListener("change", _ => NotifyChange(input.Files?.ToArray() ?? []));
#if NET11_0_OR_GREATER
        input.AddEventListener("cancel", _ => NotifyChange([]));
#endif

        void NotifyChange(IReadOnlyList<Meziantou.Framework.WebPlatform.Dom.FileApi.File> files)
        {
            var selectedFiles = _selectedFiles.GetOrCreateValue(input);
            selectedFiles.Clear();
            var browserFiles = files.Select(file => selectedFiles.Add(file, file.Name, DateTimeOffset.FromUnixTimeMilliseconds(file.LastModified), (long)file.Size, file.Type)).ToArray();
            runtime.InvokeDotNet(callback, "NotifyChange", "the change handler of an InputFile", [browserFiles]);
        }
    }

    public async Task<IJSStreamReference> ReadFileDataAsync(Element? element, int fileId)
    {
        var (_, content) = GetFile(element, fileId);
        return new MemoryJSStreamReference(await content.Bytes().ConfigureAwait(true));
    }

    /// <summary>Resizes an image so that it fits a size, and converts it to a format.</summary>
    public async Task<BrowserFileInfo> ConvertToImageFileAsync(Element? element, int fileId, string format, int maxWidth, int maxHeight)
    {
        var (file, content) = GetFile(element, fileId);
        var document = element!.OwnerDocument!;
        var bytes = await content.Bytes().ConfigureAwait(true);
        var image = HtmlImageElement.Create(document);
        try
        {
            image.Src = $"data:{content.Type};base64,{Convert.ToBase64String(bytes)}";
            await image.Decode().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The promise of Blazor is never settled for an invalid image: a test gets the reason instead
            throw new JSException($"The file '{file.Name}' is not an image that can be decoded: {ex.Message}", ex);
        }

        var ratio = Math.Min(1, Math.Min((double)maxWidth / image.NaturalWidth, (double)maxHeight / image.NaturalHeight));
        var canvas = (HtmlCanvasElement)document.CreateElement("canvas");
        canvas.Width = (uint)Math.Round(image.NaturalWidth * ratio, MidpointRounding.AwayFromZero);
        canvas.Height = (uint)Math.Round(image.NaturalHeight * ratio, MidpointRounding.AwayFromZero);
        (canvas.GetContext("2d") as CanvasRenderingContext2D)?.DrawImage(image, 0, 0, canvas.Width, canvas.Height);

        var completion = new TaskCompletionSource<Blob?>();
        canvas.ToBlob(blob => completion.TrySetResult(blob), format);
        var result = await completion.Task.ConfigureAwait(true);

        // A canvas without pixels (a side of a very thin image is rounded to 0) gives no blob: as the script of Blazor does,
        // the component gets the original file, with a size of 0
        return _selectedFiles.GetOrCreateValue((HtmlInputElement)element).Add(result ?? content, file.Name, file.LastModified, (long)(result?.Size ?? 0), format);
    }

    private (BrowserFileInfo Info, Blob Content) GetFile(Element? element, int fileId)
    {
        if (element is HtmlInputElement input && _selectedFiles.TryGetValue(input, out var files) && files.TryGet(fileId, out var file))
            return file;

        throw new JSException($"There is no file with ID {fileId}. The file list may have changed. See https://aka.ms/aspnet/blazor-input-file-multiple-selections.");
    }

    /// <summary>A file, as the component reads it from the JSON of the script.</summary>
    internal sealed record BrowserFileInfo(int Id, string Name, DateTimeOffset LastModified, long Size, string ContentType);

    private sealed class SelectedFiles
    {
        private readonly Dictionary<int, (BrowserFileInfo Info, Blob Content)> _files = [];
        private int _nextId;

        public void Clear() => _files.Clear();

        public bool TryGet(int id, out (BrowserFileInfo Info, Blob Content) file) => _files.TryGetValue(id, out file);

        public BrowserFileInfo Add(Blob content, string name, DateTimeOffset lastModified, long size, string contentType)
        {
            var info = new BrowserFileInfo(++_nextId, name, lastModified, size, contentType);
            _files.Add(info.Id, (info, content));
            return info;
        }
    }
}

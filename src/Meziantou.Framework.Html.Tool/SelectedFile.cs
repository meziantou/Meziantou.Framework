namespace Meziantou.Framework.Html.Tool;

/// <param name="DisplayPath">The path as the user or the glob pattern gives it.</param>
/// <param name="FullPath">The full path of the file.</param>
/// <param name="RootDirectory">The folder that contains the resources of the page.</param>
internal sealed record SelectedFile(string DisplayPath, FullPath FullPath, FullPath RootDirectory);

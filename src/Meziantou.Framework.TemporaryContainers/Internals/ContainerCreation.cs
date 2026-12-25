namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>What is known about the creation of a container before the runtime returns its id, which is what is needed to remove everything a creation that failed or was canceled left behind.</summary>
internal sealed class ContainerCreation
{
    /// <summary>Recorded in the labels of the container, which tells it from the one another process created with the same name.</summary>
    public string InstanceId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Whether the runtime was asked to create the container, whatever its answer. The container can exist from then on, even when the request fails.</summary>
    public bool IsRequested { get; set; }

    /// <summary>The images the runtime was asked to build for the container, which nobody else uses.</summary>
    public List<string> BuiltImages { get; } = [];
}

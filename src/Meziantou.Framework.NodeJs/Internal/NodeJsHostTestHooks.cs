namespace Meziantou.Framework.NodeJs.Internal;

/// <summary>Code that tests run at specific steps of the lifecycle of a host, to reproduce races and failures of the operating system. A hook can throw.</summary>
internal sealed class NodeJsHostTestHooks
{
    /// <summary>Gets or sets a hook called when the host is terminated, before its connections are.</summary>
    public Action? Terminating { get; set; }

    /// <summary>Gets or sets a hook called before reading data from a connection.</summary>
    public Action? Reading { get; set; }

    /// <summary>Gets or sets a hook called before accepting the connection of a worker thread.</summary>
    public Action? AcceptingWorker { get; set; }

    /// <summary>Gets or sets a hook called once the process is killed.</summary>
    public Action? ProcessKilled { get; set; }

    /// <summary>Gets or sets a hook called at the end of the disposal of a host.</summary>
    public Action? Disposed { get; set; }
}

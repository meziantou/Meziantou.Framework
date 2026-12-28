---
title: How it works
description: The scope of an instance on each operating system, the location of the socket, the lifetime of the SingleInstance object, and how malformed messages are handled.
---

## Detecting the first instance

[StartApplication](cref:Meziantou.Framework.SingleInstance.StartApplication) tries to acquire a named mutex derived from the application id, without waiting. The [SingleInstance](cref:Meziantou.Framework.SingleInstance) object that owns the mutex is the first instance; the others get `false`, even in the same process. When the first instance exits or crashes, the operating system releases the mutex, and the next process that calls [StartApplication](cref:Meziantou.Framework.SingleInstance.StartApplication) becomes the first instance.

Calling [StartApplication](cref:Meziantou.Framework.SingleInstance.StartApplication) again after it returned `true` returns `true` and does nothing else. Calling it after [Dispose](cref:Meziantou.Framework.SingleInstance.Dispose) throws an `ObjectDisposedException`.

[StartApplication](cref:Meziantou.Framework.SingleInstance.StartApplication) throws an exception when it cannot do its work. The application is then not the first instance: another call tries again.

- `IOException`: the operating system does not allow the application to create the mutex or to listen for notifications, for instance because another program uses the name of the pipe. An application that prefers to run without notifications can set [StartServer](cref:Meziantou.Framework.SingleInstance.StartServer) to `false` before the second call.
- `UnauthorizedAccessException`: the mutex exists, but the application cannot access it, for instance because the first instance runs with higher privileges.

## Scope of an instance

| Operating system | Scope |
| --- | --- |
| Windows | The logon session of the user: the mutex and the pipe are created in the `Local\` namespace, and the pipe name includes the session id |
| Linux, macOS | The user: the names include a hash of the user name, so other users of the machine get their own instance |

On every operating system, the pipe only accepts connections from processes of the same user. On Windows, the first instance never joins a pipe that another program created with the same name, because it would have the access rights of this program: [StartApplication](cref:Meziantou.Framework.SingleInstance.StartApplication) waits up to one second for the pipe to be released, then throws an `IOException`.

## Location of the socket

On Linux and macOS, .NET implements named pipes with Unix domain sockets. The first instance creates the socket in the first of these folders that works:

1. `$XDG_RUNTIME_DIR/single-instance`, when the variable is set. This is usually the case in the Linux sessions.
2. `~/.local/state/single-instance`.
3. The temporary folder. It is used when the user has no home folder or cannot write to it, as in some containers, when the file system of the other folders does not support sockets, or when the path of the socket is too long there (more than 103 bytes).

The first two folders are created for the user only, so another user cannot prevent the application from listening. On Linux, all the users share the temporary folder: another user can create the file first, and [StartApplication](cref:Meziantou.Framework.SingleInstance.StartApplication) then throws an `IOException`.

[NotifyFirstInstance](cref:Meziantou.Framework.SingleInstance.NotifyFirstInstance) looks for the socket in the same folders, in the same order. The versions of the library up to 3.1.4 always use the temporary folder: the next instances can notify a first instance that uses one of them, for instance while the application is being updated.

.NET also uses `XDG_RUNTIME_DIR` for the mutex, so start all the instances with the same value. A service or a scheduled task often runs without it: it does not see the instance that runs in the session of the user.

## Notifications

When [StartServer](cref:Meziantou.Framework.SingleInstance.StartServer) is `true` (the default), the first instance listens on a named pipe derived from the application id.

[NotifyFirstInstance](cref:Meziantou.Framework.SingleInstance.NotifyFirstInstance) connects to the pipe, sends the process id and the arguments in one message, and closes the connection. The first instance raises [NewInstance](cref:Meziantou.Framework.SingleInstance.NewInstance) for each message. A message that is truncated or malformed is ignored, and so is a message that is not received entirely within 10 seconds of the connection. The first instance keeps accepting the next notifications.

## Lifetime

[SingleInstance](cref:Meziantou.Framework.SingleInstance) implements `IDisposable`. An instance stays the first one until [Dispose](cref:Meziantou.Framework.SingleInstance.Dispose) is called or the process ends, whatever the thread that called [StartApplication](cref:Meziantou.Framework.SingleInstance.StartApplication): this thread can end. So keep the object alive for as long as the application runs: store it in a field of the application, or declare it with `using var` at the top of `Main`, as in [Getting started](02-GettingStarted.md).

[Dispose](cref:Meziantou.Framework.SingleInstance.Dispose) can be called from any thread. It stops the notification server, then releases the mutex: once it returns, another process can become the first instance, even if this process is still running. An application that restarts itself disposes the object, starts the new process, then exits. [NewInstance](cref:Meziantou.Framework.SingleInstance.NewInstance) is not raised for a message that is still being received when [Dispose](cref:Meziantou.Framework.SingleInstance.Dispose) is called. A handler that is already running is not interrupted.

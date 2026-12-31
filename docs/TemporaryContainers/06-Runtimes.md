---
title: Container runtimes
description: The supported container runtimes, how one is detected automatically, how to choose one, and how they differ.
---

The library does not run containers itself: it drives a container runtime installed on the machine.

| Runtime | [ContainerRuntime](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntime) | Talks to |
| --- | --- | --- |
| Docker Engine API | [ContainerRuntime.DockerApi](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntime.DockerApi) | The Docker daemon, over its socket or named pipe, without the `docker` CLI |
| Docker | [ContainerRuntime.Docker](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntime.Docker) | The `docker` CLI |
| Podman | [ContainerRuntime.Podman](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntime.Podman) | The `podman` CLI |
| Apple container | [ContainerRuntime.AppleContainer](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntime.AppleContainer) | Apple's `container` CLI (macOS) |
| WSL containers | [ContainerRuntime.Wslc](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntime.Wslc) | The `wslc` CLI (Windows) |

## Automatic detection

A definition uses [ContainerRuntime.Auto](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntime.Auto) unless you set another runtime. It uses the first runtime of this list that is available:

1. `wslc`, on Windows.
1. Apple's `container`, on macOS.
1. The Docker Engine API.
1. The `docker` CLI.
1. The `podman` CLI.

A runtime is available when its command line is found on the `PATH` (the Docker Engine API needs none) and its daemon answers. A daemon that is installed but stopped does not count: start Docker Desktop, the Podman machine, or Apple's `container` service (`container system start`) before the tests. The first runtime that answers is kept for the rest of the process; when none answers, the next attempt probes them again, so a daemon started later is still found.

When no runtime is available, [StartAsync](cref:Meziantou.Framework.TemporaryContainers.TemporaryContainer.StartAsync) throws an `InvalidOperationException` that lists the runtimes it looked for.

On a machine that has several runtimes, the order matters: a Mac with both Apple's `container` and Docker Desktop uses Apple's `container` as long as its service runs, and a Windows machine with `wslc` uses it. Choose the runtime explicitly to use another one.

## Choose a runtime

Set [Runtime](cref:Meziantou.Framework.TemporaryContainers.ContainerDefinition.Runtime) on the definition:

<!-- ref:../../samples/Meziantou.Framework.TemporaryContainers.Samples/DocumentationExamples.cs;region=TemporaryContainers_SelectRuntime;format=md-fenced-code-block;dedent=true -->
```csharp
var definition = ContainerDefinition.CreateRedis();
definition.Runtime = ContainerRuntime.Podman; // ContainerRuntime.Auto by default
```
<!-- endref -->

To let each developer and build agent choose, read the runtime from the environment and check that it answers before the tests:

<!-- ref:../../samples/Meziantou.Framework.TemporaryContainers.Samples/DocumentationExamples.cs;region=TemporaryContainers_RuntimeFromEnvironment;format=md-fenced-code-block;dedent=true -->
```csharp
var runtime = Environment.GetEnvironmentVariable("TEST_CONTAINER_RUNTIME") switch
{
    "docker" => ContainerRuntime.Docker,
    "podman" => ContainerRuntime.Podman,
    _ => ContainerRuntime.Auto,
};

// Probes the runtime: runs a command or connects to the daemon
if (!await runtime.IsSupportedAsync())
    throw new InvalidOperationException($"The container runtime '{runtime}' is not available.");
```
<!-- endref -->

[IsSupportedAsync](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntime.IsSupportedAsync) runs a command or opens a connection to the daemon. It caches a success, not a failure. [VolumeDefinition.Runtime](cref:Meziantou.Framework.TemporaryContainers.VolumeDefinition.Runtime) chooses the runtime of a volume the same way.

## Connect to a Docker daemon

The `docker` and `podman` runtimes connect wherever their command line is configured to (contexts, `DOCKER_HOST`). The Docker Engine API runtime finds the daemon the way the docker CLI does, and uses the first source that is set:

1. `DOCKER_HOST`: `unix://`, `npipe://`, `tcp://`, `http://` or `https://`. As with the docker CLI, a `tcp://` address without a port uses port 2375, with or without TLS, and an address without a host uses `localhost`: `tcp://docker.example.com` is `tcp://docker.example.com:2375`, and `tcp://:2376` is `tcp://localhost:2376`. An IPv6 address is written between brackets, followed only by the port: the runtime rejects the addresses that the docker CLI rejects, such as `tcp://[::1/64]` or a user name with `[`. It also rejects an address that contains a bidirectional control character, whose host would not resolve, and a user name with `@`.
2. The docker context named by `DOCKER_CONTEXT`.
3. The current context of `config.json` (`currentContext`, set by `docker context use`). The configuration directory is `DOCKER_CONFIG`, `~/.docker` by default. A context reached over TCP uses the TLS certificates stored with it, and honors `skip-tls-verify`. Like the docker CLI, the runtime uses the address of a context as written: a `tcp://` address without a port connects to port 80, or 443 with TLS, so write the port of the daemon in the context.
4. Otherwise, or with the `default` context, the sockets of the usual distributions, in this order, and the `docker_engine` named pipe on Windows:

   | Socket | Daemon |
   | --- | --- |
   | `/var/run/docker.sock` | Docker Engine, Docker Desktop |
   | `~/.docker/run/docker.sock`, `~/.docker/desktop/docker.sock` (Linux) | Docker Desktop without the default socket |
   | `~/.colima/default/docker.sock`, `~/.colima/docker.sock` | Colima |
   | `~/.orbstack/run/docker.sock` | OrbStack |
   | `~/.rd/docker.sock` | Rancher Desktop |
   | `$XDG_RUNTIME_DIR/docker.sock` (`/run/user/$UID` on Linux) | Rootless Docker |
   | `$XDG_RUNTIME_DIR/podman/podman.sock` | Podman |

A `DOCKER_HOST` or a context that cannot be used (a missing context, an `ssh://` address) is not replaced by another daemon: the runtime is unavailable, as the docker CLI would fail.

For `DOCKER_HOST` with `tcp://` or `https://`, TLS follows the environment variables of the docker CLI:

- `DOCKER_TLS_VERIFY` turns on TLS and verifies the daemon certificate against the authorities of `ca.pem`. The file can hold several certificates, such as an intermediate authority and its root. The certificate must also be issued for the host name or the IP address of `DOCKER_HOST`, which is checked in the same way on every system.
- `DOCKER_TLS` alone turns on TLS without verifying the daemon certificate.
- The `ca.pem`, `cert.pem` and `key.pem` files are read from `DOCKER_CERT_PATH`, the configuration directory by default. `cert.pem` and `key.pem` are the client certificate, when the daemon requires one.

The runtime connects to a daemon of this machine (a socket, a named pipe, `localhost`) directly. A daemon on another machine is reached through the proxies of the environment (`HTTP_PROXY`, `ALL_PROXY`), except for the standard input of a command, which always connects directly.

Like the docker CLI, the runtime gives the proxies of the `proxies` section of `config.json` to the containers and to the builds, as environment variables and build arguments. The proxies set for the address of the daemon, such as `tcp://docker.example.com:2376`, are used instead of the `default` ones. A variable of the definition wins.

When no daemon answers, the "not available" exception lists each endpoint the runtime tried and why it failed. The [Logger](cref:Meziantou.Framework.TemporaryContainers.ContainerLoggingOptions.Logger) of a container logs, at the `Debug` level, the endpoint the Docker Engine API uses, or why the Auto runtime did not use it.

A daemon on another machine publishes the ports of the containers on that machine: see [Connect to a remote daemon](04-Configuration/04-Ports.md#connect-to-a-remote-daemon) for the address to connect to.

## Runtime differences

| | Docker Engine API, Docker | Podman | Apple container | wslc |
| --- | --- | --- | --- | --- |
| Volumes ([TemporaryVolume](cref:Meziantou.Framework.TemporaryContainers.TemporaryVolume)) | Yes | Yes | Yes, no driver | No |
| Networks ([TemporaryNetwork](cref:Meziantou.Framework.TemporaryContainers.TemporaryNetwork)), several networks per container | Yes | Yes | Yes, no driver | No |
| Network aliases | Yes | Yes | With a [DNS domain](04-Configuration/07-Networks.md#aliases-with-apples-container) | No |
| Pause, restart | Yes | Yes | No (a restart is a stop and a start) | Pause only (a restart is a stop and a start) |
| [Hostname](cref:Meziantou.Framework.TemporaryContainers.ContainerDefinition.Hostname) | Yes | Yes | No | Yes |
| Privileged mode, extra hosts, healthcheck, stop signal and timeout, exposed ports, tmpfs options ([Advanced options](04-Configuration/08-AdvancedOptions.md)) | Yes | Yes | No | Not verified |
| [HostIp](cref:Meziantou.Framework.TemporaryContainers.ContainerPort.HostIp) of a port | Yes, except Windows containers | Yes | Yes, IPv4 only | No, loopback forwarding of WSL |
| [PullPolicy.Never](cref:Meziantou.Framework.TemporaryContainers.PullPolicy.Never) | Yes | Yes | Yes | No |
| [Platform](cref:Meziantou.Framework.TemporaryContainers.ContainerDefinition.Platform) of a container | Yes | Yes | Yes | No |
| Built images removed and cleaned up | Yes | Yes | Yes | No, they are not labeled |
| Anonymous volumes removed with the container | Yes | Yes | Yes | No |
| [Reaper](07-Cleanup.md#remove-the-containers-as-soon-as-the-process-dies) | Yes, with a local daemon | Yes, with a local daemon | No | No |
| Standard output and standard error told apart in the logs, [ContainerLogsOptions.IncludeStandardOutput and IncludeStandardError](cref:Meziantou.Framework.TemporaryContainers.ContainerLogsOptions.IncludeStandardOutput) | Yes | Yes | No | Yes |
| Logs of the earlier runs of a container that is started again | Yes | Yes | No, the start clears them | Yes |
| Log timestamps, [ContainerLogsOptions.Since and Until](cref:Meziantou.Framework.TemporaryContainers.ContainerLogsOptions.Since) | Yes | Yes | No | Yes, clock of the WSL virtual machine |

With Apple's `container`, verified with version 1.8.0:

- The logs do not tell the standard error from the standard output: every entry is reported as [LogStream.Stdout](cref:Meziantou.Framework.TemporaryContainers.LogStream.Stdout), and selecting a single stream throws a `NotSupportedException`.
- The command line does not end the logs it follows when the container exits. The library inspects the container every 500 ms while it follows its logs, so the end of the logs is reported about a second after the exit.
- The command line loses the permissions of a file copied on its own. The library sets them after the copy with `chmod`, which the image must have, along with a shell: otherwise, copying a file whose permissions are not `0644` to the container throws a [ContainerRuntimeException](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntimeException).
- A build fails with "changes out of order" when an exception of the `.dockerignore` file (`!logs/keep.log`) brings back a file below an excluded directory. The library then copies the files of the context that are not excluded to a temporary directory, and builds that copy.

The Docker Engine API cannot send [ExecOptions.StandardInput](cref:Meziantou.Framework.TemporaryContainers.ExecOptions.StandardInput) to a daemon reached over a named pipe, the default on Windows: use the `docker` runtime there.

Every runtime reports a failed operation with a [ContainerRuntimeException](cref:Meziantou.Framework.TemporaryContainers.ContainerRuntimeException). See [Troubleshooting](10-Troubleshooting.md).

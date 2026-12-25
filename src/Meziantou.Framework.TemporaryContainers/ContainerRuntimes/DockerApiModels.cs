using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.TemporaryContainers.Internals;

internal static class DockerApiModels
{
    internal sealed class Version
    {
        public string? ApiVersion { get; set; }
        public string? MinAPIVersion { get; set; }
        public string? Os { get; set; }
    }

    internal sealed class ErrorResponse
    {
        public string? Message { get; set; }
    }

    internal sealed class CreateContainerResponse
    {
        public string? Id { get; set; }
    }

    internal sealed class ContainerSummary
    {
        public string? Id { get; set; }
        public Dictionary<string, string>? Labels { get; set; }
    }

    internal sealed class VolumeInspectResponse
    {
        public string? Name { get; set; }
        public Dictionary<string, string>? Labels { get; set; }
    }

    internal sealed class PullProgress
    {
        public string? Id { get; set; }

        /// <summary>The data of the message, whose type depends on <see cref="Id"/>.</summary>
        public JsonElement? Aux { get; set; }
        public string? Stream { get; set; }
        public string? Error { get; set; }
        public ErrorDetail? ErrorDetail { get; set; }
    }

    internal sealed class ErrorDetail
    {
        public string? Message { get; set; }
    }

    internal sealed class ExecCreateResponse
    {
        public string? Id { get; set; }
    }

    internal sealed class ExecInspectResponse
    {
        public bool Running { get; set; }

        /// <summary>The exit code, which the daemon only records once it has processed the exit of the process. See <see cref="DockerStateDto.ExitCode"/> for its range.</summary>
        public long? ExitCode { get; set; }
    }

    internal sealed class ExecCreateRequest
    {
        public bool AttachStdout { get; set; }
        public bool AttachStderr { get; set; }
        public bool AttachStdin { get; set; }
        public bool Tty { get; set; }
        public bool Privileged { get; set; }
        public string[]? Cmd { get; set; }
        public string[]? Env { get; set; }
        public string? User { get; set; }
        public string? WorkingDir { get; set; }
    }

    internal sealed class ExecStartRequest
    {
        public bool Detach { get; set; }
        public bool Tty { get; set; }
    }

    internal sealed class CreateContainerRequest
    {
        public string? Image { get; set; }
        public string? Hostname { get; set; }
        public string? User { get; set; }
        public string? WorkingDir { get; set; }
        public Dictionary<string, string>? Labels { get; set; }
        public string[]? Env { get; set; }
        public string[]? Entrypoint { get; set; }
        public string[]? Cmd { get; set; }
        public Dictionary<string, EmptyObject>? ExposedPorts { get; set; }
        public HostConfig? HostConfig { get; set; }
        public NetworkingConfig? NetworkingConfig { get; set; }
        public Healthcheck? Healthcheck { get; set; }
        public int? StopTimeout { get; set; }
        public string? StopSignal { get; set; }
    }

    internal sealed class Healthcheck
    {
        public string[]? Test { get; set; }

        /// <summary>The durations are in nanoseconds.</summary>
        public long? Interval { get; set; }
        public long? Timeout { get; set; }
        public long? StartPeriod { get; set; }
        public int? Retries { get; set; }
    }

    internal sealed class Ulimit
    {
        public string? Name { get; set; }
        public long Soft { get; set; }
        public long Hard { get; set; }
    }

    internal sealed class NetworkCreateRequest
    {
        public string? Name { get; set; }
        public string? Driver { get; set; }
        public bool Internal { get; set; }
        public bool CheckDuplicate { get; set; }
        public Dictionary<string, string>? Labels { get; set; }
    }

    internal sealed class NetworkConnectRequest
    {
        public string? Container { get; set; }
        public EndpointSettings? EndpointConfig { get; set; }
    }

    internal sealed class NetworkSummary
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public Dictionary<string, string>? Labels { get; set; }
    }

    internal sealed class VolumeListResponse
    {
        public List<VolumeSummary>? Volumes { get; set; }
    }

    internal sealed class VolumeSummary
    {
        public string? Name { get; set; }
        public Dictionary<string, string>? Labels { get; set; }
    }

    internal sealed class VolumeCreateRequest
    {
        public string? Name { get; set; }
        public string? Driver { get; set; }
        public Dictionary<string, string>? DriverOpts { get; set; }
        public Dictionary<string, string>? Labels { get; set; }
    }

    internal sealed class EmptyObject
    {
        public static EmptyObject Instance { get; } = new EmptyObject();
    }

    internal sealed class HostConfig
    {
        public bool ReadonlyRootfs { get; set; }
        public long? Memory { get; set; }
        public long? NanoCpus { get; set; }
        public string? NetworkMode { get; set; }
        public Dictionary<string, List<DockerPortBindingDto>?>? PortBindings { get; set; }
        public List<Mount>? Mounts { get; set; }
        public Dictionary<string, string>? Tmpfs { get; set; }
        public bool Privileged { get; set; }
        public string[]? CapAdd { get; set; }
        public string[]? CapDrop { get; set; }
        public string[]? ExtraHosts { get; set; }
        public long? ShmSize { get; set; }
        public Ulimit[]? Ulimits { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool AutoRemove { get; set; }
    }

    internal sealed class Mount
    {
        public string? Type { get; set; }
        public string? Source { get; set; }
        public string? Target { get; set; }

        [JsonPropertyName("ReadOnly")]
        public bool ReadOnly { get; set; }
    }

    internal sealed class NetworkingConfig
    {
        public Dictionary<string, EndpointSettings>? EndpointsConfig { get; set; }
    }

    internal sealed class EndpointSettings
    {
        public string[]? Aliases { get; set; }
    }

    internal sealed class AuthConfigFile
    {
        public Dictionary<string, AuthEntry>? Auths { get; set; }
        public string? CredsStore { get; set; }
        public Dictionary<string, string>? CredHelpers { get; set; }
        public Dictionary<string, ProxyConfiguration?>? Proxies { get; set; }
    }

    internal sealed class ProxyConfiguration
    {
        public string? HttpProxy { get; set; }
        public string? HttpsProxy { get; set; }
        public string? NoProxy { get; set; }
        public string? FtpProxy { get; set; }
        public string? AllProxy { get; set; }
    }

    internal sealed class AuthEntry
    {
        public string? Auth { get; set; }
        public string? Username { get; set; }
        public string? Password { get; set; }
        public string? IdentityToken { get; set; }
    }

    internal sealed class CredentialHelperGetResponse
    {
        public string? ServerURL { get; set; }
        public string? Username { get; set; }
        public string? Secret { get; set; }
    }

    internal sealed class RegistryAuthHeader
    {
        public string? ServerAddress { get; set; }
        public string? Username { get; set; }
        public string? Password { get; set; }
        public string? IdentityToken { get; set; }
    }

    /// <summary>The metadata the daemon reports for a container path in the <c>X-Docker-Container-Path-Stat</c> header.</summary>
    internal sealed class ContainerPathStat
    {
        public string? Name { get; set; }
        public long Size { get; set; }
        public uint Mode { get; set; }
        public string? LinkTarget { get; set; }

        /// <summary>The mode is a Go <c>os.FileMode</c>, whose highest bit marks a directory.</summary>
        [JsonIgnore]
        public bool IsDirectory => (Mode & 0x8000_0000) != 0;

        /// <summary>The <c>os.ModeSymlink</c> bit of the Go <c>os.FileMode</c>.</summary>
        [JsonIgnore]
        public bool IsSymbolicLink => (Mode & 0x0800_0000) != 0;
    }
}

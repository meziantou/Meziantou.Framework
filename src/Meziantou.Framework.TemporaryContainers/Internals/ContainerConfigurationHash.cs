using System.Security.Cryptography;
using System.Text;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Hashes what a container is made of, so a process that adopts a container through <see cref="ContainerDefinition.ReuseId"/> can tell whether it was created from the same definition.</summary>
internal static class ContainerConfigurationHash
{
    /// <summary>Computes the hash of a definition.</summary>
    /// <remarks>Only what ends up in the container counts: how the library waits for it, logs it, or pulls its image does not. A credential the library generated is left out, since every process generates its own; the adopting process reads the value back from the container instead.</remarks>
    public static string Compute(ContainerDefinition definition)
    {
        var builder = new StringBuilder();
        Append(builder, "image", definition.Image switch
        {
            RegistryImage registry => "registry:" + registry.Name,
            DockerfileImage dockerfile => "dockerfile:" + dockerfile.DockerfilePath + "|" + dockerfile.ContextDirectory + GetBuildSettings(dockerfile.Settings),
            ArchiveImage archive => "archive:" + archive.ArchivePath,
            ExistingImage existing => "existing:" + existing.ImageId,
            var other => other.ToString(),
        });

        // Only added when set, so the hash of a container created before the platform could be chosen does not change.
        if (definition.Platform is not null)
            Append(builder, "platform", definition.Platform);

        Append(builder, "name", definition.Name);
        Append(builder, "hostname", definition.Hostname);
        Append(builder, "user", definition.User);
        Append(builder, "workdir", definition.WorkingDirectory);

        foreach (var token in definition.Entrypoint)
            Append(builder, "entrypoint", token);

        foreach (var token in definition.Command)
            Append(builder, "command", token);

        foreach (var (name, value) in definition.Environment.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            if (!definition.IsGeneratedEnvironmentValue(name, value))
                Append(builder, "env", name + "=" + value);
        }

        foreach (var (name, value) in definition.Labels.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
            Append(builder, "label", name + "=" + value);

        foreach (var port in definition.Ports.OrderBy(static port => port.Port))
            Append(builder, "port", string.Create(CultureInfo.InvariantCulture, $"{port.HostIp}:{port.HostPort}:{port.Port}") + (port.Protocol is ContainerPortProtocol.Tcp ? "" : "/" + port.ProtocolName));

        foreach (var port in definition.ExposedPorts)
            Append(builder, "expose", string.Create(CultureInfo.InvariantCulture, $"{port.Port}/{ContainerPort.GetProtocolName(port.Protocol)}"));

        foreach (var mount in definition.Mounts)
        {
            Append(builder, "mount", mount switch
            {
                BindMount bind => string.Create(CultureInfo.InvariantCulture, $"bind|{bind.Source}|{bind.Target}|{bind.ReadOnly}"),
                VolumeMount volume => string.Create(CultureInfo.InvariantCulture, $"volume|{volume.Name}|{volume.Target}|{volume.ReadOnly}"),
                OwnedVolumeMount owned => string.Create(CultureInfo.InvariantCulture, $"volume|{owned.Volume.Name}|{owned.Target}|{owned.ReadOnly}"),
                TmpfsMount tmpfs => "tmpfs|" + tmpfs.Target + (tmpfs.FormatOptions() is { Length: > 0 } options ? "|" + options : ""),
                var other => other.ToString(),
            });
        }

        Append(builder, "network", definition.Network.Network);
        Append(builder, "alias", definition.Network.Alias);
        Append(builder, "memory", definition.Resources.MemoryLimit?.ToString(CultureInfo.InvariantCulture));
        Append(builder, "cpus", definition.Resources.CpuLimit?.ToString(CultureInfo.InvariantCulture));
        Append(builder, "read-only", definition.Resources.ReadOnlyRootFilesystem ? "true" : "false");

        // The options below were added later. They are only hashed when they are set, so a container created by an
        // earlier version of the library keeps the hash it was created with.
        foreach (var attachment in definition.Network.Attachments)
            Append(builder, "network-attachment", attachment.Network + "|" + string.Join(',', attachment.Aliases));

        AppendIfSet(builder, "shm-size", definition.Resources.SharedMemorySize?.ToString(CultureInfo.InvariantCulture));
        foreach (var ulimit in definition.Resources.Ulimits)
            Append(builder, "ulimit", ulimit.Format());

        AppendIfSet(builder, "privileged", definition.Privileged ? "true" : null);
        foreach (var capability in definition.CapAdd)
            Append(builder, "cap-add", capability);

        foreach (var capability in definition.CapDrop)
            Append(builder, "cap-drop", capability);

        foreach (var host in definition.ExtraHosts)
            Append(builder, "extra-host", host.Format());

        AppendIfSet(builder, "healthcheck", definition.Healthcheck?.GetHashValue());
        AppendIfSet(builder, "stop-timeout", definition.StopTimeout is { } stopTimeout ? ((long)stopTimeout.TotalSeconds).ToString(CultureInfo.InvariantCulture) : null);
        AppendIfSet(builder, "stop-signal", definition.StopSignal);
        foreach (var argument in definition.AdditionalCreateArguments)
            Append(builder, "create-argument", argument);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    /// <summary>Computes the hash of the content of the Dockerfile of a definition. Returns <see langword="null"/> when there is none, or when it cannot be read, which the build reports.</summary>
    public static string? ComputeDockerfileHash(ContainerDefinition definition)
    {
        if (definition.Image is not DockerfileImage dockerfile)
            return null;

        try
        {
            using var stream = File.OpenRead(dockerfile.DockerfilePath);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void AppendIfSet(StringBuilder builder, string name, string? value)
    {
        if (value is not null)
            Append(builder, name, value);
    }

    /// <summary>The build options that change the content of the image. Nothing is added for the default options, so the hash of a container created before the options existed does not change.</summary>
    private static string GetBuildSettings(DockerfileBuildSettings settings)
    {
        var builder = new StringBuilder();
        foreach (var (name, value) in settings.BuildArguments)
            Append(builder, "build-arg", name + "=" + value);

        foreach (var (name, value) in settings.Labels)
            Append(builder, "build-label", name + "=" + value);

        if (settings.Target is not null)
            Append(builder, "target", settings.Target);

        if (settings.Platform is not null)
            Append(builder, "build-platform", settings.Platform);

        return builder.Length is 0 ? "" : "|" + builder;
    }

    /// <summary>Appends one field. The length prefix keeps a value containing a separator from being read as two fields.</summary>
    private static void Append(StringBuilder builder, string name, string? value)
    {
        builder.Append(name).Append(':');
        if (value is null)
        {
            builder.Append("null\n");
            return;
        }

        builder.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('\n');
    }
}

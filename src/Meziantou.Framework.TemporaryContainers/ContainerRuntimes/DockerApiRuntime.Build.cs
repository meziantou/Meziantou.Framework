using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Meziantou.Framework.TemporaryContainers.Internals;

internal sealed partial class DockerApiRuntime
{
    /// <summary>The number of lines of the output of a build that its failure reports.</summary>
    private const int MaxReportedBuildLines = 50;

    private async Task<string> BuildImageAsync(ContainerDefinition definition, DockerfileImage dockerfile, CancellationToken cancellationToken)
    {
        var settings = dockerfile.Settings;
        var contextDirectory = Path.GetFullPath(dockerfile.ContextDirectory);
        var dockerfileName = Path.GetRelativePath(contextDirectory, Path.GetFullPath(dockerfile.DockerfilePath)).Replace('\\', '/');

        // The daemon only ever sees the build context, so a Dockerfile stored outside of it is added to the archive under a name of our own.
        (string SourcePath, string EntryName)? additionalFile = null;
        if (Path.IsPathRooted(dockerfileName) || dockerfileName.StartsWith("../", StringComparison.Ordinal))
        {
            dockerfileName = "Dockerfile.meziantou-tc-" + Guid.NewGuid().ToString("N");
            additionalFile = (dockerfile.DockerfilePath, dockerfileName);
        }

        var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
        var dockerfileContent = await File.ReadAllTextAsync(dockerfile.DockerfilePath, cancellationToken).ConfigureAwait(false);
        var isBuildKit = await SupportsBuildKitAsync(connection, cancellationToken).ConfigureAwait(false);

        // The classic builder does not know the heredocs. It does not always fail either: it can build an image without
        // running their content.
        if (!isBuildKit && DockerfileBaseImages.HasHeredoc(dockerfileContent))
            throw CreateException($"Unable to build the image from '{dockerfile.DockerfilePath}': the Dockerfile contains a heredoc, which needs BuildKit, and the daemon does not support it.", statusCode: null);

        // The context is archived into the body of the request as it is sent, rather than into a temporary file first.
        var ignore = await DockerIgnore.LoadAsync(contextDirectory, dockerfile.DockerfilePath, dockerfileName, cancellationToken).ConfigureAwait(false);
        Action<string>? onSocketSkipped = definition.Logging.Logger is { } logger ? path => Log.SocketSkipped(logger, dockerfile.DockerfilePath, path) : null;
        using var content = DockerApiTarArchive.CreateContent((stream, ct) => DockerApiTarArchive.WriteDirectoryAsync(stream, contextDirectory, entryPrefix: "", additionalFile, ignore, onSocketSkipped, ct));

        // The daemon pulls the base images itself. The classic builder takes the credentials of the registries with the
        // request, like the docker CLI sends them. BuildKit does not: it only takes them from a session the client keeps
        // open, so the private images are pulled first, and it finds them on the machine.
        var pull = settings.Pull;
        IReadOnlyCollection<string> pullFailures = [];
        string? registryConfig = null;
        if (isBuildKit)
        {
            (var isPrivateImagePulled, pullFailures) = await PullPrivateBaseImagesAsync(definition, dockerfile, dockerfileContent, cancellationToken).ConfigureAwait(false);
            if (isPrivateImagePulled)
                pull = false;
        }
        else
        {
            var images = DockerfileBaseImages.Parse(dockerfileContent, settings.BuildArguments);
            if (images.Count > 0)
                registryConfig = await _authProvider.GetRegistryConfigHeaderValueAsync(images, cancellationToken).ConfigureAwait(false);
        }

        var tag = ImageBuild.GetTag(definition, dockerfile);
        var endpoint = CreateBuildEndpoint(definition, dockerfile, tag, dockerfileName, isBuildKit, pull, GetProxyVariables(connection, definition.Logging.Logger));
        using var request = new HttpRequestMessage(HttpMethod.Post, BuildEndpoint(connection, endpoint))
        {
            Content = content,
        };

        if (registryConfig is not null)
            request.Headers.TryAddWithoutValidation("X-Registry-Config", registryConfig);

        try
        {
            using var response = await SendRequestAsync(connection, request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw await CreateRequestExceptionAsync(response, request.Method.Method, request.RequestUri?.AbsolutePath ?? "/build", cancellationToken).ConfigureAwait(false);

            // The daemon answers as soon as the build starts, so a failure is only reported in the stream of messages that follows.
            await ReadProgressAsync(response, "Unable to build the image from '" + dockerfile.DockerfilePath + "': ", cancellationToken, ImageBuild.CreateOutputCallback(definition, dockerfile)).ConfigureAwait(false);
        }
        catch (ContainerRuntimeException ex) when (pullFailures.Count > 0 && ex.InnerException is null)
        {
            // The builder only says that it is not allowed to pull the image, as it has no credentials
            throw CreateException(ex.Message + "\nSome base images could not be pulled before the build:\n" + string.Join('\n', pullFailures), ex.StatusCode);
        }

        return tag;
    }

    private static string CreateBuildEndpoint(ContainerDefinition definition, DockerfileImage dockerfile, string tag, string dockerfileName, bool isBuildKit, bool pull, IReadOnlyList<KeyValuePair<string, string>> proxyVariables)
    {
        var settings = dockerfile.Settings;

        // 'forcerm' also removes the containers of the classic builder when the build fails. BuildKit creates none.
        var endpoint = new StringBuilder("/build?rm=1&forcerm=1");
        if (isBuildKit)
            endpoint.Append("&version=2");

        // The labels are what the cleanup and the reaper find a built image by.
        var labels = ImageBuild.GetLabels(definition, dockerfile, includeLibraryLabels: true);
        endpoint.Append("&dockerfile=").Append(Uri.EscapeDataString(dockerfileName))
            .Append("&t=").Append(Uri.EscapeDataString(tag))
            .Append("&labels=").Append(Uri.EscapeDataString(JsonSerializer.Serialize(labels, DockerApiJsonContext.Default.DictionaryStringString)));

        var buildArguments = new Dictionary<string, string>(settings.BuildArguments, StringComparer.Ordinal);
        foreach (var (name, value) in proxyVariables)
            buildArguments.TryAdd(name, value);

        if (buildArguments.Count > 0)
            endpoint.Append("&buildargs=").Append(Uri.EscapeDataString(JsonSerializer.Serialize(buildArguments, DockerApiJsonContext.Default.DictionaryStringString)));

        if (settings.Target is not null)
            endpoint.Append("&target=").Append(Uri.EscapeDataString(settings.Target));

        if (settings.GetPlatform(definition) is { } platform)
            endpoint.Append("&platform=").Append(Uri.EscapeDataString(platform));

        if (settings.NoCache)
            endpoint.Append("&nocache=1");

        if (pull)
            endpoint.Append("&pull=1");

        return endpoint.ToString();
    }

    /// <summary>Determines whether the daemon builds with BuildKit, as it tells the docker CLI. The daemons of the Windows containers and the service of podman do not.</summary>
    private async Task<bool> SupportsBuildKitAsync(DockerApiConnection connection, CancellationToken cancellationToken)
    {
        if (connection.IsWindowsDaemon)
            return false;

        using var request = new HttpRequestMessage(HttpMethod.Get, "/_ping");
        using var response = await SendRequestAsync(connection, request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode && response.Headers.TryGetValues("Builder-Version", out var values) && values.Contains("2", StringComparer.Ordinal);
    }

    /// <summary>Pulls the base images whose registry has credentials. An image that cannot be pulled is not a failure: the builder may not need it, for instance because it belongs to a stage that is not built.</summary>
    /// <returns>Whether a private image was pulled, in which case the builder must not pull the images again: it would do it without the credentials. The other images are then up to date too. And why some images could not be pulled.</returns>
    private async Task<(bool IsPrivateImagePulled, IReadOnlyCollection<string> Failures)> PullPrivateBaseImagesAsync(ContainerDefinition definition, DockerfileImage dockerfile, string dockerfileContent, CancellationToken cancellationToken)
    {
        var settings = dockerfile.Settings;
        var privateImages = new List<(string Name, string? Platform)>();
        var publicImages = new List<(string Name, string? Platform)>();
        var hasUnknownImage = false;
        foreach (var reference in DockerfileBaseImages.ParseReferences(dockerfileContent, settings.BuildArguments))
        {
            // The rest of the name is only known by the builder
            if (!reference.IsComplete)
            {
                hasUnknownImage = true;
                continue;
            }

            var platform = reference.Platform switch
            {
                null => settings.GetPlatform(definition),
                "" => null,
                var value => value,
            };
            var images = await _authProvider.HasCredentialsAsync(reference.Name, cancellationToken).ConfigureAwait(false) ? privateImages : publicImages;
            images.Add((ImageReference.WithDefaultTag(reference.Name), platform));
        }

        var logger = definition.Logging.Logger;
        var failures = new List<string>();
        var isPrivateImagePulled = false;
        foreach (var (name, platform) in privateImages)
            isPrivateImagePulled |= await TryPullAsync(name, platform).ConfigureAwait(false);

        if (settings.Pull && isPrivateImagePulled)
        {
            foreach (var (name, platform) in publicImages)
                await TryPullAsync(name, platform).ConfigureAwait(false);

            if (hasUnknownImage && logger is not null)
                Log.BaseImagesNotRefreshed(logger, dockerfile.DockerfilePath);
        }

        return (isPrivateImagePulled, failures);

        async Task<bool> TryPullAsync(string name, string? platform)
        {
            try
            {
                if (!settings.Pull && await ImageExistsAsync(name, platform, logger, cancellationToken).ConfigureAwait(false))
                    return false;

                await PullImageAsync(name, platform, logger, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (ContainerRuntimeException ex)
            {
                failures.Add(ex.Message);
                if (logger is not null)
                    Log.BaseImageNotPulled(logger, dockerfile.DockerfilePath, name);

                return false;
            }
        }
    }

    private async Task<string> LoadImageAsync(ArchiveImage archive, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(archive.ArchivePath);
        using var content = new StreamContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-tar");

        using var response = await SendAsync(HttpMethod.Post, "/images/load", content, cancellationToken, completionOption: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        var output = await ReadProgressAsync(response, "Unable to load the image archive '" + archive.ArchivePath + "': ", cancellationToken).ConfigureAwait(false);
        return ContainerImageOutputParser.TryParseLoadedImage(output)
            ?? throw CreateException("Unable to determine the image reference from the load output: " + output, statusCode: null);
    }

    private async Task<string> ReadProgressAsync(HttpResponseMessage response, string errorPrefix, CancellationToken cancellationToken, Action<string>? onOutput = null)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadProgressAsync(stream, errorPrefix, onOutput, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
            throw CreateConnectionException(connection, ex);
        }
    }

    /// <summary>Reads the stream of JSON messages the daemon answers a build, a load or a pull with, and returns the text they carry. A failure is only ever reported there.</summary>
    internal async Task<string> ReadProgressAsync(Stream stream, string errorPrefix, Action<string>? onOutput, CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        var trace = new BuildKitTraceReader();
        using var reader = new StreamReader(stream, leaveOpen: true);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Length is 0)
                continue;

            var progress = JsonSerializer.Deserialize(line, DockerApiJsonContext.Default.PullProgress);
            var errorMessage = progress?.ErrorDetail?.Message ?? progress?.Error;
            if (!string.IsNullOrEmpty(errorMessage))
                throw CreateException(errorPrefix + errorMessage + FormatLastLines(output.ToString()), statusCode: null);

            if (progress?.Stream is { } text)
            {
                output.Append(text);
                onOutput?.Invoke(text);
            }
            else if (progress is { Id: "moby.buildkit.trace", Aux: { ValueKind: JsonValueKind.String } aux } && aux.TryGetBytesFromBase64(out var message))
            {
                var traceText = trace.Read(message);
                output.Append(traceText);
                if (onOutput is not null)
                {
                    foreach (var traceLine in traceText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        onOutput(traceLine);
                }
            }
        }

        return output.ToString();
    }

    /// <summary>Formats the end of the output of a build, which is where the command that failed says why.</summary>
    private static string FormatLastLines(string output)
    {
        var lines = output.Split('\n').Select(static line => line.TrimEnd('\r')).Where(static line => line.Length > 0).ToList();
        if (lines.Count is 0)
            return "";

        return "\nOutput:\n" + string.Join('\n', lines.TakeLast(MaxReportedBuildLines));
    }
}

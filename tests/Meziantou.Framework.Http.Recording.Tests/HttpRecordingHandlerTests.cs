using System.IO.Compression;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;

namespace Meziantou.Framework.Http.Recording.Tests;

public sealed class HttpRecordingHandlerTests
{
    private static HttpRecordingHandler CreateHandler(
        HttpMessageHandler innerHandler,
        IHttpRecordingStore store,
        HttpRecordingOptions? options = null)
    {
        return new HttpRecordingHandler(innerHandler, store, options);
    }

    private static HttpClient CreateClient(HttpRecordingHandler handler)
    {
        return new HttpClient(handler)
        {
            BaseAddress = new Uri("https://example.com"),
        };
    }

    [Fact]
    public void ReadmeExample_IgnoringRequestBody()
    {
        #region HttpRecordingOptions_IgnoringRequestBody
        var options = new HttpRecordingOptions
        {
            RequestMatcher = DefaultHttpRequestMatcher.IgnoringRequestBody,
        };
        #endregion

        Assert.Same(DefaultHttpRequestMatcher.IgnoringRequestBody, options.RequestMatcher);
    }

    [Fact]
    public async Task ReadmeExample_AutoWithThrowOnMiss()
    {
        #region HttpRecordingOptions_AutoWithThrowOnMiss
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Auto,
            MissBehavior = HttpRecordingMissBehavior.Throw,
        };
        #endregion

        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK);
        using var handler = CreateHandler(innerHandler, new InMemoryRecordingStore(), options);
        using var client = CreateClient(handler);
        await Assert.ThrowsAsync<HttpRecordingMissException>(() => client.GetAsync("/api/test"));
        Assert.Equal(0, innerHandler.CallCount);
    }

    [Fact]
    public async Task ReadmeExample_AutoSave()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "hello");
        var store = new InMemoryRecordingStore();
        {
            #region HttpRecordingOptions_AutoSave
            var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Auto, AutoSave = true };
            await using var recordingHandler = new HttpRecordingHandler(innerHandler, store, options);
            #endregion

            using var client = CreateClient(recordingHandler);
            using var response = await client.GetAsync("/api/test");
        }

        Assert.Single(store.SavedEntries);
    }

    [Fact]
    public async Task ReadmeExample_Sanitizers()
    {
        #region HttpRecordingOptions_Sanitizers
        var options = new HttpRecordingOptions
        {
            Sanitizers =
            {
                new HeaderRemovalSanitizer("Authorization", "Cookie"),
                new UriQueryParameterSanitizer("api_key", "sig"),
            },
        };
        #endregion

        options.Mode = HttpRecordingMode.Record;
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "hello");
        var store = new InMemoryRecordingStore();
        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/test?api_key=secret-key");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer secret-token");
        using var response = await client.SendAsync(request);
        await handler.SaveAsync();

        var entry = Assert.Single(store.SavedEntries);
        Assert.DoesNotContain("secret-key", entry.RequestUri);
        Assert.False(entry.RequestHeaders?.ContainsKey("Authorization") ?? false);
    }

    [Fact]
    public async Task RecordMode_CallsInnerHandler_AndRecordsEntry()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "hello");
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/test");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, innerHandler.CallCount);

        await handler.SaveAsync();
        Assert.Single(store.SavedEntries);
        Assert.Equal("GET", store.SavedEntries[0].Method);
        Assert.Contains("/api/test", store.SavedEntries[0].RequestUri);
    }

    [Fact]
    public async Task ReplayMode_ReturnsRecordedResponse_WithoutCallingInner()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/test",
                StatusCode = 200,
                ResponseBody = "recorded"u8.ToArray(),
                ResponseHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = ["text/plain; charset=utf-8"],
                },
            },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Replay };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/test");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, innerHandler.CallCount);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("recorded", body);
    }

    [Fact]
    public async Task ReplayMode_MissBehaviorThrow_ThrowsException()
    {
        var store = new InMemoryRecordingStore();
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK);
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            MissBehavior = HttpRecordingMissBehavior.Throw,
        };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<HttpRecordingMissException>(() => client.GetAsync("/api/missing"));
        Assert.Equal("GET", ex.Method);
        Assert.Contains("/api/missing", ex.RequestUri);
    }

    [Fact]
    public async Task ReplayMode_MissBehaviorReturnDefault_Returns500()
    {
        var store = new InMemoryRecordingStore();
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK);
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            MissBehavior = HttpRecordingMissBehavior.ReturnDefault,
        };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/missing");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("No recorded response found", body);
    }

    [Fact]
    public async Task AutoMode_ReplaysExistingMatch()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/test",
                StatusCode = 200,
                ResponseBody = "cached"u8.ToArray(),
            },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Auto };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/test");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, innerHandler.CallCount);
    }

    [Fact]
    public async Task AutoMode_RecordsOnMiss()
    {
        var store = new InMemoryRecordingStore();
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "new-response");
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Auto };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/new");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, innerHandler.CallCount);

        await handler.SaveAsync();
        Assert.Single(store.SavedEntries);
    }

    [Fact]
    public async Task RecordMode_AppliesSanitizer()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK);
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Record,
            Sanitizers = { new HeaderRemovalSanitizer("Authorization") },
        };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/test");
        request.Headers.Add("Authorization", "Bearer secret");
        using var response = await client.SendAsync(request);

        await handler.SaveAsync();
        var entry = Assert.Single(store.SavedEntries);
        Assert.NotNull(entry.RequestHeaders);
        Assert.DoesNotContain("Authorization", entry.RequestHeaders);
    }

    [Fact]
    public async Task ReplayMode_FIFO_MultipleIdenticalRequests()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/data",
                StatusCode = 200,
                ResponseBody = "first"u8.ToArray(),
            },
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/data",
                StatusCode = 200,
                ResponseBody = "second"u8.ToArray(),
            },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Replay };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response1 = await client.GetAsync("/api/data");
        var body1 = await response1.Content.ReadAsStringAsync();
        Assert.Equal("first", body1);

        using var response2 = await client.GetAsync("/api/data");
        var body2 = await response2.Content.ReadAsStringAsync();
        Assert.Equal("second", body2);
    }

    [Fact]
    public async Task InitializeAsync_CanBeCalledExplicitly()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/test",
                StatusCode = 204,
            },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Replay };

        using var handler = CreateHandler(innerHandler, store, options);
        await handler.InitializeAsync();

        using var client = CreateClient(handler);
        using var response = await client.GetAsync("/api/test");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task RecordMode_CapturesPostBody()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.Created);
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var content = new StringContent("{\"name\":\"test\"}", System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/api/items", content);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await handler.SaveAsync();

        var entry = Assert.Single(store.SavedEntries);
        Assert.Equal("POST", entry.Method);
        Assert.NotNull(entry.RequestBody);
        Assert.Contains("test", System.Text.Encoding.UTF8.GetString(entry.RequestBody));
    }

    [Fact]
    public async Task Integration_JsonStore_RecordThenReplay()
    {
        using var recordingsFile = TemporaryFile.Create("recordings.json");
        var recordingsPath = (string)recordingsFile;
        File.Delete(recordingsPath);
        var (app, baseAddress) = await StartTestServerAsync();
        try
        {
            using var recordInnerHandler = new SocketsHttpHandler();
            using var recordHandler = new HttpRecordingHandler(recordInnerHandler, new JsonHttpRecordingStore(recordingsPath), new HttpRecordingOptions
            {
                Mode = HttpRecordingMode.Record,
            });

            using var recordClient = new HttpClient(recordHandler)
            {
                BaseAddress = baseAddress,
            };

            using (var response = await recordClient.GetAsync("/api/text"))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("hello integration", await response.Content.ReadAsStringAsync());
            }

            using (var response = await recordClient.GetAsync("/api/items/42?b=2&a=1"))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("{\"id\":42,\"name\":\"item-42\"}", await response.Content.ReadAsStringAsync());
            }

            using var postContent = new StringContent("posted-value");
            using (var response = await recordClient.PostAsync("/api/echo", postContent))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("echo:posted-value", await response.Content.ReadAsStringAsync());
            }

            await recordHandler.SaveAsync();
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        using var replayInnerHandler = new SocketsHttpHandler();
        using var replayHandler = new HttpRecordingHandler(replayInnerHandler, new JsonHttpRecordingStore(recordingsPath), new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
        });

        using var replayClient = new HttpClient(replayHandler)
        {
            BaseAddress = baseAddress,
        };

        using (var response = await replayClient.GetAsync("/api/text"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("hello integration", await response.Content.ReadAsStringAsync());
        }

        using (var response = await replayClient.GetAsync("/api/items/42?a=1&b=2"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("{\"id\":42,\"name\":\"item-42\"}", await response.Content.ReadAsStringAsync());
        }

        using var replayPostContent = new StringContent("posted-value");
        using (var response = await replayClient.PostAsync("/api/echo", replayPostContent))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("echo:posted-value", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Integration_HarStore_RecordThenReplay()
    {
        using var recordingsFile = TemporaryFile.Create("recordings.har");
        var recordingsPath = (string)recordingsFile;
        File.Delete(recordingsPath);
        var (app, baseAddress) = await StartTestServerAsync();
        try
        {
            using var recordInnerHandler = new SocketsHttpHandler();
            using var recordHandler = new HttpRecordingHandler(recordInnerHandler, new HarHttpRecordingStore(recordingsPath), new HttpRecordingOptions
            {
                Mode = HttpRecordingMode.Record,
            });

            using var recordClient = new HttpClient(recordHandler)
            {
                BaseAddress = baseAddress,
            };

            using (var response = await recordClient.GetAsync("/api/binary"))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("AAECAwQF/w==", Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync()));
            }

            using var postContent = new ByteArrayContent(new byte[] { 0x00, 0x01, 0x7F, 0x80, 0xFF });
            using (var response = await recordClient.PostAsync("/api/echo", postContent))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("echo-bytes:00017F80FF", await response.Content.ReadAsStringAsync());
            }

            await recordHandler.SaveAsync();
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        using var replayInnerHandler = new SocketsHttpHandler();
        using var replayHandler = new HttpRecordingHandler(replayInnerHandler, new HarHttpRecordingStore(recordingsPath), new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
        });

        using var replayClient = new HttpClient(replayHandler)
        {
            BaseAddress = baseAddress,
        };

        using (var response = await replayClient.GetAsync("/api/binary"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("AAECAwQF/w==", Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync()));
        }

        using var replayPostContent = new ByteArrayContent(new byte[] { 0x00, 0x01, 0x7F, 0x80, 0xFF });
        using (var response = await replayClient.PostAsync("/api/echo", replayPostContent))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("echo-bytes:00017F80FF", await response.Content.ReadAsStringAsync());
        }
    }

    private static async Task<(WebApplication App, Uri BaseAddress)> StartTestServerAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var app = builder.Build();
        app.MapGet("/api/text", static () => Results.Text("hello integration"));
        app.MapGet("/api/token", static () => Results.Text("""{"access_token":"s3cr3t-t0ken"}""", "application/json"));
        app.MapGet("/api/items/{id:int}", static (int id) => Results.Json(new { id, name = $"item-{id}" }));
        app.MapGet("/redirect", static () => Results.Redirect("/api/text"));
        app.MapPost("/login", static () => Results.Redirect("/api/text"));
        app.MapGet("/api/binary", static () => Results.Bytes(new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0xFF }, "application/octet-stream"));
        app.MapPost("/api/echo", static async (HttpRequest request) =>
        {
            await using var stream = new MemoryStream();
            await request.Body.CopyToAsync(stream);
            var bytes = stream.ToArray();
            if (request.ContentType is not null && request.ContentType.StartsWith("text/plain", StringComparison.Ordinal))
            {
                return Results.Text("echo:" + System.Text.Encoding.UTF8.GetString(bytes));
            }

            return Results.Text("echo-bytes:" + Convert.ToHexString(bytes));
        });

        await app.StartAsync();
        var address = app.Urls.First(static u => u.StartsWith("http://", StringComparison.Ordinal));
        return (app, new Uri(address));
    }

    [Fact]
    public async Task AutoMode_MissBehaviorThrow_DoesNotCallInnerHandler()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Auto,
            MissBehavior = HttpRecordingMissBehavior.Throw,
        };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        await Assert.ThrowsAsync<HttpRecordingMissException>(() => client.GetAsync("/api/data"));
        Assert.Equal(0, innerHandler.CallCount);
    }

    [Fact]
    public async Task AutoMode_MissBehaviorReturnDefault_DoesNotCallInnerHandler()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Auto,
            MissBehavior = HttpRecordingMissBehavior.ReturnDefault,
        };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, innerHandler.CallCount);
    }

    [Fact]
    public async Task AutoMode_DefaultMissBehavior_RecordsRealCall()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Auto };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, innerHandler.CallCount);

        await handler.SaveAsync();
        Assert.Single(store.SavedEntries);
    }

    [Fact]
    public async Task AutoMode_TwoIdenticalRequests_RecordBothAndReplayLater()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Auto };

        using (var handler = CreateHandler(innerHandler, store, options))
        {
            using var client = CreateClient(handler);
            using var response1 = await client.GetAsync("/api/poll");
            using var response2 = await client.GetAsync("/api/poll");
            await handler.SaveAsync();
        }

        // A recorded entry must not be replayed within the session that produced it, otherwise the second request
        // consumes the first one's recording and the file cannot replay its own scenario.
        Assert.Equal(2, innerHandler.CallCount);
        Assert.HasCount(2, store.SavedEntries);

        var replayStore = new InMemoryRecordingStore(store.SavedEntries);
        using var replayInner = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var replayHandler = CreateHandler(replayInner, replayStore, new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var replayClient = CreateClient(replayHandler);

        using var replayed1 = await replayClient.GetAsync("/api/poll");
        using var replayed2 = await replayClient.GetAsync("/api/poll");
        Assert.Equal(HttpStatusCode.OK, replayed1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replayed2.StatusCode);
        Assert.Equal(0, replayInner.CallCount);
    }

    [Fact]
    public async Task RecordMode_ReplacesExistingEntries_DoesNotAppend()
    {
        var existing = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/data",
                StatusCode = 200,
                ResponseBody = "stale"u8.ToArray(),
            },
        };
        var store = new InMemoryRecordingStore(existing);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "fresh");
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data");
        await handler.SaveAsync();

        var entry = Assert.Single(store.SavedEntries);
        Assert.Equal("fresh", System.Text.Encoding.UTF8.GetString(entry.ResponseBody!));
    }

    [Fact]
    public async Task ReplayMode_DifferentPostBodies_ReturnTheirOwnResponse()
    {
        var store = new InMemoryRecordingStore();
        using (var recordInner = new EchoHttpHandler())
        using (var recordHandler = CreateHandler(recordInner, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Record }))
        {
            using var recordClient = CreateClient(recordHandler);
            using var recordGetUser = new StringContent("{getUser}");
            using var first = await recordClient.PostAsync("/graphql", recordGetUser);
            using var recordDeleteAll = new StringContent("{deleteAll}");
            using var second = await recordClient.PostAsync("/graphql", recordDeleteAll);
            await recordHandler.SaveAsync();
        }

        var replayStore = new InMemoryRecordingStore(store.SavedEntries);
        using var replayInner = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(replayInner, replayStore, new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = CreateClient(handler);

        // Requested in the opposite order: matching on the body must not hand back the other query's response.
        using var deleteAllContent = new StringContent("{deleteAll}");
        using var deleteAll = await client.PostAsync("/graphql", deleteAllContent);
        using var getUserContent = new StringContent("{getUser}");
        using var getUser = await client.PostAsync("/graphql", getUserContent);

        Assert.Equal("echo:{deleteAll}", await deleteAll.Content.ReadAsStringAsync());
        Assert.Equal("echo:{getUser}", await getUser.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CustomMatcher_CanMatchOnRequestBody()
    {
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Record,
            RequestMatcher = new RequestBodyMatcher(),
        };

        using (var recordInner = new EchoHttpHandler())
        using (var recordHandler = CreateHandler(recordInner, store, options))
        {
            using var recordClient = CreateClient(recordHandler);
            using var recordContent = new StringContent("{getUser}");
            using var recorded = await recordClient.PostAsync("/graphql", recordContent);
            await recordHandler.SaveAsync();
        }

        var replayStore = new InMemoryRecordingStore(store.SavedEntries);
        using var replayInner = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(replayInner, replayStore, new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            RequestMatcher = new RequestBodyMatcher(),
        });
        using var client = CreateClient(handler);

        using var replayContent = new StringContent("{getUser}");
        using var response = await client.PostAsync("/graphql", replayContent);
        Assert.Equal("echo:{getUser}", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, replayInner.CallCount);
    }

    [Fact]
    public async Task Sanitizer_IsAppliedToLookupEntry_SoCustomMatcherStillMatches()
    {
        var store = new InMemoryRecordingStore();
        var recordOptions = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Record,
            RequestMatcher = new AuthorizationHeaderMatcher(),
            Sanitizers = { new HeaderRemovalSanitizer("Authorization") },
        };

        using (var recordInner = new FakeHttpHandler(HttpStatusCode.OK, "recorded"))
        using (var recordHandler = CreateHandler(recordInner, store, recordOptions))
        {
            using var recordClient = CreateClient(recordHandler);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/data");
            request.Headers.Add("Authorization", "Bearer secret");
            using var recorded = await recordClient.SendAsync(request);
            await recordHandler.SaveAsync();
        }

        var replayStore = new InMemoryRecordingStore(store.SavedEntries);
        using var replayInner = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(replayInner, replayStore, new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            RequestMatcher = new AuthorizationHeaderMatcher(),
            Sanitizers = { new HeaderRemovalSanitizer("Authorization") },
        });
        using var client = CreateClient(handler);

        using var replayRequest = new HttpRequestMessage(HttpMethod.Get, "/api/data");
        replayRequest.Headers.Add("Authorization", "Bearer secret");
        using var response = await client.SendAsync(replayRequest);

        Assert.Equal("recorded", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UriQueryParameterSanitizer_RedactsSecretAndStillReplays()
    {
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Record,
            Sanitizers = { new UriQueryParameterSanitizer("api_key") },
        };

        using (var recordInner = new FakeHttpHandler(HttpStatusCode.OK, "recorded"))
        using (var recordHandler = CreateHandler(recordInner, store, options))
        {
            using var recordClient = CreateClient(recordHandler);
            using var recorded = await recordClient.GetAsync("/api/data?api_key=SUPERSECRET&page=1");
            await recordHandler.SaveAsync();
        }

        var entry = Assert.Single(store.SavedEntries);
        Assert.DoesNotContain("SUPERSECRET", entry.RequestUri);
        Assert.Contains("page=1", entry.RequestUri);

        var replayStore = new InMemoryRecordingStore(store.SavedEntries);
        using var replayInner = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(replayInner, replayStore, new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            Sanitizers = { new UriQueryParameterSanitizer("api_key") },
        });
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data?api_key=SUPERSECRET&page=1");
        Assert.Equal("recorded", await response.Content.ReadAsStringAsync());
    }

    // System.Uri only changes the case of the percent-encodings of a URL that contains other characters that it rewrites
    [Theory]
    [InlineData("caf%C3%A9", "test")]
    [InlineData("test", "caf%C3%A9")]
    [InlineData("secret%7e1", "test")]
    public async Task UriQueryParameterSanitizer_ReplaysWithAnotherSecret(string recordedSecret, string replayedSecret)
    {
        var store = new InMemoryRecordingStore();
        using (var recordInner = new FakeHttpHandler(HttpStatusCode.OK, "recorded"))
        using (var recordHandler = CreateHandler(recordInner, store, new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Record,
            Sanitizers = { new UriQueryParameterSanitizer("user") },
        }))
        {
            using var recordClient = CreateClient(recordHandler);
            using var recorded = await recordClient.GetAsync($"/api/%7bid%7d?user={recordedSecret}&filter=%7b%22a%22%3a1%7d");
            await recordHandler.SaveAsync();
        }

        var entry = Assert.Single(store.SavedEntries);
        Assert.Contains("?user=***&", entry.RequestUri);

        using var replayInner = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(replayInner, new InMemoryRecordingStore(store.SavedEntries), new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            Sanitizers = { new UriQueryParameterSanitizer("user") },
        });
        using var client = CreateClient(handler);

        using var response = await client.GetAsync($"/api/%7bid%7d?user={replayedSecret}&filter=%7b%22a%22%3a1%7d");
        Assert.Equal("recorded", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RecordMode_StripsCredentialsFromRequestUri()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK);
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = new HttpClient(handler);

        using var response = await client.GetAsync("https://user:password@example.com/api/data");
        await handler.SaveAsync();

        var entry = Assert.Single(store.SavedEntries);
        Assert.DoesNotContain("password", entry.RequestUri);
    }

    [Fact]
    public async Task RecordMode_NonSeekableStreamContent_IsRecorded()
    {
        using var innerHandler = new ConsumingHttpHandler();
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var content = new StreamContent(CreateNonSeekableStream("payload-bytes"u8.ToArray()));
        using var response = await client.PostAsync("/api/upload", content);

        await handler.SaveAsync();
        var entry = Assert.Single(store.SavedEntries);
        Assert.Equal("payload-bytes", System.Text.Encoding.UTF8.GetString(entry.RequestBody!));
    }

    [Fact]
    public async Task RecordMode_WhenRecordingFails_DisposesTheResponse()
    {
        using var content = new DisposeTrackingContent("body");
        using var innerHandler = new FakeHttpHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Record,
            Sanitizers = { new ThrowingSanitizer() },
        };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync("/api/data"));

        // The response never reaches the caller, so the handler must dispose it rather than leak its connection.
        Assert.True(content.IsDisposed);
    }

    [Fact]
    public async Task ReplayMode_ResponseCarriesTheRequestMessage()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new() { Method = "GET", RequestUri = "https://example.com/api/data", StatusCode = 200 },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data");

        Assert.NotNull(response.RequestMessage);
        Assert.Equal(new Uri("https://example.com/api/data"), response.RequestMessage.RequestUri);
    }

    [Fact]
    public async Task ReplayMode_RoundTripsReasonPhraseAndVersion()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/data",
                StatusCode = 599,
                ReasonPhrase = "Vendor Failure",
                HttpVersion = "2.0",
            },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data");

        Assert.Equal(599, (int)response.StatusCode);
        Assert.Equal("Vendor Failure", response.ReasonPhrase);
        Assert.Equal(new Version(2, 0), response.Version);
    }

    [Fact]
    public async Task ReplayMode_IgnoresRecordedContentLength()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/data",
                StatusCode = 200,
                ResponseHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = ["application/json; charset=utf-8"],
                    ["Content-Length"] = ["99999"],
                },
                ResponseBody = "hello"u8.ToArray(),
            },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data");

        Assert.Equal(5, response.Content.Headers.ContentLength);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.Equal("hello", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("HEAD", 200, "Content-Length", "123", "", 123L)]
    [InlineData("head", 200, "content-length", "123", null, 123L)]
    [InlineData("HEAD", 304, "Content-Length", "123", "", 123L)]
    [InlineData("HEAD", 200, "Content-Length", "5000000000", "", 5_000_000_000L)]
    [InlineData("HEAD", 200, "Content-Length", "99999", "hello", 5L)]
    [InlineData("HEAD", 200, "Content-Length", "invalid", "", 0L)]
    [InlineData("HEAD", 200, "Content-Length", "-1", "", 0L)]
    [InlineData("HEAD", 200, "Content-Length", null, "", 0L)]
    [InlineData("GET", 200, "Content-Length", "123", "", 0L)]
    [InlineData("GET", 304, "Content-Length", "123", "", 0L)]
    [InlineData("GET", 304, "Content-Length", "5000000000", "", 0L)] // HttpClient cannot buffer a response with this length
    public async Task ReplayMode_ContentLengthOfResponseWithoutBody(string method, int statusCode, string headerName, string? recordedValue, string? body, long expected)
    {
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = method,
                RequestUri = "https://example.com/api/data",
                StatusCode = statusCode,
                ResponseHeaders = new Dictionary<string, string[]>(StringComparer.Ordinal) { [headerName] = recordedValue is null ? null! : [recordedValue] },
                ResponseBody = body is null ? null : Encoding.UTF8.GetBytes(body),
            },
        };
        using var handler = new HttpRecordingHandler(new InMemoryRecordingStore(entries), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = CreateClient(handler);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/data");

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.Content.Headers.ContentLength);
        if (expected <= int.MaxValue)
        {
            Assert.Equal(body ?? "", await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeadRequest_RecordThenReplay_KeepsTheContentLength(bool isHar)
    {
        using var temporaryFile = TemporaryFile.Create("recordings");
        File.Delete(temporaryFile);
        IHttpRecordingStore CreateStore() => isHar ? new HarHttpRecordingStore(temporaryFile) : new JsonHttpRecordingStore(temporaryFile);

        using var innerHandler = new FakeHttpHandler(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
            response.Content.Headers.ContentLength = 123;
            return response;
        });
        using (var handler = CreateHandler(innerHandler, CreateStore(), new HttpRecordingOptions { Mode = HttpRecordingMode.Record }))
        using (var client = CreateClient(handler))
        using (var request = new HttpRequestMessage(HttpMethod.Head, "/api/data"))
        using (var response = await client.SendAsync(request))
        {
            Assert.Equal(123, response.Content.Headers.ContentLength);
            await handler.SaveAsync();
        }

        using var replayHandler = new HttpRecordingHandler(CreateStore(), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var replayClient = CreateClient(replayHandler);
        using var replayRequest = new HttpRequestMessage(HttpMethod.Head, "/api/data");
        using var replayResponse = await replayClient.SendAsync(replayRequest);

        Assert.Equal(123, replayResponse.Content.Headers.ContentLength);
        Assert.Empty(await replayResponse.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1000)]
    public async Task ReplayMode_OutOfRangeStatusCode_ThrowsDiagnosableError(int statusCode)
    {
        var entries = new List<HttpRecordingEntry>
        {
            new() { Method = "GET", RequestUri = "https://example.com/api/data", StatusCode = statusCode },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync("/api/data"));
        Assert.Contains("out-of-range status code", exception.Message);
    }

    [Fact]
    public async Task ReplayMode_CanceledToken_Throws()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new() { Method = "GET", RequestUri = "https://example.com/api/data", StatusCode = 200 },
        };
        var store = new InMemoryRecordingStore(entries);
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.InternalServerError);
        using var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = CreateClient(handler);
        await handler.InitializeAsync();

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("/api/data", cts.Token));
    }

    [Fact]
    public async Task ReplayMode_Passthrough_CallsInnerHandlerWithoutRecording()
    {
        var store = new InMemoryRecordingStore();
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            MissBehavior = HttpRecordingMissBehavior.Passthrough,
        };

        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data");
        Assert.Equal("live", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, innerHandler.CallCount);

        await handler.SaveAsync();
        Assert.Empty(store.SavedEntries);
    }

    [Theory]
    [InlineData(HttpRecordingMode.Record)]
    [InlineData(HttpRecordingMode.Auto)]
    public void Constructor_WithoutInnerHandler_RequiresReplayMode(HttpRecordingMode mode)
    {
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = mode };

        var exception = Assert.Throws<ArgumentException>(() => new HttpRecordingHandler(store, options));
        Assert.Contains(nameof(HttpRecordingMode.Replay), exception.Message);
    }

    [Fact]
    public void Constructor_WithoutInnerHandler_RejectsPassthrough()
    {
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            MissBehavior = HttpRecordingMissBehavior.Passthrough,
        };

        Assert.Throws<ArgumentException>(() => new HttpRecordingHandler(store, options));
    }

    [Fact]
    public async Task Constructor_WithoutInnerHandler_ReplaysWithoutTouchingTheNetwork()
    {
        var entries = new List<HttpRecordingEntry>
        {
            new() { Method = "GET", RequestUri = "https://example.com/api/data", StatusCode = 204 },
        };
        var store = new InMemoryRecordingStore(entries);
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Replay };

        using var handler = new HttpRecordingHandler(store, options);
        using var client = CreateClient(handler);

        using var response = await client.GetAsync("/api/data");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task AutoSave_SavesOnAsyncDispose()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Auto, AutoSave = true };

        await using (var handler = CreateHandler(innerHandler, store, options))
        {
            using var client = CreateClient(handler);
            using var response = await client.GetAsync("/api/data");
        }

        Assert.Single(store.SavedEntries);
    }

    [Fact]
    public async Task WithoutAutoSave_AsyncDisposeSavesNothing()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Auto };

        await using (var handler = CreateHandler(innerHandler, store, options))
        {
            using var client = CreateClient(handler);
            using var response = await client.GetAsync("/api/data");
        }

        Assert.Empty(store.SavedEntries);
    }

    [Fact]
    public async Task Documentation_RecordThenReplay()
    {
        using var recordingFile = TemporaryFile.Create("GetText.json");
        var recordingPath = (string)recordingFile;
        File.Delete(recordingPath);

        var (app, serverUrl) = await StartTestServerAsync();
        try
        {
            // First run: no recording yet, the request reaches the server
            await GetTextWithRecordingAsync(recordingPath, serverUrl);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        Assert.True(File.Exists(recordingPath));

        // Later run: the server is stopped, the response comes from the recording
        await GetTextWithRecordingAsync(recordingPath, serverUrl);
    }

    private static async Task GetTextWithRecordingAsync(string recordingPath, Uri serverUrl)
    {
        #region HttpRecording_RecordThenReplay
        var store = new JsonHttpRecordingStore(recordingPath);
        var options = new HttpRecordingOptions { AutoSave = true }; // Mode is Auto by default

        using var innerHandler = new SocketsHttpHandler();
        await using var recordingHandler = new HttpRecordingHandler(innerHandler, store, options);
        using var httpClient = new HttpClient(recordingHandler);

        // The first run calls the server and records the response. Later runs replay it.
        var text = await httpClient.GetStringAsync(new Uri(serverUrl, "/api/text"));
        Assert.Equal("hello integration", text);
        #endregion
    }

    private static async Task<(string RecordingPath, Uri ServerUrl)> RecordDocumentationRequestsAsync(TemporaryFile recordingFile, HttpRecordingOptions? options, params string[] paths)
    {
        var recordingPath = (string)recordingFile;
        File.Delete(recordingPath);

        var (app, serverUrl) = await StartTestServerAsync();
        try
        {
            options ??= new HttpRecordingOptions();
            options.Mode = HttpRecordingMode.Record;
            using var innerHandler = new SocketsHttpHandler();
            using var handler = new HttpRecordingHandler(innerHandler, new JsonHttpRecordingStore(recordingPath), options);
            using var client = new HttpClient(handler);
            foreach (var path in paths)
            {
                using var response = await client.GetAsync(new Uri(serverUrl, path));
                response.EnsureSuccessStatusCode();
            }

            await handler.SaveAsync();
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        return (recordingPath, serverUrl);
    }

    [Fact]
    public async Task Documentation_ReplayWithoutInnerHandler()
    {
        using var recordingFile = TemporaryFile.Create("recordings.json");
        var (recordingPath, serverUrl) = await RecordDocumentationRequestsAsync(recordingFile, options: null, "/api/text");

        #region HttpRecording_ReplayWithoutInnerHandler
        var store = new JsonHttpRecordingStore(recordingPath);
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Replay };

        // Without an inner handler, no request can reach the network
        using var recordingHandler = new HttpRecordingHandler(store, options);
        using var httpClient = new HttpClient(recordingHandler);

        Assert.Equal("hello integration", await httpClient.GetStringAsync(new Uri(serverUrl, "/api/text")));

        // Nothing was recorded for this request: Replay throws by default
        await Assert.ThrowsAsync<HttpRecordingMissException>(() => httpClient.GetStringAsync(new Uri(serverUrl, "/api/items/1")));
        #endregion
    }

    [Fact]
    public async Task Documentation_RecordingsAreConsumedInOrder()
    {
        using var recordingFile = TemporaryFile.Create("recordings.json");
        var (recordingPath, serverUrl) = await RecordDocumentationRequestsAsync(recordingFile, options: null, "/api/text");

        #region HttpRecording_RecordingsAreConsumedInOrder
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Replay };
        using var recordingHandler = new HttpRecordingHandler(new JsonHttpRecordingStore(recordingPath), options);
        using var httpClient = new HttpClient(recordingHandler);

        // The recording holds one GET /api/text: it answers the first request only
        Assert.Equal("hello integration", await httpClient.GetStringAsync(new Uri(serverUrl, "/api/text")));
        await Assert.ThrowsAsync<HttpRecordingMissException>(() => httpClient.GetStringAsync(new Uri(serverUrl, "/api/text")));
        #endregion
    }

    [Fact]
    public async Task Documentation_CustomRequestMatcher()
    {
        using var recordingFile = TemporaryFile.Create("recordings.json");
        var (recordingPath, serverUrl) = await RecordDocumentationRequestsAsync(recordingFile, new HttpRecordingOptions { RequestMatcher = new PathOnlyRequestMatcher() }, "/api/items/42?timestamp=1");

        #region HttpRecording_UseCustomRequestMatcher
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            RequestMatcher = new PathOnlyRequestMatcher(),
        };
        using var recordingHandler = new HttpRecordingHandler(new JsonHttpRecordingStore(recordingPath), options);
        using var httpClient = new HttpClient(recordingHandler);

        // Recorded as /api/items/42?timestamp=1: the query string is not part of the fingerprint
        var json = await httpClient.GetStringAsync(new Uri(serverUrl, "/api/items/42?timestamp=2"));
        Assert.Equal("""{"id":42,"name":"item-42"}""", json);
        #endregion
    }

    [Fact]
    public async Task Documentation_ReturnDefaultOnMiss()
    {
        using var recordingFile = TemporaryFile.Create("recordings.json");
        var recordingPath = (string)recordingFile;
        File.Delete(recordingPath);

        #region HttpRecording_ReturnDefaultOnMiss
        var options = new HttpRecordingOptions
        {
            Mode = HttpRecordingMode.Replay,
            MissBehavior = HttpRecordingMissBehavior.ReturnDefault,
        };
        using var recordingHandler = new HttpRecordingHandler(new JsonHttpRecordingStore(recordingPath), options);
        using var httpClient = new HttpClient(recordingHandler);

        using var response = await httpClient.GetAsync(new Uri("https://example.com/api/items/1"));
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("No recorded response found for GET https://example.com/api/items/1.", await response.Content.ReadAsStringAsync());
        #endregion
    }

    [Fact]
    public async Task Documentation_MissException()
    {
        using var recordingFile = TemporaryFile.Create("recordings.json");
        var recordingPath = (string)recordingFile;
        File.Delete(recordingPath);

        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Replay };
        using var recordingHandler = new HttpRecordingHandler(new JsonHttpRecordingStore(recordingPath), options);
        using var httpClient = new HttpClient(recordingHandler);

        #region HttpRecording_MissException
        var exception = await Assert.ThrowsAsync<HttpRecordingMissException>(
            () => httpClient.GetAsync(new Uri("https://example.com/api/items?token=secret")));

        // The message is safe to log: query values are masked
        Assert.Equal("No recorded response found for GET https://example.com/api/items?token=***.", exception.Message);

        // The properties hold the request as it was sent
        Assert.Equal("GET", exception.Method);
        Assert.Equal("https://example.com/api/items?token=secret", exception.RequestUri);
        #endregion
    }

    [Fact]
    public async Task Documentation_ResponseBodySanitizer()
    {
        using var recordingFile = TemporaryFile.Create("recordings.json");

        #region HttpRecording_UseResponseBodySanitizer
        var options = new HttpRecordingOptions
        {
            Sanitizers = { new ResponseBodySanitizer("s3cr3t-t0ken") },
        };
        #endregion

        var (recordingPath, serverUrl) = await RecordDocumentationRequestsAsync(recordingFile, options, "/api/token");
        Assert.DoesNotContain("s3cr3t-t0ken", await File.ReadAllTextAsync(recordingPath));

        using var replayHandler = new HttpRecordingHandler(new JsonHttpRecordingStore(recordingPath), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var replayClient = new HttpClient(replayHandler);
        Assert.Equal("""{"access_token":"***"}""", await replayClient.GetStringAsync(new Uri(serverUrl, "/api/token")));
    }

    [Fact]
    public async Task Documentation_HarStore()
    {
        using var recordingFile = TemporaryFile.Create("recordings.har");
        var recordingPath = (string)recordingFile;
        File.Delete(recordingPath);
        var (app, serverUrl) = await StartTestServerAsync();
        try
        {
            #region HttpRecording_HarStore
            var store = new HarHttpRecordingStore(recordingPath);
            var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record };

            using var innerHandler = new SocketsHttpHandler();
            using var recordingHandler = new HttpRecordingHandler(innerHandler, store, options);
            using var httpClient = new HttpClient(recordingHandler);

            await httpClient.GetStringAsync(new Uri(serverUrl, "/api/text"));

            // Writes an HTTP Archive (HAR 1.2) file
            await recordingHandler.SaveAsync();
            #endregion
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        var document = Meziantou.Framework.HttpArchive.HarDocument.Parse(await File.ReadAllTextAsync(recordingPath));
        Assert.Equal("1.2", document.Log?.Version);
        Assert.Single(document.Log?.Entries ?? []);
    }

    [Theory]
    [InlineData(HttpRecordingMode.Record)]
    [InlineData(HttpRecordingMode.Replay)]
    [InlineData(HttpRecordingMode.Auto)]
    public void Send_ThrowsWithoutCallingInnerHandler(HttpRecordingMode mode)
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        using var handler = CreateHandler(innerHandler, new InMemoryRecordingStore(), new HttpRecordingOptions { Mode = mode });
        using var client = CreateClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/data");

        Assert.Throws<NotSupportedException>(() => client.Send(request));
        Assert.Equal(0, innerHandler.CallCount);
    }

    [Fact]
    public async Task RedirectedRequests_AreReplayed()
    {
        var store = new InMemoryRecordingStore();
        var (app, serverUrl) = await StartTestServerAsync();
        try
        {
            using var innerHandler = new SocketsHttpHandler();
            using var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Record });
            using var client = new HttpClient(handler);
            await SendRequestsAsync(client, serverUrl);
            await handler.SaveAsync();
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }

        Assert.HasCount(2, store.SavedEntries);
        var getEntry = store.SavedEntries[0];
        Assert.Equal("GET", getEntry.Method);
        Assert.Equal(new Uri(serverUrl, "/redirect?a=1").AbsoluteUri, getEntry.RequestUri);
        Assert.Equal(new Uri(serverUrl, "/api/text").AbsoluteUri, getEntry.FinalRequestUri);

        var postEntry = store.SavedEntries[1];
        Assert.Equal("POST", postEntry.Method);
        Assert.Equal(new Uri(serverUrl, "/login").AbsoluteUri, postEntry.RequestUri);
        Assert.Equal(new Uri(serverUrl, "/api/text").AbsoluteUri, postEntry.FinalRequestUri);
        Assert.Equal("u=1", Encoding.UTF8.GetString(postEntry.RequestBody!));
        Assert.Equal(["Bearer token"], postEntry.RequestHeaders!["Authorization"]);
        Assert.Equal(["text/plain; charset=utf-8"], postEntry.RequestHeaders["Content-Type"]);

        using var replayHandler = new HttpRecordingHandler(new InMemoryRecordingStore(store.SavedEntries), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var replayClient = new HttpClient(replayHandler);
        await SendRequestsAsync(replayClient, serverUrl);

        static async Task SendRequestsAsync(HttpClient client, Uri serverUrl)
        {
            using var getResponse = await client.GetAsync(new Uri(serverUrl, "/redirect?a=1"));
            Assert.Equal("hello integration", await getResponse.Content.ReadAsStringAsync());
            Assert.Equal(new Uri(serverUrl, "/api/text"), getResponse.RequestMessage?.RequestUri);

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(serverUrl, "/login")) { Content = new StringContent("u=1") };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer token");
            using var postResponse = await client.SendAsync(request);
            Assert.Equal("hello integration", await postResponse.Content.ReadAsStringAsync());
            Assert.Equal(new Uri(serverUrl, "/api/text"), postResponse.RequestMessage?.RequestUri);
        }
    }

    [Fact]
    public async Task TrailingHeaders_AreReplayed()
    {
        using var innerHandler = new FakeHttpHandler(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("hello") };
            response.TrailingHeaders.TryAddWithoutValidation("grpc-status", "0");
            response.TrailingHeaders.TryAddWithoutValidation("X-Secret", "secret");
            return response;
        });
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record, Sanitizers = { new HeaderRemovalSanitizer("x-secret") } };
        using (var handler = CreateHandler(innerHandler, store, options))
        {
            using var client = CreateClient(handler);
            using var response = await client.GetAsync("/api/data");
            Assert.True(response.TrailingHeaders.Contains("X-Secret"));
            await handler.SaveAsync();
        }

        using var replayHandler = new HttpRecordingHandler(new InMemoryRecordingStore(store.SavedEntries), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var replayClient = CreateClient(replayHandler);
        using var replayedResponse = await replayClient.GetAsync("/api/data");

        var header = Assert.Single(replayedResponse.TrailingHeaders);
        Assert.Equal("grpc-status", header.Key);
        Assert.Equal("0", Assert.Single(header.Value));
    }

    [Fact]
    public async Task RecordMode_StripsFragmentFromRequestUri()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "hello");
        var store = new InMemoryRecordingStore();
        using (var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Record }))
        {
            using var client = CreateClient(handler);
            using var response = await client.GetAsync("/api/data?a=%C3%A9#access_token=secret");
            await handler.SaveAsync();
        }

        var entry = Assert.Single(store.SavedEntries);
        Assert.Equal("https://example.com/api/data?a=%C3%A9", entry.RequestUri);
        Assert.Null(entry.FinalRequestUri);
    }

    [Theory]
    [InlineData("https://example.com/?a=1&api_key=secret#fragment", "https://example.com/?a=1&api_key=***#fragment")]
    [InlineData("https://example.com/?%61pi_key=secret&API_KEY=secret", "https://example.com/?api_key=***&API_KEY=***")]
    [InlineData("https://example.com/?my+key=secret&my%20key=secret&my%2Bkey=1", "https://example.com/?my+key=***&my%20key=***&my%2Bkey=1")]
    [InlineData("https://example.com/%3Fapi_key=1?api_key=a=b", "https://example.com/%3Fapi_key=1?api_key=***")]
    [InlineData("https://example.com/?api_key", "https://example.com/?api_key")]
    [InlineData("https://example.com/?api_key=caf%C3%A9%20&a=%20#b", "https://example.com/?api_key=***&a=%20#b")]
    [InlineData("https://example.com/?a=1&api_key=caf%C3%A9%20", "https://example.com/?a=1&api_key=***")]
    public void UriQueryParameterSanitizer_MasksTheValues(string uri, string expected)
    {
        var entry = new HttpRecordingEntry { Method = "GET", RequestUri = uri, FinalRequestUri = uri, StatusCode = 200 };

        new UriQueryParameterSanitizer("api_key", "my key").Sanitize(entry);

        Assert.Equal(expected, entry.RequestUri);
        Assert.Equal(expected, entry.FinalRequestUri);
    }

    [Theory]
    [InlineData("https://example.com/?a+b=secret", "https://example.com/?a+b=***")]
    [InlineData("https://example.com/?a%2Bb=secret", "https://example.com/?a%2Bb=***")]
    [InlineData("https://example.com/?a%20b=1&a=2", "https://example.com/?a%20b=1&a=2")]
    public void UriQueryParameterSanitizer_NameWithPlusSign(string uri, string expected)
    {
        var entry = new HttpRecordingEntry { Method = "GET", RequestUri = uri, StatusCode = 200 };

        new UriQueryParameterSanitizer("a+b").Sanitize(entry);

        Assert.Equal(expected, entry.RequestUri);
    }

    [Theory]
    [InlineData("https://example.com/file?secret", "https://example.com/file?***")]
    [InlineData("https://example.com/file?c2VjcmV0MQ==", "https://example.com/file?***")]
    [InlineData("https://user:password@example.com/file?a=1&secret&&b=c=d&=e#fragment", "https://example.com/file?a=***&***&&b=***&=***")]
    [InlineData("https://example.com/file?", "https://example.com/file?")]
    public void MissException_MessageHasNoSecret(string uri, string expected)
    {
        var exception = new HttpRecordingMissException("GET", uri);

        Assert.Equal($"No recorded response found for GET {expected}.", exception.Message);
        Assert.Equal(uri, exception.RequestUri);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sanitizers_CompressedResponse_ReceiveTheDecodedBody(bool isHar)
    {
        using var temporaryFile = TemporaryFile.Create(isHar ? "recordings.har" : "recordings.json");
        var filePath = (string)temporaryFile;
        IHttpRecordingStore CreateStore() => isHar ? new HarHttpRecordingStore(filePath) : new JsonHttpRecordingStore(filePath);

        using var innerHandler = new FakeHttpHandler(() => CreateCompressedResponse("token=s3cr3t-t0ken"));
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record, Sanitizers = { new HeaderRemovalSanitizer("X-Secret"), new ResponseBodySanitizer("s3cr3t-t0ken") } };
        using (var handler = CreateHandler(innerHandler, CreateStore(), options))
        {
            using var client = CreateClient(handler);
            using var response = await client.GetAsync("/api/data");

            // Only the recording is sanitized
            Assert.Equal(["gzip"], response.Content.Headers.ContentEncoding);
            Assert.True(response.Headers.Contains("X-Secret"));
            await handler.SaveAsync();
        }

        var entry = Assert.Single(await CreateStore().LoadAsync(CancellationToken.None));
        Assert.Equal("token=***", Encoding.UTF8.GetString(entry.ResponseBody!));
        Assert.Equal(["Content-Type"], entry.ResponseHeaders!.Keys);
    }

    [Theory]
    [InlineData("X-Secret", new[] { "Content-Encoding", "Content-Length", "Content-Type" })]
    [InlineData("content-length", new[] { "Content-Encoding", "Content-Type", "X-Secret" })]
    public async Task Sanitizers_CompressedResponseThatDoesNotChange_KeepTheEncodedBody(string removedHeader, string[] expectedHeaders)
    {
        using var innerHandler = new FakeHttpHandler(() => CreateCompressedResponse("hello"));
        var store = new InMemoryRecordingStore();
        var options = new HttpRecordingOptions { Mode = HttpRecordingMode.Record, Sanitizers = { new HeaderRemovalSanitizer(removedHeader), new ResponseBodySanitizer("s3cr3t-t0ken") } };
        using var handler = CreateHandler(innerHandler, store, options);
        using var client = CreateClient(handler);
        using var response = await client.GetAsync("/api/data");
        await handler.SaveAsync();

        var entry = Assert.Single(store.SavedEntries);
        Assert.Equal(await response.Content.ReadAsByteArrayAsync(), entry.ResponseBody);
        Assert.Equal(["gzip"], entry.ResponseHeaders!["Content-Encoding"]);
        Assert.Equal(expectedHeaders, entry.ResponseHeaders.Keys.Order(StringComparer.Ordinal));
    }

    private static HttpResponseMessage CreateCompressedResponse(string text)
    {
        using var stream = new MemoryStream();
        using (var gzipStream = new GZipStream(stream, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzipStream.Write(Encoding.UTF8.GetBytes(text));
        }

        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(stream.ToArray()) };
        response.Headers.TryAddWithoutValidation("X-Secret", "secret");
        response.Content.Headers.TryAddWithoutValidation("Content-Type", "text/plain");
        response.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");
        response.Content.Headers.ContentLength = stream.Length;
        return response;
    }

    [Theory]
    [InlineData(HttpRecordingMode.Record)]
    [InlineData(HttpRecordingMode.Replay)]
    [InlineData(HttpRecordingMode.Auto)]
    public async Task AutoSave_WithoutRequest_KeepsTheFile(HttpRecordingMode mode)
    {
        using var temporaryFile = TemporaryFile.Create("recordings.json");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, """[{"method":"GET","requestUri":"https://example.com/api/data","statusCode":200}]""");
        var content = await File.ReadAllTextAsync(filePath);

        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        await using (var handler = CreateHandler(innerHandler, new JsonHttpRecordingStore(filePath), new HttpRecordingOptions { Mode = mode, AutoSave = true }))
        {
            await handler.SaveAsync();
        }

        Assert.Equal(content, await File.ReadAllTextAsync(filePath));
    }

    [Fact]
    public async Task AutoSave_WhenEveryRequestIsReplayed_DoesNotWriteTheFile()
    {
        using var temporaryFile = TemporaryFile.Create("recordings.json");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, """[{"method":"GET","requestUri":"https://example.com/api/data","statusCode":200}]""");
        var content = await File.ReadAllTextAsync(filePath);

        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        await using (var handler = CreateHandler(innerHandler, new JsonHttpRecordingStore(filePath), new HttpRecordingOptions { AutoSave = true }))
        {
            using var client = CreateClient(handler);
            using var response = await client.GetAsync("/api/data");
        }

        Assert.Equal(0, innerHandler.CallCount);
        Assert.Equal(content, await File.ReadAllTextAsync(filePath));
    }

    [Fact]
    public async Task AutoSave_WhenTheFileCannotBeLoaded_KeepsTheFile()
    {
        using var temporaryFile = TemporaryFile.Create("recordings.json");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, "[ <<<<<<< HEAD");

        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        await using (var handler = CreateHandler(innerHandler, new JsonHttpRecordingStore(filePath), new HttpRecordingOptions { AutoSave = true }))
        {
            using var client = CreateClient(handler);
            await Assert.ThrowsAsync<InvalidDataException>(() => client.GetAsync("/api/data"));
            await handler.SaveAsync();
        }

        Assert.Equal(0, innerHandler.CallCount);
        Assert.Equal("[ <<<<<<< HEAD", await File.ReadAllTextAsync(filePath));
    }

    [Fact]
    public async Task AutoSave_WhenTheSaveFails_DisposeAsyncTriesAgain()
    {
        using var innerHandler = new FakeHttpHandler(HttpStatusCode.OK, "live");
        var store = new InMemoryRecordingStore { FailedSaveCount = 1 };
        var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { AutoSave = true });
        using (var client = CreateClient(handler))
        {
            using var response = await client.GetAsync("/api/data");
        }

        await Assert.ThrowsAsync<IOException>(async () => await handler.DisposeAsync());
        Assert.Empty(store.SavedEntries);

        await handler.DisposeAsync();
        Assert.Single(store.SavedEntries);
    }

    [Fact]
    public async Task MultipartRequest_IsReplayed()
    {
        using var innerHandler = new EchoHttpHandler();
        var store = new InMemoryRecordingStore();
        using (var handler = CreateHandler(innerHandler, store, new HttpRecordingOptions { Mode = HttpRecordingMode.Record }))
        {
            using var client = CreateClient(handler);
            using var content = CreateMultipartContent("value");
            using var response = await client.PostAsync("/api/upload", content);
            await handler.SaveAsync();
        }

        using var replayHandler = new HttpRecordingHandler(new InMemoryRecordingStore(store.SavedEntries), new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var replayClient = CreateClient(replayHandler);
        using var otherContent = CreateMultipartContent("other value");
        await Assert.ThrowsAsync<HttpRecordingMissException>(() => replayClient.PostAsync("/api/upload", otherContent));

        using var replayedContent = CreateMultipartContent("value");
        using var replayedResponse = await replayClient.PostAsync("/api/upload", replayedContent);
        Assert.Equal(HttpStatusCode.OK, replayedResponse.StatusCode);

        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The multipart content disposes its parts")]
        static MultipartFormDataContent CreateMultipartContent(string value) => new() { { new StringContent(value), "name" } };
    }

    [Theory]
    [InlineData("OK\r\nX: 1")]
    [InlineData("OK\rX")]
    [InlineData("OK\nX")]
    [InlineData("OK\0X")]
    public async Task ReplayMode_ReasonPhraseWithInvalidCharacter_ThrowsDiagnosableError(string reasonPhrase)
    {
        var store = new InMemoryRecordingStore([new() { Method = "GET", RequestUri = "https://example.com/api/data?key=secret", StatusCode = 200, ReasonPhrase = reasonPhrase }]);
        using var handler = new HttpRecordingHandler(store, new HttpRecordingOptions { Mode = HttpRecordingMode.Replay });
        using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync("/api/data?key=secret"));
        Assert.Contains("https://example.com/api/data?key=***", exception.Message);
    }

    private sealed class EchoHttpHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("echo:" + body) };
        }
    }

    /// <summary>An inner handler that consumes the request body the way a real transport does, instead of buffering it.</summary>
    private sealed class ConsumingHttpHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            if (request.Content is not null)
            {
                await request.Content.CopyToAsync(Stream.Null, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }
    }

    private static RestrictedStream CreateNonSeekableStream(byte[] data)
    {
        return new RestrictedStream(new MemoryStream(data), new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowSynchronousCalls = true,
            AllowAsynchronousCalls = true,
        });
    }

    private sealed class DisposeTrackingContent : HttpContent
    {
        private readonly byte[] _data;

        public DisposeTrackingContent(string text)
        {
            _data = System.Text.Encoding.UTF8.GetBytes(text);
        }

        public bool IsDisposed { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(_data, 0, _data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = _data.Length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                IsDisposed = true;
            }

            base.Dispose(disposing);
        }
    }

    private sealed class ThrowingSanitizer : IHttpRecordingSanitizer
    {
        public void Sanitize(HttpRecordingEntry entry) => throw new InvalidOperationException("Sanitizer failed");
    }

    private sealed class RequestBodyMatcher : IHttpRequestMatcher
    {
        public string ComputeFingerprint(HttpRecordingEntry entry)
        {
            var body = entry.RequestBody is null ? "<none>" : Convert.ToBase64String(entry.RequestBody);
            return $"{entry.Method} {entry.RequestUri} body={body}";
        }
    }

    private sealed class AuthorizationHeaderMatcher : IHttpRequestMatcher
    {
        public string ComputeFingerprint(HttpRecordingEntry entry)
        {
            var authorization = entry.RequestHeaders is not null && entry.RequestHeaders.TryGetValue("Authorization", out var values)
                ? string.Join(",", values)
                : "<none>";
            return $"{entry.Method} {entry.RequestUri} auth={authorization}";
        }
    }

    private sealed class FakeHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _responseFactory;

        public FakeHttpHandler(HttpStatusCode statusCode)
            : this(() => new HttpResponseMessage(statusCode))
        {
        }

        public FakeHttpHandler(HttpStatusCode statusCode, string responseContent)
            : this(() => new HttpResponseMessage(statusCode) { Content = new StringContent(responseContent) })
        {
        }

        public FakeHttpHandler(Func<HttpResponseMessage> responseFactory)
        {
            _responseFactory = responseFactory;
        }

        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(_responseFactory());
        }
    }

    private sealed class InMemoryRecordingStore : IHttpRecordingStore
    {
        private readonly List<HttpRecordingEntry> _entries;

        public InMemoryRecordingStore()
        {
            _entries = [];
        }

        public InMemoryRecordingStore(List<HttpRecordingEntry> entries)
        {
            _entries = entries;
        }

        public List<HttpRecordingEntry> SavedEntries { get; private set; } = [];

        public int FailedSaveCount { get; set; }

        public ValueTask<IReadOnlyList<HttpRecordingEntry>> LoadAsync(CancellationToken cancellationToken)
        {
            return new ValueTask<IReadOnlyList<HttpRecordingEntry>>(_entries);
        }

        public ValueTask SaveAsync(IReadOnlyList<HttpRecordingEntry> entries, CancellationToken cancellationToken)
        {
            if (FailedSaveCount > 0)
            {
                FailedSaveCount--;
                throw new IOException("The file is used by another process");
            }

            SavedEntries = new List<HttpRecordingEntry>(entries);
            return default;
        }
    }
}

#pragma warning disable MA0048 // File name must match type name: documentation examples
#region HttpRecording_PathOnlyRequestMatcher
// Matches the requests on their method and path, whatever their query string and body
public sealed class PathOnlyRequestMatcher : IHttpRequestMatcher
{
    public string ComputeFingerprint(HttpRecordingEntry entry)
    {
        var uri = new Uri(entry.RequestUri);
        return entry.Method + " " + uri.GetLeftPart(UriPartial.Path);
    }
}
#endregion

#region HttpRecording_ResponseBodySanitizer
// Replaces a known secret in the response bodies. It runs before the entries are saved.
public sealed class ResponseBodySanitizer(string secret) : IHttpRecordingSanitizer
{
    public void Sanitize(HttpRecordingEntry entry)
    {
        if (entry.ResponseBody is { } body)
        {
            var text = Encoding.UTF8.GetString(body);
            entry.ResponseBody = Encoding.UTF8.GetBytes(text.Replace(secret, "***", StringComparison.Ordinal));
        }
    }
}
#endregion
#pragma warning restore MA0048

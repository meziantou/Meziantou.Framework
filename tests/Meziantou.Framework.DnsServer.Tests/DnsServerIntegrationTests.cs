using TestUtilities;
using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Hosting;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Meziantou.Framework.DnsServer.Protocol.Wire;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Meziantou.Framework.DnsServer.Listeners;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using ClientDns = Meziantou.Framework.DnsClient;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;

namespace Meziantou.Framework.DnsServer.Tests;

public sealed class DnsServerIntegrationTests
{
    [Fact]
    public async Task Udp_SimpleQuery_ReturnsARecord()
    {
        var port = 0;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options =>
            {
                options.AddUdpListener(port, IPAddress.Loopback);
            });

            var server = builder.Build();
            server.MapDnsHandler(async (context, ct) =>
            {
                await Task.Yield();
                var response = context.CreateResponse();
                if (context.Query.Questions.Count > 0 && context.Query.Questions[0].Type == DnsQueryType.A)
                {
                    response.Answers.Add(new DnsResourceRecord
                    {
                        Name = context.Query.Questions[0].Name,
                        Type = DnsQueryType.A,
                        Class = DnsQueryClass.IN,
                        TimeToLive = 300,
                        Data = new DnsARecordData { Address = IPAddress.Parse("10.0.0.1") },
                    });
                }

                return response;
            });

            return server;
        });

        try
        {
            using var client = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Udp);
            var response = await XUnitStaticHelpers.Retry(() => client.QueryAsync("test.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken));

            Assert.True(response.Header.IsResponse);
            Assert.Equal(ClientDns.Response.DnsResponseCode.NoError, response.Header.ResponseCode);
            Assert.Single(response.Answers);

            var aRecord = Assert.IsType<ClientDns.Response.Records.DnsARecord>(response.Answers[0]);
            Assert.Equal(IPAddress.Parse("10.0.0.1"), aRecord.Address);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Documentation_GettingStarted()
    {
        var port = 0;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();

            #region DnsServer_GettingStarted
            var builder = WebApplication.CreateBuilder();
            builder.AddDnsServer(options =>
            {
                options.AddUdpListener(port, IPAddress.Loopback);
                options.AddTcpListener(port, IPAddress.Loopback);
            });

            var app = builder.Build();
            app.MapDnsHandler((context, cancellationToken) =>
            {
                var response = context.CreateResponse();
                foreach (var question in context.Query.Questions)
                {
                    if (question.Type is DnsQueryType.A && string.Equals(question.Name, "www.example.com", StringComparison.OrdinalIgnoreCase))
                    {
                        response.Answers.Add(new DnsResourceRecord
                        {
                            Name = question.Name,
                            Type = DnsQueryType.A,
                            Class = DnsQueryClass.IN,
                            TimeToLive = 300,
                            Data = new DnsARecordData { Address = IPAddress.Parse("192.0.2.10") },
                        });
                    }
                }

                return ValueTask.FromResult(response);
            });
            #endregion

            return app;
        });

        try
        {
            using var udpClient = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Udp);
            var udpResponse = await XUnitStaticHelpers.Retry(() => udpClient.QueryAsync("www.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken));
            Assert.Equal(IPAddress.Parse("192.0.2.10"), Assert.Single(udpResponse.Answers.OfType<ClientDns.Response.Records.DnsARecord>()).Address);

            using var tcpClient = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Tcp);
            var tcpResponse = await tcpClient.QueryAsync("www.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken);
            Assert.Equal(IPAddress.Parse("192.0.2.10"), Assert.Single(tcpResponse.Answers.OfType<ClientDns.Response.Records.DnsARecord>()).Address);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Documentation_Zone()
    {
        #region DnsServer_Zone
        var soa = new DnsResourceRecord
        {
            Name = "example.com",
            Type = DnsQueryType.SOA,
            Class = DnsQueryClass.IN,
            TimeToLive = 3600,
            Data = new DnsSoaRecordData
            {
                PrimaryNameServer = "ns1.example.com",
                ResponsibleMailbox = "hostmaster.example.com",
                Serial = 2026102901,
                Refresh = 7200,
                Retry = 3600,
                Expire = 1209600,
                Minimum = 300, // how long resolvers may cache a negative answer
            },
        };

        DnsResourceRecord[] records =
        [
            soa,
            new() { Name = "example.com", Type = DnsQueryType.MX, Class = DnsQueryClass.IN, TimeToLive = 3600, Data = new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" } },
            new() { Name = "www.example.com", Type = DnsQueryType.A, Class = DnsQueryClass.IN, TimeToLive = 3600, Data = new DnsARecordData { Address = IPAddress.Parse("192.0.2.10") } },
            new() { Name = "www.example.com", Type = DnsQueryType.AAAA, Class = DnsQueryClass.IN, TimeToLive = 3600, Data = new DnsAaaaRecordData { Address = IPAddress.Parse("2001:db8::10") } },
            new() { Name = "mail.example.com", Type = DnsQueryType.A, Class = DnsQueryClass.IN, TimeToLive = 3600, Data = new DnsARecordData { Address = IPAddress.Parse("192.0.2.25") } },
        ];

        DnsRequestDelegate handler = (context, cancellationToken) =>
        {
            var response = context.CreateResponse();
            if (context.Query.Questions is not [var question])
            {
                response.ResponseCode = DnsResponseCode.FormError;
                return ValueTask.FromResult(response);
            }

            var name = question.Name.TrimEnd('.');
            if (!string.Equals(name, "example.com", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".example.com", StringComparison.OrdinalIgnoreCase))
            {
                // Not a name of this zone, and this server does not resolve other names
                response.ResponseCode = DnsResponseCode.Refused;
                return ValueTask.FromResult(response);
            }

            response.IsAuthoritative = true;
            var recordsOfName = records.Where(record => string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var record in recordsOfName.Where(record => record.Type == question.Type))
            {
                response.Answers.Add(record);
            }

            if (response.Answers.Count is 0)
            {
                // NXDOMAIN when the name does not exist, NODATA (no error, no answer) when it only has other types
                response.ResponseCode = recordsOfName.Count is 0 ? DnsResponseCode.NameError : DnsResponseCode.NoError;
                response.Authorities.Add(soa);
            }

            return ValueTask.FromResult(response);
        };
        #endregion

        var port = 0;
        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();
            var builder = WebApplication.CreateBuilder();
            builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.MapDnsHandler(handler);
            return app;
        });

        try
        {
            using var client = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Udp);

            var www = await XUnitStaticHelpers.Retry(() => client.QueryAsync("WWW.example.com", ClientDns.Query.DnsQueryType.AAAA, XunitCancellationToken));
            Assert.True(www.Header.IsAuthoritative);
            Assert.Equal(IPAddress.Parse("2001:db8::10"), Assert.Single(www.Answers.OfType<ClientDns.Response.Records.DnsAaaaRecord>()).Address);

            var missing = await client.QueryAsync("missing.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken);
            Assert.Equal(ClientDns.Response.DnsResponseCode.NameError, missing.Header.ResponseCode);
            Assert.Equal(300u, Assert.Single(missing.Authorities.OfType<ClientDns.Response.Records.DnsSoaRecord>()).Minimum);

            var noData = await client.QueryAsync("www.example.com", ClientDns.Query.DnsQueryType.MX, XunitCancellationToken);
            Assert.Equal(ClientDns.Response.DnsResponseCode.NoError, noData.Header.ResponseCode);
            Assert.Empty(noData.Answers);
            Assert.Single(noData.Authorities.OfType<ClientDns.Response.Records.DnsSoaRecord>());

            var otherZone = await client.QueryAsync("example.org", ClientDns.Query.DnsQueryType.A, XunitCancellationToken);
            Assert.Equal(ClientDns.Response.DnsResponseCode.Refused, otherZone.Header.ResponseCode);
            Assert.False(otherZone.Header.IsAuthoritative);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Documentation_RequestContext()
    {
        #region DnsServer_RequestContext
        DnsRequestDelegate handler = (context, cancellationToken) =>
        {
            var response = context.CreateResponse();
            foreach (var question in context.Query.Questions)
            {
                if (question.Type is DnsQueryType.TXT && string.Equals(question.Name, "whoami.example.com", StringComparison.OrdinalIgnoreCase))
                {
                    response.Answers.Add(new DnsResourceRecord
                    {
                        Name = question.Name,
                        Type = DnsQueryType.TXT,
                        Class = DnsQueryClass.IN,
                        TimeToLive = 0, // must not be cached: it depends on the client
                        Data = new DnsTxtRecordData
                        {
                            Text =
                            [
                                $"address={((IPEndPoint)context.RemoteEndPoint).Address}",
                                $"protocol={context.Protocol}",
                                $"dnssec-ok={context.Query.EdnsOptions?.DnssecOk ?? false}",
                            ],
                        },
                    });
                }
            }

            if (response.Answers.Count is 0)
            {
                response.ResponseCode = DnsResponseCode.NameError;
            }

            return ValueTask.FromResult(response);
        };
        #endregion

        var port = 0;
        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();
            var builder = WebApplication.CreateBuilder();
            builder.AddDnsServer(options =>
            {
                options.AddUdpListener(port, IPAddress.Loopback);
                options.AddTcpListener(port, IPAddress.Loopback);
            });
            var app = builder.Build();
            app.MapDnsHandler(handler);
            return app;
        });

        try
        {
            using var udpClient = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Udp, new ClientDns.DnsClientOptions { DnssecOk = true });
            var udpResponse = await XUnitStaticHelpers.Retry(() => udpClient.QueryAsync("whoami.example.com", ClientDns.Query.DnsQueryType.TXT, XunitCancellationToken));
            Assert.Equal(["address=127.0.0.1", "protocol=Udp", "dnssec-ok=True"], Assert.Single(udpResponse.Answers.OfType<ClientDns.Response.Records.DnsTxtRecord>()).Text);

            using var tcpClient = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Tcp);
            var tcpResponse = await tcpClient.QueryAsync("whoami.example.com", ClientDns.Query.DnsQueryType.TXT, XunitCancellationToken);
            Assert.Equal(["address=127.0.0.1", "protocol=Tcp", "dnssec-ok=False"], Assert.Single(tcpResponse.Answers.OfType<ClientDns.Response.Records.DnsTxtRecord>()).Text);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Documentation_HandlerErrors()
    {
        #region DnsServer_HandlerErrors
        Func<string, CancellationToken, Task<IPAddress>> lookupAddress = (name, cancellationToken) => throw new InvalidOperationException("The database is not available");

        DnsRequestDelegate handler = async (context, cancellationToken) =>
        {
            var response = context.CreateResponse();
            try
            {
                foreach (var question in context.Query.Questions.Where(question => question.Type is DnsQueryType.A))
                {
                    var address = await lookupAddress(question.Name, cancellationToken);
                    response.Answers.Add(new DnsResourceRecord
                    {
                        Name = question.Name,
                        Type = DnsQueryType.A,
                        Class = DnsQueryClass.IN,
                        TimeToLive = 60,
                        Data = new DnsARecordData { Address = address },
                    });
                }
            }
            catch (InvalidOperationException)
            {
                // Without this, the exception is logged and the client gets no answer until it times out
                response.Answers.Clear();
                response.ResponseCode = DnsResponseCode.ServerFailure;
            }

            return response;
        };
        #endregion

        var port = 0;
        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();
            var builder = WebApplication.CreateBuilder();
            builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.MapDnsHandler(handler);
            return app;
        });

        try
        {
            using var client = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Udp);
            var response = await XUnitStaticHelpers.Retry(() => client.QueryAsync("www.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken));
            Assert.Equal(ClientDns.Response.DnsResponseCode.ServerFailure, response.Header.ResponseCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Udp_HandlerException_LeavesTheClientWithoutAnAnswer()
    {
        var port = 0;
        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();
            var builder = WebApplication.CreateBuilder();
            builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.MapDnsHandler((context, cancellationToken) => throw new InvalidOperationException("Handler failure"));
            return app;
        });

        try
        {
            using var client = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Udp, new ClientDns.DnsClientOptions { Timeout = TimeSpan.FromSeconds(2) });
            await Assert.ThrowsAsync<TimeoutException>(() => client.QueryAsync("www.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken));
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation")]
    public async Task Documentation_DnsOverHttps()
    {
        using var certificate = CreateSelfSignedCertificate();

        #region DnsServer_DnsOverHttpsLocal
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            // Port 0: the system picks a free port
            kestrel.Listen(IPAddress.Loopback, 0, listenOptions => listenOptions.UseHttps(certificate));
        });
        builder.AddDnsServer(options => { }); // DNS over HTTPS needs no DNS listener

        await using var app = builder.Build();
        app.MapDnsHandler((context, cancellationToken) =>
        {
            var response = context.CreateResponse();
            response.Answers.Add(new DnsResourceRecord
            {
                Name = "www.example.com",
                Type = DnsQueryType.A,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsARecordData { Address = IPAddress.Parse("192.0.2.10") },
            });
            return ValueTask.FromResult(response);
        });
        app.MapDnsOverHttps("/dns-query");
        await app.StartAsync();

        var url = app.Urls.First() + "/dns-query"; // https://127.0.0.1:<port>/dns-query
        #endregion

        try
        {
            using var handler = new SocketsHttpHandler();
            handler.SslOptions.RemoteCertificateValidationCallback = (sender, serverCertificate, chain, errors) => serverCertificate is not null && serverCertificate.GetCertHashString() == certificate.GetCertHashString();
            using var client = new ClientDns.DnsClient(url, ClientDns.DnsClientProtocol.Https, new ClientDns.DnsClientOptions { HttpHandler = handler });

            var response = await client.QueryAsync("www.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken);
            Assert.Equal(IPAddress.Parse("192.0.2.10"), Assert.Single(response.Answers.OfType<ClientDns.Response.Records.DnsARecord>()).Address);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Tcp_SimpleQuery_ReturnsARecord()
    {
        var port = 0;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableTcpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options =>
            {
                options.AddTcpListener(port, IPAddress.Loopback);
            });

            var server = builder.Build();
            server.MapDnsHandler(async (context, ct) =>
            {
                await Task.Yield();
                var response = context.CreateResponse();
                if (context.Query.Questions.Count > 0 && context.Query.Questions[0].Type == DnsQueryType.AAAA)
                {
                    response.Answers.Add(new DnsResourceRecord
                    {
                        Name = context.Query.Questions[0].Name,
                        Type = DnsQueryType.AAAA,
                        Class = DnsQueryClass.IN,
                        TimeToLive = 600,
                        Data = new DnsAaaaRecordData { Address = IPAddress.Parse("::1") },
                    });
                }

                return response;
            });

            return server;
        });

        try
        {
            using var client = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Tcp);
            var response = await client.QueryAsync("test.example.com", ClientDns.Query.DnsQueryType.AAAA);

            Assert.True(response.Header.IsResponse);
            Assert.Equal(ClientDns.Response.DnsResponseCode.NoError, response.Header.ResponseCode);
            Assert.Single(response.Answers);

            var aaaaRecord = Assert.IsType<ClientDns.Response.Records.DnsAaaaRecord>(response.Answers[0]);
            Assert.Equal(IPAddress.Parse("::1"), aaaaRecord.Address);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task DoH_PostQuery_ReturnsResponse()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddDnsServer(_ => { });

        await using var app = builder.Build();
        app.MapDnsHandler(async (context, ct) =>
        {
            await Task.Yield();
            var response = context.CreateResponse();
            response.Answers.Add(new DnsResourceRecord
            {
                Name = "example.com",
                Type = DnsQueryType.A,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsARecordData { Address = IPAddress.Parse("1.2.3.4") },
            });

            return response;
        });
        app.MapDnsOverHttps("/dns-query");

        await app.StartAsync();

        try
        {
            var httpAddress = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(httpAddress) };
            var queryBytes = CreateQueryBytes("example.com", DnsQueryType.A);

            using var content = new ByteArrayContent(queryBytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");

            using var httpResponse = await httpClient.PostAsync("/dns-query", content);
            httpResponse.EnsureSuccessStatusCode();

            Assert.Equal("application/dns-message", httpResponse.Content.Headers.ContentType?.MediaType);

            var responseBytes = await httpResponse.Content.ReadAsByteArrayAsync();
            var dnsResponse = DnsMessageEncoder.DecodeQuery(responseBytes);

            Assert.True(dnsResponse.IsResponse);
            Assert.Single(dnsResponse.Answers);
            var aRecord = Assert.IsType<DnsARecordData>(dnsResponse.Answers[0].Data);
            Assert.Equal(IPAddress.Parse("1.2.3.4"), aRecord.Address);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task DoH_GetQuery_ReturnsResponse()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddDnsServer(_ => { });

        await using var app = builder.Build();
        app.MapDnsHandler(async (context, ct) =>
        {
            await Task.Yield();
            var response = context.CreateResponse();
            response.Answers.Add(new DnsResourceRecord
            {
                Name = "example.com",
                Type = DnsQueryType.MX,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" },
            });

            return response;
        });
        app.MapDnsOverHttps("/dns-query");

        await app.StartAsync();

        try
        {
            var httpAddress = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(httpAddress) };
            var queryBytes = CreateQueryBytes("example.com", DnsQueryType.MX);

            // Base64url encode (RFC 8484)
            var base64 = Convert.ToBase64String(queryBytes)
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');

            using var httpResponse = await httpClient.GetAsync($"/dns-query?dns={base64}");
            httpResponse.EnsureSuccessStatusCode();

            var responseBytes = await httpResponse.Content.ReadAsByteArrayAsync();
            var dnsResponse = DnsMessageEncoder.DecodeQuery(responseBytes);

            Assert.True(dnsResponse.IsResponse);
            Assert.Single(dnsResponse.Answers);
            var mxRecord = Assert.IsType<DnsMxRecordData>(dnsResponse.Answers[0].Data);
            Assert.Equal(10, mxRecord.Preference);
            Assert.Equal("mail.example.com", mxRecord.Exchange);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Udp_ServerFailure_WhenNoHandlerConfigured()
    {
        var port = 0;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options =>
            {
                options.AddUdpListener(port, IPAddress.Loopback);
            });

            var server = builder.Build();

            // Do NOT call MapDnsHandler - the default holder should return ServerFailure

            return server;
        });

        try
        {
            using var client = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Udp);
            var response = await Retry(() => client.QueryAsync("test.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken));

            Assert.True(response.Header.IsResponse);
            Assert.Equal(ClientDns.Response.DnsResponseCode.ServerFailure, response.Header.ResponseCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Udp_ProtocolIsUdp()
    {
        var port = 0;
        DnsServerProtocol? capturedProtocol = null;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options =>
            {
                options.AddUdpListener(port, IPAddress.Loopback);
            });

            var server = builder.Build();
            server.MapDnsHandler(async (context, ct) =>
            {
                await Task.Yield();
                capturedProtocol = context.Protocol;

                return context.CreateResponse();
            });

            return server;
        });

        try
        {
            using var client = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Udp);
            await Retry(() => client.QueryAsync("test.example.com", ClientDns.Query.DnsQueryType.A, XunitCancellationToken));

            Assert.Equal(DnsServerProtocol.Udp, capturedProtocol);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Tcp_ProtocolIsTcp()
    {
        var port = 0;
        DnsServerProtocol? capturedProtocol = null;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableTcpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options =>
            {
                options.AddTcpListener(port, IPAddress.Loopback);
            });

            var server = builder.Build();
            server.MapDnsHandler(async (context, ct) =>
            {
                await Task.Yield();
                capturedProtocol = context.Protocol;

                return context.CreateResponse();
            });

            return server;
        });

        try
        {
            using var client = new ClientDns.DnsClient($"127.0.0.1:{port}", ClientDns.DnsClientProtocol.Tcp);
            await client.QueryAsync("test.example.com", ClientDns.Query.DnsQueryType.A);

            Assert.Equal(DnsServerProtocol.Tcp, capturedProtocol);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task AllProtocols_SingleServer_CanHandleUdpTcpDoTAndDoH()
    {
        using var certificate = CreateSelfSignedCertificate();
        var server = await StartAllProtocolsServerAsync(certificate, includeQuic: false);
        await using var app = server.App;

        try
        {
            // Query via UDP
            using var udpClient = new ClientDns.DnsClient($"127.0.0.1:{server.UdpPort}", ClientDns.DnsClientProtocol.Udp);
            var udpResponse = await udpClient.QueryAsync("udp.example.com", ClientDns.Query.DnsQueryType.A);

            Assert.True(udpResponse.Header.IsResponse);
            Assert.Equal(ClientDns.Response.DnsResponseCode.NoError, udpResponse.Header.ResponseCode);
            var udpRecord = Assert.IsType<ClientDns.Response.Records.DnsARecord>(Assert.Single(udpResponse.Answers));
            Assert.Equal(IPAddress.Parse("10.0.0.1"), udpRecord.Address);

            // Query via TCP
            using var tcpClient = new ClientDns.DnsClient($"127.0.0.1:{server.TcpPort}", ClientDns.DnsClientProtocol.Tcp);
            var tcpResponse = await tcpClient.QueryAsync("tcp.example.com", ClientDns.Query.DnsQueryType.A);

            Assert.True(tcpResponse.Header.IsResponse);
            Assert.Equal(ClientDns.Response.DnsResponseCode.NoError, tcpResponse.Header.ResponseCode);
            var tcpRecord = Assert.IsType<ClientDns.Response.Records.DnsARecord>(Assert.Single(tcpResponse.Answers));
            Assert.Equal(IPAddress.Parse("10.0.0.1"), tcpRecord.Address);

            // Query via DNS over TLS (raw SslStream to bypass cert validation with self-signed cert)
            await AssertDnsOverTls(server.TlsPort);

            // Query via DoH (POST)
            var httpAddress = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(httpAddress) };
            var queryBytes = CreateQueryBytes("doh.example.com", DnsQueryType.A);

            using var content = new ByteArrayContent(queryBytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");

            using var httpResponse = await httpClient.PostAsync("/dns-query", content);
            httpResponse.EnsureSuccessStatusCode();

            var responseBytes = await httpResponse.Content.ReadAsByteArrayAsync();
            var dohResponse = DnsMessageEncoder.DecodeQuery(responseBytes);

            Assert.True(dohResponse.IsResponse);
            var dohRecord = Assert.IsType<DnsARecordData>(Assert.Single(dohResponse.Answers).Data);
            Assert.Equal(IPAddress.Parse("10.0.0.1"), dohRecord.Address);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task AllProtocols_SingleServer_CanHandleUdpTcpDoTDoQAndDoH()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        if (!System.Net.Quic.QuicListener.IsSupported)
            return;

        using var certificate = CreateSelfSignedCertificate();
        var server = await StartAllProtocolsServerAsync(certificate, includeQuic: true);
        await using var app = server.App;
        var quicPort = server.QuicPort ?? throw new InvalidOperationException("QUIC listener port was not configured.");

        try
        {
            // Query via UDP
            using var udpClient = new ClientDns.DnsClient($"127.0.0.1:{server.UdpPort}", ClientDns.DnsClientProtocol.Udp);
            var udpResponse = await udpClient.QueryAsync("udp.example.com", ClientDns.Query.DnsQueryType.A);

            Assert.True(udpResponse.Header.IsResponse);
            Assert.Equal(ClientDns.Response.DnsResponseCode.NoError, udpResponse.Header.ResponseCode);
            var udpRecord = Assert.IsType<ClientDns.Response.Records.DnsARecord>(Assert.Single(udpResponse.Answers));
            Assert.Equal(IPAddress.Parse("10.0.0.1"), udpRecord.Address);

            // Query via TCP
            using var tcpClient = new ClientDns.DnsClient($"127.0.0.1:{server.TcpPort}", ClientDns.DnsClientProtocol.Tcp);
            var tcpResponse = await tcpClient.QueryAsync("tcp.example.com", ClientDns.Query.DnsQueryType.A);

            Assert.True(tcpResponse.Header.IsResponse);
            Assert.Equal(ClientDns.Response.DnsResponseCode.NoError, tcpResponse.Header.ResponseCode);
            var tcpRecord = Assert.IsType<ClientDns.Response.Records.DnsARecord>(Assert.Single(tcpResponse.Answers));
            Assert.Equal(IPAddress.Parse("10.0.0.1"), tcpRecord.Address);

            // Query via DNS over TLS
            await AssertDnsOverTls(server.TlsPort);

            // Query via DNS over QUIC
            await AssertDnsOverQuic(quicPort);

            // Query via DoH (POST)
            var httpAddress = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(httpAddress) };
            var queryBytes = CreateQueryBytes("doh.example.com", DnsQueryType.A);

            using var content = new ByteArrayContent(queryBytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");

            using var httpResponse = await httpClient.PostAsync("/dns-query", content);
            httpResponse.EnsureSuccessStatusCode();

            var responseBytes = await httpResponse.Content.ReadAsByteArrayAsync();
            var dohResponse = DnsMessageEncoder.DecodeQuery(responseBytes);

            Assert.True(dohResponse.IsResponse);
            var dohRecord = Assert.IsType<DnsARecordData>(Assert.Single(dohResponse.Answers).Data);
            Assert.Equal(IPAddress.Parse("10.0.0.1"), dohRecord.Address);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation")]
    public async Task DoQ_FailedHandshake_DoesNotStopTheListener()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        if (!System.Net.Quic.QuicListener.IsSupported)
            return;

        using var certificate = CreateSelfSignedCertificate();
        var server = await StartAllProtocolsServerAsync(certificate, includeQuic: true);
        await using var app = server.App;
        var quicPort = server.QuicPort ?? throw new InvalidOperationException("QUIC listener port was not configured.");
        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();

        try
        {
            // A client that rejects the server certificate makes the server-side handshake fail
            var rejectingClientOptions = new System.Net.Quic.QuicClientConnectionOptions
            {
                RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, quicPort),
                DefaultStreamErrorCode = 0,
                DefaultCloseErrorCode = 0,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    TargetHost = "127.0.0.1",
                    ApplicationProtocols = [new SslApplicationProtocol("doq")],
                    RemoteCertificateValidationCallback = (_, _, _, _) => false,
                },
            };

            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await using var connection = await System.Net.Quic.QuicConnection.ConnectAsync(rejectingClientOptions);
            });

            // A client that does not speak DoQ fails the ALPN negotiation
            var wrongAlpnClientOptions = new System.Net.Quic.QuicClientConnectionOptions
            {
                RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, quicPort),
                DefaultStreamErrorCode = 0,
                DefaultCloseErrorCode = 0,
                ClientAuthenticationOptions = new SslClientAuthenticationOptions
                {
                    TargetHost = "127.0.0.1",
                    ApplicationProtocols = [new SslApplicationProtocol("h3")],
                    RemoteCertificateValidationCallback = (_, _, _, _) => true,
                },
            };

            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await using var connection = await System.Net.Quic.QuicConnection.ConnectAsync(wrongAlpnClientOptions);
            });

            await AssertDnsOverQuic(quicPort).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation")]
    private static async Task AssertDnsOverQuic(int quicPort)
    {
        var connectionOptions = new System.Net.Quic.QuicClientConnectionOptions
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, quicPort),
            DefaultStreamErrorCode = 0,
            DefaultCloseErrorCode = 0,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                TargetHost = "127.0.0.1",
                ApplicationProtocols = [new SslApplicationProtocol("doq")],
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            },
        };

        await using var connection = await System.Net.Quic.QuicConnection.ConnectAsync(connectionOptions);
        await using var stream = await connection.OpenOutboundStreamAsync(System.Net.Quic.QuicStreamType.Bidirectional);

        var queryBytes = CreateQueryBytes("quic.example.com", DnsQueryType.A);
        var lengthPrefix = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lengthPrefix, (ushort)queryBytes.Length);
        await stream.WriteAsync(lengthPrefix);
        await stream.WriteAsync(queryBytes);
        stream.CompleteWrites();

        await stream.ReadExactlyAsync(lengthPrefix);
        var responseLength = BinaryPrimitives.ReadUInt16BigEndian(lengthPrefix);
        var responseBytes = new byte[responseLength];
        await stream.ReadExactlyAsync(responseBytes);

        var quicResponse = DnsMessageEncoder.DecodeQuery(responseBytes);
        Assert.True(quicResponse.IsResponse);
        var quicRecord = Assert.IsType<DnsARecordData>(Assert.Single(quicResponse.Answers).Data);
        Assert.Equal(IPAddress.Parse("10.0.0.1"), quicRecord.Address);
    }

    private static async Task<AllProtocolsServer> StartAllProtocolsServerAsync(X509Certificate2 certificate, bool includeQuic)
    {
        var udpPort = 0;
        var tcpPort = 0;
        var tlsPort = 0;
        int? quicPort = null;

        var app = await StartServerAsync(() =>
        {
            udpPort = GetAvailableUdpPort();
            tcpPort = GetAvailableTcpPort();
            tlsPort = GetAvailableTcpPort();
            quicPort = includeQuic ? GetAvailableUdpPort() : null;

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                // UseUrls is ignored when Kestrel has explicit Listen calls.
                kestrel.Listen(IPAddress.Loopback, 0);
            });
            builder.AddDnsServer(options =>
            {
                options.AddUdpListener(udpPort, IPAddress.Loopback);
                options.AddTcpListener(tcpPort, IPAddress.Loopback);
                options.AddTlsListener(tlsPort, certificate, IPAddress.Loopback);
                if (quicPort is int actualQuicPort)
                {
                    options.AddQuicListener(actualQuicPort, certificate, IPAddress.Loopback);
                }
            });

            var server = builder.Build();
            server.MapDnsHandler(async (context, ct) =>
            {
                await Task.Yield();
                var response = context.CreateResponse();
                if (context.Query.Questions.Count > 0)
                {
                    var question = context.Query.Questions[0];
                    response.Answers.Add(new DnsResourceRecord
                    {
                        Name = question.Name,
                        Type = DnsQueryType.A,
                        Class = DnsQueryClass.IN,
                        TimeToLive = 300,
                        Data = new DnsARecordData { Address = IPAddress.Parse("10.0.0.1") },
                    });
                }

                return response;
            });
            server.MapDnsOverHttps("/dns-query");

            return server;
        });

        return new AllProtocolsServer(app, udpPort, tcpPort, tlsPort, quicPort);
    }

    /// <summary>
    /// Builds and starts a server, re-running <paramref name="factory"/> when the ports it picked were taken
    /// between the moment they were probed and the moment the listeners bound them.
    /// </summary>
    /// <remarks>
    /// The ports are probed by binding and releasing them, so anything else on the machine can be handed the
    /// same port in between - the tests running in parallel beside this one, or the same test in the other
    /// target framework's process, which shares the machine's ephemeral port range. A port probed over UDP can
    /// also be unusable over TCP: Windows reports a port of a TCP excluded port range, or one bound with
    /// SO_EXCLUSIVEADDRUSE, as an access denied error.
    /// </remarks>
    private static async Task<WebApplication> StartServerAsync(Func<WebApplication> factory)
    {
        const int MaxAttempts = 10;

        for (var attempt = 1; ; attempt++)
        {
            var app = factory();
            try
            {
                await app.StartAsync();
                return app;
            }
            catch (Exception exception) when (attempt < MaxAttempts && IsAddressAlreadyInUse(exception))
            {
                await app.DisposeAsync();
            }
        }
    }

    private static bool IsAddressAlreadyInUse(Exception exception)
    {
        if (exception is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied })
        {
            return true;
        }

        if (exception.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return exception.InnerException is not null && IsAddressAlreadyInUse(exception.InnerException);
    }

    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation")]
    private static async Task AssertDnsOverTls(int tlsPort)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, tlsPort);
        await using var sslStream = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
        var sslOptions = new SslClientAuthenticationOptions
        {
            TargetHost = "127.0.0.1",
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        };
        await sslStream.AuthenticateAsClientAsync(sslOptions);

        var queryBytes = CreateQueryBytes("tls.example.com", DnsQueryType.A);
        var lengthPrefix = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lengthPrefix, (ushort)queryBytes.Length);
        await sslStream.WriteAsync(lengthPrefix, XunitCancellationToken);
        await sslStream.WriteAsync(queryBytes, XunitCancellationToken);
        await sslStream.FlushAsync(XunitCancellationToken);

        await sslStream.ReadExactlyAsync(lengthPrefix, XunitCancellationToken);
        var responseLength = BinaryPrimitives.ReadUInt16BigEndian(lengthPrefix);
        var responseBytes = new byte[responseLength];
        await sslStream.ReadExactlyAsync(responseBytes);

        var tlsResponse = DnsMessageEncoder.DecodeQuery(responseBytes);
        Assert.True(tlsResponse.IsResponse);
        var tlsRecord = Assert.IsType<DnsARecordData>(Assert.Single(tlsResponse.Answers).Data);
        Assert.Equal(IPAddress.Parse("10.0.0.1"), tlsRecord.Address);
    }

    [Fact]
    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation")]
    public async Task DoT_AlpnIsNegotiatedAndProtocolIsTls()
    {
        using var certificate = CreateSelfSignedCertificate();
        var tlsPort = 0;

        DnsServerProtocol? observedProtocol = null;

        await using var app = await StartServerAsync(() =>
        {
            tlsPort = GetAvailableTcpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
            builder.AddDnsServer(options => options.AddTlsListener(tlsPort, certificate, IPAddress.Loopback));

            var server = builder.Build();
            server.MapDnsHandler((context, ct) =>
            {
                observedProtocol = context.Protocol;
                return ValueTask.FromResult(context.CreateResponse());
            });

            return server;
        });
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, tlsPort, XunitCancellationToken);
            await using var sslStream = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);

            // RFC 7858 3.1: a DNS over TLS client indicates the "dot" application protocol.
            await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "127.0.0.1",
                ApplicationProtocols = [new SslApplicationProtocol("dot")],
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            }, XunitCancellationToken);

            Assert.Equal(new SslApplicationProtocol("dot"), sslStream.NegotiatedApplicationProtocol);

            await SendLengthPrefixedQueryAsync(sslStream, CreateQueryBytes("dot.example.com", DnsQueryType.A));

            Assert.Equal(DnsServerProtocol.Tls, observedProtocol);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Udp_ResponseNeverExceedsTheUdpSizeLimit()
    {
        var port = 0;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));

            var server = builder.Build();
            server.MapDnsHandler((context, ct) =>
            {
                var response = context.CreateResponse();
                for (var i = 0; i < 100; i++)
                {
                    response.Answers.Add(new DnsResourceRecord
                    {
                        Name = $"host{i}.example.com",
                        Type = DnsQueryType.A,
                        Class = DnsQueryClass.IN,
                        TimeToLive = 300,
                        Data = new DnsARecordData { Address = IPAddress.Loopback },
                    });
                }

                return ValueTask.FromResult(response);
            });

            return server;
        });
        try
        {
            // No EDNS in the query, so the classic 512-byte limit applies.
            var responseBytes = await SendUdpQueryAsync(port, CreateQueryBytes("example.com", DnsQueryType.A));

            Assert.NotNull(responseBytes);
            Assert.HasCountLessThanOrEqual(512, responseBytes);
            Assert.True(DnsMessageEncoder.DecodeQuery(responseBytes).IsTruncated);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Udp_MessageWithTheQrBitSet_IsDropped()
    {
        var port = 0;
        var handlerInvoked = false;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));

            var server = builder.Build();
            server.MapDnsHandler((context, ct) =>
            {
                handlerInvoked = true;
                return ValueTask.FromResult(context.CreateResponse());
            });

            return server;
        });
        try
        {
            // RFC 5625 4.4: answering a response lets two servers be pointed at each other.
            var query = CreateQueryBytes("example.com", DnsQueryType.A);
            query[2] |= 0x80; // set QR

            Assert.Null(await SendUdpQueryAsync(port, query, TimeSpan.FromSeconds(2)));
            Assert.False(handlerInvoked);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Udp_UnsupportedEdnsVersion_IsAnsweredWithBadVersion()
    {
        var port = 0;
        var handlerInvoked = false;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));

            var server = builder.Build();
            server.MapDnsHandler((context, ct) =>
            {
                handlerInvoked = true;
                return ValueTask.FromResult(context.CreateResponse());
            });

            return server;
        });
        try
        {
            var query = new DnsMessage { Id = 7, RecursionDesired = true, EdnsOptions = new DnsEdnsOptions { Version = 1 } };
            query.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));

            var responseBytes = await SendUdpQueryAsync(port, DnsMessageEncoder.EncodeResponse(query));

            Assert.NotNull(responseBytes);
            var response = DnsMessageEncoder.DecodeQuery(responseBytes);
            Assert.Equal(DnsResponseCode.BadVersion, response.ResponseCode);
            Assert.False(handlerInvoked);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Udp_MalformedQuery_IsAnsweredWithFormatError()
    {
        var port = 0;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableUdpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));

            var server = builder.Build();
            server.MapDnsHandler((context, ct) => ValueTask.FromResult(context.CreateResponse()));

            return server;
        });
        try
        {
            // A complete header that claims one question, with no question following it.
            var malformed = new byte[12];
            BinaryPrimitives.WriteUInt16BigEndian(malformed.AsSpan(0), 0x4242);
            BinaryPrimitives.WriteUInt16BigEndian(malformed.AsSpan(4), 1);

            var responseBytes = await SendUdpQueryAsync(port, malformed);

            Assert.NotNull(responseBytes);
            var response = DnsMessageEncoder.DecodeQuery(responseBytes);
            Assert.Equal(0x4242, response.Id);
            Assert.True(response.IsResponse);
            Assert.Equal(DnsResponseCode.FormError, response.ResponseCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task DoH_MalformedMessage_ReturnsBadRequest()
    {
        await using var app = await StartDohServerAsync();
        try
        {
            var address = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(address) };

            // A CAA record whose tag length exceeds its RDLENGTH.
            var malformed = new List<byte>([0x12, 0x34, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00]);
            malformed.Add(0x00);
            malformed.AddRange([0x01, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x40]);
            malformed.AddRange(Enumerable.Repeat((byte)0x41, 64));

            using var content = new ByteArrayContent(malformed.ToArray());
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");

            using var response = await httpClient.PostAsync("/dns-query", content, XunitCancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory]
    [InlineData("!!!!")]
    [InlineData("AAAA*AAA")]
    [InlineData("A")]
    [InlineData("q80BAAAAAA=")]
    public async Task DoH_Get_InvalidBase64Url_ReturnsBadRequest(string parameter)
    {
        await using var app = await StartDohServerAsync();
        try
        {
            var address = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(address) };

            using var response = await httpClient.GetAsync("/dns-query?dns=" + Uri.EscapeDataString(parameter), XunitCancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task DoH_OversizedBody_ReturnsPayloadTooLarge()
    {
        await using var app = await StartDohServerAsync();
        try
        {
            var address = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(address) };

            using var content = new ByteArrayContent(new byte[70_000]);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");

            using var response = await httpClient.PostAsync("/dns-query", content, XunitCancellationToken);

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task DoH_Response_CarriesACacheControlHeader()
    {
        await using var app = await StartDohServerAsync();
        try
        {
            var address = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(address) };

            using var content = new ByteArrayContent(CreateQueryBytes("example.com", DnsQueryType.A));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");

            using var response = await httpClient.PostAsync("/dns-query", content, XunitCancellationToken);
            response.EnsureSuccessStatusCode();

            // RFC 8484 5.1: the freshness lifetime is the smallest TTL in the answer.
            Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.CacheControl?.MaxAge);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory]
    // A negative answer must not outlive the SOA MINIMUM, whether it is an NXDOMAIN or a NODATA answer.
    [InlineData(DnsResponseCode.NameError, 3600u, 60u, "max-age=60")]
    [InlineData(DnsResponseCode.NoError, 3600u, 60u, "max-age=60")]
    // A zero MINIMUM forbids caching the negative answer at all.
    [InlineData(DnsResponseCode.NameError, 600u, 0u, "no-store")]
    [InlineData(DnsResponseCode.NoError, 600u, 0u, "no-store")]
    // The SOA TTL still applies when it is the shorter of the two.
    [InlineData(DnsResponseCode.NameError, 30u, 600u, "max-age=30")]
    public async Task DoH_ResponseWithoutAnswers_CacheLifetimeIsCappedByTheSoaMinimum(DnsResponseCode responseCode, uint soaTimeToLive, uint soaMinimum, string expectedCacheControl)
    {
        await using var app = await StartDohServerAsync((context, ct) =>
        {
            var response = context.CreateResponse();
            response.ResponseCode = responseCode;
            response.Authorities.Add(new DnsResourceRecord
            {
                Name = "example.com",
                Type = DnsQueryType.SOA,
                Class = DnsQueryClass.IN,
                TimeToLive = soaTimeToLive,
                Data = new DnsSoaRecordData
                {
                    PrimaryNameServer = "ns1.example.com",
                    ResponsibleMailbox = "hostmaster.example.com",
                    Serial = 1,
                    Refresh = 7200,
                    Retry = 3600,
                    Expire = 1209600,
                    Minimum = soaMinimum,
                },
            });

            return ValueTask.FromResult(response);
        });

        try
        {
            var address = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
            using var httpClient = new HttpClient { BaseAddress = new Uri(address) };

            using var content = new ByteArrayContent(CreateQueryBytes("missing.example.com", DnsQueryType.A));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/dns-message");

            using var response = await httpClient.PostAsync("/dns-query", content, XunitCancellationToken);
            response.EnsureSuccessStatusCode();

            // RFC 8484 5.1: with an empty answer section the lifetime is bounded by the authority SOA MINIMUM.
            Assert.Equal(expectedCacheControl, response.Headers.CacheControl?.ToString());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task MapDnsHandler_CalledTwice_Throws()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddDnsServer(_ => { });

        await using var app = builder.Build();
        app.MapDnsHandler((context, ct) => ValueTask.FromResult(context.CreateResponse()));

        Assert.Throws<InvalidOperationException>(() => app.MapDnsHandler((context, ct) => ValueTask.FromResult(context.CreateResponse())));
    }

    [Fact]
    public void AddDnsServer_TcpListenerWithoutAWebHost_Throws()
    {
        var builder = Host.CreateApplicationBuilder();

        // Without Kestrel the TCP listener would silently never start.
        var exception = Assert.Throws<InvalidOperationException>(() => builder.AddDnsServer(options => options.AddTcpListener(5353, IPAddress.Loopback)));
        Assert.Contains("Kestrel", exception.Message);
    }

    [Fact]
    public async Task Udp_BindFailure_IsReportedByStartAsync()
    {
        // Occupy the port first. The failure has to surface here rather than faulting the background
        // service, which would silently stop the whole host a moment after a successful start.
        using var squatter = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        squatter.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)squatter.LocalEndPoint!).Port;

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddDnsServer(options => options.AddUdpListener(port, IPAddress.Loopback));

        await using var app = builder.Build();
        app.MapDnsHandler((context, ct) => ValueTask.FromResult(context.CreateResponse()));

        await Assert.ThrowsAsync<SocketException>(() => app.StartAsync(XunitCancellationToken));
        Assert.False(app.Lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Quic_BindFailure_IsReportedByStartAsync()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        if (!System.Net.Quic.QuicListener.IsSupported)
            return;

        // A listener in the same process with the same ALPN makes the server's listener fail to bind. The failure
        // has to surface from StartAsync: binding in the background would also let a client connect before the
        // listener exists and get an ICMP port unreachable.
        using var certificate = CreateSelfSignedCertificate();
        await using var squatter = await System.Net.Quic.QuicListener.ListenAsync(new System.Net.Quic.QuicListenerOptions
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
            ApplicationProtocols = [new SslApplicationProtocol("doq")],
            ConnectionOptionsCallback = (_, _, _) => throw new InvalidOperationException("No connection is expected."),
        }, XunitCancellationToken);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddDnsServer(options => options.AddQuicListener(squatter.LocalEndPoint.Port, certificate, IPAddress.Loopback));

        await using var app = builder.Build();
        app.MapDnsHandler((context, ct) => ValueTask.FromResult(context.CreateResponse()));

        await Assert.ThrowsAnyAsync<Exception>(() => app.StartAsync(XunitCancellationToken));
        Assert.False(app.Lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Tcp_ResponseLargerThan64K_IsTruncatedInsteadOfCorruptingTheStream()
    {
        var port = 0;

        await using var app = await StartServerAsync(() =>
        {
            port = GetAvailableTcpPort();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
            builder.AddDnsServer(options => options.AddTcpListener(port, IPAddress.Loopback));

            var server = builder.Build();
            server.MapDnsHandler((context, ct) =>
            {
                var response = context.CreateResponse();
                for (var i = 0; i < 5000; i++)
                {
                    response.Answers.Add(new DnsResourceRecord
                    {
                        Name = $"host{i}.{new string('a', 60)}.example.com",
                        Type = DnsQueryType.A,
                        Class = DnsQueryClass.IN,
                        TimeToLive = 300,
                        Data = new DnsARecordData { Address = IPAddress.Loopback },
                    });
                }

                return ValueTask.FromResult(response);
            });

            return server;
        });
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port, XunitCancellationToken);
            await using var stream = tcp.GetStream();

            // Two queries on one connection: the second only arrives intact if the first response
            // framed its length correctly.
            for (var i = 0; i < 2; i++)
            {
                var query = CreateQueryBytes("example.com", DnsQueryType.A);
                var lengthPrefix = new byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(lengthPrefix, (ushort)query.Length);
                await stream.WriteAsync(lengthPrefix, XunitCancellationToken);
                await stream.WriteAsync(query, XunitCancellationToken);
                await stream.FlushAsync(XunitCancellationToken);

                await stream.ReadExactlyAsync(lengthPrefix, XunitCancellationToken);
                var responseLength = BinaryPrimitives.ReadUInt16BigEndian(lengthPrefix);
                var responseBytes = new byte[responseLength];
                await stream.ReadExactlyAsync(responseBytes, XunitCancellationToken);

                var response = DnsMessageEncoder.DecodeQuery(responseBytes);
                Assert.True(response.IsResponse);
                Assert.True(response.IsTruncated);
                Assert.Equal(1234, response.Id);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory]
    [InlineData(new byte[] { 2, (byte)'.', (byte)'a', 0 })] // the response used to fail to encode, so no response was sent
    [InlineData(new byte[] { 8, (byte)'e', (byte)'v', (byte)'i', (byte)'l', (byte)'.', (byte)'c', (byte)'o', (byte)'m', 0 })] // the response used to echo the labels "evil" and "com"
    public async Task RequestProcessor_QuestionLabelThatCannotBeRepresented_ReturnsFormatError(byte[] name)
    {
        var processor = new DnsRequestProcessor(new DnsRequestDelegateHolder(), new DnsServerOptions(), NullLogger<DnsRequestProcessor>.Instance);
        byte[] query = [0x42, 0x42, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, .. name, 0x00, 0x01, 0x00, 0x01];

        var responseBytes = await processor.ProcessAsync(query, DnsServerProtocol.Udp, new IPEndPoint(IPAddress.Loopback, 5353), 512, XunitCancellationToken);

        Assert.NotNull(responseBytes);
        var response = DnsMessageEncoder.DecodeQuery(responseBytes);
        Assert.Equal(0x4242, response.Id);
        Assert.Equal(DnsResponseCode.FormError, response.ResponseCode);
        Assert.Empty(response.Questions);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Disposing the listener concurrently with StopAsync is what this test exercises")]
    public async Task UdpListener_ConcurrentStopAndDispose_IsSafe()
    {
        // A host that fails to start unwinds by stopping and disposing the services it already
        // started, and StopAsync waits for in-flight requests, so the two can overlap. This is a race,
        // so it is repeated: it can only fail when the listener is actually unsafe.
        for (var attempt = 0; attempt < 25; attempt++)
        {
            // Port 0 lets the OS pick a free port for each listener when it binds. Probing ports up front
            // and binding them again later races with the other processes on the machine.
            var options = new DnsServerOptions();
            for (var i = 0; i < 20; i++)
            {
                options.AddUdpListener(port: 0, IPAddress.Loopback);
            }

            var processor = new DnsRequestProcessor(new DnsRequestDelegateHolder(), options, NullLogger<DnsRequestProcessor>.Instance);
            var listener = new DnsUdpListener(options, processor, NullLogger<DnsUdpListener>.Instance);

            await listener.StartAsync(XunitCancellationToken);

            await Task.WhenAll(
                Task.Run(() => listener.StopAsync(CancellationToken.None), XunitCancellationToken),
                Task.Run(listener.Dispose, XunitCancellationToken));
        }
    }

    [Fact]
    public async Task Udp_HostDisposedDuringAFailedStartup_DoesNotRaceTheListener()
    {
        // A hosted service registered after the DNS server fails once the UDP listener is already
        // running, so the host unwinds and disposes it while ExecuteAsync is still starting up.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddDnsServer(options =>
            {
                // Port 0 lets the OS pick a distinct free port for each listener, so no other process can
                // take one between probing and binding and fail the startup with a SocketException.
                for (var i = 0; i < 4; i++)
                {
                    options.AddUdpListener(port: 0, IPAddress.Loopback);
                }
            });
            builder.Services.AddHostedService<FailingHostedService>();

            await using var app = builder.Build();
            app.MapDnsHandler((context, ct) => ValueTask.FromResult(context.CreateResponse()));

            var exception = await Assert.ThrowsAnyAsync<Exception>(() => app.StartAsync(XunitCancellationToken));

            // The startup failure has to be the one the service reported, not a collection-modified
            // race inside the listener.
            Assert.IsType<InvalidTimeZoneException>(exception);
        }
    }

    private sealed class FailingHostedService : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => throw new InvalidTimeZoneException("Simulated startup failure.");

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static Task<WebApplication> StartDohServerAsync()
    {
        return StartDohServerAsync((context, ct) =>
        {
            var response = context.CreateResponse();
            response.Answers.Add(new DnsResourceRecord
            {
                Name = "example.com",
                Type = DnsQueryType.A,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsARecordData { Address = IPAddress.Parse("1.2.3.4") },
            });

            return ValueTask.FromResult(response);
        });
    }

    private static async Task<WebApplication> StartDohServerAsync(DnsRequestDelegate handler)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.AddDnsServer(_ => { });

        var app = builder.Build();
        app.MapDnsHandler(handler);
        app.MapDnsOverHttps("/dns-query");

        await app.StartAsync();
        return app;
    }

    private static async Task<byte[]?> SendUdpQueryAsync(int port, byte[] query, TimeSpan? timeout = null)
    {
        using var client = new UdpClient();
        await client.SendAsync(query, new IPEndPoint(IPAddress.Loopback, port));

        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        try
        {
            var result = await client.ReceiveAsync(cts.Token);
            return result.Buffer;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task SendLengthPrefixedQueryAsync(Stream stream, byte[] query)
    {
        var lengthPrefix = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lengthPrefix, (ushort)query.Length);
        await stream.WriteAsync(lengthPrefix);
        await stream.WriteAsync(query);
        await stream.FlushAsync();

        await stream.ReadExactlyAsync(lengthPrefix);
        var responseLength = BinaryPrimitives.ReadUInt16BigEndian(lengthPrefix);
        await stream.ReadExactlyAsync(new byte[responseLength]);
    }

    private static byte[] CreateQueryBytes(string name, DnsQueryType type)
    {
        var query = new DnsMessage
        {
            Id = 1234,
            RecursionDesired = true,
        };
        query.Questions.Add(new DnsQuestion(name, type));

        return DnsMessageEncoder.EncodeResponse(query);
    }

    private static int GetAvailableUdpPort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private sealed record AllProtocolsServer(WebApplication App, int UdpPort, int TcpPort, int TlsPort, int? QuicPort);

    private static int GetAvailableTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return port;
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", ecdsa, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(sanBuilder.Build());

        var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));

        // Export and re-import to ensure the private key is available on all platforms.
        // MsQuic built with OpenSSL (macOS) exports the certificate as PKCS #12, so the key must be exportable.
        var pfxBytes = cert.Export(X509ContentType.Pfx);
        return X509CertificateLoader.LoadPkcs12(pfxBytes, password: null, X509KeyStorageFlags.Exportable);
    }
}

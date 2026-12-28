---
title: Limitations
description: What the server does not support, so you can plan around it.
---

The library implements the protocol of SQL Server, not a database. This page lists what it does not do.

## General

- **Needs the ASP.NET Core shared framework.**
- **The query engine needs reflection**: the package is trimmable and compatible with Native AOT, but the query engine is not. See [Trimming and Native AOT](03-HostingTheServer.md#trimming-and-native-aot).
- **No database**: the server stores nothing and runs no SQL by itself. Your query handler, or the [query engine](07-QueryEngine.md), answers every request.

## Protocol

- **SQL batches, RPC calls, bulk loads and local transactions only.** Other request types return the error 50001 "Unsupported packet type".
- **An RPC request has at most 2,100 parameters**, as with SQL Server, including the ones of `sp_executesql` itself. A request with more gets the error 8003.
- **No distributed transactions** (`System.Transactions`, MSDTC): their requests return the error 50001. See [Transactions](05-HandlingQueries.md#transactions).
- **Bulk loads are received batch by batch**: a batch of `SqlBulkCopy` cannot be larger than `MaxMessageSize`, and decimal columns are declared `decimal(38, 10)` unless they set their scale. See [Bulk loads](11-BulkLoads.md).
- **A response is built in memory before it is sent**, and cannot exceed about 2 GB, unless its rows are [streamed](06-ReturningResults.md#stream-rows).
- **Text columns use one collation.** [Variant](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.Variant), [UserDefined](cref:Meziantou.Framework.Tds.Handler.TdsColumnType.UserDefined) and `Table` columns are sent as `nvarchar` text.

- **Pooled connections are not reported when they are reused**: the server ignores the connection resets that clients request when they take a connection from their pool. See [Connection lifetime](03-HostingTheServer.md#connection-lifetime).
- **A handler that ignores its cancellation token** delays the rollback and the notification of a closed connection, the end of the transaction its request was part of, the requests of the other MARS sessions meanwhile, and the graceful stop of an ASP.NET Core application.
- [TdsServer.Dispose](cref:Meziantou.Framework.Tds.TdsServer.Dispose) does not wait for the handlers, nor for the connection closed handler.
- **A connection stops reading when 8 of its canceled requests are still running**, until one of them completes: a handler that ignores its cancellation token can stall the connection of a client that cancels its requests. See [Limit the resources of the clients](03-HostingTheServer.md#limit-the-resources-of-the-clients).
- **The standalone server has no limit on the number of connections by default.** Set [MaxConcurrentConnections](cref:Meziantou.Framework.Tds.TdsServerOptions.MaxConcurrentConnections), or use the limits of Kestrel in an ASP.NET Core application.

## Authentication and encryption

- **No Microsoft Entra ID authentication.** SQL logins and integrated Windows authentication (NTLM, Kerberos, through an SSPI exchange run by the authentication handler) are supported. See [Authentication](04-Authentication.md).
- **TLS 1.2 when TLS is negotiated in the TDS PRELOGIN exchange** (`Encrypt=True` or `Optional`). Use `Encrypt=Strict` for TLS 1.3. See [Encryption](09-Encryption.md).
- **No encryption by default**: without a certificate, passwords and data travel in clear text.

## Query engine

- `SELECT`, `INSERT`, `UPDATE` and `DELETE` statements only: no `MERGE`, `DECLARE` or `SET`, and no `OUTPUT` clause. See [Supported SQL](08-SupportedSql.md).
- `INSERT`, `UPDATE` and `DELETE` call your handlers, which save the changes: the engine does not roll them back when the transaction is rolled back. See [Modify data](07-QueryEngine.md#modify-data).
- The result sets are not [streamed](06-ReturningResults.md#stream-rows): all their rows are in memory.
- Recursive common table expressions are computed in memory, with LINQ to objects.
- `LIKE` compares characters ordinally, so it is case-sensitive.
- The XML methods take XPath 1.0, not XQuery.
- The nesting and the size of a statement are limited. See [Limits of a statement](08-SupportedSql.md#limits-of-a-statement).
- The size of the text values that a statement computes is not limited: nested `REPLACE` or `CONCAT` calls can build long texts. The XML methods are the exception: see [XML methods](08-SupportedSql.md#xml-methods).
- The number of rows that a query reads or joins is not limited. With LINQ to objects, a query stops when it is canceled. See [Cancellation](07-QueryEngine.md#cancellation).
- A stored procedure that returns an `IQueryable` is enumerated synchronously.

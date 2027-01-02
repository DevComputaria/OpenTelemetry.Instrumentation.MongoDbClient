using System;
using System.Net;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.Core.Servers;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    internal static class DriverEvents
    {
        public static ConnectionId Connection(EndPoint endPoint) =>
            new(new ServerId(new ClusterId(), endPoint));

        public static CommandStartedEvent Started(
            string commandName = "find",
            BsonDocument? command = null,
            string database = "db",
            int requestId = 1,
            ConnectionId? connection = null) =>
            new(
                commandName,
                command ?? new BsonDocument(commandName, "items"),
                new DatabaseNamespace(database),
                null,
                requestId,
                connection ?? Connection(new IPEndPoint(IPAddress.Loopback, 27017)));

        public static CommandSucceededEvent Succeeded(
            int requestId = 1,
            string commandName = "find",
            double milliseconds = 5) =>
            new(
                commandName,
                new BsonDocument("ok", 1),
                null,
                requestId,
                Connection(new IPEndPoint(IPAddress.Loopback, 27017)),
                TimeSpan.FromMilliseconds(milliseconds));

        public static CommandFailedEvent Failed(
            Exception exception,
            int requestId = 1,
            string commandName = "find",
            double milliseconds = 5) =>
            new(
                commandName,
                exception,
                null,
                requestId,
                Connection(new IPEndPoint(IPAddress.Loopback, 27017)),
                TimeSpan.FromMilliseconds(milliseconds));
    }
}

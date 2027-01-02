using System;
using System.Collections.Generic;
using System.Diagnostics;
using Moq;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;
using OpenTelemetry.Trace;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    // Feeds events produced by a real server into a listener with custom options.
    [Collection(MongoDbCollection.Name)]
    public class ListenerOptionsIntegrationTests
    {
        private readonly MongoDbFixture mongo;

        public ListenerOptionsIntegrationTests(MongoDbFixture mongo) => this.mongo = mongo;

        [MongoDbFact]
        public void ConfiguredClient_ExportsCommandSpansWithoutManualTracing()
        {
            var exported = new List<Activity>();
            var processor = new Mock<BaseProcessor<Activity>> { CallBase = true };
            processor.Setup(p => p.OnEnd(It.IsAny<Activity>()))
                .Callback<Activity>(activity => exported.Add(activity));
            using var provider = Sdk.CreateTracerProviderBuilder()
                .AddMongoDbClientInstrumentation(options => options.Filter = (command, _, _) => command == "find")
                .AddProcessor(processor.Object)
                .Build();

            var settings = MongoClientSettings.FromConnectionString(mongo.ConnectionString);
            settings.ApplicationName = Guid.NewGuid().ToString("N");
            MongoDbInstrumentation.ConfigureClientSettings(settings);
            var client = new MongoClient(settings);
            var databaseName = "otel_export_" + Guid.NewGuid().ToString("N");
            var items = client.GetDatabase(databaseName).GetCollection<BsonDocument>("items");
            try
            {
                items.InsertOne(new BsonDocument("value", 1));
                using var parent = new Activity("incoming")
                    .SetIdFormat(ActivityIdFormat.W3C)
                    .SetParentId(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded)
                    .Start();
                items.Find(new BsonDocument("value", 1)).ToList();
                Assert.Throws<MongoCommandException>(() => items.Find(new BsonDocument("$invalid_operator", 1)).ToList());

                Assert.Collection(
                    exported,
                    success =>
                    {
                        Assert.Equal("find items", success.DisplayName);
                        Assert.Equal(ActivityKind.Client, success.Kind);
                        Assert.Equal(ActivityStatusCode.Ok, success.Status);
                        Assert.Equal(parent.SpanId, success.ParentSpanId);
                    },
                    failure =>
                    {
                        Assert.Equal("find items", failure.DisplayName);
                        Assert.Equal(ActivityStatusCode.Error, failure.Status);
                        Assert.Equal(parent.SpanId, failure.ParentSpanId);
                    });
            }
            finally
            {
                client.DropDatabase(databaseName);
            }
        }

        [MongoDbFact]
        public void ConfigureClientSettings_AppliesProviderOptions()
        {
            using var telemetry = new TelemetryScope("database");
            var settings = MongoClientSettings.FromConnectionString(mongo.ConnectionString);
            // A unique application name avoids reusing a cached cluster.
            settings.ApplicationName = Guid.NewGuid().ToString("N");
            MongoDbInstrumentation.ConfigureClientSettings(settings);

            // Built after the client settings to show that the order does not matter.
            var enrich = new Mock<Action<Activity, string, object>>();
            using var provider = Sdk.CreateTracerProviderBuilder()
                .AddMongoDbClientInstrumentation(o =>
                {
                    o.CaptureCommandText = true;
                    o.RecordException = true;
                    o.Filter = (command, _, _) => command == "find";
                    o.EnrichWithCommand = enrich.Object;
                })
                .Build();
            var client = new MongoClient(settings);
            var databaseName = "otel_provider_" + Guid.NewGuid().ToString("N");
            var items = client.GetDatabase(databaseName).GetCollection<BsonDocument>("items");
            try
            {
                items.InsertOne(new BsonDocument("value", 1));
                items.Find(new BsonDocument("value", 1)).ToList();
                Assert.Throws<MongoCommandException>(() => items.Find(new BsonDocument("$invalid_operator", 1)).ToList());

                Assert.Collection(
                    telemetry.Activities,
                    activity =>
                    {
                        Assert.Equal("find items", activity.DisplayName);
                        Assert.NotNull(activity.GetTagItem("db.query.text"));
                        Assert.DoesNotContain("Unspecified", (string)activity.GetTagItem("server.address")!);
                        Assert.NotNull(activity.GetTagItem("server.port"));
                    },
                    activity =>
                    {
                        Assert.Equal(ActivityStatusCode.Error, activity.Status);
                        Assert.Contains(activity.Events, e => e.Name == "exception");
                    });
                enrich.Verify(e => e(It.IsAny<Activity>(), "find", It.IsAny<CommandStartedEvent>()), Times.Exactly(2));
                enrich.Verify(e => e(It.IsAny<Activity>(), "CommandSucceeded", It.IsAny<CommandSucceededEvent>()), Times.Once);
                enrich.Verify(e => e(It.IsAny<Activity>(), "CommandFailed", It.IsAny<CommandFailedEvent>()), Times.Once);
            }
            finally
            {
                client.DropDatabase(databaseName);
            }
        }

        [MongoDbFact]
        public void RealEvents_HonorFilterEnrichmentAndExceptionRecording()
        {
            using var telemetry = new TelemetryScope("database");
            var filter = new Mock<Func<string, string, string, bool>>();
            filter.Setup(f => f("find", It.IsAny<string>(), "items")).Returns(true);
            var enrich = new Mock<Action<Activity, string, object>>();
            var listener = new MongoDbClientDiagnosticListener(new()
            {
                Filter = filter.Object,
                EnrichWithCommand = enrich.Object,
                RecordException = true,
                CaptureCommandText = true,
            });
            var settings = MongoClientSettings.FromConnectionString(mongo.ConnectionString);
            settings.ClusterConfigurator = builder =>
            {
                builder.Subscribe<CommandStartedEvent>(listener.OnCommandStarted);
                builder.Subscribe<CommandSucceededEvent>(listener.OnCommandSucceeded);
                builder.Subscribe<CommandFailedEvent>(listener.OnCommandFailed);
            };
            var client = new MongoClient(settings);
            var databaseName = "otel_options_" + Guid.NewGuid().ToString("N");
            var database = client.GetDatabase(databaseName);
            var items = database.GetCollection<BsonDocument>("items");
            try
            {
                items.InsertOne(new BsonDocument("value", 1));
                items.Find(new BsonDocument("value", 1)).ToList();
                Assert.Throws<MongoCommandException>(() => items.Find(new BsonDocument("$invalid_operator", 1)).ToList());

                filter.Verify(f => f("insert", databaseName, "items"), Times.Once);
                Assert.Collection(
                    telemetry.Activities,
                    success => Assert.Equal(ActivityStatusCode.Ok, success.Status),
                    failure =>
                    {
                        Assert.Equal(ActivityStatusCode.Error, failure.Status);
                        Assert.Equal(typeof(MongoCommandException).FullName, failure.GetTagItem("error.type"));
                        Assert.Contains(failure.Events, e => e.Name == "exception");
                        Assert.Contains("$invalid_operator", (string)failure.GetTagItem("db.query.text")!);
                    });
                enrich.Verify(e => e(It.IsAny<Activity>(), "find", It.IsAny<CommandStartedEvent>()), Times.Exactly(2));
                enrich.Verify(e => e(It.IsAny<Activity>(), "CommandSucceeded", It.IsAny<CommandSucceededEvent>()), Times.Once);
                enrich.Verify(e => e(It.IsAny<Activity>(), "CommandFailed", It.IsAny<CommandFailedEvent>()), Times.Once);
            }
            finally
            {
                client.DropDatabase(databaseName);
            }
        }
    }
}

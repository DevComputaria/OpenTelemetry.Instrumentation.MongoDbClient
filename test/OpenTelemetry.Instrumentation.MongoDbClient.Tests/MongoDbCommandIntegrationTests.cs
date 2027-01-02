using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using Moq;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    [Collection(MongoDbCollection.Name)]
    public class MongoDbCommandIntegrationTests
    {
        private readonly MongoDbFixture mongo;

        public MongoDbCommandIntegrationTests(MongoDbFixture mongo) => this.mongo = mongo;

        [MongoDbFact]
        public void RealCommands_RecordFilteredMetricsWithoutTracing() => AssertIndependentMetrics(false);

        [MongoDbFact]
        public void RealCommands_RecordFilteredMetricsWithUnsampledTracing() => AssertIndependentMetrics(true);

        [MongoDbFact]
        public void RealCommands_CreateAndStopActivities_AndRecordDurations()
        {
            var started = new List<CommandStartedEvent>();
            var succeeded = new List<CommandSucceededEvent>();
            var failed = new List<CommandFailedEvent>();
            var stoppedActivities = new List<Activity>();
            var durations = new List<double>();

            using var activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "OpenTelemetry.Instrumentation.MongoDbClient",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => stoppedActivities.Add(activity),
            };
            ActivitySource.AddActivityListener(activityListener);

            using var meterListener = new MeterListener();
            meterListener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "OpenTelemetry.Instrumentation.MongoDbClient"
                    && instrument.Name == "db.client.operation.duration")
                {
                    listener.EnableMeasurementEvents(instrument);
                }

            };
            meterListener.SetMeasurementEventCallback<double>((_, value, _, _) => durations.Add(value));
            meterListener.Start();
            using var meterProvider = Sdk.CreateMeterProviderBuilder().AddMongoDbClientInstrumentation().Build();

            var settings = MongoClientSettings.FromConnectionString(mongo.ConnectionString);
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(10);
            settings.ClusterConfigurator = builder =>
            {
                builder.Subscribe<CommandStartedEvent>(started.Add);
                builder.Subscribe<CommandSucceededEvent>(succeeded.Add);
                builder.Subscribe<CommandFailedEvent>(failed.Add);
            };
            MongoDbInstrumentation.ConfigureClientSettings(settings);

            var client = new MongoClient(settings);
            var databaseName = "otel_integration_" + Guid.NewGuid().ToString("N");
            var database = client.GetDatabase(databaseName);
            try
            {
                database.GetCollection<BsonDocument>("items").InsertOne(new BsonDocument("value", 1));
                started.Clear();
                succeeded.Clear();
                failed.Clear();
                stoppedActivities.Clear();
                durations.Clear();

                database.RunCommand<BsonDocument>(new BsonDocument
                {
                    { "find", "items" },
                    { "filter", new BsonDocument("value", 1) },
                });

                var successfulStart = Assert.Single(started, e => e.CommandName == "find");
                var successfulEnd = Assert.Single(succeeded, e => e.RequestId == successfulStart.RequestId);
                var successfulActivity = Assert.Single(stoppedActivities);
                Assert.Equal("find items", successfulActivity.DisplayName);
                Assert.Equal(ActivityKind.Client, successfulActivity.Kind);
                Assert.Equal(ActivityStatusCode.Ok, successfulActivity.Status);
                Assert.Equal(successfulStart.RequestId, successfulActivity.GetTagItem("mongodb.request_id"));
                Assert.Equal(successfulEnd.Duration.TotalMilliseconds, successfulActivity.GetTagItem("mongodb.request_duration_ms"));
                Assert.Equal(successfulEnd.Duration.TotalSeconds, Assert.Single(durations));

                started.Clear();
                stoppedActivities.Clear();
                durations.Clear();

                Assert.Throws<MongoCommandException>(() => database.RunCommand<BsonDocument>(new BsonDocument
                {
                    { "find", "items" },
                    { "filter", new BsonDocument("$invalid_operator", 1) },
                }));

                var failedStart = Assert.Single(started, e => e.CommandName == "find");
                var failedEnd = Assert.Single(failed, e => e.RequestId == failedStart.RequestId);
                var failedActivity = Assert.Single(stoppedActivities);
                Assert.Equal("find items", failedActivity.DisplayName);
                Assert.Equal(ActivityStatusCode.Error, failedActivity.Status);
                Assert.Equal(failedStart.RequestId, failedActivity.GetTagItem("mongodb.request_id"));
                Assert.Equal(failedEnd.Duration.TotalMilliseconds, failedActivity.GetTagItem("mongodb.request_duration_ms"));
                Assert.Equal(failedEnd.Duration.TotalSeconds, Assert.Single(durations));
                Assert.False(failedActivity.Events.Any());
            }
            finally
            {
                client.DropDatabase(databaseName);
            }
        }

        private void AssertIndependentMetrics(bool useUnsampledTracing)
        {
            var durations = new List<double>();
            var succeeded = new List<CommandSucceededEvent>();
            var failed = new List<CommandFailedEvent>();
            var filterCalls = new List<(string Command, string Database, string Collection)>();
            var processor = new Mock<BaseProcessor<Activity>> { CallBase = true };
            using var tracerProvider = useUnsampledTracing
                ? Sdk.CreateTracerProviderBuilder()
                    .SetSampler(new AlwaysOffSampler())
                    .AddMongoDbClientInstrumentation()
                    .AddProcessor(processor.Object)
                    .Build()
                : null;
            using var meterListener = new MeterListener();
            meterListener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "OpenTelemetry.Instrumentation.MongoDbClient"
                    && instrument.Name == "db.client.operation.duration")
                    listener.EnableMeasurementEvents(instrument);
            };
            meterListener.SetMeasurementEventCallback<double>((_, value, _, _) => durations.Add(value));
            meterListener.Start();
            var databaseName = "otel_metrics_" + Guid.NewGuid().ToString("N");
            using var meterProvider = Sdk.CreateMeterProviderBuilder()
                .AddMongoDbClientInstrumentation(options => options.Filter = (command, database, collection) =>
                {
                    filterCalls.Add((command, database, collection));
                    return command == "find" && database == databaseName && collection == "items";
                })
                .Build();

            var settings = MongoClientSettings.FromConnectionString(mongo.ConnectionString);
            settings.ApplicationName = Guid.NewGuid().ToString("N");
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(10);
            settings.ClusterConfigurator = builder =>
            {
                builder.Subscribe<CommandSucceededEvent>(succeeded.Add);
                builder.Subscribe<CommandFailedEvent>(failed.Add);
            };
            MongoDbInstrumentation.ConfigureClientSettings(settings);
            var client = new MongoClient(settings);
            var database = client.GetDatabase(databaseName);
            try
            {
                database.GetCollection<BsonDocument>("items").InsertOne(new BsonDocument("value", 1));
                database.RunCommand<BsonDocument>(new BsonDocument
                {
                    { "find", "items" },
                    { "filter", new BsonDocument("value", 1) },
                });
                Assert.Throws<MongoCommandException>(() => database.RunCommand<BsonDocument>(new BsonDocument
                {
                    { "find", "items" },
                    { "filter", new BsonDocument("$invalid_operator", 1) },
                }));

                Assert.Contains(("insert", databaseName, "items"), filterCalls);
                Assert.Equal(2, filterCalls.Count(call => call == ("find", databaseName, "items")));
                Assert.Equal(
                    new[]
                    {
                        Assert.Single(succeeded, e => e.CommandName == "find").Duration.TotalSeconds,
                        Assert.Single(failed, e => e.CommandName == "find").Duration.TotalSeconds,
                    },
                    durations);
                processor.Verify(p => p.OnEnd(It.IsAny<Activity>()), Times.Never);
            }
            finally
            {
                client.DropDatabase(databaseName);
            }
        }
    }
}

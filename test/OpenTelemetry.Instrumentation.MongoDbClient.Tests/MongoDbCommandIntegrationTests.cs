using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using OpenTelemetry.Metrics;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class MongoDbCommandIntegrationTests
    {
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

            var settings = MongoClientSettings.FromConnectionString(Environment.GetEnvironmentVariable("MONGODB_TEST_CONNECTION_STRING"));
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

        private sealed class MongoDbFactAttribute : FactAttribute
        {
            public MongoDbFactAttribute()
            {
                if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MONGODB_TEST_CONNECTION_STRING")))
                {
                    Skip = "Set MONGODB_TEST_CONNECTION_STRING to run MongoDB integration tests.";
                }
            }
        }
    }
}

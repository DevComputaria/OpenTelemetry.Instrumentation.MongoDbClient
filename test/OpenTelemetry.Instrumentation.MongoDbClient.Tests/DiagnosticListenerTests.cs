using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using Moq;
using MongoDB.Bson;
using MongoDB.Driver.Core.Events;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class DiagnosticListenerTests
    {
        [Fact]
        public void Filter_ReceivesCommandContext_AndSuppressesSpan()
        {
            using var telemetry = new TelemetryScope();
            var filter = new Mock<Func<string, string, string, bool>>();
            filter.Setup(f => f("find", "db", "items")).Returns(false);
            var listener = Listener(new() { Filter = filter.Object });

            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandSucceeded(DriverEvents.Succeeded());

            filter.Verify(f => f("find", "db", "items"), Times.Once);
            Assert.Empty(telemetry.Activities);
        }

        [Fact]
        public void Enrichers_AreInvokedInLifecycleOrder()
        {
            using var telemetry = new TelemetryScope();
            var enrich = new Mock<Action<Activity, string, string, string>>();
            var enrichCommand = new Mock<Action<Activity, string, object>>(MockBehavior.Strict);
            var sequence = new MockSequence();
            var started = DriverEvents.Started();
            var succeeded = DriverEvents.Succeeded();
            enrichCommand.InSequence(sequence).Setup(e => e(It.IsAny<Activity>(), "find", started));
            enrichCommand.InSequence(sequence).Setup(e => e(It.IsAny<Activity>(), "CommandSucceeded", succeeded));
            var listener = Listener(new()
            {
                Filter = (_, _, _) => true,
                EnrichActivity = enrich.Object,
                EnrichWithCommand = enrichCommand.Object,
            });

            listener.OnCommandStarted(started);
            listener.OnCommandSucceeded(succeeded);

            var activity = Assert.Single(telemetry.Activities);
            enrich.Verify(e => e(activity, "find", "db", "items"), Times.Once);
            enrichCommand.Verify(e => e(activity, It.IsAny<string>(), It.IsAny<object>()), Times.Exactly(2));
            Assert.Equal(ActivityStatusCode.Ok, activity.Status);
        }

        [Theory]
        [InlineData(null, true, false)]
        [InlineData("database", false, true)]
        [InlineData("database/dup", true, true)]
        [InlineData("unrelated", true, false)]
        public void Attributes_FollowSemanticConventionOptIn(string? optIn, bool old, bool stable)
        {
            using var telemetry = new TelemetryScope(optIn);
            var listener = Listener(new() { CaptureCommandText = true });
            var started = DriverEvents.Started();

            listener.OnCommandStarted(started);
            listener.OnCommandSucceeded(DriverEvents.Succeeded());

            var activity = Assert.Single(telemetry.Activities);
            Assert.Equal(old ? "mongodb" : null, activity.GetTagItem("db.system"));
            Assert.Equal(old ? "db" : null, activity.GetTagItem("db.name"));
            Assert.Equal(old ? "find" : null, activity.GetTagItem("db.operation"));
            Assert.Equal(old ? "items" : null, activity.GetTagItem("db.mongodb.collection"));
            Assert.Equal(old ? "127.0.0.1:27017" : null, activity.GetTagItem("net.peer.name"));
            Assert.Equal(stable ? "mongodb" : null, activity.GetTagItem("db.system.name"));
            Assert.Equal(stable ? "db" : null, activity.GetTagItem("db.namespace"));
            Assert.Equal(stable ? "find" : null, activity.GetTagItem("db.operation.name"));
            Assert.Equal(stable ? "items" : null, activity.GetTagItem("db.collection.name"));
            Assert.Equal(stable ? "127.0.0.1" : null, activity.GetTagItem("server.address"));
            Assert.Equal(stable ? 27017 : null, activity.GetTagItem("server.port"));
            Assert.Equal(stable ? started.Command.ToString() : null, activity.GetTagItem("db.query.text"));
            Assert.Equal(stable ? "find items" : null, activity.GetTagItem("db.query.summary"));
        }

        [Fact]
        public void CommandText_IsNotCapturedByDefault()
        {
            using var telemetry = new TelemetryScope("database");
            var listener = Listener(new());

            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandSucceeded(DriverEvents.Succeeded());

            Assert.Null(Assert.Single(telemetry.Activities).GetTagItem("db.query.text"));
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData(null, true)]
        [InlineData("database", false)]
        [InlineData("database", true)]
        [InlineData("database/dup", true)]
        public void Failure_RecordsErrorAccordingToOptions(string? optIn, bool recordException)
        {
            using var telemetry = new TelemetryScope(optIn);
            var listener = Listener(new() { RecordException = recordException });
            var exception = Thrown();

            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandFailed(DriverEvents.Failed(exception));

            var activity = Assert.Single(telemetry.Activities);
            var old = optIn != "database";
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal("boom", activity.StatusDescription);
            Assert.Equal(optIn != null ? typeof(InvalidOperationException).FullName : null, activity.GetTagItem("error.type"));
            Assert.Equal(recordException && old ? "boom" : null, activity.GetTagItem("exception.message"));
            Assert.Equal(recordException && old ? typeof(InvalidOperationException).FullName : null, activity.GetTagItem("exception.type"));
            Assert.Equal(recordException && old, activity.GetTagItem("exception.stacktrace") != null);
            Assert.Equal(recordException ? 1 : 0, activity.Events.Count(e => e.Name == "exception"));
        }

        [Fact]
        public void EndEvents_ForUnknownRequest_AreIgnored()
        {
            using var telemetry = new TelemetryScope();
            var enrich = new Mock<Action<Activity, string, object>>();
            var listener = Listener(new() { EnrichWithCommand = enrich.Object });

            listener.OnCommandSucceeded(DriverEvents.Succeeded(requestId: 99));
            listener.OnCommandFailed(DriverEvents.Failed(Thrown(), requestId: 99));

            enrich.VerifyNoOtherCalls();
            Assert.Empty(telemetry.Activities);
        }

        [Fact]
        public void Start_WithoutActivityListeners_SkipsFilter()
        {
            var filter = new Mock<Func<string, string, string, bool>>();

            Listener(new() { Filter = filter.Object }).OnCommandStarted(DriverEvents.Started());

            filter.VerifyNoOtherCalls();
        }

        [Fact]
        public void Dispose_StopsPendingActivitiesAsErrors()
        {
            using var telemetry = new TelemetryScope();
            var listener = Listener(new());
            listener.OnCommandStarted(DriverEvents.Started(requestId: 1));
            listener.OnCommandStarted(DriverEvents.Started(requestId: 2));

            listener.Dispose();

            Assert.Equal(2, telemetry.Activities.Count);
            Assert.All(telemetry.Activities, a => Assert.Equal(ActivityStatusCode.Error, a.Status));
        }

        [Fact]
        public void CollectionName_FallsBackWhenCommandValueIsNotACollection()
        {
            using var telemetry = new TelemetryScope();
            var listener = Listener(new());

            listener.OnCommandStarted(DriverEvents.Started("ping", new BsonDocument("ping", 1), requestId: 1));
            listener.OnCommandStarted(DriverEvents.Started("hello", new BsonDocument("other", 1), requestId: 2));
            listener.OnCommandStarted(DriverEvents.Started("drop", new BsonDocument("drop", BsonNull.Value), requestId: 3));
            listener.Dispose();

            Assert.Equal(
                new[] { "drop drop", "hello hello", "ping unknown" },
                telemetry.Activities.Select(a => a.DisplayName).OrderBy(n => n));
        }

        [Fact]
        public void HostWithoutPort_EmitsAddressOnly()
        {
            using var telemetry = new TelemetryScope("database");
            var listener = Listener(new());
            var endPoint = new Mock<EndPoint>();
            endPoint.Setup(e => e.ToString()).Returns("socket");

            listener.OnCommandStarted(DriverEvents.Started(connection: DriverEvents.Connection(endPoint.Object)));
            listener.OnCommandSucceeded(DriverEvents.Succeeded());

            var activity = Assert.Single(telemetry.Activities);
            Assert.Equal("socket", activity.GetTagItem("server.address"));
            Assert.Null(activity.GetTagItem("server.port"));
        }

        [Theory]
        [InlineData("localhost")]
        [InlineData("::1")]
        public void ServerAddress_IsReadFromTheEndPointType(string host)
        {
            using var telemetry = new TelemetryScope("database");
            var listener = Listener(new());
            EndPoint endPoint = IPAddress.TryParse(host, out var ip)
                ? new IPEndPoint(ip, 27018)
                : new DnsEndPoint(host, 27018);

            listener.OnCommandStarted(DriverEvents.Started(connection: DriverEvents.Connection(endPoint)));
            listener.OnCommandSucceeded(DriverEvents.Succeeded());

            var activity = Assert.Single(telemetry.Activities);
            Assert.Equal(host, activity.GetTagItem("server.address"));
            Assert.Equal(27018, activity.GetTagItem("server.port"));
        }

        [Fact]
        public void Constructor_RejectsNullOptions() =>
            Assert.Throws<ArgumentNullException>(() => new MongoDbClientDiagnosticListener(null!));

        private static MongoDbClientDiagnosticListener Listener(MongoDbClientTraceInstrumentationOptions options) =>
            new(options);

        private static Exception Thrown()
        {
            try
            {
                throw new InvalidOperationException("boom");
            }
            catch (InvalidOperationException ex)
            {
                return ex;
            }
        }
    }
}

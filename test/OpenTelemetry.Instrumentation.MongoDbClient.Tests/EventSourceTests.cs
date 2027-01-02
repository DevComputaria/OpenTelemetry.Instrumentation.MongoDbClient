using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class EventSourceTests
    {
        [Fact]
        public void EveryDiagnostic_IsWrittenWithItsIdLevelAndDetail()
        {
            var log = MongoDbClientInstrumentationEventSource.Log;
            var error = new InvalidOperationException("detail");
            var cases = new (Action Write, int Id, EventLevel Level, string Text)[]
            {
                (log.MongoDriverAssemblyNotFound, 1, EventLevel.Warning, "MongoDB.Driver assembly"),
                (log.MongoDriverCoreAssemblyNotFound, 2, EventLevel.Warning, "MongoDB.Driver.Core assembly"),
                (log.MongoDbRequiredTypesNotFound, 3, EventLevel.Warning, "Required MongoDB types"),
                (log.MongoDbEventTypesNotFound, 4, EventLevel.Warning, "event types"),
                (log.MongoDbDiagnosticListenerSubscribed, 5, EventLevel.Informational, "successfully subscribed"),
                (() => log.MongoDbDiagnosticListenerSubscribeError(error), 6, EventLevel.Error, "detail"),
                (log.MongoDbEventSubscriptionSucceeded, 7, EventLevel.Informational, "Successfully subscribed"),
                (() => log.MongoDbEventSubscriptionFailed(error), 8, EventLevel.Error, "detail"),
                (() => log.MongoDbCommandStartHandlingError(error), 9, EventLevel.Error, "detail"),
                (() => log.MongoDbCommandSuccessHandlingError(error), 10, EventLevel.Error, "detail"),
                (() => log.MongoDbCommandFailureHandlingError(error), 11, EventLevel.Error, "detail"),
                (() => log.Information("info-text"), 12, EventLevel.Informational, "info-text"),
                (() => log.Error("error-text"), 13, EventLevel.Error, "error-text"),
                (log.MongoInstrumentationInitialized, 14, EventLevel.Informational, "initialized"),
                (() => log.MongoInstrumentationException("why"), 15, EventLevel.Error, "why"),
                (() => log.MongoCommandIntercepted("find", "db", "items"), 16, EventLevel.Verbose, "find, Database: db, Collection: items"),
                (log.MongoInstrumentationDisposed, 17, EventLevel.Informational, "disposed"),
            };
            using var listener = new Collector();

            foreach (var (write, id, level, text) in cases)
            {
                listener.Events.Clear();

                write();

                var written = Assert.Single(listener.Events);
                Assert.Equal(id, written.EventId);
                Assert.Equal(level, written.Level);
                Assert.Contains(text, (string)written.Payload![0]!);
            }
        }

        private sealed class Collector : EventListener
        {
            public Collector()
            {
                EnableEvents(MongoDbClientInstrumentationEventSource.Log, EventLevel.Verbose);
            }

            public List<EventWrittenEventArgs> Events { get; } = new();

            protected override void OnEventWritten(EventWrittenEventArgs eventData) => Events?.Add(eventData);
        }
    }
}

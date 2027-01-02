using System;
using System.Diagnostics;
using System.Linq;
using FsCheck;
using FsCheck.Xunit;
using MongoDB.Bson;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    public class DiagnosticListenerPropertyTests
    {
        [Property]
        public bool SpanNameAndTags_ReflectCommandAndCollection(NonEmptyString command, NonNull<string> collection, int requestId)
        {
            using var telemetry = new TelemetryScope();
            var listener = new MongoDbClientDiagnosticListener(new());
            // BSON element names cannot contain NUL.
            var name = "c" + command.Get.Replace("\0", string.Empty);

            listener.OnCommandStarted(DriverEvents.Started(name, new BsonDocument(name, collection.Get), requestId: requestId));
            listener.OnCommandSucceeded(DriverEvents.Succeeded(requestId, name));

            var activity = telemetry.Activities.Single();
            return activity.DisplayName == $"{name} {collection.Get}"
                && Equals(activity.GetTagItem("db.mongodb.collection"), collection.Get)
                && Equals(activity.GetTagItem("mongodb.request_id"), requestId);
        }

        // Any interleaving of completions must close each span exactly once with its own outcome.
        [Property]
        public bool Completions_AreCorrelatedByRequestId(int[] requestIds, bool[] outcomes)
        {
            using var telemetry = new TelemetryScope();
            var listener = new MongoDbClientDiagnosticListener(new());
            var ids = requestIds.Distinct().ToArray();
            bool Fails(int index) => outcomes.Length > 0 && outcomes[index % outcomes.Length];

            foreach (var id in ids)
            {
                listener.OnCommandStarted(DriverEvents.Started(requestId: id));
            }

            for (var i = ids.Length - 1; i >= 0; i--)
            {
                if (Fails(i))
                {
                    listener.OnCommandFailed(DriverEvents.Failed(new TimeoutException(), ids[i]));
                }
                else
                {
                    listener.OnCommandSucceeded(DriverEvents.Succeeded(ids[i]));
                }

                listener.OnCommandSucceeded(DriverEvents.Succeeded(ids[i]));
            }

            return telemetry.Activities.Count == ids.Length
                && ids.Select((id, i) => telemetry.Activities.Single(a => Equals(a.GetTagItem("mongodb.request_id"), id)).Status
                    == (Fails(i) ? ActivityStatusCode.Error : ActivityStatusCode.Ok)).All(ok => ok);
        }

        [Property]
        public bool Duration_IsPreservedOnTheSpan(NonNegativeInt milliseconds)
        {
            using var telemetry = new TelemetryScope();
            var listener = new MongoDbClientDiagnosticListener(new());

            listener.OnCommandStarted(DriverEvents.Started());
            listener.OnCommandSucceeded(DriverEvents.Succeeded(milliseconds: milliseconds.Get));

            return Equals(telemetry.Activities.Single().GetTagItem("mongodb.request_duration_ms"), (double)milliseconds.Get);
        }

        [Property]
        public bool OptIn_AlwaysEmitsAtLeastOneConvention(string? value)
        {
            // Environment variables cannot contain NUL.
            using var telemetry = new TelemetryScope(value?.Replace("\0", string.Empty));

            return DatabaseSemanticConventionHelper.ShouldEmitOldAttributes()
                || DatabaseSemanticConventionHelper.ShouldEmitNewAttributes();
        }
    }
}

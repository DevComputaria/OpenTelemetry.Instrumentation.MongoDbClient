using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Coyote;
using Microsoft.Coyote.Rewriting;
using Microsoft.Coyote.Runtime;
using Microsoft.Coyote.Specifications;
using Microsoft.Coyote.SystematicTesting;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Events;
using MongoDB.Driver.Core.Servers;
using MongoDbClientSample.PipelineExtension;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;
using OpenTelemetry.Trace;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.ConcurrencyTests
{
    public class CommandConcurrencyTests
    {
        [Fact]
        public void ConcurrentCommands_CompleteWithTheirOwnStatus()
        {
            RunCoyote(async () =>
            {
                var activities = new ConcurrentQueue<Activity>();
                using var activityListener = CreateActivityListener(activities);
                using var listener = new MongoDbClientDiagnosticListener(new());
                var first = Task.Run(() => Execute(listener, 1, false));
                var second = Task.Run(() => Execute(listener, 2, true));

                await Task.WhenAll(first, second);

                Specification.Assert(activities.Count == 2, "Both commands must stop exactly one span.");
                var results = activities.ToDictionary(a => (int)a.GetTagItem("mongodb.request_id")!, a => a.Status);
                Specification.Assert(results[1] == ActivityStatusCode.Ok, "The successful command must have OK status.");
                Specification.Assert(results[2] == ActivityStatusCode.Error, "The failed command must have error status.");
            });
        }

        [Fact]
        public void ConcurrentTerminalEvents_StopOnlyOneSpan()
        {
            RunCoyote(async () =>
            {
                var activities = new ConcurrentQueue<Activity>();
                using var activityListener = CreateActivityListener(activities);
                using var listener = new MongoDbClientDiagnosticListener(new());
                listener.OnCommandStarted(Started(1));
                var succeeded = Task.Run(() => listener.OnCommandSucceeded(Succeeded(1)));
                var failed = Task.Run(() => listener.OnCommandFailed(Failed(1)));

                await Task.WhenAll(succeeded, failed);

                Specification.Assert(activities.Count == 1, "Only one terminal event may stop the span.");
                var status = activities.Single().Status;
                Specification.Assert(status == ActivityStatusCode.Ok || status == ActivityStatusCode.Error, "The span must have a terminal status.");
            });
        }

        [Fact]
        public void ConcurrentTerminalEvents_RecordOnlyOneMetric()
        {
            RunCoyote(async () =>
            {
                var count = 0;
                using var meterListener = new MeterListener();
                meterListener.InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == "OpenTelemetry.Instrumentation.MongoDbClient"
                        && instrument.Name == "db.client.operation.duration")
                        listener.EnableMeasurementEvents(instrument);
                };
                meterListener.SetMeasurementEventCallback<double>((_, _, _, _) => Interlocked.Increment(ref count));
                meterListener.Start();
                using var metrics = new MongoDbClientMetricsInstrumentation();
                using var listener = new MongoDbClientDiagnosticListener(new());
                listener.OnCommandStarted(Started(1));

                await Task.WhenAll(
                    Task.Run(() => listener.OnCommandSucceeded(Succeeded(1))),
                    Task.Run(() => listener.OnCommandFailed(Failed(1))));

                Specification.Assert(count == 1, "Only one terminal event may record a metric.");
            });
        }

        [Fact]
        public void ConcurrentDisposeAndCompletion_StopTheSpanOnce()
        {
            RunCoyote(async () =>
            {
                var activities = new ConcurrentQueue<Activity>();
                using var activityListener = CreateActivityListener(activities);
                var listener = new MongoDbClientDiagnosticListener(new());
                listener.OnCommandStarted(Started(1));

                await Task.WhenAll(
                    Task.Run(listener.Dispose),
                    Task.Run(listener.Dispose),
                    Task.Run(() => listener.OnCommandSucceeded(Succeeded(1))));

                Specification.Assert(activities.Count == 1, "Disposal and completion must stop the span exactly once.");
            });
        }

        [Fact]
        public void ConcurrentHandleDisposal_DoesNotReleaseAnotherHandle()
        {
            RunCoyote(async () =>
            {
                using var survivingHandle = MongoDbClientInstrumentation.AddTracingHandle();
                var sharedHandle = MongoDbClientInstrumentation.AddTracingHandle();
                var instance = MongoDbClientInstrumentation.GetInstance();

                await Task.WhenAll(Task.Run(sharedHandle.Dispose), Task.Run(sharedHandle.Dispose));

                Specification.Assert(
                    ReferenceEquals(instance, MongoDbClientInstrumentation.GetInstance()),
                    "Disposing the same handle twice must not release another active handle.");
            });
        }

        [Fact]
        public void ConcurrentProviderDisposal_PreservesTheOtherProvider()
        {
            RunCoyote(async () =>
            {
                var first = Sdk.CreateTracerProviderBuilder().AddMongoDbClientInstrumentation().Build();
                var second = Sdk.CreateTracerProviderBuilder().AddMongoDbClientInstrumentation().Build();
                using var survivor = Sdk.CreateTracerProviderBuilder().AddMongoDbClientInstrumentation().Build();
                var instance = MongoDbClientInstrumentation.GetInstance();

                await Task.WhenAll(Task.Run(first.Dispose), Task.Run(second.Dispose));

                Specification.Assert(
                    ReferenceEquals(instance, MongoDbClientInstrumentation.GetInstance()),
                    "Disposing providers must not release another active provider.");
            });
        }

        [Fact]
        public void ConcurrentHandleCreationAndLastDisposal_PreserveNewHandle()
        {
            RunCoyote(async () =>
            {
                var original = MongoDbClientInstrumentation.AddTracingHandle();
                var acquired = Task.Run(() => MongoDbClientInstrumentation.AddTracingHandle());
                var disposed = Task.Run(original.Dispose);
                await Task.WhenAll(acquired, disposed);
                var survivor = await acquired;
                var instance = MongoDbClientInstrumentation.GetInstance();
                using var anchor = MongoDbClientInstrumentation.AddTracingHandle();

                survivor.Dispose();

                Specification.Assert(
                    ReferenceEquals(instance, MongoDbClientInstrumentation.GetInstance()),
                    "Releasing one handle must not release another active handle.");
            });
        }

        [Fact]
        public void ConcurrentProviderCreationAndDisposal_PreservesNewProvider()
        {
            RunCoyote(async () =>
            {
                var existing = Sdk.CreateTracerProviderBuilder().AddMongoDbClientInstrumentation().Build();
                var create = Task.Run(() => Sdk.CreateTracerProviderBuilder()
                    .AddMongoDbClientInstrumentation(options => options.RecordException = true)
                    .Build());
                var dispose = Task.Run(existing.Dispose);

                await Task.WhenAll(create, dispose);
                using var created = await create;
                var instance = MongoDbClientInstrumentation.GetInstance();
                using var other = Sdk.CreateTracerProviderBuilder().AddMongoDbClientInstrumentation().Build();
                created.Dispose();

                Specification.Assert(
                    ReferenceEquals(instance, MongoDbClientInstrumentation.GetInstance()),
                    "Disposing a newly created provider must not release another active provider.");
            });
        }

        [Fact]
        public void ConcurrentHandleAcquisitionAndRelease_PreservesLiveOptions()
        {
            RunCoyote(async () =>
            {
                var initial = MongoDbClientInstrumentation.AddTracingHandle();
                var options = new MongoDbClientTraceInstrumentationOptions { RecordException = true };
                var acquire = Task.Run(() => MongoDbClientInstrumentation.AddTracingHandle(options));
                var release = Task.Run(initial.Dispose);

                await Task.WhenAll(acquire, release);
                using var active = await acquire;
                Specification.Assert(
                    ReferenceEquals(options, MongoDbClientInstrumentation.TracingOptions),
                    "Releasing the old handle must not reset options belonging to a live handle.");
            });
        }

        [Fact]
        public void ConcurrentPipelineDisposal_DisposesProviderOnce()
        {
            Assert.True(RewritingEngine.IsAssemblyRewritten(typeof(OpenTelemetryPipeline).Assembly), "Rewrite the sample assembly with Coyote before running.");
            RunCoyote(async () =>
            {
                var processor = new DisposeCountingProcessor();
                var pipeline = OpenTelemetryPipeline.CreateAndConfigure(builder =>
                    builder.WithConsoleExporter(false).WithAdditionalTracing(tracing => tracing.AddProcessor(processor)));

                await Task.WhenAll(Task.Run(pipeline.Dispose), Task.Run(pipeline.Dispose));

                Specification.Assert(processor.DisposeCount == 1, "The pipeline must dispose its tracer provider once.");
            });
        }

        private static void RunCoyote(Func<Task> test)
        {
            Assert.True(RewritingEngine.IsAssemblyRewritten(typeof(CommandConcurrencyTests).Assembly), "Rewrite the test assembly with Coyote before running.");
            Assert.True(RewritingEngine.IsAssemblyRewritten(typeof(MongoDbClientDiagnosticListener).Assembly), "Rewrite the instrumentation assembly with Coyote before running.");
            var configuration = Configuration.Create().WithTestingIterations(1000);
            using var engine = TestingEngine.Create(configuration, test);
            engine.Run();
            engine.ThrowIfBugFound();
            Assert.True(engine.TestReport.NumOfExploredFairPaths + engine.TestReport.NumOfExploredUnfairPaths > 1, "Coyote must explore multiple schedules.");
        }

        private static ActivityListener CreateActivityListener(ConcurrentQueue<Activity> activities)
        {
            var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "OpenTelemetry.Instrumentation.MongoDbClient",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activities.Enqueue,
            };
            ActivitySource.AddActivityListener(listener);
            return listener;
        }

        private static void Execute(MongoDbClientDiagnosticListener listener, int requestId, bool fail)
        {
            listener.OnCommandStarted(Started(requestId));
            SchedulingPoint.Interleave();
            if (fail)
                listener.OnCommandFailed(Failed(requestId));
            else
                listener.OnCommandSucceeded(Succeeded(requestId));
        }

        private static ConnectionId Connection() => new(new ServerId(new ClusterId(), new IPEndPoint(IPAddress.Loopback, 27017)));

        private static CommandStartedEvent Started(int requestId) =>
            new("find", new BsonDocument("find", "items"), new DatabaseNamespace("db"), null, requestId, Connection());

        private static CommandSucceededEvent Succeeded(int requestId) =>
            new("find", new BsonDocument("ok", 1), null, requestId, Connection(), TimeSpan.FromMilliseconds(1));

        private static CommandFailedEvent Failed(int requestId) =>
            new("find", new InvalidOperationException("failed"), null, requestId, Connection(), TimeSpan.FromMilliseconds(1));

        private sealed class DisposeCountingProcessor : BaseProcessor<Activity>
        {
            private int disposeCount;

            public int DisposeCount => disposeCount;

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    Interlocked.Increment(ref disposeCount);
            }
        }
    }
}

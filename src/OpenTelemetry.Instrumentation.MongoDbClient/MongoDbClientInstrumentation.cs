using System;
using System.Threading;
using OpenTelemetry.Instrumentation.MongoDbClient.Implementation;

namespace OpenTelemetry.Instrumentation.MongoDbClient
{
    internal sealed class MongoDbClientInstrumentation : IDisposable
    {
        private static readonly MongoDbClientInstrumentationEventSource Log = MongoDbClientInstrumentationEventSource.Log;
        private static MongoDbClientInstrumentation? instance;
        private static readonly object LockObj = new();
        private int refCount;

        private static volatile MongoDbClientTraceInstrumentationOptions tracingOptions = new();

        internal static MongoDbClientTraceInstrumentationOptions TracingOptions
        {
            get => tracingOptions;
            set => tracingOptions = value;
        }

        private MongoDbClientInstrumentation()
        {
            Log.Information("MongoDbClient instrumentation initialized successfully.");
        }

        public static MongoDbClientInstrumentation GetInstance()
        {
            lock (LockObj)
            {
                return instance ??= new MongoDbClientInstrumentation();
            }
        }

        public static IDisposable AddTracingHandle(MongoDbClientTraceInstrumentationOptions? options = null)
        {
            lock (LockObj)
            {
                if (options != null)
                    TracingOptions = options;

                var instrumentation = instance ??= new MongoDbClientInstrumentation();
                instrumentation.refCount++;
                return new ReferenceCountedDisposable(instrumentation);
            }
        }

        public void Dispose()
        {
            lock (LockObj)
            {
                if (--refCount == 0 && ReferenceEquals(instance, this))
                {
                    Log.Information("Disposing MongoDbClient instrumentation.");
                    instance = null;
                    TracingOptions = new();
                }
            }
        }

        private sealed class ReferenceCountedDisposable : IDisposable
        {
            private readonly MongoDbClientInstrumentation instrumentation;
            private int isDisposed;

            public ReferenceCountedDisposable(MongoDbClientInstrumentation instrumentation)
            {
                this.instrumentation = instrumentation;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref isDisposed, 1) == 0)
                {
                    instrumentation.Dispose();
                }
            }
        }
    }
}

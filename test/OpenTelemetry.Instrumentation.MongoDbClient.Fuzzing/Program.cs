using SharpFuzz;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Fuzzing;

internal static class Program
{
    private static void Main() => Fuzzer.LibFuzzer.Run(CommandEventFuzzTarget.Run);
}

using System;
using System.ComponentModel;
using System.Diagnostics;
using Xunit;

namespace OpenTelemetry.Instrumentation.MongoDbClient.Tests
{
    internal sealed class MongoDbFactAttribute : FactAttribute
    {
        public const string Variable = "MONGODB_TEST_CONNECTION_STRING";

        private static readonly Lazy<bool> ContainerSupport = new(DetectLinuxDocker);

        public MongoDbFactAttribute()
        {
            // Linux CI must fail, not skip, if Docker is broken.
            var required = OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CI") == "true";
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)) && !required && !CanStartContainer)
            {
                Skip = $"Start Docker (Linux containers) or set {Variable} to run MongoDB integration tests.";
            }
        }

        public static bool CanStartContainer => ContainerSupport.Value;

        private static bool DetectLinuxDocker()
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo("docker", "info --format {{.OSType}}")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                })!;
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                return output.Trim() == "linux";
            }
            catch (Win32Exception)
            {
                return false;
            }
        }
    }
}

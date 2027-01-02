using Xunit;

// ActivitySource, Meter, metric callbacks and semantic convention opt-in are process-wide state.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

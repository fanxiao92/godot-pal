using Xunit;

// Pal.Build.Tests spawns external dotnet/git/make/cmd subprocesses across ~20 test classes.
// Bounding xUnit collection concurrency prevents Windows process-creation thrashing and timeouts
// while keeping default `dotnet test` execution fast and parallel.
[assembly: CollectionBehavior(MaxParallelThreads = 4)]

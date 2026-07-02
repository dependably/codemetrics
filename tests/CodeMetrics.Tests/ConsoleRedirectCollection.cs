using Xunit;

namespace CodeMetrics.Tests;

/// <summary>
/// Serializes all test classes that redirect the process-global Console.Out (via Console.SetOut)
/// so they never run concurrently.  Concurrent SetOut calls race and cause ~30% intermittent
/// failures in AppTests and CliArgsExtraTests on branches with a widened test surface.
/// Any new test class that calls Console.SetOut must join this collection.
/// </summary>
[CollectionDefinition("ConsoleRedirect", DisableParallelization = true)]
public sealed class ConsoleRedirectCollection { }

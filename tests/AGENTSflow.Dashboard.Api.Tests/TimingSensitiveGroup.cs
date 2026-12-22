using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

/// <summary>
/// Tests that depend on response times. They run after the parallel tests, because a busy runner distorts them.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingSensitiveGroup
{
    public const string Name = "TimingSensitive";
}

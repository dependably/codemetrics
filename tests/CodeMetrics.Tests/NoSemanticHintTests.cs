using Xunit;

namespace CodeMetrics.Tests;

/// <summary>
/// Locks the pure decision behind the large-repo <c>--no-semantic</c> stderr hint. The hint is advisory
/// only: it never changes which tier runs, the result, or the exit code (see <c>RepositoryAnalyzer</c>).
/// </summary>
public class NoSemanticHintTests
{
    [Fact]
    public void LargeRepoInSemanticMode_SuggestsNoSemantic()
    {
        Assert.True(RepositoryAnalyzer.ShouldSuggestNoSemantic(fileCount: 6000, noSemantic: false));
    }

    [Fact]
    public void LargeRepoAlreadyNoSemantic_DoesNotSuggest()
    {
        Assert.False(RepositoryAnalyzer.ShouldSuggestNoSemantic(fileCount: 6000, noSemantic: true));
    }

    [Fact]
    public void SmallRepoInSemanticMode_DoesNotSuggest()
    {
        Assert.False(RepositoryAnalyzer.ShouldSuggestNoSemantic(fileCount: 100, noSemantic: false));
    }

    [Fact]
    public void AtThreshold_DoesNotSuggest_StrictlyAbove()
    {
        // Threshold is an exclusive lower bound (fileCount must exceed it), so exactly 5000 stays quiet.
        Assert.False(RepositoryAnalyzer.ShouldSuggestNoSemantic(fileCount: 5000, noSemantic: false));
        Assert.True(RepositoryAnalyzer.ShouldSuggestNoSemantic(fileCount: 5001, noSemantic: false));
    }
}

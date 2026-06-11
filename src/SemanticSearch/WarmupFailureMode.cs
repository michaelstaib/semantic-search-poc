namespace HotChocolate.SemanticSearch;

public enum WarmupFailureMode
{
    ThrowAndFailExecutor = 0,
    DegradeToBM25WithLoudWarning = 1,
}

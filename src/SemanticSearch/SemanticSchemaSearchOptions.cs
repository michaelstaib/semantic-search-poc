namespace HotChocolate.SemanticSearch;

public sealed class SemanticSchemaSearchOptions
{
    public WarmupFailureMode WarmupFailureMode { get; set; } = WarmupFailureMode.ThrowAndFailExecutor;
    public TimeSpan WarmupTimeout { get; set; } = TimeSpan.FromSeconds(60);
    public int MaxQueryLength { get; set; } = 1024;
    public ScoreNormalization ScoreNormalization { get; set; } = ScoreNormalization.TopRelative;
    public int BatchSize { get; set; } = 64;
    public int MaxConcurrency { get; set; } = 4;
    public int Dimensions { get; set; } = 1536;
}

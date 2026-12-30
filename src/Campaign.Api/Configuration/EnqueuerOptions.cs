using System.ComponentModel.DataAnnotations;

namespace Campaign.Api.Configuration;

public sealed class EnqueuerOptions
{
    public const string SectionName = "Enqueuer";

    public bool Enabled { get; set; } = true;

    [Range(1, 5000)]
    public int BatchSize { get; set; } = 500;

    [Range(100, 60000)]
    public int PollIntervalMs { get; set; } = 1000;

    [Range(1, 300)]
    public int CommandTimeoutSeconds { get; set; } = 30;

    [Range(100, 60000)]
    public int ErrorBackoffMs { get; set; } = 3000;
}

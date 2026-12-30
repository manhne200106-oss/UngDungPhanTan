using System.ComponentModel.DataAnnotations;

namespace Campaign.Api.Configuration;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    [Required]
    public string Host { get; set; } = "localhost";

    [Range(1, 65535)]
    public int Port { get; set; } = 5672;

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    [Required]
    public string VirtualHost { get; set; } = "/";

    [Required]
    public string QueueName { get; set; } = "email.notifications";

    [Range(1, 60)]
    public int PublishConfirmTimeoutSeconds { get; set; } = 5;
}

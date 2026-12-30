using Shared.Contracts;

namespace Campaign.Api.Services;

public interface IRabbitMqPublisher
{
    Task PublishAsync(SendEmailNotificationCommand command, CancellationToken cancellationToken = default);
}

using System.Text.Json;
using Campaign.Api.Configuration;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Shared.Contracts;

namespace Campaign.Api.Services;

public sealed class RabbitMqPublisher : IRabbitMqPublisher, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqPublisher> _logger;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    private IConnection? _connection;
    private IChannel? _channel;
    private bool _queueDeclared;
    private bool _disposed;

    public RabbitMqPublisher(
        IOptions<RabbitMqOptions> options,
        ILogger<RabbitMqPublisher> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task PublishAsync(
        SendEmailNotificationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.DeliveryId == Guid.Empty)
        {
            throw new ArgumentException("DeliveryId must not be empty.", nameof(command));
        }

        if (command.CampaignId == Guid.Empty)
        {
            throw new ArgumentException("CampaignId must not be empty.", nameof(command));
        }

        ObjectDisposedException.ThrowIf(_disposed, this);

        var body = JsonSerializer.SerializeToUtf8Bytes(command, JsonOptions);
        var properties = new BasicProperties
        {
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = command.MessageId.ToString("D")
        };

        await _syncLock.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var channel = await EnsureChannelAsync(cancellationToken);

            using var timeoutCts = new CancellationTokenSource(
                TimeSpan.FromSeconds(_options.PublishConfirmTimeoutSeconds));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutCts.Token);

            try
            {
                await channel.BasicPublishAsync(
                    exchange: string.Empty,
                    routingKey: _options.QueueName,
                    mandatory: false,
                    basicProperties: properties,
                    body: body,
                    cancellationToken: linkedCts.Token);

                _logger.LogDebug(
                    "Published notification command {MessageId} for delivery {DeliveryId} (campaign {CampaignId}, expectedClaimVersion {ExpectedClaimVersion}) to queue {QueueName}.",
                    command.MessageId,
                    command.DeliveryId,
                    command.CampaignId,
                    command.ExpectedClaimVersion,
                    _options.QueueName);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(
                    "RabbitMQ publisher confirm timed out after {TimeoutSeconds}s for message {MessageId} (delivery {DeliveryId}, campaign {CampaignId}).",
                    _options.PublishConfirmTimeoutSeconds,
                    command.MessageId,
                    command.DeliveryId,
                    command.CampaignId);

                await ResetChannelAsync();
                throw new TimeoutException(
                    $"RabbitMQ publisher confirm timed out after {_options.PublishConfirmTimeoutSeconds} seconds for delivery {command.DeliveryId}.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(
                    ex,
                    "Failed to publish notification command {MessageId} for delivery {DeliveryId} (campaign {CampaignId}) to RabbitMQ queue {QueueName}.",
                    command.MessageId,
                    command.DeliveryId,
                    command.CampaignId,
                    _options.QueueName);

                await ResetConnectionAsync();
                throw;
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task<IChannel> EnsureChannelAsync(CancellationToken cancellationToken)
    {
        if (_connection is not { IsOpen: true })
        {
            await ResetConnectionAsync();

            var factory = new ConnectionFactory
            {
                HostName = _options.Host,
                Port = _options.Port,
                UserName = _options.Username,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost
            };

            _logger.LogInformation(
                "Connecting to RabbitMQ broker {Host}:{Port} (vhost {VirtualHost}).",
                _options.Host,
                _options.Port,
                _options.VirtualHost);

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _queueDeclared = false;
        }

        if (_channel is not { IsOpen: true })
        {
            await ResetChannelAsync();

            var channelOptions = new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true);

            _channel = await _connection.CreateChannelAsync(channelOptions, cancellationToken);
            _queueDeclared = false;
        }

        if (!_queueDeclared)
        {
            await _channel.QueueDeclareAsync(
                queue: _options.QueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: cancellationToken);

            _queueDeclared = true;
            _logger.LogInformation("Declared durable RabbitMQ queue {QueueName}.", _options.QueueName);
        }

        return _channel;
    }

    private async Task ResetChannelAsync()
    {
        _queueDeclared = false;

        if (_channel is not null)
        {
            var channelToDispose = _channel;
            _channel = null;

            try
            {
                await channelToDispose.DisposeAsync();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ignoring error while disposing RabbitMQ channel during reset.");
            }
        }
    }

    private async Task ResetConnectionAsync()
    {
        await ResetChannelAsync();

        if (_connection is not null)
        {
            var connectionToDispose = _connection;
            _connection = null;

            try
            {
                await connectionToDispose.DisposeAsync();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Ignoring error while disposing RabbitMQ connection during reset.");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _syncLock.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await ResetConnectionAsync();
        }
        finally
        {
            _syncLock.Release();
            _syncLock.Dispose();
        }
    }
}

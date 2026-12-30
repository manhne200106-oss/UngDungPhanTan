using System.Text.Json;
using Campaign.Api.Configuration;
using Campaign.Api.Services;
using Infrastructure.Data;
using Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Shared.Contracts;
using Shared.Enums;

namespace Campaign.Api.IntegrationTests;

public sealed class CampaignEnqueuerIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static string GetTestConnectionString()
    {
        var cs = Environment.GetEnvironmentVariable("ConnectionStrings__TestConnection");
        if (string.IsNullOrWhiteSpace(cs))
        {
            throw new InvalidOperationException(
                "Missing required environment variable 'ConnectionStrings__TestConnection'. " +
                "Configure it to point to the PostgreSQL test database before running integration tests.");
        }

        return cs;
    }

    private static RabbitMqOptions GetTestRabbitMqOptions(string queueName)
    {
        var host = Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "localhost";
        var portRaw = Environment.GetEnvironmentVariable("RABBITMQ_PORT");
        var port = int.TryParse(portRaw, out var parsed) ? parsed : 5672;
        var user = Environment.GetEnvironmentVariable("RABBITMQ_USER") ?? "bulk_user";
        var pass = Environment.GetEnvironmentVariable("RABBITMQ_PASSWORD");
        var vhost = Environment.GetEnvironmentVariable("RABBITMQ_VHOST") ?? "/";

        if (string.IsNullOrWhiteSpace(pass))
        {
            throw new InvalidOperationException(
                "Missing required environment variable 'RABBITMQ_PASSWORD'. " +
                "Provide it at runtime without committing credentials.");
        }

        return new RabbitMqOptions
        {
            Host = host,
            Port = port,
            Username = user,
            Password = pass,
            VirtualHost = vhost,
            QueueName = queueName,
            PublishConfirmTimeoutSeconds = 5
        };
    }

    private static ServiceProvider BuildServiceProvider(
        string connectionString,
        IRabbitMqPublisher publisher,
        EnqueuerOptions? enqueuerOptions = null)
    {
        var services = new ServiceCollection();
        services.AddDbContext<BulkNotificationDbContext>(options =>
            options.UseNpgsql(connectionString));
        services.AddSingleton(publisher);
        services.AddSingleton(Options.Create(enqueuerOptions ?? new EnqueuerOptions()));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task RabbitMqPublisher_PublishesConfirmedPersistentCommandWithoutPii()
    {
        var queueName = $"test.enqueuer.{Guid.NewGuid():N}";
        var options = GetTestRabbitMqOptions(queueName);

        await using var publisher = new RabbitMqPublisher(
            Options.Create(options),
            NullLogger<RabbitMqPublisher>.Instance);

        var expected = new SendEmailNotificationCommand
        {
            MessageId = Guid.NewGuid(),
            DeliveryId = Guid.NewGuid(),
            CampaignId = Guid.NewGuid(),
            ExpectedClaimVersion = 2,
            EnqueuedAt = DateTimeOffset.UtcNow
        };

        var factory = new ConnectionFactory
        {
            HostName = options.Host,
            Port = options.Port,
            UserName = options.Username,
            Password = options.Password,
            VirtualHost = options.VirtualHost
        };

        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        try
        {
            await publisher.PublishAsync(expected);

            var result = await channel.BasicGetAsync(queueName, autoAck: true);
            Assert.NotNull(result);
            Assert.Equal("application/json", result.BasicProperties.ContentType);
            Assert.Equal(DeliveryModes.Persistent, result.BasicProperties.DeliveryMode);
            Assert.Equal(expected.MessageId.ToString("D"), result.BasicProperties.MessageId);

            var json = System.Text.Encoding.UTF8.GetString(result.Body.ToArray());
            Assert.DoesNotContain("recipientEmail", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("recipientName", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("body", json, StringComparison.OrdinalIgnoreCase);

            var actual = JsonSerializer.Deserialize<SendEmailNotificationCommand>(json, JsonOptions);
            Assert.NotNull(actual);
            Assert.Equal(expected.MessageId, actual.MessageId);
            Assert.Equal(expected.DeliveryId, actual.DeliveryId);
            Assert.Equal(expected.CampaignId, actual.CampaignId);
            Assert.Equal(expected.ExpectedClaimVersion, actual.ExpectedClaimVersion);
            Assert.Equal(expected.EnqueuedAt, actual.EnqueuedAt);
        }
        finally
        {
            await channel.QueueDeleteAsync(queueName);
        }
    }

    [Fact]
    public async Task Enqueuer_PublishesPendingDeliveries_UpdatesToQueued_ThenTransitionsToProcessing()
    {
        var cs = GetTestConnectionString();
        var queueName = $"test.enqueuer.{Guid.NewGuid():N}";
        var rabbitOptions = GetTestRabbitMqOptions(queueName);

        await using var publisher = new RabbitMqPublisher(
            Options.Create(rabbitOptions),
            NullLogger<RabbitMqPublisher>.Instance);
        await using var sp = BuildServiceProvider(cs, publisher);

        var campaignId = Guid.NewGuid();
        var deliveryIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

        await SeedCampaignAsync(cs, campaignId, CampaignStatus.Enqueuing, deliveryIds);

        var factory = new ConnectionFactory
        {
            HostName = rabbitOptions.Host,
            Port = rabbitOptions.Port,
            UserName = rabbitOptions.Username,
            Password = rabbitOptions.Password,
            VirtualHost = rabbitOptions.VirtualHost
        };

        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        try
        {
            var enqueuer = new CampaignEnqueuerHostedService(
                sp.GetRequiredService<IServiceScopeFactory>(),
                publisher,
                Options.Create(new EnqueuerOptions { BatchSize = 500 }),
                NullLogger<CampaignEnqueuerHostedService>.Instance);

            var published = await enqueuer.ProcessEnqueuingCycleAsync(CancellationToken.None);
            Assert.Equal(3, published);

            await using (var verifyScope = sp.CreateAsyncScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<BulkNotificationDbContext>();
                var campaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
                Assert.Equal(CampaignStatus.Enqueuing, campaign.Status);

                var deliveries = await db.Deliveries.AsNoTracking()
                    .Where(d => d.CampaignId == campaignId)
                    .ToListAsync();
                Assert.All(deliveries, d =>
                {
                    Assert.Equal(DeliveryStatus.Queued, d.Status);
                    Assert.NotNull(d.QueuedAt);
                });
            }

            // Second cycle sees 0 Pending deliveries and transitions campaign Enqueuing -> Processing.
            var publishedSecond = await enqueuer.ProcessEnqueuingCycleAsync(CancellationToken.None);
            Assert.Equal(0, publishedSecond);

            await using (var verifyScope = sp.CreateAsyncScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<BulkNotificationDbContext>();
                var campaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
                Assert.Equal(CampaignStatus.Processing, campaign.Status);
            }

            var receivedDeliveryIds = new HashSet<Guid>();
            for (var i = 0; i < 3; i++)
            {
                var msg = await channel.BasicGetAsync(queueName, autoAck: true);
                Assert.NotNull(msg);
                var cmd = JsonSerializer.Deserialize<SendEmailNotificationCommand>(msg.Body.Span, JsonOptions);
                Assert.NotNull(cmd);
                Assert.Equal(campaignId, cmd.CampaignId);
                receivedDeliveryIds.Add(cmd.DeliveryId);
            }

            Assert.Equal(deliveryIds.ToHashSet(), receivedDeliveryIds);
        }
        finally
        {
            await channel.QueueDeleteAsync(queueName);
            await CleanupCampaignAsync(cs, campaignId);
        }
    }

    [Fact]
    public async Task Enqueuer_WhenPublisherFails_RollsBackDeliveriesToPending_AndDoesNotCrash()
    {
        var cs = GetTestConnectionString();
        var failingPublisher = new FailingPublisher();
        await using var sp = BuildServiceProvider(cs, failingPublisher);

        var campaignId = Guid.NewGuid();
        var deliveryIds = new[] { Guid.NewGuid(), Guid.NewGuid() };

        await SeedCampaignAsync(cs, campaignId, CampaignStatus.Enqueuing, deliveryIds);

        try
        {
            var enqueuer = new CampaignEnqueuerHostedService(
                sp.GetRequiredService<IServiceScopeFactory>(),
                failingPublisher,
                Options.Create(new EnqueuerOptions { BatchSize = 500 }),
                NullLogger<CampaignEnqueuerHostedService>.Instance);

            var published = await enqueuer.ProcessEnqueuingCycleAsync(CancellationToken.None);
            Assert.Equal(0, published);

            await using var verifyScope = sp.CreateAsyncScope();
            var db = verifyScope.ServiceProvider.GetRequiredService<BulkNotificationDbContext>();
            var campaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
            Assert.Equal(CampaignStatus.Enqueuing, campaign.Status);

            var deliveries = await db.Deliveries.AsNoTracking()
                .Where(d => d.CampaignId == campaignId)
                .ToListAsync();
            Assert.All(deliveries, d =>
            {
                Assert.Equal(DeliveryStatus.Pending, d.Status);
                Assert.Null(d.QueuedAt);
            });
        }
        finally
        {
            await CleanupCampaignAsync(cs, campaignId);
        }
    }

    [Fact]
    public async Task Enqueuer_CancelledCampaign_IsIgnored()
    {
        var cs = GetTestConnectionString();
        var spyPublisher = new SpyPublisher();
        await using var sp = BuildServiceProvider(cs, spyPublisher);

        var campaignId = Guid.NewGuid();
        var deliveryIds = new[] { Guid.NewGuid() };

        await SeedCampaignAsync(cs, campaignId, CampaignStatus.Cancelled, deliveryIds);

        try
        {
            var enqueuer = new CampaignEnqueuerHostedService(
                sp.GetRequiredService<IServiceScopeFactory>(),
                spyPublisher,
                Options.Create(new EnqueuerOptions { BatchSize = 500 }),
                NullLogger<CampaignEnqueuerHostedService>.Instance);

            var published = await enqueuer.ProcessEnqueuingCycleAsync(CancellationToken.None);
            Assert.Equal(0, published);
            Assert.Empty(spyPublisher.PublishedCommands);
        }
        finally
        {
            await CleanupCampaignAsync(cs, campaignId);
        }
    }

    private static async Task SeedCampaignAsync(
        string connectionString,
        Guid campaignId,
        CampaignStatus status,
        Guid[] deliveryIds)
    {
        var options = new DbContextOptionsBuilder<BulkNotificationDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        await using var db = new BulkNotificationDbContext(options);
        var now = DateTimeOffset.UtcNow;

        db.Campaigns.Add(new global::Infrastructure.Entities.Campaign
        {
            Id = campaignId,
            Name = "Enqueuer Test Campaign",
            Subject = "Test Subject",
            Body = "<p>Hello</p>",
            SenderEmail = "noreply@example.com",
            SenderName = "Tester",
            Status = status,
            TotalRecipients = deliveryIds.Length,
            CreatedAt = now,
            StartedAt = status == CampaignStatus.Enqueuing ? now : null
        });

        for (var i = 0; i < deliveryIds.Length; i++)
        {
            db.Deliveries.Add(new Delivery
            {
                Id = deliveryIds[i],
                CampaignId = campaignId,
                RecipientEmail = $"user{i}@example.com",
                RecipientName = $"User {i}",
                Status = DeliveryStatus.Pending,
                AttemptCount = 0,
                MaxAttempts = 3,
                ClaimVersion = 0,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync();
    }

    private static async Task CleanupCampaignAsync(string connectionString, Guid campaignId)
    {
        var options = new DbContextOptionsBuilder<BulkNotificationDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        await using var db = new BulkNotificationDbContext(options);
        await db.Deliveries.Where(d => d.CampaignId == campaignId).ExecuteDeleteAsync();
        await db.Campaigns.Where(c => c.Id == campaignId).ExecuteDeleteAsync();
    }

    private sealed class FailingPublisher : IRabbitMqPublisher
    {
        public Task PublishAsync(SendEmailNotificationCommand command, CancellationToken cancellationToken = default)
            => throw new TimeoutException("Simulated RabbitMQ publisher confirm timeout.");
    }

    private sealed class SpyPublisher : IRabbitMqPublisher
    {
        public List<SendEmailNotificationCommand> PublishedCommands { get; } = [];

        public Task PublishAsync(SendEmailNotificationCommand command, CancellationToken cancellationToken = default)
        {
            PublishedCommands.Add(command);
            return Task.CompletedTask;
        }
    }
}

using System.ComponentModel.DataAnnotations;
using Campaign.Api.Configuration;
using Campaign.Api.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shared.Contracts;

namespace Campaign.Api.Tests;

public sealed class CampaignEnqueuerTests
{
    [Fact]
    public void RabbitMqOptions_DefaultValues_AreValid()
    {
        var options = new RabbitMqOptions();
        var results = Validate(options);

        Assert.Empty(results);
        Assert.Equal("localhost", options.Host);
        Assert.Equal(5672, options.Port);
        Assert.Equal("/", options.VirtualHost);
        Assert.Equal("email.notifications", options.QueueName);
        Assert.Equal(5, options.PublishConfirmTimeoutSeconds);
    }

    [Fact]
    public void RabbitMqOptions_InvalidPortOrTimeout_FailsValidation()
    {
        var options = new RabbitMqOptions
        {
            Port = 0,
            PublishConfirmTimeoutSeconds = 0
        };

        var results = Validate(options);

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(RabbitMqOptions.Port)));
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(RabbitMqOptions.PublishConfirmTimeoutSeconds)));
    }

    [Fact]
    public void EnqueuerOptions_DefaultValues_AreValid()
    {
        var options = new EnqueuerOptions();
        var results = Validate(options);

        Assert.Empty(results);
        Assert.True(options.Enabled);
        Assert.Equal(500, options.BatchSize);
        Assert.Equal(1000, options.PollIntervalMs);
        Assert.Equal(30, options.CommandTimeoutSeconds);
        Assert.Equal(3000, options.ErrorBackoffMs);
    }

    [Fact]
    public void EnqueuerOptions_InvalidRanges_FailsValidation()
    {
        var options = new EnqueuerOptions
        {
            BatchSize = 0,
            PollIntervalMs = 10,
            CommandTimeoutSeconds = 0,
            ErrorBackoffMs = 10
        };

        var results = Validate(options);

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(EnqueuerOptions.BatchSize)));
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(EnqueuerOptions.PollIntervalMs)));
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(EnqueuerOptions.CommandTimeoutSeconds)));
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(EnqueuerOptions.ErrorBackoffMs)));
    }

    [Fact]
    public async Task CampaignEnqueuerHostedService_WhenDisabled_StopsImmediately()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var service = new CampaignEnqueuerHostedService(
            services.GetRequiredService<IServiceScopeFactory>(),
            new FakePublisher(),
            Options.Create(new EnqueuerOptions { Enabled = false }),
            NullLogger<CampaignEnqueuerHostedService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(50);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RabbitMqPublisher_EmptyDeliveryId_ThrowsArgumentException()
    {
        await using var publisher = new RabbitMqPublisher(
            Options.Create(new RabbitMqOptions()),
            NullLogger<RabbitMqPublisher>.Instance);

        var command = new SendEmailNotificationCommand
        {
            DeliveryId = Guid.Empty,
            CampaignId = Guid.NewGuid()
        };

        await Assert.ThrowsAsync<ArgumentException>(() => publisher.PublishAsync(command));
    }

    [Fact]
    public async Task RabbitMqPublisher_EmptyCampaignId_ThrowsArgumentException()
    {
        await using var publisher = new RabbitMqPublisher(
            Options.Create(new RabbitMqOptions()),
            NullLogger<RabbitMqPublisher>.Instance);

        var command = new SendEmailNotificationCommand
        {
            DeliveryId = Guid.NewGuid(),
            CampaignId = Guid.Empty
        };

        await Assert.ThrowsAsync<ArgumentException>(() => publisher.PublishAsync(command));
    }

    private static List<ValidationResult> Validate(object instance)
    {
        var context = new ValidationContext(instance);
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(instance, context, results, validateAllProperties: true);
        return results;
    }

    private sealed class FakePublisher : IRabbitMqPublisher
    {
        public Task PublishAsync(SendEmailNotificationCommand command, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}

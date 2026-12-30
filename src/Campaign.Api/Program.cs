using Campaign.Api.Configuration;
using Campaign.Api.Endpoints;
using Campaign.Api.Infrastructure;
using Campaign.Api.Services;
using Infrastructure.Data;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Đăng ký PostgreSQL DbContext với kiểm tra cấu hình bắt buộc
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Missing required configuration 'ConnectionStrings:DefaultConnection'. " +
        "Please provide a valid connection string via 'ConnectionStrings__DefaultConnection' environment variable, " +
        "appsettings.json, or .env file.");
}

builder.Services.AddDbContext<BulkNotificationDbContext>(options =>
    options.UseNpgsql(connectionString));

// CSV Upload Options & Multipart Limits
builder.Services
    .AddOptions<CsvUploadOptions>()
    .Bind(builder.Configuration.GetSection(CsvUploadOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<FormOptions>()
    .Configure<IOptions<CsvUploadOptions>>((formOptions, csvOptions) =>
    {
        formOptions.MultipartBodyLengthLimit = csvOptions.Value.MultipartBodyLengthLimit;
    });

// RabbitMQ & Enqueuer Options
builder.Services
    .AddOptions<RabbitMqOptions>()
    .Bind(builder.Configuration.GetSection(RabbitMqOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<EnqueuerOptions>()
    .Bind(builder.Configuration.GetSection(EnqueuerOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Validation & RFC 9457 Problem Details
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// Application Services
builder.Services.AddSingleton<ICsvRecipientParser, CsvRecipientParser>();
builder.Services.AddScoped<ICampaignService, CampaignService>();
builder.Services.AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>();
builder.Services.AddHostedService<CampaignEnqueuerHostedService>();

// OpenAPI
builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapCampaignEndpoints();

app.Run();

public partial class Program;

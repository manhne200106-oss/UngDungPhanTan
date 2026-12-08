using Campaign.Api.Endpoints;
using Campaign.Api.Infrastructure;
using Campaign.Api.Services;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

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

// Validation & RFC 9457 Problem Details
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// Application Services
builder.Services.AddScoped<ICampaignService, CampaignService>();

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

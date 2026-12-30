using Ecosystem.AccountService.Api;
using Ecosystem.AccountService.Api.GrpcServices;
using Ecosystem.AccountService.Api.Hubs;
using Ecosystem.AccountService.Api.Middlewares;
using Ecosystem.AccountService.Data.Context;
using Ecosystem.AccountService.Infra.IoC;
using Ecosystem.Infra.IoC.Extensions;
using Ecosystem.Infra.IoC.MultiTenancy;

var builder = WebApplication.CreateBuilder(args);

var httpPort = int.Parse(builder.Configuration["ASPNETCORE_HTTP_PORTS"] ?? "8080");
var grpcPort = int.Parse(builder.Configuration["ASPNETCORE_GRPC_PORT"] ?? "50051");

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(httpPort, listenOptions =>
        listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2);
    options.ListenAnyIP(grpcPort, listenOptions =>
        listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2);
});

// Core services
builder.Services.AddControllers()
    .AddNewtonsoftJson();
builder.Services.AddApiVersioning(opt =>
{
    opt.DefaultApiVersion = new Asp.Versioning.ApiVersion(1, 0);
    opt.AssumeDefaultVersionWhenUnspecified = true;
    opt.ReportApiVersions = true;
    opt.ApiVersionReader = Asp.Versioning.ApiVersionReader.Combine(
        new Asp.Versioning.UrlSegmentApiVersionReader(),
        new Asp.Versioning.HeaderApiVersionReader("x-api-version"));
}).AddMvc().AddApiExplorer(opt =>
{
    opt.GroupNameFormat = "'v'VVV";
    opt.SubstituteApiVersionInUrl = true;
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks();
builder.Services.AddSignalR();
builder.Services.AddGrpc();

// Shared infrastructure (RabbitMQ + MassTransit)
var rabbitHost = builder.Configuration["RabbitMQ:Host"] ?? "rabbitmq://localhost";
var rabbitUser = builder.Configuration["RabbitMQ:Username"] ?? "guest";
var rabbitPass = builder.Configuration["RabbitMQ:Password"] ?? "guest";

// AccountService dependencies (MediatR, Repositories, Multi-tenancy, Consumers, AutoMapper)
builder.Services.AddAccountServiceDependencies(
    builder.Configuration, rabbitHost, rabbitUser, rabbitPass,
    typeof(Ecosystem.AccountService.Api.Mappings.GrpcMappingProfile).Assembly);

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
TenantResolutionMiddleware.AddSkipPrefix("/account.AccountGrpc/");

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

app.UseTenantResolution();
app.UseMiddleware<ExceptionMiddleware>();

app.MapHealthChecks("/health");
app.MapControllers();
app.MapSessionStates();
app.MapHub<TicketHubService>("/hubs/tickets");
app.MapGrpcService<AccountGrpcService>();

await app.ApplyMigrationsAsync<AccountServiceDbContext>();
await app.RunAsync();

using KaprukaAgent.Application;
using KaprukaAgent.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Add controllers
builder.Services.AddControllers();

// Register Clean Architecture layers
builder.Services.AddApplication();
builder.Services.AddInfrastructure();

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? [];

// Configure CORS for local development and the deployed frontend.
builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        var origins = allowedOrigins.Length > 0
            ? allowedOrigins
            : ["http://localhost:5173", "http://127.0.0.1:5173"];

        policy.WithOrigins(origins)
            .AllowAnyMethod()
            .AllowAnyHeader();
    });
});

// Register OpenAPI (Swagger alternative in .NET 9+)
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Kapruka Shopping Agent API v1");
    });
}

app.UseCors("Frontend");

app.UseAuthorization();

app.MapControllers();

app.Run();

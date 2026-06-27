# Kapruka AI Shopping Agent Backend

ASP.NET Core API for the Kapruka AI shopping assistant.

## Local development

Configure the Gemini API key with .NET user secrets or an environment variable:

```text
Gemini__ApiKey=your-key
Gemini__Model=gemini-2.5-flash-lite
```

Then run:

```text
dotnet run --project src/KaprukaAgent.WebApi
```

The frontend origin can be configured with:

```text
Cors__AllowedOrigins__0=https://your-frontend.example
```

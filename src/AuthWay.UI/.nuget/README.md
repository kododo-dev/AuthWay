# Kododo.AuthWay.UI

Admin panel for AuthWay, running in Way.Shell and served from the host application.

> AuthWay is in early development.

```csharp
builder.AddAuthWay<AppUser>(x => x.AddUiEditor());

app.UseAuthWay().RequireAuthorization("Admin"); // the panel at /auth
```

Outside the Development environment the panel answers 403 until authorization is required or anonymous access is allowed explicitly.

## Links

- Source: https://github.com/kododo-dev/AuthWay

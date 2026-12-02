var startedAt = DateTime.Now; // put a breakpoint here: proves startup debugging works
var redis = Environment.GetEnvironmentVariable("ConnectionStrings__cache");

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => $"Hello from Api, started {startedAt:T}, redis = {redis}");

app.Run();

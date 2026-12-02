var builder = DistributedApplication.CreateBuilder(args);

var cache = builder.AddRedis("cache");

builder.AddProject<Projects.Sample_Api>("api")
    .WithReference(cache)
    .WaitFor(cache);

builder.Build().Run();

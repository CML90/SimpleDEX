using Argus.Sync.Data.Models;
using Argus.Sync.Extensions;
using SimpleDEX.Data;

// Build the application
var builder = WebApplication.CreateBuilder(args);

// Register Argus services
builder.Services.AddCardanoIndexer<SimpleDEXDbContext>(builder.Configuration);
builder.Services.AddReducers<SimpleDEXDbContext, IReducerModel>(builder.Configuration);

// Launch!
var app = builder.Build();
app.Run();


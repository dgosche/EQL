using EQL.Data;
using Microsoft.AspNetCore.HttpOverrides;
using EQL.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();

// Database: "Sqlite" (a local test file) or "MySql". Set DatabaseProvider and ConnectionStrings:Default
// in appsettings.json, User Secrets, or environment variables. On the Linux server use environment variables:
//   DatabaseProvider=MySql
//   ConnectionStrings__Default="Server=localhost;Database=eql;User=eql;Password=...;"
var provider = builder.Configuration["DatabaseProvider"] ?? "Sqlite";
var connectionString = builder.Configuration.GetConnectionString("Default")
                       ?? "Data Source=App_Data/eql.db";
bool useMySql = provider.Equals("MySql", StringComparison.OrdinalIgnoreCase);
if (!useMySql)
{
    // Make the SQLite file path relative to the project folder, not whatever folder the app starts in.
    connectionString = connectionString.Replace("Data Source=App_Data",
        "Data Source=" + Path.Combine(builder.Environment.ContentRootPath, "App_Data"));
}
builder.Services.AddDbContext<EqlDbContext>(options =>
{
    if (useMySql)
        options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString));
    else
        options.UseSqlite(connectionString);
});
builder.Services.AddScoped<ItemCsvImporter>();
builder.Services.AddSingleton<EffectCatalog>();
// Eras to count as in the game even before items.csv is re-made, e.g. "kunark" (comma-separated).
GameRules.AlsoAvailableEras = new HashSet<string>(
    (builder.Configuration["AlsoAvailableEras"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    StringComparer.OrdinalIgnoreCase);   // effects.csv (what each proc/worn/click effect does)

var app = builder.Build();

// When running behind nginx on Linux, trust the X-Forwarded-* headers nginx adds
// so redirects and generated links use the visitor's real scheme and host.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
});

// Create the database and tables on first run (fine for a class project; switch to
// EF Core migrations once the schema settles).
if (!useMySql) Directory.CreateDirectory(Path.Combine(app.Environment.ContentRootPath, "App_Data"));
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<EqlDbContext>();
    db.Database.EnsureCreated();
    SchemaUpgrade.Apply(db);   // adds newer columns (effects, focus) to an existing database
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();

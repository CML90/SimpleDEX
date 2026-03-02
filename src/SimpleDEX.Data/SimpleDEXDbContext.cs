using Argus.Sync.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SimpleDEX.Data.Models;

namespace SimpleDEX.Data;

public class SimpleDEXDbContext(DbContextOptions<SimpleDEXDbContext> options, IConfiguration configuration)
    : CardanoDbContext(options, configuration)
{
    public DbSet<Order> OrderBook => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Order>(e => e.HasKey(b => b.OutputReference));
    }
}
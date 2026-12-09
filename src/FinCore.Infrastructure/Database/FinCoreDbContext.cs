using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using FinCore.Domain;
using FinCore.Infrastructure.Identity;

namespace FinCore.Infrastructure.Database;

public sealed class FinCoreDbContext(DbContextOptions<FinCoreDbContext> options) : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<FinancialRecord> Transactions => Set<FinancialRecord>();

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ProtectTerminalRecords();
        return base.SaveChangesAsync(cancellationToken);
    }
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectTerminalRecords();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ProtectTerminalRecords();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }
    private void ProtectTerminalRecords()
    {
        foreach (var entry in ChangeTracker.Entries<FinancialRecord>())
            if (entry.State is EntityState.Modified or EntityState.Deleted && entry.Property(x => x.Status).OriginalValue != FinancialStatus.Pending)
                throw new InvalidOperationException("Terminal financial record is immutable.");
    }
    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasDefaultSchema("yui");
        model.Entity<Customer>(e =>
        {
            e.HasKey(x => x.Id); e.HasIndex(x => x.UserId).IsUnique();
            e.Property(x => x.FirstName).HasMaxLength(100).IsRequired();
            e.Property(x => x.LastName).HasMaxLength(100).IsRequired();
            e.HasOne<ApplicationUser>().WithOne().HasForeignKey<Customer>(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<Account>(e =>
        {
            e.HasKey(x => x.Id); e.HasIndex(x => x.AccountNumber).IsUnique();
            e.Property(x => x.AccountNumber).HasMaxLength(35).IsRequired();
            e.Property(x => x.Balance).HasPrecision(18, 2).HasDefaultValue(0m);
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable("Accounts", t =>
            {
                t.HasCheckConstraint("CK_Accounts_Balance", "\"Balance\" >= 0 AND \"Balance\" <= 9999999999999999.99");
                t.HasCheckConstraint("CK_Accounts_Currency", "\"Currency\" = 'TRY'");
            });
        });
        model.Entity<FinancialRecord>(e =>
        {
            e.ToTable("Transactions", t =>
            {
                t.HasCheckConstraint("CK_Transactions_Identifiers", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"TransactionNumber\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                t.HasCheckConstraint("CK_Transactions_Amount", "\"Amount\" > 0 AND \"Amount\" <= 9999999999999999.99 AND \"Currency\" = 'TRY'");
                t.HasCheckConstraint("CK_Transactions_Key", "\"IdempotencyKey\" ~ '^[A-Za-z0-9._:-]{1,128}$' AND \"Fingerprint\" ~ '^[0-9a-f]{64}$'");
                t.HasCheckConstraint("CK_Transactions_Shape", "(\"Type\" = 'Deposit' AND \"SourceAccountId\" IS NULL AND \"TargetAccountId\" IS NOT NULL) OR (\"Type\" = 'Withdrawal' AND \"SourceAccountId\" IS NOT NULL AND \"TargetAccountId\" IS NULL) OR (\"Type\" = 'Transfer' AND \"SourceAccountId\" IS NOT NULL AND \"TargetAccountId\" IS NOT NULL AND \"SourceAccountId\" <> \"TargetAccountId\")");
                t.HasCheckConstraint("CK_Transactions_Status", "(\"Status\" = 'Pending' AND \"CompletedAt\" IS NULL AND \"FailureCode\" IS NULL AND \"HttpStatus\" IS NULL) OR (\"Status\" = 'Success' AND \"CompletedAt\" IS NOT NULL AND \"HttpStatus\" IS NOT NULL AND \"CompletedAt\" >= \"CreatedAt\" AND \"HttpStatus\" = 200 AND \"FailureCode\" IS NULL AND \"SourceApplied\" = (\"SourceAccountId\" IS NOT NULL) AND \"TargetApplied\" = (\"TargetAccountId\" IS NOT NULL)) OR (\"Status\" = 'Failed' AND \"CompletedAt\" IS NOT NULL AND \"HttpStatus\" IS NOT NULL AND \"FailureCode\" IS NOT NULL AND \"CompletedAt\" >= \"CreatedAt\" AND \"HttpStatus\" = 409 AND \"FailureCode\" IN ('insufficient_funds','account_inactive','balance_overflow') AND NOT \"SourceApplied\" AND NOT \"TargetApplied\")");
            });
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TransactionNumber).IsUnique();
            e.HasIndex(x => new { x.RequesterId, x.IdempotencyKey }).IsUnique();
            e.HasIndex(x => new { x.SourceAccountId, x.CompletedAt });
            e.HasIndex(x => new { x.TargetAccountId, x.CompletedAt });
            e.HasIndex(x => new { x.CompletedAt, x.Id });
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).HasDefaultValue(FinancialStatus.Pending);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.Property(x => x.IdempotencyKey).HasMaxLength(128);
            e.Property(x => x.Fingerprint).HasMaxLength(64);
            e.Property(x => x.FailureCode).HasMaxLength(64);
            e.Property(x => x.SourceApplied).HasDefaultValue(false);
            e.Property(x => x.TargetApplied).HasDefaultValue(false);
            e.Property<long>("OriginTransactionId").HasDefaultValueSql("txid_current()");
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.SourceAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.TargetAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequesterId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

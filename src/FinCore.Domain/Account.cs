namespace FinCore.Domain;

public sealed class Account
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid CustomerId { get; private set; }
    public string AccountNumber { get; private set; } = "YUI" + Guid.NewGuid().ToString("N").ToUpperInvariant();
    public decimal Balance { get; private set; }
    public string Currency { get; private set; } = "TRY";
    public bool IsActive { get; private set; } = true;
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;
    private Account() { }
    public Account(Guid customerId)
    {
        if (customerId == Guid.Empty) throw new ArgumentException("Customer required.");
        CustomerId = customerId;
    }
    public void ChangeStatus(bool active) => IsActive = active;
}

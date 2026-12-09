namespace FinCore.Domain;

public sealed class Customer
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid UserId { get; private set; }
    public string FirstName { get; private set; } = "";
    public string LastName { get; private set; } = "";
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;
    private Customer() { }
    public Customer(Guid userId, string firstName, string lastName)
    {
        if (userId == Guid.Empty) throw new ArgumentException("User required.");
        UserId = userId;
        Rename(firstName, lastName);
    }
    public void Rename(string firstName, string lastName)
    {
        FirstName = Name(firstName); LastName = Name(lastName);
    }
    private static string Name(string value)
        => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 100
            ? value.Trim() : throw new ArgumentException("Name must contain 1 to 100 characters.");
}

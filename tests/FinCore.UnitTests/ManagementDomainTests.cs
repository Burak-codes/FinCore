using FinCore.Domain;

namespace FinCore.UnitTests;

public sealed class ManagementDomainTests
{
    [Fact]
    public void NewAccountsAreActiveTryZeroAndUnique()
    {
        var customer = Guid.NewGuid(); var first = new Account(customer); var second = new Account(customer);
        Assert.Equal(0m, first.Balance); Assert.Equal("TRY", first.Currency);
        Assert.True(first.IsActive); Assert.Equal(customer, first.CustomerId);
        Assert.NotEqual(first.AccountNumber, second.AccountNumber);
        Assert.Matches("^YUI[0-9A-F]{32}$", first.AccountNumber);
        first.ChangeStatus(false); Assert.False(first.IsActive); Assert.Equal(0m, first.Balance);
    }
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CustomerRejectsInvalidNames(string name)
        => Assert.Throws<ArgumentException>(() => new Customer(Guid.NewGuid(), name, "Synthetic"));
    [Fact]
    public void CustomerNameUpdatePreservesIdentity()
    {
        var user = Guid.NewGuid(); var customer = new Customer(user, "First", "Last"); var id = customer.Id;
        customer.Rename(" Changed ", "Name"); Assert.Equal("Changed", customer.FirstName);
        Assert.Equal(user, customer.UserId); Assert.Equal(id, customer.Id);
    }
}

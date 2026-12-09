namespace FinCore.IntegrationTests;

internal sealed class DatabaseIdentityMismatchException : Exception
{
    public DatabaseIdentityMismatchException() : base("YUI test database identity mismatch.") { }
}

internal sealed class DatabaseConnectionVerificationException : Exception
{
    public DatabaseConnectionVerificationException() : base("YUI test database connection verification failed; diagnostics suppressed.") { }
}

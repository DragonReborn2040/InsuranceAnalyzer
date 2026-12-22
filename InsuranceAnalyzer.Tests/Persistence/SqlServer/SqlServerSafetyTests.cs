namespace InsuranceAnalyzer.Tests.Persistence.SqlServer;

public sealed class SqlServerSafetyTests
{
    [Theory]
    [InlineData("Server=localhost;Database=InsuranceAnalyzerDB;Integrated Security=true")]
    [InlineData("Server=remote.example;Database=master;Integrated Security=true")]
    [InlineData("Server=localhost;Database=master;AttachDbFilename=C:\\production.mdf;Integrated Security=true")]
    [InlineData("Server=localhost;Database=master;Failover Partner=remote;Integrated Security=true")]
    public void RejectsUnsafeTestTargets(string connection)
        => Assert.Throws<InvalidOperationException>(() => SqlServerTestDatabase.Validate(connection));

    [Fact]
    public void RequiresExplicitConnectionAndDisablesPoolingAndAmbientEnlistment()
    {
        Assert.Throws<InvalidOperationException>(() => SqlServerTestDatabase.Validate(null));
        var result = SqlServerTestDatabase.Validate("Server=localhost;Database=master;Integrated Security=true");
        Assert.Equal("master", result.InitialCatalog);
        Assert.False(result.Pooling);
        Assert.False(result.Enlist);
    }
}

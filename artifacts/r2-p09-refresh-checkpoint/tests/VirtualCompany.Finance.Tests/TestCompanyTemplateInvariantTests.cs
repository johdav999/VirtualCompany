using VirtualCompany.Application.Companies;
using VirtualCompany.Shared.Contracts.Companies;
using Xunit;

namespace VirtualCompany.Finance.Tests;

public sealed class TestCompanyTemplateInvariantTests
{
    [Theory]
    [InlineData(int.MinValue)] [InlineData(0)] [InlineData(73)] [InlineData(int.MaxValue)]
    public void Legacy_definition_retains_exact_prices_ids_counts_and_date_limits(int seed)
    {
        var registry = new TestCompanyTemplateRegistry(); var legacy = registry.Resolve("fictional-services/1");
        var company = Guid.Parse("00000000-1234-5678-9012-123456789012");
        foreach (var size in new[] { "small", "medium", "large" })
        {
            var old = TestCompanyPopulationTemplateV1.Counts(size); var current = legacy.Counts(size);
            Assert.Equal((old.Customers, old.Suppliers, old.Products, old.History), (current.Customers, current.Suppliers, current.Products, current.History));
        }
        foreach (var key in new[] { "account:1000", "customer:0", "product-catalog", "product:1" })
        {
            Assert.Equal(TestCompanyPopulationTemplateV1.Id(company, key), legacy.Id(company, 0, key));
            Assert.Equal(TestCompanyPopulationTemplateV1.Price(seed, key), legacy.Price(seed, key));
            Assert.NotEqual(legacy.Id(company, 0, key), legacy.Id(company, 1, key));
            Assert.NotEqual(legacy.Id(company, 1, key), registry.Resolve("fictional-workshop/1").Id(company, 1, key));
        }
        var request = new PopulateTestCompanyRequest(" KEY ", seed, "SMALL", new(2000, 1, 1), new(2000, 12, 31));
        Assert.Equal(TestCompanyPopulationTemplateV1.Normalize(request), registry.Normalize(request));
        Assert.Throws<TestCompanyException>(() => registry.Normalize(request with { EndDate = new(2001, 1, 1) }));
        Assert.Throws<TestCompanyException>(() => registry.Resolve("fictional-services/2"));
    }
}

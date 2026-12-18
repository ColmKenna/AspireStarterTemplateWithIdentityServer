using System.Reflection;
using Sales.Modules.Catalog;
using Sales.Modules.Catalog.Contracts;
using Sales.Modules.Orders;
using Sales.Modules.Shared;

namespace Sales.Api.UnitTests;

public sealed class ModuleBoundaryTests
{
    [Fact]
    public void CatalogModule_DoesNotReference_OrdersModule()
    {
        Assembly catalogAssembly = typeof(CatalogModule).Assembly;
        string[] references = catalogAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToArray();

        Assert.DoesNotContain(typeof(OrdersModule).Assembly.GetName().Name, references);
    }

    [Fact]
    public void OrdersModule_DoesNotReference_CatalogImplementation_OnlyContracts()
    {
        Assembly ordersAssembly = typeof(OrdersModule).Assembly;
        string[] references = ordersAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToArray();

        Assert.DoesNotContain(typeof(CatalogModule).Assembly.GetName().Name, references);
        Assert.Contains(typeof(ICatalogItemLookup).Assembly.GetName().Name, references);
    }

    [Fact]
    public void SharedModule_DoesNotReference_AnyFeatureModule()
    {
        Assembly sharedAssembly = typeof(ISalesModule).Assembly;
        string[] references = sharedAssembly.GetReferencedAssemblies().Select(a => a.Name!).ToArray();

        Assert.DoesNotContain(typeof(CatalogModule).Assembly.GetName().Name, references);
        Assert.DoesNotContain(typeof(OrdersModule).Assembly.GetName().Name, references);
        Assert.DoesNotContain(typeof(ICatalogItemLookup).Assembly.GetName().Name, references);
    }

    [Fact]
    public void CatalogContracts_DoesNotReference_OtherSalesAssemblies()
    {
        Assembly contractsAssembly = typeof(ICatalogItemLookup).Assembly;
        string[] salesRefs = contractsAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(name => name.StartsWith("Sales.", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(salesRefs);
    }
}

using HoReCa.Contracts.Events;
using HoReCa.CrdtCore;
using Xunit;

namespace HoReCa.UnitTests;

public class CrdtOrSetMathematicalTests
{
    [Fact]
    public void Commutativity_Merge_MustBeSymmetric()
    {
        // Property: A ⊔ B ≡ B ⊔ A
        var setA = new ORSet<string>();
        var tagA1 = setA.Add("Pizza Margherita", "client-1");
        var tagA2 = setA.Add("Espresso", "client-1");
        setA.Remove(tagA2);

        var setB = new ORSet<string>();
        var tagB1 = setB.Add("Pasta Carbonara", "client-2");
        var tagB2 = setB.Add("Tiramisu", "client-2");
        setB.Remove(tagB1);

        // A ⊔ B
        var mergeAB = setA.Clone();
        mergeAB.Merge(setB);

        // B ⊔ A
        var mergeBA = setB.Clone();
        mergeBA.Merge(setA);

        // Assert semilattice equality
        Assert.True(mergeAB.StateEquals(mergeBA), "CRDT OR-Set merge must satisfy commutativity (A ⊔ B ≡ B ⊔ A).");
        Assert.Equal(mergeAB.GetVisibleValues().OrderBy(x => x), mergeBA.GetVisibleValues().OrderBy(x => x));
    }

    [Fact]
    public void Associativity_Merge_MustBeIndependentOfGrouping()
    {
        // Property: (A ⊔ B) ⊔ C ≡ A ⊔ (B ⊔ C)
        var setA = new ORSet<string>();
        setA.Add("Steak Ribeye", "tablet-A");
        var soupTag = setA.Add("Soup of the day", "tablet-A");

        var setB = new ORSet<string>();
        setB.Add("Caesar Salad", "tablet-B");
        // Tablet B also observed and removed Soup
        setB.ApplyState(setA.GetState());
        setB.Remove(soupTag);

        var setC = new ORSet<string>();
        setC.Add("Red Wine 0.75L", "tablet-C");

        // (A ⊔ B) ⊔ C
        var left = setA.Clone();
        left.Merge(setB);
        left.Merge(setC);

        // A ⊔ (B ⊔ C)
        var rightBC = setB.Clone();
        rightBC.Merge(setC);
        var right = setA.Clone();
        right.Merge(rightBC);

        Assert.True(left.StateEquals(right), "CRDT OR-Set merge must satisfy associativity ((A ⊔ B) ⊔ C ≡ A ⊔ (B ⊔ C)).");
        Assert.Equal(left.GetVisibleValues().OrderBy(x => x), right.GetVisibleValues().OrderBy(x => x));
    }

    [Fact]
    public void Idempotence_MergeWithSelf_ProducesIdenticalState()
    {
        // Property: A ⊔ A ≡ A
        var setA = new ORSet<string>();
        var tag1 = setA.Add("Cheesecake", "waiter-1");
        var tag2 = setA.Add("Latte", "waiter-1");
        setA.Remove(tag1);

        var merged = setA.Clone();
        merged.Merge(setA);

        Assert.True(merged.StateEquals(setA), "CRDT OR-Set merge must satisfy idempotence (A ⊔ A ≡ A).");
        Assert.Equal(setA.GetVisibleValues(), merged.GetVisibleValues());
    }

    [Fact]
    public void ConcurrentOfflineEdits_WaiterRemovesDish_WaiterAddsDrink_ConvergesCleanly()
    {
        // Scenario from Master's Thesis:
        // Waiter 1 and Waiter 2 both synchronize initial order with a Burger.
        var initialSet = new ORSet<OrderItem>();
        var burgerTag = initialSet.Add(
            new OrderItem(Guid.NewGuid(), "Craft Burger", 1, 250m, "KitchenHot"),
            "waiter-pos");

        // Both go offline with initial replica
        var waiter1Tablet = initialSet.Clone();
        var waiter2Tablet = initialSet.Clone();

        // Waiter 1 (offline) removes the Burger (guest changed mind)
        waiter1Tablet.Remove(burgerTag);
        Assert.Empty(waiter1Tablet.GetVisibleValues());

        // Waiter 2 (offline) concurrently adds Craft Beer
        var beerItem = new OrderItem(Guid.NewGuid(), "Craft IPA 0.5L", 1, 95m, "Bar");
        var beerTag = waiter2Tablet.Add(beerItem, "waiter-2-tablet");
        Assert.Equal(2, waiter2Tablet.GetVisibleValues().Count);

        // Replicas synchronize / merge at server
        var serverSet = new ORSet<OrderItem>();
        serverSet.Merge(waiter1Tablet);
        serverSet.Merge(waiter2Tablet);

        // Assert Convergence:
        // 1. Burger was removed by Waiter 1 -> must NOT be visible
        // 2. Beer was added by Waiter 2 -> MUST be visible
        var visibleItems = serverSet.GetVisibleValues();
        Assert.Single(visibleItems);
        Assert.Equal("Craft IPA 0.5L", visibleItems[0].DishName);
        Assert.False(serverSet.ContainsTag(burgerTag), "Burger must be in remove set.");
        Assert.True(serverSet.ContainsTag(beerTag), "Beer must remain visible.");
    }

    [Fact]
    public void ConcurrentAdds_OfIdenticalItems_AreTrackedDistinctlyByUniqueTags()
    {
        var set1 = new ORSet<string>();
        var tag1 = set1.Add("Espresso", "waiter-1");

        var set2 = new ORSet<string>();
        var tag2 = set2.Add("Espresso", "waiter-2");

        var server = new ORSet<string>();
        server.Merge(set1);
        server.Merge(set2);

        // Two distinct Espresso cups were ordered
        Assert.Equal(2, server.GetVisibleValues().Count);
        Assert.True(server.ContainsTag(tag1));
        Assert.True(server.ContainsTag(tag2));

        // Removing one still leaves the other visible
        server.Remove(tag1);
        Assert.Single(server.GetVisibleValues());
        Assert.True(server.ContainsTag(tag2));
    }
}

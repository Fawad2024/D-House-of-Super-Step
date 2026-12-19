using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Inventory;
using Apex.SolePOS.Domain.Organizations;

namespace Apex.SolePOS.UnitTests.Domain;

public sealed class DocumentRulesTests
{
    private static readonly Guid Branch = Guid.CreateVersion7();
    private static readonly DateOnly Today = new(2026, 12, 13);
    private static readonly DateTime Now = new(2026, 12, 13, 5, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_posted_document_can_no_longer_change()
    {
        var adjustment = new StockAdjustment(Branch, Guid.CreateVersion7(), Today, AdjustmentReason.Found);
        Assert.Throws<DomainException>(() => adjustment.Post("ADJ-000001", Now, null)); // no lines yet
        adjustment.AddLine(Guid.CreateVersion7(), 2, 1_200m);
        adjustment.Post("ADJ-000001", Now, null);

        Assert.Equal(DocumentStatus.Posted, adjustment.Status);
        Assert.Equal("ADJ-000001", adjustment.Number);
        Assert.Throws<DomainException>(() => adjustment.AddLine(Guid.CreateVersion7(), 1, 1m));
        Assert.Throws<DomainException>(() => adjustment.SetNotes("changed"));
        Assert.Throws<DomainException>(() => adjustment.Cancel());
        Assert.Throws<DomainException>(() => adjustment.Post("ADJ-000002", Now, null));
    }

    [Fact]
    public void A_journal_entry_posts_only_when_balanced_and_is_corrected_by_a_reversal()
    {
        var cash = Guid.CreateVersion7();
        var sales = Guid.CreateVersion7();
        var entry = new JournalEntry(Branch, Today, "Cash sale");
        entry.Debit(cash, 1_000.50m);
        entry.Credit(sales, 1_000.49m);
        Assert.Throws<DomainException>(() => entry.Post("JV-000001", Now, null));

        var balanced = new JournalEntry(Branch, Today, "Cash sale");
        balanced.Debit(cash, 1_000.50m);
        balanced.Credit(sales, 1_000.50m);
        Assert.Throws<DomainException>(() => balanced.CreateReversal(Today, "Too early")); // drafts are just edited
        balanced.Post("JV-000001", Now, null);

        var reversal = balanced.CreateReversal(Today, "Reversal of JV-000001");
        Assert.Equal(balanced.Id, reversal.ReversesEntryId);
        Assert.Equal((1_000.50m, 0m), (reversal.Lines[0].Credit, reversal.Lines[0].Debit));
        Assert.Equal(reversal.TotalDebit, reversal.TotalCredit);
        reversal.Post("JV-000002", Now, null);
    }

    [Fact]
    public void Inventory_balance_keeps_a_weighted_average_cost()
    {
        var balance = new InventoryBalance(Guid.CreateVersion7(), Guid.CreateVersion7());
        balance.Receive(StockState.Good, 10, 1_000m, Now);
        balance.Receive(StockState.Good, 5, 1_300m, Now);
        Assert.Equal(15, balance.QuantityOnHand);
        Assert.Equal(1_100m, balance.AverageUnitCost);
        Assert.Equal(16_500m, balance.StockValue);

        var sale = balance.Issue(StockState.Good, 3, Now); // a sale does not change the average
        Assert.Equal((1_100m, -3_300m), (sale.UnitCost, sale.Value));
        Assert.Equal(1_100m, balance.AverageUnitCost);
        balance.Reserve(4);
        Assert.Equal(8, balance.QuantityAvailable);
        Assert.Throws<DomainException>(() => balance.Release(5));
        Assert.Throws<DomainException>(() => balance.Receive(StockState.Good, 0, 1m, Now));
    }

    [Fact]
    public void Document_sequences_hand_out_padded_numbers_in_order()
    {
        var sequence = new DocumentSequence(Branch, DocumentType.Sale, "dh-");
        Assert.Equal("DH-000001", sequence.Allocate());
        Assert.Equal("DH-000002", sequence.Allocate());
        Assert.Equal(3, sequence.NextNumber);
    }
}

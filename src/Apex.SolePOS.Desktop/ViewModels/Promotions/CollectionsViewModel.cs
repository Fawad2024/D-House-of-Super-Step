using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record CollectionRow(CollectionItem Item)
{
    public string StateText => Item.IsActive ? Item.Offers is { } offers ? "On offer: " + offers : string.Empty : "Switched off";
}

public sealed record CollectionArticleRow(CollectionArticleItem Item, bool CanRemove)
{
    public string PriceText => Amounts.Format(Item.Price);
    public string FromText => Item.FromDetails ? "Chosen in the article" : string.Empty;
}

/// <summary>The Collections tab: Eid, Summer, Bridal and the shop's own collections, and which articles belong to them.</summary>
public sealed partial class CollectionsViewModel : AccountsTabViewModel
{
    private readonly IPromotionService _promotions;
    private bool _loading;

    public CollectionsViewModel(IPromotionService promotions, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _promotions = promotions;
        CanManage = session.HasPermission(Permissions.PromotionsManage);
    }

    public bool CanManage { get; }

    public ObservableCollection<CollectionRow> Items { get; } = [];
    public ObservableCollection<CollectionArticleRow> Articles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelected), nameof(SwitchText), nameof(Heading))]
    private CollectionRow? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _newName = string.Empty;

    [ObservableProperty] private string _nameText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _articleNumbers = string.Empty;

    public bool HasSelected => Selected is not null;
    public string SwitchText => Selected is { Item.IsActive: false } ? "Switch on" : "Switch off";
    public string Heading => Selected is { } row ? $"{row.Item.Name} · {row.Item.Articles.ToString("#,##0", CultureInfo.InvariantCulture)} {(row.Item.Articles == 1 ? "article" : "articles")}" : string.Empty;
    public override bool HasUnsavedChanges => CanManage && (NewName.Trim().Length > 0 || ArticleNumbers.Trim().Length > 0);

    protected override Task ReadAsync() => ReadAsync(Selected?.Item.Id);

    private async Task ReadAsync(Guid? select)
    {
        var rows = await _promotions.GetCollectionsAsync();
        _loading = true;
        Items.Clear();
        foreach (var row in rows)
        {
            Items.Add(new CollectionRow(row));
        }

        Selected = Items.FirstOrDefault(i => i.Item.Id == select);
        _loading = false;
        await ShowAsync();
    }

    partial void OnSelectedChanged(CollectionRow? value)
    {
        if (!_loading)
        {
            _ = RunAsync(ShowAsync);
        }
    }

    private async Task ShowAsync()
    {
        var chosen = Selected;
        NameText = chosen?.Item.Name ?? string.Empty;
        var articles = chosen is null ? [] : await _promotions.GetCollectionArticlesAsync(chosen.Item.Id);
        if (Selected != chosen)
        {
            return;
        }

        Articles.Clear();
        foreach (var article in articles)
        {
            Articles.Add(new CollectionArticleRow(article, CanManage && !article.FromDetails));
        }
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        var name = NewName.Trim();
        if (await RunAsync(async () => await ReadAsync(await _promotions.SaveCollectionAsync(null, name, active: true)), $"{name} was added. Now put its articles in."))
        {
            NewName = string.Empty;
        }
    }

    [RelayCommand]
    private Task RenameAsync() => Selected is not { } row ? Task.CompletedTask : RunAsync(async () =>
    {
        await _promotions.SaveCollectionAsync(row.Item.Id, NameText, row.Item.IsActive);
        await ReadAsync(row.Item.Id);
    }, "The name was saved.");

    [RelayCommand]
    private Task SwitchAsync() => Selected is not { } row ? Task.CompletedTask : RunAsync(async () =>
    {
        await _promotions.SaveCollectionAsync(row.Item.Id, row.Item.Name, !row.Item.IsActive);
        await ReadAsync(row.Item.Id);
    }, row.Item.IsActive ? $"{row.Item.Name} is switched off: it can no longer be chosen for articles and new offers." : $"{row.Item.Name} is switched on.");

    [RelayCommand]
    private async Task AddArticlesAsync()
    {
        if (Selected is not { } row)
        {
            return;
        }

        var added = 0;
        if (await RunAsync(async () =>
            {
                added = await _promotions.AddArticlesAsync(row.Item.Id, ArticleNumbers);
                await ReadAsync(row.Item.Id);
            }))
        {
            ArticleNumbers = string.Empty;
            StatusMessage = added switch { 0 => "They were already in the collection.", 1 => "1 article was added.", _ => $"{added} articles were added." };
        }
    }

    [RelayCommand]
    private Task RemoveArticleAsync(CollectionArticleRow? article) => article is null || Selected is not { } row ? Task.CompletedTask : RunAsync(async () =>
    {
        await _promotions.RemoveArticleAsync(row.Item.Id, article.Item.ProductId);
        await ReadAsync(row.Item.Id);
    }, $"{article.Item.ArticleNumber} was taken out of {row.Item.Name}.");
}

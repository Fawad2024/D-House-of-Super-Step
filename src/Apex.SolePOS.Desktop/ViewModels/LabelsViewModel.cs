using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Labels;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>One item on the list of labels to print.</summary>
public sealed partial class LabelRow : ObservableObject
{
    private readonly Action _changed;

    public LabelRow(LabelItem item, Action changed)
    {
        Item = item;
        _changed = changed;
        _copiesText = item.Copies.ToString(CultureInfo.InvariantCulture);
    }

    public LabelItem Item { get; private set; }

    public string Variant => string.Join(" · ", new[] { Item.Colour, Item.Size }.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } text ? text : "Standard";

    public string Price => LabelComposer.Price(Item.Price);

    /// <summary>What code the label carries: the item's barcode and its kind, or its SKU, or none.</summary>
    public string CodeText => Item.Barcode is { } code ? $"{KindName(Item.BarcodeKind ?? Barcodes.Detect(code))} {code}" : $"SKU {Item.Sku}";

    [ObservableProperty]
    private string _copiesText;

    /// <summary>The number of labels, or 0 when the text is not a number from 1 to 999.</summary>
    public int Copies => int.TryParse(CopiesText, NumberStyles.None, CultureInfo.InvariantCulture, out var copies) && copies is >= 1 and <= LabelPrintLine.MaxCopies
        ? copies
        : 0;

    public LabelItem ForPrinting => Item with { Copies = Copies };

    public void SetCopies(int copies) => CopiesText = Math.Clamp(copies, 1, LabelPrintLine.MaxCopies).ToString(CultureInfo.InvariantCulture);

    partial void OnCopiesTextChanged(string value) => _changed();

    private static string KindName(BarcodeKind kind) => kind switch
    {
        BarcodeKind.Ean13 => "EAN-13",
        BarcodeKind.Ean8 => "EAN-8",
        BarcodeKind.UpcA => "UPC-A",
        _ => "Code 128",
    };
}

/// <summary>A print job in the history list.</summary>
public sealed record LabelJobRow(LabelJobItem Item, string When)
{
    public string Printer => Item.Printer ?? "Chosen when printing";
}

/// <summary>
/// Barcode and Labels: find items by scanning or typing a barcode, SKU or article number (or take a goods receipt),
/// choose how many labels, look at them and print them on a label printer or A4 sheets. Every print is kept in the
/// history and can be printed again. The setup (size, margins, printer dots, code) is shared by all computers.
/// </summary>
public sealed partial class LabelsViewModel : PageViewModel
{
    public const string ArticleAction = "article:";
    public const string VariantAction = "variant:";
    public const string ReceiptAction = "receipt:";

    private readonly ILabelService _labels;
    private readonly ReceiptOutput _output;
    private readonly ShellNavigator _navigator;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private readonly TimeProvider _time;
    private LabelSetup? _setup;
    private LabelSource _source = LabelSource.Manual;
    private string? _reference;
    private bool _loadingSetup;

    public LabelsViewModel(ILabelService labels, ReceiptOutput output, ShellNavigator navigator, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider time,
        CurrentSession session)
    {
        _labels = labels;
        _output = output;
        _navigator = navigator;
        _dialogs = dialogs;
        _timeZone = timeZone;
        _time = time;
        CanChangeSetup = session.HasPermission(Permissions.SettingsManage);
        _selectedSize = SizeChoices[1];
        _stock = Stocks[0];
        _code = Codes[0];
        _sheetPrinter = SheetPrinters[0];
        ApplyToFields(LabelSettings.Default);
    }

    public override string Title => "Barcode and Labels";
    public override string Subtitle => "Shoe box labels with article number, size, colour, price and an optional barcode.";
    public override bool HasUnsavedChanges => HasUnsavedSetup;

    // ---- Items --------------------------------------------------------------------------------------------------------

    public ObservableCollection<LabelRow> Rows { get; } = [];
    public ObservableCollection<LabelItem> Results { get; } = [];
    public ObservableCollection<LabelReceiptChoice> Receipts { get; } = [];

    [ObservableProperty]
    private string _findText = string.Empty;

    [ObservableProperty]
    private string? _resultsHeading;

    [ObservableProperty]
    private LabelReceiptChoice? _selectedReceipt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private LabelRow? _selectedRow;

    [ObservableProperty]
    private ImageSource? _previewImage;

    [ObservableProperty]
    private string _totalText = "No labels yet.";

    [ObservableProperty]
    private string? _warnings;

    public bool HasSelection => SelectedRow is not null;

    public bool HasRows => Rows.Count > 0;

    public bool HasResults => Results.Count > 0;

    [RelayCommand]
    private async Task FindAsync()
    {
        var text = FindText.Trim();
        if (text.Length == 0)
        {
            ErrorMessage = "Scan a barcode, or type a barcode, SKU or article number.";
            return;
        }

        LabelSearch? found = null;
        if (!await RunAsync(async () => found = await _labels.FindAsync(text)))
        {
            return;
        }

        Results.Clear();
        if (found!.Items.Count == 0)
        {
            ResultsHeading = null;
            ErrorMessage = $"Nothing matches \"{text}\". Check the barcode or article number.";
        }
        else if (found.ExactCode)
        {
            // A scanned barcode: one more label of that item.
            Add(found.Items, LabelSource.Variant, found.Items[0].ArticleNumber, addCopies: true);
            ResultsHeading = null;
            FindText = string.Empty;
            StatusMessage = $"{found.Items[0].ArticleNumber} {found.Items[0].Colour} {found.Items[0].Size}: added.".Replace("  ", " ", StringComparison.Ordinal);
        }
        else
        {
            foreach (var item in found.Items)
            {
                Results.Add(item);
            }

            var articles = found.Items.Select(i => i.ArticleNumber).Distinct().Count();
            ResultsHeading = $"{found.Items.Count} sizes and colours of {articles} {(articles == 1 ? "article" : "articles")}: add one, or all of them.";
        }

        OnPropertyChanged(nameof(HasResults));
    }

    [RelayCommand]
    private void AddResult(LabelItem? item)
    {
        if (item is not null)
        {
            Add([item], LabelSource.Variant, item.ArticleNumber, addCopies: true);
        }
    }

    [RelayCommand]
    private void AddAllResults()
    {
        var articles = Results.Select(i => i.ArticleNumber).Distinct().ToList();
        Add([.. Results], articles.Count == 1 ? LabelSource.Article : LabelSource.Manual, articles.Count == 1 ? articles[0] : null, addCopies: true);
        CloseResults();
    }

    /// <summary>Hides the items found, leaving room for the labels list.</summary>
    [RelayCommand]
    private void CloseResults()
    {
        Results.Clear();
        ResultsHeading = null;
        OnPropertyChanged(nameof(HasResults));
    }

    [RelayCommand]
    private async Task AddReceiptAsync()
    {
        if (SelectedReceipt is not { } receipt)
        {
            ErrorMessage = "Choose the goods receipt.";
            return;
        }

        await LoadReceiptAsync(receipt.Id);
    }

    [RelayCommand]
    private void Remove(LabelRow? row)
    {
        if (row is not null)
        {
            Rows.Remove(row);
            RowsChanged();
        }
    }

    [RelayCommand]
    private void OneEach()
    {
        foreach (var row in Rows)
        {
            row.SetCopies(1);
        }
    }

    /// <summary>One label per pair in stock (items with no stock keep one label).</summary>
    [RelayCommand]
    private void PerPairInStock()
    {
        foreach (var row in Rows)
        {
            row.SetCopies(Math.Max(1, row.Item.Available));
        }
    }

    [RelayCommand]
    private void Clear()
    {
        Rows.Clear();
        (_source, _reference) = (LabelSource.Manual, null);
        RowsChanged();
    }

    [RelayCommand]
    private async Task PrintAsync()
    {
        if (Rows.Count == 0)
        {
            ErrorMessage = "Add the items to print labels for.";
            return;
        }

        if (Rows.FirstOrDefault(r => r.Copies == 0) is { } bad)
        {
            SelectedRow = bad;
            ErrorMessage = $"Type how many labels of {bad.Item.ArticleNumber} {bad.Variant} to print (1 to {LabelPrintLine.MaxCopies}).";
            return;
        }

        if (ReadSettings() is not { } settings)
        {
            return;
        }

        var items = Rows.Select(r => r.ForPrinting).ToList();
        if (items.Sum(i => i.Copies) > LabelService.MaxLabelsPerJob)
        {
            ErrorMessage = $"Print at most {LabelService.MaxLabelsPerJob:N0} labels at a time.";
            return;
        }

        ErrorMessage = StatusMessage = null;
        var shop = _setup?.ShopName ?? string.Empty;
        var pages = LabelOutput.Pages(items, settings, shop);
        var warnings = LabelPages.Warnings(items.Select(i => LabelComposer.Compose(i, settings, shop)), settings);
        var printer = LabelOutput.DefaultPrinter(settings, _setup?.LabelPrinter);
        var printedOn = _dialogs.ShowLabelPreview(pages, printer, _output.Printers(), warnings, $"Labels ({pages.LabelCount})");
        if (printedOn is null)
        {
            return;
        }

        var request = new LabelPrintRequest(_source, _reference, settings.Describe(), printedOn.Length == 0 ? null : printedOn,
            [.. items.Select(i => new LabelPrintItem(i.VariantId, LabelComposer.CodeValue(i, settings), i.Copies))]);
        await RunAsync(async () =>
        {
            await _labels.RecordAsync(request);
            await LoadHistoryAsync();
        }, $"{pages.LabelCount:N0} {(pages.LabelCount == 1 ? "label" : "labels")} sent to the printer.");
    }

    // ---- Setup --------------------------------------------------------------------------------------------------------

    public IReadOnlyList<Choice<LabelSize?>> SizeChoices { get; } =
        [.. LabelSettings.Sizes.Select(s => new Choice<LabelSize?>(s, s.Name)), new Choice<LabelSize?>(null, "Custom size")];

    public IReadOnlyList<Choice<LabelStock>> Stocks { get; } =
        [new(LabelStock.Roll, "Label printer (a roll of labels)"), new(LabelStock.A4Sheet, "Ordinary printer (A4 label sheets)")];

    public IReadOnlyList<Choice<LabelCode>> Codes { get; } =
        [new(LabelCode.Barcode, "Barcode"), new(LabelCode.QrCode, "QR code"), new(LabelCode.None, "No code")];

    public IReadOnlyList<int> DpiChoices { get; } = LabelSettings.CommonDpi;

    public ObservableCollection<Choice<string?>> SheetPrinters { get; } = [new(null, "Choose when printing")];

    public bool CanChangeSetup { get; }

    [ObservableProperty]
    private Choice<LabelSize?> _selectedSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomSize))]
    private string _widthText = string.Empty;

    [ObservableProperty]
    private string _heightText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSheet))]
    private Choice<LabelStock> _stock;

    [ObservableProperty]
    private string _marginText = string.Empty;

    [ObservableProperty]
    private string _gapText = string.Empty;

    [ObservableProperty]
    private string _sheetMarginText = string.Empty;

    [ObservableProperty]
    private int _dpi = LabelSettings.Default.Dpi;

    [ObservableProperty]
    private Choice<LabelCode> _code;

    [ObservableProperty]
    private bool _skuAsBarcode;

    [ObservableProperty]
    private bool _showLogo;

    [ObservableProperty]
    private bool _showName;

    [ObservableProperty]
    private Choice<string?> _sheetPrinter;

    [ObservableProperty]
    private string? _setupError;

    [ObservableProperty]
    private string? _layoutText;

    [ObservableProperty]
    private string? _printerText;

    [ObservableProperty]
    private bool _hasUnsavedSetup;

    public bool IsCustomSize => SelectedSize.Value is null;

    public bool IsSheet => Stock.Value == LabelStock.A4Sheet;

    [RelayCommand]
    private async Task SaveSetupAsync()
    {
        if (ReadSettings() is not { } settings)
        {
            return;
        }

        if (await RunAsync(() => _labels.SaveSettingsAsync(settings), "Label setup saved."))
        {
            _setup = _setup is null ? null : _setup with { Settings = settings };
            HasUnsavedSetup = false;
        }
    }

    [RelayCommand]
    private void ResetSetup()
    {
        ApplyToFields(_setup?.Settings ?? LabelSettings.Default);
        HasUnsavedSetup = false;
    }

    partial void OnSelectedSizeChanged(Choice<LabelSize?> value)
    {
        if (value.Value is { } size && !_loadingSetup)
        {
            _loadingSetup = true;
            WidthText = LabelText(size.WidthMm);
            HeightText = LabelText(size.HeightMm);
            _loadingSetup = false;
        }

        OnPropertyChanged(nameof(IsCustomSize));
        SetupChanged();
    }

    partial void OnWidthTextChanged(string value) => SetupChanged();
    partial void OnHeightTextChanged(string value) => SetupChanged();
    partial void OnStockChanged(Choice<LabelStock> value) => SetupChanged();
    partial void OnMarginTextChanged(string value) => SetupChanged();
    partial void OnGapTextChanged(string value) => SetupChanged();
    partial void OnSheetMarginTextChanged(string value) => SetupChanged();
    partial void OnDpiChanged(int value) => SetupChanged();
    partial void OnCodeChanged(Choice<LabelCode> value) => SetupChanged();
    partial void OnSkuAsBarcodeChanged(bool value) => SetupChanged();
    partial void OnShowLogoChanged(bool value) => SetupChanged();
    partial void OnShowNameChanged(bool value) => SetupChanged();
    partial void OnSheetPrinterChanged(Choice<string?> value) => SetupChanged();
    partial void OnSelectedRowChanged(LabelRow? value) => Preview();

    private void SetupChanged()
    {
        if (_loadingSetup)
        {
            return;
        }

        HasUnsavedSetup = _setup is not null && TryRead(out var settings, out _) && settings != _setup.Settings;
        Preview();
    }

    /// <summary>The setup on the screen, or null (with the reason shown) when a value is not right.</summary>
    private LabelSettings? ReadSettings()
    {
        if (TryRead(out var settings, out var error))
        {
            return settings;
        }

        ErrorMessage = error;
        return null;
    }

    private bool TryRead(out LabelSettings settings, out string? error)
    {
        settings = LabelSettings.Default;
        static decimal? Number(string text) =>
            decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
        if (Number(WidthText) is not { } width || Number(HeightText) is not { } height)
        {
            error = "Type the label's width and height in millimetres.";
            return false;
        }

        if (Number(MarginText) is not { } margin || Number(GapText) is not { } gap || Number(SheetMarginText) is not { } sheetMargin)
        {
            error = "Type the margins in millimetres.";
            return false;
        }

        settings = new LabelSettings(width, height, Stock.Value, margin, gap, sheetMargin, Dpi, Code.Value, SkuAsBarcode, ShowLogo, ShowName, SheetPrinter.Value);
        error = settings.Check();
        return error is null;
    }

    private void ApplyToFields(LabelSettings settings)
    {
        _loadingSetup = true;
        try
        {
            SelectedSize = SizeChoices.FirstOrDefault(c => c.Value is { } s && s.WidthMm == settings.WidthMm && s.HeightMm == settings.HeightMm) ?? SizeChoices[^1];
            WidthText = LabelText(settings.WidthMm);
            HeightText = LabelText(settings.HeightMm);
            Stock = Stocks.First(s => s.Value == settings.Stock);
            MarginText = LabelText(settings.MarginMm);
            GapText = LabelText(settings.GapMm);
            SheetMarginText = LabelText(settings.SheetMarginMm);
            Dpi = settings.Dpi;
            Code = Codes.First(c => c.Value == settings.Code);
            SkuAsBarcode = settings.SkuAsBarcode;
            ShowLogo = settings.ShowLogo;
            ShowName = settings.ShowName;
            if (settings.SheetPrinter is { } name && SheetPrinters.All(p => !string.Equals(p.Value, name, StringComparison.OrdinalIgnoreCase)))
            {
                SheetPrinters.Add(new Choice<string?>(name, name));
            }

            SheetPrinter = SheetPrinters.First(p => string.Equals(p.Value, settings.SheetPrinter, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _loadingSetup = false;
        }

        Preview();
    }

    private static string LabelText(decimal mm) => mm.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>The chosen item's label as it prints, the layout and any warning about its code.</summary>
    private void Preview()
    {
        if (!TryRead(out var settings, out var error))
        {
            SetupError = error;
            PreviewImage = null;
            return;
        }

        SetupError = null;
        LayoutText = $"{settings.Describe()}, {settings.Dpi} dots per inch.";
        PrinterText = settings.Stock == LabelStock.Roll
            ? _setup?.LabelPrinter is { } printer ? $"Label printer: {printer} (Settings › Devices)." : "No label printer is set up in Settings › Devices: the printer is chosen when printing."
            : settings.SheetPrinter is { } sheet ? $"Sheets print on {sheet}." : "The printer for sheets is chosen when printing.";
        var row = SelectedRow ?? Rows.FirstOrDefault();
        if (row is null)
        {
            PreviewImage = null;
            Warnings = null;
            return;
        }

        var content = LabelComposer.Compose(row.Item, settings, _setup?.ShopName ?? string.Empty);
        var image = new DrawingImage(LabelPages.DrawSingle(content, settings, LabelOutput.Logo()));
        image.Freeze();
        PreviewImage = image;
        var warnings = LabelPages.Warnings(Rows.Select(r => LabelComposer.Compose(r.Item, settings, _setup?.ShopName ?? string.Empty)), settings);
        Warnings = warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings);
    }

    // ---- History ------------------------------------------------------------------------------------------------------

    public ObservableCollection<LabelJobRow> History { get; } = [];
    public ObservableCollection<LabelJobLine> JobLines { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrintAgainCommand))]
    private LabelJobRow? _selectedJob;

    async partial void OnSelectedJobChanged(LabelJobRow? value)
    {
        JobLines.Clear();
        if (value is null)
        {
            return;
        }

        IReadOnlyList<LabelJobLine> lines = [];
        if (await RunAsync(async () => lines = await _labels.GetJobLinesAsync(value.Item.Id)))
        {
            foreach (var line in lines)
            {
                JobLines.Add(line);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedJob))]
    private async Task PrintAgainAsync()
    {
        if (SelectedJob is not { } job)
        {
            return;
        }

        IReadOnlyList<LabelItem> items = [];
        if (await RunAsync(async () => items = await _labels.ForReprintAsync(job.Item.Id)))
        {
            Rows.Clear();
            Add(items, LabelSource.Reprint, job.Item.Reference, addCopies: false);
            SelectedTab = 0;
            StatusMessage = $"The labels of {job.When} are on the list with today's prices. Check them and press Preview and print.";
        }
    }

    private bool HasSelectedJob() => SelectedJob is not null;

    [ObservableProperty]
    private int _selectedTab;

    // ---- Loading ------------------------------------------------------------------------------------------------------

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            _setup = await _labels.GetSetupAsync();
            foreach (var name in _output.Printers().Where(n => SheetPrinters.All(p => !string.Equals(p.Value, n, StringComparison.OrdinalIgnoreCase))))
            {
                SheetPrinters.Add(new Choice<string?>(name, name));
            }

            ApplyToFields(_setup.Settings);
            HasUnsavedSetup = false;
            Replace(Receipts, await _labels.GetRecentReceiptsAsync());
            await LoadHistoryAsync();
        });

        // Opened from a product, a size or a goods receipt.
        var action = _navigator.TakeAction(ModuleKeys.Barcodes);
        if (action?.StartsWith(ArticleAction, StringComparison.Ordinal) == true && Guid.TryParse(action[ArticleAction.Length..], out var productId))
        {
            IReadOnlyList<LabelItem> items = [];
            if (await RunAsync(async () => items = await _labels.ForArticleAsync(productId)))
            {
                Rows.Clear();
                Add(items, LabelSource.Article, (items.Count > 0 ? items[0].ArticleNumber : null), addCopies: false);
            }
        }
        else if (action?.StartsWith(VariantAction, StringComparison.Ordinal) == true && Guid.TryParse(action[VariantAction.Length..], out var variantId))
        {
            IReadOnlyList<LabelItem> items = [];
            if (await RunAsync(async () => items = await _labels.ForVariantsAsync([variantId])))
            {
                Rows.Clear();
                Add(items, LabelSource.Variant, (items.Count > 0 ? items[0].ArticleNumber : null), addCopies: false);
            }
        }
        else if (action?.StartsWith(ReceiptAction, StringComparison.Ordinal) == true && Guid.TryParse(action[ReceiptAction.Length..], out var receiptId))
        {
            Rows.Clear();
            await LoadReceiptAsync(receiptId);
        }
    }

    private async Task LoadReceiptAsync(Guid receiptId)
    {
        LabelReceiptItems? received = null;
        if (await RunAsync(async () => received = await _labels.ForGoodsReceiptAsync(receiptId)))
        {
            Add(received!.Items, LabelSource.GoodsReceipt, received.Number, addCopies: false);
            var pieces = received.Items.Sum(i => i.Copies);
            StatusMessage = $"{received.Number}: one label for each of the {pieces:N0} pieces received.";
        }
    }

    private async Task LoadHistoryAsync()
    {
        var today = DateOnly.FromDateTime(_timeZone.ToLocal(_time.GetUtcNow().UtcDateTime));
        var from = _timeZone.LocalDayToUtcRange(today.AddDays(-90)).StartUtc;
        var to = _timeZone.LocalDayToUtcRange(today).EndUtc;
        var jobs = await _labels.GetHistoryAsync(from, to);
        Replace(History, jobs.Select(j => new LabelJobRow(j, _timeZone.Format(j.PrintedAtUtc, "dd-MMM-yyyy hh:mm tt"))));
    }

    /// <summary>Adds items to the list; an item already there gets more labels (or keeps its own number when <paramref name="addCopies"/> is false).</summary>
    private void Add(IReadOnlyList<LabelItem> items, LabelSource source, string? reference, bool addCopies)
    {
        if (items.Count == 0)
        {
            return;
        }

        var wasEmpty = Rows.Count == 0;
        foreach (var item in items)
        {
            if (Rows.FirstOrDefault(r => r.Item.VariantId == item.VariantId) is { } existing)
            {
                existing.SetCopies((addCopies ? existing.Copies : 0) + item.Copies);
            }
            else
            {
                Rows.Add(new LabelRow(item, RowsChanged));
            }
        }

        // The history says where the labels came from: one source, or "chosen items" when they were mixed.
        if (wasEmpty)
        {
            (_source, _reference) = (source, reference);
        }
        else if (_source != source || _reference != reference)
        {
            (_source, _reference) = (LabelSource.Manual, null);
        }

        SelectedRow ??= Rows.FirstOrDefault();
        RowsChanged();
    }

    private void RowsChanged()
    {
        var labels = Rows.Sum(r => r.Copies);
        TotalText = Rows.Count == 0 ? "No labels yet." : $"{Rows.Count:N0} {(Rows.Count == 1 ? "item" : "items")}, {labels:N0} {(labels == 1 ? "label" : "labels")}.";
        if (SelectedRow is not null && !Rows.Contains(SelectedRow))
        {
            SelectedRow = Rows.FirstOrDefault();
        }

        OnPropertyChanged(nameof(HasRows));
        Preview();
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}

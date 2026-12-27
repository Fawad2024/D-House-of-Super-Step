using System.Windows.Threading;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

public partial class OwnerDashboard
{
    /// <summary>Today's sales are read again every minute, only while the page is on the screen.</summary>
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };

    public OwnerDashboard()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) =>
        {
            if (IsVisible && DataContext is DashboardViewModel page)
            {
                await page.UpdateTodayAsync();
            }
        };
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }
}

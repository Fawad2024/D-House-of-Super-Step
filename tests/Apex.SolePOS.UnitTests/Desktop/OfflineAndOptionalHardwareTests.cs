using System.Text.RegularExpressions;

namespace Apex.SolePOS.UnitTests.Desktop;

/// <summary>
/// The program runs on a plain Windows PC with no internet and no devices. These checks read the source: only the
/// optional e-mail sender, the optional shop-server connection and the update check open a network connection (a standalone
/// PC never creates the second, and the third runs only when a person asks or switched it on), and the device code is reached only through guarded calls.
/// </summary>
public sealed partial class OfflineAndOptionalHardwareTests
{
    private static readonly string[] Allowed =
    [
        Path.Combine("Infrastructure", "Email", "SmtpEmailSender.cs"),
        Path.Combine("Infrastructure", "Network", "ApiConnection.cs"), // only for a counter of a shop server
        Path.Combine("Infrastructure", "Updates", "HttpsUpdateSource.cs"), // only when asked, or the daily look for a new version, which can be switched off
    ];

    [GeneratedRegex(@"\b(HttpClient|WebClient|WebRequest|TcpClient|UdpClient|SmtpClient|Socket|Ping|Dns\.)\b")]
    private static partial Regex NetworkApi();

    [Fact]
    public void Only_the_optional_email_sender_uses_the_network()
    {
        var offenders = Sources()
            .Where(f => !Allowed.Any(a => f.EndsWith(a, StringComparison.OrdinalIgnoreCase)))
            .Where(f => NetworkApi().IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(RepositoryFiles.Path("src"), f))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void A_standalone_pc_never_connects_to_a_server()
    {
        // The connection to the shop server is made in one place only, and only after a person chose the shop server
        // on the Server connection window (network.json); otherwise the program uses its own SQLite database.
        var creators = Sources().Where(f => File.ReadAllText(f).Contains("new ApiConnection(", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).ToList();
        Assert.Equal(["App.xaml.cs"], creators);
        var app = File.ReadAllText(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop", "App.xaml.cs"));
        var choice = app.IndexOf("if (network.IsNetwork)", StringComparison.Ordinal);
        Assert.True(choice > 0 && choice < app.IndexOf("new ApiConnection(", StringComparison.Ordinal), "The server connection must only be made in network mode.");
        Assert.Contains("AddSqlitePersistence", app, StringComparison.Ordinal);
        Assert.False(Apex.SolePOS.Infrastructure.Network.NetworkSettings.Standalone.IsNetwork);
    }

    [Fact]
    public void Device_calls_in_the_till_and_cash_screens_are_guarded()
    {
        // Every place that talks to a printer or the drawer while money is handled catches the failure, so a missing
        // or broken device never stops a sale, a return or a cash entry.
        foreach (var name in new[] { "PointOfSaleViewModel.cs", "CashViewModel.cs", "ReturnsViewModel.cs" })
        {
            var text = File.ReadAllText(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop", "ViewModels", name));
            var calls = Regex.Matches(text, @"(SaleReceipts\.OpenCashDrawer|ReceiptOutput\.Print|PrintPages\.Print|_dialogs\.PrintReceipt)\(").Count;
            var guards = Regex.Matches(text, @"catch \(Exception ex\) when \(DeviceErrors\.IsDeviceFailure\(ex\)\)").Count;
            Assert.True(calls > 0, $"{name} has no device call: the check is out of date.");
            Assert.True(guards >= calls, $"{name}: {calls} device calls but only {guards} guarded catches.");
        }
    }

    private static IEnumerable<string> Sources() =>
        Directory.EnumerateFiles(RepositoryFiles.Path("src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
}

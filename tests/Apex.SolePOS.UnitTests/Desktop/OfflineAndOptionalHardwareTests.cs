using System.Text.RegularExpressions;

namespace Apex.SolePOS.UnitTests.Desktop;

/// <summary>
/// The program runs on a plain Windows PC with no internet and no devices. These checks read the source: only the
/// optional e-mail sender opens a network connection, and the device code is reached only through guarded calls.
/// </summary>
public sealed partial class OfflineAndOptionalHardwareTests
{
    private static readonly string[] Allowed = [Path.Combine("Infrastructure", "Email", "SmtpEmailSender.cs")];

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
    public void Device_calls_in_the_till_and_cash_screens_are_guarded()
    {
        // Every place that talks to a printer or the drawer while money is handled catches the failure, so a missing
        // or broken device never stops a sale, a return or a cash entry.
        foreach (var name in new[] { "PointOfSaleViewModel.cs", "CashViewModel.cs", "ReturnsViewModel.cs" })
        {
            var text = File.ReadAllText(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop", "ViewModels", name));
            var calls = Regex.Matches(text, @"(SaleReceipts\.OpenCashDrawer|ReceiptOutput\.Print|SaleReceipts\.Print)\(").Count;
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

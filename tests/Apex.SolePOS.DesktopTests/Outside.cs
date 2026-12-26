using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.Views;
using Apex.SolePOS.Hardware.Printing;
using Microsoft.Win32;

namespace Apex.SolePOS.DesktopTests;

internal sealed record Question(string Heading, string Message);

internal sealed record PrintJob(string Title, int Pages);

/// <summary>
/// Stands in for everything outside the program: the person who answers questions and chooses files, the printer, other
/// programs and the clipboard. It keeps what it is given, so a test can check it. Nothing is printed, opened or sent.
/// </summary>
internal static class Outside
{
    public static List<Question> Questions { get; } = [];
    public static List<PrintJob> Printed { get; } = [];
    public static List<ProcessStartInfo> Started { get; } = [];
    public static List<Window> Windows { get; } = [];
    public static string? Copied { get; private set; }
    public static bool Closed { get; private set; }

    /// <summary>What the person answers to a question.</summary>
    public static bool Answer { get; set; }

    /// <summary>The file or folder the person chooses; null = Cancel.</summary>
    public static string? File { get; set; }

    /// <summary>False: the person closes the Windows print window.</summary>
    public static bool Prints { get; set; }

    /// <summary>The printers installed in Windows.</summary>
    public static IReadOnlyList<InstalledPrinter> Printers { get; set; } = [];

    /// <summary>The exit code of a program that is started and waited for (the Windows Task Scheduler).</summary>
    public static int ExitCode { get; set; }

    /// <summary>What the person does in a preview window before closing it.</summary>
    public static Func<Window, bool?>? InWindow { get; set; }

    public static void Reset()
    {
        Questions.Clear();
        Printed.Clear();
        Started.Clear();
        Windows.Clear();
        (Copied, File, InWindow, Printers) = (null, null, null, []);
        (Answer, Prints, ExitCode, Closed) = (true, true, 0, false);
    }

    /// <summary>Presses a button of a preview window (they have no view model).</summary>
    public static bool? Click(Window window, string text)
    {
        var button = Buttons(window).First(b => b.Content as string == text);
        Assert.True(button.IsEnabled, $"\"{text}\" is not available.");
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        return null;
    }

    private static IEnumerable<Button> Buttons(DependencyObject parent) => LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
        .SelectMany(child => child is Button button ? [button] : Buttons(child));

    public static void StandIn()
    {
        Reset();
        WindowsShell.ShowWindow = window =>
        {
            Windows.Add(window);
            if (window is MessageDialog)
            {
                Questions.Add(new Question(window.Title, ((TextBlock)window.FindName("MessageText")).Text));
                return Answer;
            }

            return InWindow?.Invoke(window);
        };
        WindowsShell.ShowFileDialog = (dialog, _) =>
        {
            if (File is null)
            {
                return false;
            }

            if (dialog is FileDialog file)
            {
                file.FileName = File;
            }
            else
            {
                ((OpenFolderDialog)dialog).FolderName = File;
            }

            return true;
        };
        WindowsShell.Printers = () => Printers;
        WindowsShell.ShowPrintDialog = _ => Prints;
        WindowsShell.PrintPages = (_, pages, title) =>
        {
            pages.ComputePageCount();
            Assert.True(pages.PageCount > 0, $"\"{title}\" has no page to print.");
            for (var i = 0; i < pages.PageCount; i++)
            {
                using var page = pages.GetPage(i);
                Assert.True(page.Size is { Width: > 0, Height: > 0 }, $"Page {i + 1} of \"{title}\" is empty.");
            }

            Printed.Add(new PrintJob(title, pages.PageCount));
        };
        WindowsShell.StartProcess = start =>
        {
            Started.Add(start);
            return start.RedirectStandardOutput
                ? Process.Start(new ProcessStartInfo("cmd.exe", $"/c exit {ExitCode}")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                })
                : null;
        };
        WindowsShell.CloseProgram = () => Closed = true;
        WindowsShell.CopyText = text => Copied = text;
    }
}

/// <summary>A clock the tests move by hand.</summary>
internal sealed class ShopClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 13, 5, 0, 0, TimeSpan.Zero); // 10 o'clock in Quetta

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A mail server that keeps the messages.</summary>
internal sealed class ShopMail : IEmailSender
{
    public List<EmailMessage> Sent { get; } = [];

    public Task SendAsync(EmailAccount account, EmailMessage message, CancellationToken cancellationToken = default)
    {
        Sent.Add(message);
        return Task.CompletedTask;
    }
}

/// <summary>The update website; it holds what a test puts there.</summary>
internal sealed class ShopUpdates : IUpdateSource, IUpdateLauncher
{
    public string? Manifest { get; set; }
    public byte[] Setup { get; set; } = [];
    public List<string> Launched { get; } = [];

    public Task<string> ReadManifestAsync(Uri address, CancellationToken cancellationToken = default) =>
        Task.FromResult(Manifest ?? throw new AppValidationException("The update service could not be reached."));

    public async Task DownloadAsync(Uri address, Stream destination, long size, IProgress<double>? progress, CancellationToken cancellationToken = default)
    {
        await destination.WriteAsync(Setup, cancellationToken);
        progress?.Report(1);
    }

    public void Launch(string setupFile, string logFile) => Launched.Add(setupFile);
}

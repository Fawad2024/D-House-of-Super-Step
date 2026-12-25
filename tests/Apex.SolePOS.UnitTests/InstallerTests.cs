using System.Text.RegularExpressions;
using Apex.SolePOS.Application.Backups;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Infrastructure.Environment;

namespace Apex.SolePOS.UnitTests;

/// <summary>
/// The installer is written in another language and cannot share constants with the program. These tests keep both in
/// agreement, and keep the promise that setup and uninstall never delete the shop's data.
/// (Installing for real is tested with build\Test-Installer.ps1.)
/// </summary>
public sealed class InstallerTests
{
    private static readonly string Script = Read("installer", "ApexSolePOS.iss");
    private static readonly string Code = Read("installer", "SetupCode.pas");

    [Fact]
    public void Installer_and_program_agree_on_folders_and_names()
    {
        Assert.Contains(@"DefaultDirName={autopf}\Apex\SolePOS", Script, StringComparison.Ordinal);
        Assert.Contains($"#define DatabaseFile \"{AppPaths.DatabaseFileName}\"", Script, StringComparison.Ordinal);
        Assert.Contains($@"Result := Common + '\{AppPaths.DefaultFolder}'", Code, StringComparison.Ordinal);
        Assert.Contains($@"Earlier := Common + '\{AppPaths.EarlierFolder}'", Code, StringComparison.Ordinal);
        Assert.Contains($"/TN \"{ScheduledBackupTask.TaskName}\"", Code, StringComparison.Ordinal);
        Assert.Contains($"#define AppPublisher \"{ProductInfo.DeveloperName}\"", Script, StringComparison.Ordinal);

        var app = Read("src", "Apex.SolePOS.Desktop", "App.xaml.cs");
        var mutex = Regex.Match(app, "SingleInstanceMutexName = \"([^\"]+)\"").Groups[1].Value.Replace(@"\\", @"\", StringComparison.Ordinal);
        Assert.Contains($"ProgramMutex = '{mutex}'", Code, StringComparison.Ordinal);
        var argument = Regex.Match(app, "InstallationCheckArgument = \"([^\"]+)\"").Groups[1].Value;
        Assert.Contains($"'{argument}'", Code, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_in_the_installer_deletes_the_shops_data()
    {
        var dataFolders = Script.Split('\n').Where(l => l.StartsWith("Name: \"{code:DataRoot}", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, dataFolders.Count);
        Assert.All(dataFolders, l => Assert.Contains("uninsneveruninstall", l, StringComparison.Ordinal));

        Assert.DoesNotContain("[InstallDelete]", Script, StringComparison.Ordinal);
        Assert.DoesNotContain("DelTree", Code, StringComparison.Ordinal);
        // The only files setup deletes: an incomplete copy it just made, and a default settings file when uninstalling.
        Assert.Equal(["DeleteFile(Target)", "DeleteFile(Target + '-wal')", @"DeleteFile(ExpandConstant('{app}\appsettings.json'))"],
            Regex.Matches(Code, @"DeleteFile\((?>[^()]+|\((?<d>)|\)(?<-d>))*\)").Select(m => m.Value));
        var uninstallDelete = Script[Script.IndexOf("[UninstallDelete]", StringComparison.Ordinal)..Script.IndexOf("[Code]", StringComparison.Ordinal)];
        Assert.Single(Regex.Matches(uninstallDelete, "Name:"));
    }

    [Fact]
    public void The_backup_comes_before_any_file_is_replaced()
    {
        var prepare = Code[Code.IndexOf("function PrepareToInstall", StringComparison.Ordinal)..];
        Assert.Contains("Result := BackUpData(", prepare[..prepare.IndexOf("\nend;", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Fact]
    public void Server_scripts_hold_no_password_and_work_in_Windows_PowerShell()
    {
        var install = Read("build", "server", "Install-ApexServer.ps1");
        Assert.Contains("-AsSecureString", install, StringComparison.Ordinal);
        Assert.DoesNotContain("ToHexString", install, StringComparison.Ordinal); // not in the .NET Framework
        Assert.DoesNotContain("HashData", install, StringComparison.Ordinal);
        foreach (var file in Directory.EnumerateFiles(RepositoryFiles.Path("build"), "*.ps1", SearchOption.AllDirectories))
        {
            // Windows PowerShell 5 reads scripts without a byte-order mark in the ANSI code page.
            Assert.True(File.ReadAllText(file).All(char.IsAscii), file);
        }
    }

    private static string Read(params string[] parts) => File.ReadAllText(RepositoryFiles.Path(parts)).ReplaceLineEndings("\n");
}

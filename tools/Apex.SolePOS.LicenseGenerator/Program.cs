using System.Globalization;
using System.Text;
using Apex.SolePOS.Application.Licensing;
using Apex.SolePOS.Application.Updates;
using Apex.SolePOS.Domain.SystemData;
using Apex.SolePOS.LicenseGenerator;

// apex-license: the developer-only licence generator of Apex Integrated Services (Pvt.) Ltd.
//   new-key  --key-id <id> --out <folder outside any repository>
//   issue    --key <id.private.pem> (--request <APEXREQ1-…> | --installation <guid> --customer <name>)
//            --type Trial|Annual|Perpetual --scope SinglePc|MultipleTerminals|MultiBranch
//            [--terminals N] [--branches N] [--activates yyyy-MM-dd] [--expires yyyy-MM-dd | --months N | --days N]
//            [--grace N] [--features network,multi-branch,fbr] [--replaces <licence ID>] [--id <licence ID>] --out <file.apexlic>
//   inspect  <file.apexlic> [--public <id.public.pem>]
//   request  <APEXREQ1-…>
//   sign-update --key <id.private.pem> --package <setup.exe> --brand <brand id> --version 1.1.0 --minimum 1.0.0
//            --migrations <src/Apex.SolePOS.Persistence/Migrations> --notes <text file, one line per change> [--url https://…/setup.exe]
//   inspect-update <file.apexupdate> [--public <id.public.pem>]
try
{
    return args.Length == 0 ? Usage() : args[0] switch
    {
        "new-key" => NewKey(Options.Parse(args[1..])),
        "issue" => Issue(Options.Parse(args[1..])),
        "inspect" when args.Length >= 2 => Inspect(args[1], Options.Parse(args[2..])),
        "request" when args.Length >= 2 => ShowRequest(args[1]),
        "sign-update" => SignUpdate(Options.Parse(args[1..])),
        "inspect-update" when args.Length >= 2 => InspectUpdate(args[1], Options.Parse(args[2..])),
        _ => Usage(),
    };
}
catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or IOException)
{
    Console.Error.WriteLine("Error: " + ex.Message);
    return 1;
}

static int Usage()
{
    Console.WriteLine("""
        apex-license: licence generator of Apex Integrated Services (Pvt.) Ltd. (developer use only)

          new-key  --key-id apex-2026-1 --out D:\ApexKeys
          issue    --key D:\ApexKeys\apex-2026-1.private.pem --request APEXREQ1-... --type Annual --scope SinglePc --months 12 --grace 30 --out shop.apexlic
          inspect  shop.apexlic
          request  APEXREQ1-...
          new-key  --key-id apex-updates-2026-1 --out D:\ApexKeys      (a separate key for program updates)
          sign-update --key D:\ApexKeys\apex-updates-2026-1.private.pem --package Setup-1.1.0.exe --brand d-house-of-super-steps
                   --version 1.1.0 --minimum 1.0.0 --migrations src\Apex.SolePOS.Persistence\Migrations --notes notes.txt [--url https://...]
          inspect-update Setup-1.1.0.apexupdate

        Keep the private key offline (USB drive, password-protected archive), never in the project or on a shop PC.
        """);
    return 2;
}

static int NewKey(Options options)
{
    var keyId = options.Required("key-id");
    var folder = Path.GetFullPath(options.Required("out"));
    if (FindRepository(folder) is { } repository)
    {
        throw new InvalidOperationException($"{folder} is inside the repository {repository}. Keep the private key outside any project folder.");
    }

    Directory.CreateDirectory(folder);
    var privatePath = Path.Combine(folder, keyId + ".private.pem");
    var publicPath = Path.Combine(folder, keyId + ".public.pem");
    if (File.Exists(privatePath) || File.Exists(publicPath))
    {
        throw new InvalidOperationException($"A key named {keyId} already exists in {folder}; it is never overwritten.");
    }

    var (privatePem, publicPem) = LicenseSigner.NewKeyPair();
    File.WriteAllText(privatePath, privatePem);
    File.WriteAllText(publicPath, publicPem);
    Console.WriteLine($"""
        Private key: {privatePath}
          Keep it offline and backed up. Anyone with this file can sign in your name; without it nothing new can be signed.
        Public key:  {publicPath}
          For licences add it to src\Apex.SolePOS.Application\Licensing\LicensePublicKeys.cs, for program updates to
          src\Apex.SolePOS.Application\Updates\UpdateManifest.cs (UpdatePublicKeys), under the key ID "{keyId}".
          Never use one key for both.
        """);
    return 0;
}

static int Issue(Options options)
{
    var keyPath = options.Required("key");
    var keyId = options.Get("key-id") ?? Path.GetFileName(keyPath).Replace(".private.pem", string.Empty, StringComparison.OrdinalIgnoreCase);
    var today = DateOnly.FromDateTime(DateTime.Today);
    Guid installation;
    string customer;
    if (options.Get("request") is { } code)
    {
        var request = ActivationRequest.TryParse(code) ?? throw new FormatException("The activation request code is not valid.");
        installation = request.InstallationId;
        customer = options.Get("customer") ?? request.Shop;
        Console.WriteLine($"Request: {request.Shop}, computer {request.Computer}, {request.Engine} {request.Version}, {request.Date:dd-MMM-yyyy}");
    }
    else
    {
        installation = Guid.Parse(options.Required("installation"));
        customer = options.Required("customer");
    }

    var type = Enum.Parse<LicenseType>(options.Required("type"), ignoreCase: true);
    var scope = Enum.Parse<LicenseScope>(options.Required("scope"), ignoreCase: true);
    var activates = options.Get("activates") is { } a ? DateOnly.ParseExact(a, "yyyy-MM-dd", CultureInfo.InvariantCulture) : today;
    DateOnly? expires = options.Get("expires") is { } e ? DateOnly.ParseExact(e, "yyyy-MM-dd", CultureInfo.InvariantCulture)
        : options.Get("months") is { } months ? activates.AddMonths(int.Parse(months, CultureInfo.InvariantCulture)).AddDays(-1)
        : options.Get("days") is { } days ? activates.AddDays(int.Parse(days, CultureInfo.InvariantCulture) - 1)
        : type == LicenseType.Annual ? activates.AddYears(1).AddDays(-1)
        : null;
    var terminals = int.Parse(options.Get("terminals") ?? "1", CultureInfo.InvariantCulture);
    var branches = int.Parse(options.Get("branches") ?? "1", CultureInfo.InvariantCulture);
    var features = (options.Get("features") ?? (scope == LicenseScope.SinglePc ? string.Empty : LicenseFeatures.Network))
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var document = new LicenseDocument(LicenseDocument.CurrentFormat, options.Get("id") ?? LicenseSigner.NewLicenseId(today), customer, installation, type, scope,
        today, activates, type == LicenseType.Perpetual ? null : expires, int.Parse(options.Get("grace") ?? (type == LicenseType.Trial ? "0" : "30"), CultureInfo.InvariantCulture),
        terminals, branches, features, options.Get("replaces"), "Apex Integrated Services (Pvt.) Ltd.");

    using var key = LicenseSigner.LoadPrivateKey(File.ReadAllText(keyPath));
    var file = LicenseSigner.Sign(document, keyId, key);
    // Check the result with the public half of the same key before handing it out.
    var check = new LicenseVerifier(new Dictionary<string, string> { [keyId] = key.ExportSubjectPublicKeyInfoPem() }).Verify(file.ToText());
    if (!check.IsValid)
    {
        throw new InvalidOperationException("The signed licence did not verify: " + check.Problem);
    }

    var output = Path.GetFullPath(options.Required("out"));
    if (File.Exists(output))
    {
        throw new InvalidOperationException($"{output} already exists.");
    }

    File.WriteAllText(output, file.ToText(), new UTF8Encoding(false));
    var register = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(keyPath))!, "issued-licences.csv");
    if (!File.Exists(register))
    {
        File.WriteAllText(register, "LicenceId,Customer,InstallationId,Type,Scope,Computers,Branches,IssuedOn,ActivatesOn,ExpiresOn,GraceDays,Features,Replaces,KeyId" + Environment.NewLine);
    }

    File.AppendAllText(register, string.Join(",", new object?[]
    {
        document.LicenseId, Csv(document.Customer), document.InstallationId, document.Type, document.Scope, document.MaxTerminals, document.MaxBranches,
        document.IssuedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), document.ActivatesOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        document.ExpiresOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), document.GraceDays, string.Join(' ', document.Features), document.Replaces, keyId,
    }) + Environment.NewLine);
    Print(document);
    Console.WriteLine($"Written: {output}\nRecorded in: {register}");
    return 0;
}

static int Inspect(string path, Options options)
{
    var verifier = options.Get("public") is { } publicPath
        ? new LicenseVerifier(new Dictionary<string, string> { [LicenseFile.TryParse(File.ReadAllText(path))?.KeyId ?? "?"] = File.ReadAllText(publicPath) })
        : LicenseVerifier.Production;
    var result = verifier.Verify(File.ReadAllText(path));
    if (result.Document is null)
    {
        Console.WriteLine("NOT VALID: " + result.Problem);
        return 1;
    }

    Console.WriteLine("Valid licence (signature checked).");
    Print(result.Document);
    return 0;
}

static int ShowRequest(string code)
{
    var request = ActivationRequest.TryParse(code) ?? throw new FormatException("The activation request code is not valid.");
    Console.WriteLine($"Installation: {request.InstallationId}\nShop: {request.Shop}\nComputer: {request.Computer}\nProgram: {request.Engine} {request.Version}\nDate: {request.Date:dd-MMM-yyyy}");
    return 0;
}

static int SignUpdate(Options options)
{
    var keyPath = options.Required("key");
    var keyId = options.Get("key-id") ?? Path.GetFileName(keyPath).Replace(".private.pem", string.Empty, StringComparison.OrdinalIgnoreCase);
    if (LicensePublicKeys.All.ContainsKey(keyId))
    {
        throw new InvalidOperationException($"{keyId} is the licence key. Program updates need their own key (new-key --key-id apex-updates-2026-1).");
    }

    var package = Path.GetFullPath(options.Required("package"));
    var notes = File.ReadAllLines(options.Required("notes")).Select(n => n.Trim().TrimStart('-', '*', ' ')).Where(n => n.Length > 0).ToList();
    var version = options.Required("version");
    var manifest = UpdateSigner.Describe(package, options.Required("brand"), version, options.Get("minimum") ?? version,
        DateOnly.FromDateTime(DateTime.Today), options.Get("url"), UpdateSigner.ReadMigrations(options.Required("migrations")), notes);
    using var key = LicenseSigner.LoadPrivateKey(File.ReadAllText(keyPath));
    var signed = UpdateSigner.Sign(manifest, keyId, key);
    var check = new UpdateVerifier(new Dictionary<string, string> { [keyId] = key.ExportSubjectPublicKeyInfoPem() }).Verify(signed.ToText());
    if (check.Manifest is null)
    {
        throw new InvalidOperationException("The signed update did not verify: " + check.Problem);
    }

    var output = Path.GetFullPath(options.Get("out") ?? Path.ChangeExtension(package, SignedUpdate.Extension));
    File.WriteAllText(output, signed.ToText(), new UTF8Encoding(false));
    PrintUpdate(manifest);
    Console.WriteLine($"Written: {output}");
    if (!UpdatePublicKeys.All.ContainsKey(keyId))
    {
        Console.WriteLine($"Note: the program does not contain the public key {keyId} yet, so installed copies will refuse this update.");
    }

    return 0;
}

static int InspectUpdate(string path, Options options)
{
    var text = File.ReadAllText(path);
    var verifier = options.Get("public") is { } publicPath
        ? new UpdateVerifier(new Dictionary<string, string> { [SignedUpdate.TryParse(text)?.KeyId ?? "?"] = File.ReadAllText(publicPath) })
        : UpdateVerifier.Production;
    var result = verifier.Verify(text);
    if (result.Manifest is not { } manifest)
    {
        Console.WriteLine("NOT VALID: " + result.Problem);
        return 1;
    }

    Console.WriteLine("Valid update (signature checked).");
    PrintUpdate(manifest);
    return 0;
}

static void PrintUpdate(UpdateManifest m) => Console.WriteLine($"""
    Update:       {m.Version} for {m.BrandId}, released {m.ReleasedOn:dd-MMM-yyyy}, from version {m.MinimumVersion}
    Setup file:   {m.PackageFile} ({m.PackageSize:N0} bytes)
    SHA-256:      {m.PackageSha256}
    Download:     {m.PackageUrl ?? "none (handed over as a file)"}
    Database:     {m.Migrations.Count} steps, latest {m.Migrations[^1]}
    What is new:  {string.Join(Environment.NewLine + "                  ", m.Notes)}
    """);

static void Print(LicenseDocument d) => Console.WriteLine($"""
    Licence ID:   {d.LicenseId}
    Customer:     {d.Customer}
    Installation: {d.InstallationId}
    Type:         {d.Type}, {d.Scope} ({d.MaxTerminals} computer(s), {d.MaxBranches} branch(es))
    Activation:   {d.ActivatesOn:dd-MMM-yyyy}   Expiry: {d.ExpiresOn?.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) ?? "none"}   Grace: {d.GraceDays} days
    Features:     {(d.Features.Count == 0 ? "none" : string.Join(", ", d.Features))}
    Replaces:     {d.Replaces ?? "-"}
    """);

static string Csv(string value) => value.Contains(',', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
    ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
    : value;

static string? FindRepository(string folder)
{
    for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git")))
        {
            return dir.FullName;
        }
    }

    return null;
}

/// <summary>--name value pairs.</summary>
internal sealed class Options
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
            {
                throw new ArgumentException($"Expected --name value, found '{args[i]}'.");
            }

            options._values[args[i][2..]] = args[++i];
        }

        return options;
    }

    public string? Get(string name) => _values.GetValueOrDefault(name);

    public string Required(string name) => Get(name) ?? throw new ArgumentException($"--{name} is required.");
}

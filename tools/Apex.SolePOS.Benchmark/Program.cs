using Apex.SolePOS.Benchmark;

// apex-benchmark create <folder> [sale lines]   a new shop with 10,000 articles, 100,000 variants and 1,000,000 sale lines
// apex-benchmark measure <folder> [part of a name]   times what the shop does every day
// apex-benchmark sell <folder>                  sells without a pause until it is stopped (for the crash test)
// apex-benchmark verify <folder>                checks that no sale is incomplete and the books agree
if (args.Length < 2)
{
    Console.WriteLine("Usage: apex-benchmark create|measure|sell|verify <folder> [sale lines | part of a name]");
    return 2;
}

var folder = Path.GetFullPath(args[1]);
switch (args[0])
{
    case "create":
        await LargeShop.CreateAsync(folder, args.Length > 2 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 1_000_000);
        return 0;
    case "measure":
        await Measurements.RunAsync(folder, args.Length > 2 ? args[2] : string.Empty);
        return 0;
    case "sell":
        await CrashTest.SellAsync(folder);
        return 0;
    case "verify":
        return await CrashTest.VerifyAsync(folder) ? 0 : 1;
    default:
        Console.WriteLine($"Unknown command '{args[0]}'.");
        return 2;
}

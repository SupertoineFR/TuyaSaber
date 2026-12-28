using Rustuya;

const string Usage = """
    TuyaConsole scan [seconds]
    TuyaConsole status <id> <key> [ip version]
    TuyaConsole set    <id> <key> <dp> <value> [ip version]
    TuyaConsole listen <id> <key> [ip version]

    Without ip and version, the device is looked up on the network.
    Values: true, false, a whole number, or text.
    """;

try
{
    switch (args)
    {
        case ["scan", .. var rest] when rest.Length <= 1:
            Scan(rest.Length == 1 ? double.Parse(rest[0]) : 30);
            return 0;

        case ["status", var id, var key, .. var where] when where.Length is 0 or 2:
            using (var target = Open(id, key, where))
                Console.WriteLine(target.Device.GetStatus(TimeSpan.FromSeconds(30)));
            return 0;

        case ["set", var id, var key, var dp, var value, .. var where] when where.Length is 0 or 2:
            using (var target = Open(id, key, where))
                Set(target.Device, int.Parse(dp), value);
            return 0;

        case ["listen", var id, var key, .. var where] when where.Length is 0 or 2:
            using (var target = Open(id, key, where))
                Listen(target.Device);
            return 0;

        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (TuyaException e)
{
    Console.Error.WriteLine($"{e.Code}: {e.Message}");
    return 1;
}

static void Scan(double seconds)
{
    using var discovery = new TuyaDiscovery();
    Console.WriteLine($"Scanning for {seconds} seconds...");
    var devices = discovery.Scan(TimeSpan.FromSeconds(seconds));
    foreach (var d in devices)
        Console.WriteLine($"{d.Id}  {d.Address}  v{d.Version ?? "?"}  product {d.ProductKey ?? "?"}");
    Console.WriteLine($"{devices.Count} device(s) found.");
}

static Target Open(string id, string key, string[] where)
{
    var options = new TuyaDeviceOptions(id, key);
    if (where.Length == 0)
        return new Target(options, new TuyaDiscovery());
    options.Address = where[0];
    options.Version = where[1];
    return new Target(options, null);
}

static void Set(TuyaDevice device, int dp, string value)
{
    device.WaitConnected(TimeSpan.FromSeconds(30));
    if (bool.TryParse(value, out bool b))
        device.SetValue(dp, b);
    else if (long.TryParse(value, out long n))
        device.SetValue(dp, n);
    else
        device.SetValue(dp, value);
    // Setting is fire-and-forget, so read the state back.
    Console.WriteLine(device.GetStatus());
}

static void Listen(TuyaDevice device)
{
    device.Connected += (_, _) => Console.WriteLine("connected");
    device.Disconnected += (_, e) => Console.WriteLine($"disconnected: {e.Reason}");
    device.MessageReceived += (_, e) => Console.WriteLine(e.Json);
    device.StartListening();
    Console.WriteLine("Listening. Press Enter to stop.");
    Console.ReadLine();
}

sealed class Target(TuyaDeviceOptions options, TuyaDiscovery? discovery) : IDisposable
{
    public TuyaDevice Device { get; } = new(options, discovery);

    public void Dispose()
    {
        Device.Dispose();
        discovery?.Dispose();
    }
}

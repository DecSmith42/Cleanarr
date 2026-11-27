var scenarioArg = args.FirstOrDefault(a => !a.StartsWith('-'));

if (!Enum.TryParse<E2EScenario>(scenarioArg, true, out var scenario))
    scenario = E2EScenario.Populated;

await using var host = await CleanarrE2EHostFactory.StartAsync(scenario);

Console.WriteLine($"Cleanarr E2E host running scenario '{host.Scenario}' at {host.BaseAddress}");
Console.WriteLine($"Readiness endpoint: {new Uri(host.BaseAddress, CleanarrE2EHost.ReadinessPath)}");
Console.WriteLine($"Synthetic admin sign-in: {host.AdminUsername} / {host.AdminPassword}");
Console.WriteLine("Press Ctrl+C to stop.");

var stopped = new TaskCompletionSource();

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stopped.TrySetResult();
};

await stopped.Task;

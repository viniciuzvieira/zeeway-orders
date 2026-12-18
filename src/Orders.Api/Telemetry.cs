using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Orders.Api;

public static class Telemetry
{
    public const string Name = "Zeeway.Orders";
    public static readonly ActivitySource Activities = new(Name);
    private static readonly Meter Meter = new(Name);
    public static readonly Counter<long> OrdersCreated = Meter.CreateCounter<long>("orders.created");
    public static readonly Counter<long> ChargeAttempts = Meter.CreateCounter<long>("charges.dispatch.attempts");
    public static readonly Counter<long> EventsPublished = Meter.CreateCounter<long>("outbox.published");
}

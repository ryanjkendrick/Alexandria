namespace Alexandria.Simulation.Engine;

// Clock steps and links: mechanisms the engine performs itself (Semantics.cs, "Clocks" and
// "Sites and instances").
public sealed partial class SimulatedWorld
{
    /// <summary>
    /// One step on one instance, or on every instance, running or stopped, when no site is named.
    /// A step that starts the service (RestartService, Reboot) stops a running instance first and
    /// starts it after the clocks moved; named, it also starts a stopped instance; on every instance
    /// it starts only those that were running, so that a replaced or stopped instance stays down.
    /// World time, from which a new instance's machine is set, moves only with a step on every instance.
    /// </summary>
    private async Task<Done> ChangeClock(ChangeClock change)
    {
        ArgumentNullException.ThrowIfNull(change.Step);
        RequireValid(change.Step);
        if (change.Site is { } site)
        {
            await Step(Get(site), change.Step, startStopped: true);
            return default;
        }

        foreach (var instance in OrderedInstances())
        {
            await Step(instance, change.Step, startStopped: false);
        }

        var moved = change.Step switch
        {
            ClockStep.Elapse e => e.Duration,
            ClockStep.Suspend s => s.Duration,
            ClockStep.RestartService r => r.Downtime,
            ClockStep.Reboot r => r.Downtime,
            _ => TimeSpan.Zero,
        };
        lock (_gate)
        {
            _worldTime += moved;
        }

        return default;
    }

    private static void RequireValid(ClockStep step)
    {
        switch (step)
        {
            case ClockStep.Elapse e:
                MachineClock.RequireNotNegative(e.Duration);
                break;
            case ClockStep.Suspend s:
                MachineClock.RequireNotNegative(s.Duration);
                break;
            case ClockStep.RestartService r:
                MachineClock.RequireNotNegative(r.Downtime);
                break;
            case ClockStep.Reboot r:
                MachineClock.RequireNotNegative(r.Downtime);
                break;
        }
    }

    private async Task Step(Instance instance, ClockStep step, bool startStopped)
    {
        var clock = instance.Clock;
        switch (step)
        {
            case ClockStep.Elapse e:
                clock.Elapse(e.Duration);
                break;
            case ClockStep.JumpWallClock j:
                clock.JumpWall(j.Offset);
                break;
            case ClockStep.SetWallClock s:
                clock.SetWall(s.Value);
                break;
            case ClockStep.Suspend s:
                clock.Suspend(s.Duration);
                break;
            case ClockStep.SetOperatingSystemSynchronised s:
                clock.SetSynchronised(s.IsSynchronised);
                break;
            case ClockStep.RestartService r:
                using (await Lifecycle(instance))
                {
                    var wasRunning = instance.IsRunning;
                    await StopHeld(instance);
                    clock.Elapse(r.Downtime);
                    if (wasRunning || startStopped)
                    {
                        await StartHeld(instance);
                    }
                }

                break;

            case ClockStep.Reboot r:
                using (await Lifecycle(instance))
                {
                    var wasRunning = instance.IsRunning;
                    await StopHeld(instance);
                    clock.Reboot(r.Downtime + r.WallClockError, NewBoot(), r.OperatingSystemSynchronised);
                    if (wasRunning || startStopped)
                    {
                        await StartHeld(instance);
                    }
                }

                break;

            default:
                throw new NotSupportedException($"The engine does not know the clock step {step.GetType().Name}.");
        }

        Record($"clock {instance}: {clock}");
    }

    // ---- Links ------------------------------------------------------------------------------

    private Done SetLink(SetLink set)
    {
        var (a, b) = (Get(set.A), Get(set.B));
        if (a.Ref.Name == b.Ref.Name)
        {
            throw new InvalidOperationException($"{a} and {b} are instances of one site, which are never linked.");
        }

        SetLinkState(a.Ref, b.Ref, set.IsUp);
        return default;
    }

    private void SetLinkState(SiteRef a, SiteRef b, bool isUp)
    {
        lock (_gate)
        {
            var link = _links.FirstOrDefault(l => l.Joins(a, b));
            if (link is null)
            {
                _links.Add(new Link(a, b, isUp));
            }
            else
            {
                link.IsUp = isUp;
            }
        }
    }

    /// <summary>A new instance takes the links, up or down, that another instance has now.</summary>
    private void CopyLinks(SiteRef from, SiteRef to)
    {
        List<(SiteRef Other, bool IsUp)> taken;
        lock (_gate)
        {
            taken = [.. _links.Where(l => l.Touches(from)).Select(l => (l.Other(from), l.IsUp))];
        }

        foreach (var (other, isUp) in taken)
        {
            SetLinkState(to, other, isUp);
        }
    }

    private bool IsLinkUp(SiteRef a, SiteRef b)
    {
        lock (_gate)
        {
            return _links.FirstOrDefault(l => l.Joins(a, b))?.IsUp ?? false;
        }
    }

    private bool HasLink(SiteRef a, SiteRef b)
    {
        lock (_gate)
        {
            return _links.Any(l => l.Joins(a, b));
        }
    }
}

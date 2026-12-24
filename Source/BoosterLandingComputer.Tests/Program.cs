using System;
using System.Collections.Generic;
using BoosterLandingComputer.Core;
using static BoosterLandingComputer.Tests.Harness;

namespace BoosterLandingComputer.Tests
{
    // A stub context, so trigger logic can be tested without a vessel.
    internal sealed class FakeContext : ITriggerContext
    {
        public bool HasInbound { get; set; } = true;
        public bool IsHolding { get; set; }
        public double TimeToContactSeconds { get; set; } = double.PositiveInfinity;
        public double RangeMetres { get; set; } = double.PositiveInfinity;
        public double HeightAboveTargetMetres { get; set; } = double.PositiveInfinity;
        public double SpeedMetresPerSecond { get; set; }

        public readonly HashSet<string> OnSignals =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, SlotState> SlotStates =
            new Dictionary<string, SlotState>(StringComparer.OrdinalIgnoreCase);

        public bool IsSignalOn(string name) { return OnSignals.Contains(name ?? ""); }

        public bool TryGetSlotState(string slotName, out SlotState state)
        {
            return SlotStates.TryGetValue(slotName ?? "", out state);
        }
    }

    public static class Program
    {
        private const string Site = "KSC-A";

        private static Slot MakeSlot(string name, int priority, uint markerId,
            string siteId = Site, bool open = true)
        {
            return new Slot
            {
                SiteId = siteId,
                SlotName = name,
                Priority = priority,
                MarkerFlightId = markerId,
                Open = open
            };
        }

        public static int Main()
        {
            Console.WriteLine("BoosterLandingComputer core tests");

            SlotTests();
            SignalTests();
            TriggerTests();
            PropellantTests();

            return Report();
        }

        private static void SlotTests()
        {
            Section("Slot allocator");

            Test("two requests on one tick get different slots", () =>
            {
                var allocator = new SlotAllocator();
                allocator.AddSlot(MakeSlot("Left", 0, 10));
                allocator.AddSlot(MakeSlot("Right", 0, 20));

                allocator.Request(new SlotRequest(200, Site, "", 0));
                allocator.Request(new SlotRequest(100, Site, "", 0));
                var results = allocator.Advance();

                AreEqual(2, results.Count, "two answers");
                IsTrue(results[0].Granted && results[1].Granted, "both granted");
                IsTrue(results[0].SlotName != results[1].SlotName, "different slots");
            });

            Test("two requests for one slot: one wins, the other gets a reason", () =>
            {
                var allocator = new SlotAllocator();
                allocator.AddSlot(MakeSlot("Left", 0, 10));

                allocator.Request(new SlotRequest(100, Site, "", 0));
                allocator.Request(new SlotRequest(200, Site, "", 0));
                var results = allocator.Advance();

                IsTrue(results[0].Granted, "first granted");
                IsFalse(results[1].Granted, "second refused");
                Contains(results[1].Reason, "No free slot at KSC-A", "names the site");
                Contains(results[1].Reason, "Left reserved", "names the taken slot");
            });

            Test("assignment is identical whatever order requests arrive in", () =>
            {
                string Run(bool reversed)
                {
                    var allocator = new SlotAllocator();
                    allocator.AddSlot(MakeSlot("Left", 0, 10));
                    allocator.AddSlot(MakeSlot("Right", 0, 20));

                    if (reversed)
                    {
                        allocator.Request(new SlotRequest(777, Site, "", 0));
                        allocator.Request(new SlotRequest(111, Site, "", 0));
                    }
                    else
                    {
                        allocator.Request(new SlotRequest(111, Site, "", 0));
                        allocator.Request(new SlotRequest(777, Site, "", 0));
                    }

                    var results = allocator.Advance();
                    var pairs = new List<string>();
                    foreach (var r in results) pairs.Add(r.BoosterFlightId + "=" + r.SlotName);
                    pairs.Sort(StringComparer.Ordinal);
                    return string.Join(",", pairs.ToArray());
                }

                AreEqual(Run(false), Run(true), "same assignment either way");
                Contains(Run(false), "111=Left", "lower flightID takes the first slot");
            });

            Test("a closed slot is never assigned", () =>
            {
                var allocator = new SlotAllocator();
                allocator.AddSlot(MakeSlot("Left", 0, 10, Site, open: false));
                allocator.AddSlot(MakeSlot("Right", 1, 20));

                allocator.Request(new SlotRequest(100, Site, "", 0));
                var results = allocator.Advance();

                IsTrue(results[0].Granted, "granted");
                AreEqual("Right", results[0].SlotName, "skipped the closed slot");
            });

            Test("closing a slot does not cancel its holder", () =>
            {
                var allocator = new SlotAllocator();
                Slot left = MakeSlot("Left", 0, 10);
                allocator.AddSlot(left);

                allocator.Request(new SlotRequest(100, Site, "", 0));
                allocator.Advance();
                AreEqual(SlotState.Reserved, left.State, "reserved");

                left.Open = false;

                AreEqual(SlotState.Reserved, left.State, "still reserved");
                AreEqual(100u, left.HolderFlightId, "holder kept");
                IsTrue(allocator.MarkOccupied(left, 100), "holder can still occupy it");
            });

            Test("priority beats name, name beats marker id", () =>
            {
                var allocator = new SlotAllocator();
                allocator.AddSlot(MakeSlot("Alpha", 5, 10));
                allocator.AddSlot(MakeSlot("Zulu", 1, 20));

                allocator.Request(new SlotRequest(100, Site, "", 0));
                AreEqual("Zulu", allocator.Advance()[0].SlotName, "lower priority number first");
            });

            Test("assignment is sticky: asking twice keeps the same slot", () =>
            {
                var allocator = new SlotAllocator();
                allocator.AddSlot(MakeSlot("Left", 0, 10));
                allocator.AddSlot(MakeSlot("Right", 1, 20));

                allocator.Request(new SlotRequest(100, Site, "", 0));
                string first = allocator.Advance()[0].SlotName;

                allocator.Request(new SlotRequest(100, Site, "", 0));
                var again = allocator.Advance();

                IsTrue(again[0].Granted, "granted again");
                AreEqual(first, again[0].SlotName, "same slot, not a second one");
            });

            Test("a named slot request is refused rather than substituted", () =>
            {
                var allocator = new SlotAllocator();
                allocator.AddSlot(MakeSlot("Left", 0, 10));
                allocator.AddSlot(MakeSlot("Right", 0, 20));

                allocator.Request(new SlotRequest(100, Site, "Left", 0));
                allocator.Advance();

                allocator.Request(new SlotRequest(200, Site, "Left", 0));
                var results = allocator.Advance();

                IsFalse(results[0].Granted, "refused");
                Contains(results[0].Reason, "Left reserved", "says why");
                IsFalse(results[0].Reason.IndexOf("Right", StringComparison.OrdinalIgnoreCase) >= 0,
                    "does not mention the slot it was not asked about");
            });

            Test("an unknown site is refused by name", () =>
            {
                var allocator = new SlotAllocator();
                allocator.AddSlot(MakeSlot("Left", 0, 10));

                allocator.Request(new SlotRequest(100, "Nowhere", "", 0));
                var results = allocator.Advance();

                IsFalse(results[0].Granted, "refused");
                Contains(results[0].Reason, "No site named Nowhere", "names the missing site");
            });

            Test("interface pairing filters candidates, blank pairs with anything", () =>
            {
                var allocator = new SlotAllocator();
                Slot one = MakeSlot("Left", 0, 10);
                one.InterfaceGroup = 1;
                Slot two = MakeSlot("Right", 1, 20);
                two.InterfaceGroup = 2;
                allocator.AddSlot(one);
                allocator.AddSlot(two);

                allocator.Request(new SlotRequest(100, Site, "", 2));
                AreEqual("Right", allocator.Advance()[0].SlotName, "matched group 2");

                allocator.Request(new SlotRequest(200, Site, "", 0));
                AreEqual("Left", allocator.Advance()[0].SlotName, "blank pairs with anything");
            });

            Test("release frees a slot for the next booster", () =>
            {
                var allocator = new SlotAllocator();
                Slot left = MakeSlot("Left", 0, 10);
                allocator.AddSlot(left);

                allocator.Request(new SlotRequest(100, Site, "", 0));
                allocator.Advance();
                allocator.ReleaseHolder(100);

                AreEqual(SlotState.Free, left.State, "free again");
                AreEqual(0u, left.HolderFlightId, "holder cleared");

                allocator.Request(new SlotRequest(200, Site, "", 0));
                IsTrue(allocator.Advance()[0].Granted, "reassigned");
            });

            Test("only the holder can occupy, and only from reserved", () =>
            {
                var allocator = new SlotAllocator();
                Slot left = MakeSlot("Left", 0, 10);
                allocator.AddSlot(left);

                IsFalse(allocator.MarkOccupied(left, 100), "cannot occupy a free slot");

                allocator.Request(new SlotRequest(100, Site, "", 0));
                allocator.Advance();

                IsFalse(allocator.MarkOccupied(left, 999), "a stranger cannot occupy it");
                IsTrue(allocator.MarkOccupied(left, 100), "the holder can");
                IsFalse(allocator.MarkOccupied(left, 100), "but not twice");
            });
        }

        private static void SignalTests()
        {
            Section("Signal store");

            Test("a signal set before a waiter arrives is still seen", () =>
            {
                var store = new SignalStore();
                store.Set(Site, "PAD_CLEAR");
                store.Advance();

                for (int tick = 0; tick < 50; tick++) store.Advance();

                IsTrue(store.IsOn(Site, "PAD_CLEAR"), "latched across fifty ticks");
            });

            Test("a write is invisible until the next tick", () =>
            {
                var store = new SignalStore();
                store.Set(Site, "PAD_CLEAR");

                IsFalse(store.IsOn(Site, "PAD_CLEAR"), "not visible on the writing tick");
                store.Advance();
                IsTrue(store.IsOn(Site, "PAD_CLEAR"), "visible on the next");
            });

            Test("a pulse lasts exactly one tick", () =>
            {
                var store = new SignalStore();
                store.Pulse(Site, "SEPARATION");

                store.Advance();
                IsTrue(store.IsOn(Site, "SEPARATION"), "on for its tick");

                store.Advance();
                IsFalse(store.IsOn(Site, "SEPARATION"), "off the tick after");

                store.Advance();
                IsFalse(store.IsOn(Site, "SEPARATION"), "still off");
            });

            Test("set and clear on the same tick results in clear", () =>
            {
                var store = new SignalStore();
                store.Set(Site, "GO");
                store.Clear(Site, "GO");
                store.Advance();

                IsFalse(store.IsOn(Site, "GO"), "clear wins");
            });

            Test("clear beats set whatever order they were queued in", () =>
            {
                var store = new SignalStore();
                store.Clear(Site, "GO");
                store.Set(Site, "GO");
                store.Advance();

                IsFalse(store.IsOn(Site, "GO"), "still clear");
            });

            Test("a pulse cleared on the same tick never appears", () =>
            {
                var store = new SignalStore();
                store.Pulse(Site, "GO");
                store.Clear(Site, "GO");
                store.Advance();

                IsFalse(store.IsOn(Site, "GO"), "suppressed");
                store.Advance();
                IsFalse(store.IsOn(Site, "GO"), "and does not reappear");
            });

            Test("two consumers, one signal: exactly one gets it", () =>
            {
                var store = new SignalStore();
                var key = new SignalKey(Site, "TOKEN");
                store.Set(key);
                store.Advance();

                store.RequestConsume(key, 500);
                store.RequestConsume(key, 300);
                store.Advance();

                IsTrue(store.WasConsumedBy(key, 300), "lowest flightID wins");
                IsFalse(store.WasConsumedBy(key, 500), "the other does not");
                IsFalse(store.IsOn(key), "and the signal is taken");
            });

            Test("consuming a signal that is off gets nothing", () =>
            {
                var store = new SignalStore();
                var key = new SignalKey(Site, "TOKEN");

                store.RequestConsume(key, 100);
                store.Advance();

                IsFalse(store.WasConsumedBy(key, 100), "nothing to take");
            });

            Test("clear beats consume on the same tick", () =>
            {
                var store = new SignalStore();
                var key = new SignalKey(Site, "TOKEN");
                store.Set(key);
                store.Advance();

                store.RequestConsume(key, 100);
                store.Clear(key);
                store.Advance();

                IsFalse(store.IsOn(key), "off either way");
                IsFalse(store.WasConsumedBy(key, 100), "the waiter did not get it");
            });

            Test("consume resolves against what the waiter saw, not a later set", () =>
            {
                var store = new SignalStore();
                var key = new SignalKey(Site, "TOKEN");

                // Nothing on: the waiter asks anyway, and another part sets it the same tick.
                store.RequestConsume(key, 100);
                store.Set(key);
                store.Advance();

                IsFalse(store.WasConsumedBy(key, 100), "did not take a signal raised later");
                IsTrue(store.IsOn(key), "which is therefore still on");
            });

            Test("the same name at two sites stays separate", () =>
            {
                var store = new SignalStore();
                store.Set("KSC-A", "PAD_CLEAR");
                store.Advance();

                IsTrue(store.IsOn("KSC-A", "PAD_CLEAR"), "set at A");
                IsFalse(store.IsOn("KSC-B", "PAD_CLEAR"), "not at B");
                IsFalse(store.IsOn(SignalStore.GlobalScope, "PAD_CLEAR"), "not globally");
            });

            Test("names compare case-insensitively and ignore surrounding space", () =>
            {
                var store = new SignalStore();
                store.Set(" KSC-A ", " pad_clear ");
                store.Advance();

                IsTrue(store.IsOn("KSC-A", "PAD_CLEAR"), "same signal");
            });

            Test("sys. names are refused to players", () =>
            {
                IsFalse(SignalStore.IsWritableByPlayer("sys.Left.free"), "reserved prefix");
                IsFalse(SignalStore.IsWritableByPlayer("SYS.anything"), "case ignored");
                IsFalse(SignalStore.IsWritableByPlayer(""), "blank is not a name");
                IsTrue(SignalStore.IsWritableByPlayer("PAD_CLEAR"), "ordinary name allowed");
            });

            Test("reset clears everything, including queued writes", () =>
            {
                var store = new SignalStore();
                store.Set(Site, "A");
                store.Advance();
                store.Set(Site, "B");

                store.Reset();
                store.Advance();

                IsFalse(store.IsOn(Site, "A"), "latched signal gone");
                IsFalse(store.IsOn(Site, "B"), "queued write gone");
            });
        }

        private static void TriggerTests()
        {
            Section("Trigger evaluator");

            Test("All requires every active row", () =>
            {
                var context = new FakeContext { IsHolding = true, RangeMetres = 3.0 };
                var rows = new[]
                {
                    ConditionRow.Flag(ConditionType.Holding),
                    ConditionRow.Measured(ConditionType.Range, 5.0)
                };

                IsTrue(TriggerEvaluator.Evaluate(rows, ConditionCombine.All, context), "both met");

                context.RangeMetres = 9.0;
                IsFalse(TriggerEvaluator.Evaluate(rows, ConditionCombine.All, context), "one unmet");
            });

            Test("Any needs only one row", () =>
            {
                var context = new FakeContext { IsHolding = false, RangeMetres = 3.0 };
                var rows = new[]
                {
                    ConditionRow.Flag(ConditionType.Holding),
                    ConditionRow.Measured(ConditionType.Range, 5.0)
                };

                IsTrue(TriggerEvaluator.Evaluate(rows, ConditionCombine.Any, context), "range met");

                context.RangeMetres = 9.0;
                IsFalse(TriggerEvaluator.Evaluate(rows, ConditionCombine.Any, context), "neither met");
            });

            Test("NOT inverts a row", () =>
            {
                var context = new FakeContext { IsHolding = true };
                var plain = new[] { ConditionRow.Flag(ConditionType.Holding) };
                var negated = new[] { ConditionRow.Flag(ConditionType.Holding, negate: true) };

                IsTrue(TriggerEvaluator.Evaluate(plain, ConditionCombine.All, context), "holding");
                IsFalse(TriggerEvaluator.Evaluate(negated, ConditionCombine.All, context), "not holding");
            });

            Test("empty rows are ignored, not counted as unmet", () =>
            {
                var context = new FakeContext { IsHolding = true };
                var rows = new[]
                {
                    ConditionRow.Flag(ConditionType.Holding),
                    ConditionRow.Flag(ConditionType.None),
                    ConditionRow.Flag(ConditionType.None),
                    ConditionRow.Flag(ConditionType.None)
                };

                IsTrue(TriggerEvaluator.Evaluate(rows, ConditionCombine.All, context),
                    "All ignores the blanks");
                IsTrue(TriggerEvaluator.Evaluate(rows, ConditionCombine.Any, context),
                    "Any ignores the blanks");
            });

            Test("a trigger with no active rows never fires", () =>
            {
                var context = new FakeContext { IsHolding = true };
                var rows = new[] { ConditionRow.Flag(ConditionType.None) };

                IsFalse(TriggerEvaluator.Evaluate(rows, ConditionCombine.All, context),
                    "All over nothing is false, not vacuously true");
                IsFalse(TriggerEvaluator.Evaluate(rows, ConditionCombine.Any, context), "Any too");
                IsFalse(TriggerEvaluator.Evaluate(new ConditionRow[0], ConditionCombine.All, context),
                    "an empty array too");
            });

            Test("a NOT row still needs a vehicle before it reads true", () =>
            {
                var context = new FakeContext { HasInbound = false, RangeMetres = 1.0 };
                var rows = new[] { ConditionRow.Measured(ConditionType.Range, 5.0, negate: true) };

                // Range is unmet with nothing inbound, so NOT Range is true. That is correct
                // and worth pinning: "nothing is close" is a true statement about an empty sky.
                IsTrue(TriggerEvaluator.Evaluate(rows, ConditionCombine.All, context),
                    "NOT of an unmeasurable row");

                var plain = new[] { ConditionRow.Measured(ConditionType.Range, 5.0) };
                IsFalse(TriggerEvaluator.Evaluate(plain, ConditionCombine.All, context),
                    "but the plain row does not fire at nothing");
            });

            Test("infinite time to contact never reads as below a threshold", () =>
            {
                var context = new FakeContext { TimeToContactSeconds = double.PositiveInfinity };
                var rows = new[] { ConditionRow.Measured(ConditionType.TimeToContact, 10.0) };

                IsFalse(TriggerEvaluator.Evaluate(rows, ConditionCombine.All, context), "not met");
            });

            Test("signal and slot rows work with nothing inbound", () =>
            {
                var context = new FakeContext { HasInbound = false };
                context.OnSignals.Add("PAD_CLEAR");
                context.SlotStates["Left"] = SlotState.Occupied;

                IsTrue(TriggerEvaluator.Evaluate(
                    new[] { ConditionRow.ForSignal("PAD_CLEAR") },
                    ConditionCombine.All, context), "signal readable");

                IsTrue(TriggerEvaluator.Evaluate(
                    new[] { ConditionRow.ForSlotState("Left", SlotState.Occupied) },
                    ConditionCombine.All, context), "slot state readable");

                IsFalse(TriggerEvaluator.Evaluate(
                    new[] { ConditionRow.ForSlotState("Left", SlotState.Free) },
                    ConditionCombine.All, context), "wrong state");

                IsFalse(TriggerEvaluator.Evaluate(
                    new[] { ConditionRow.ForSlotState("Nonexistent", SlotState.Free) },
                    ConditionCombine.All, context), "unknown slot is not a match");
            });

            Test("a repeating trigger does not fire again until it has gone false", () =>
            {
                var latch = new TriggerLatch();

                IsTrue(latch.Update(true, canRefire: true), "fires on the rising edge");
                IsFalse(latch.Update(true, canRefire: true), "not while it stays true");
                IsFalse(latch.Update(true, canRefire: true), "still not");

                IsFalse(latch.Update(false, canRefire: true), "nothing on the falling edge");
                IsTrue(latch.Update(true, canRefire: true), "fires again after going false");
            });

            Test("a once-only trigger fires once and then never", () =>
            {
                var latch = new TriggerLatch();

                IsTrue(latch.Update(true, canRefire: false), "fires");
                latch.Update(false, canRefire: false);
                IsFalse(latch.Update(true, canRefire: false), "does not fire again");

                latch.Reset();
                IsTrue(latch.Update(true, canRefire: false), "until it is reset");
            });

            Test("a trigger restored as fired does not fire on load", () =>
            {
                var latch = new TriggerLatch();
                latch.Restore(fired: true);

                IsFalse(latch.Update(true, canRefire: false), "stays fired across a reload");
            });
        }

        private static void PropellantTests()
        {
            Section("Propellant budget");

            // Kerbin at sea level, a booster with roughly twice the thrust it needs.
            const double G = 9.81;
            const double A = 19.62;

            Test("the descent burn matches a numerical integration", () =>
            {
                // Independent check of sqrt(2*h*g / (a*(a-g))): fall freely until the remaining
                // height is exactly what the brake needs, then brake, and count the burn.
                double Integrate(double height)
                {
                    const double dt = 0.0005;
                    double h = height, v = 0.0, burn = 0.0;
                    bool burning = false;

                    for (int step = 0; step < 20000000; step++)
                    {
                        if (!burning && h <= v * v / (2.0 * (A - G))) burning = true;

                        if (burning)
                        {
                            burn += dt;
                            v -= (A - G) * dt;
                            if (v <= 0.0) break;
                        }
                        else
                        {
                            v += G * dt;
                        }

                        h -= v * dt;
                    }

                    return burn;
                }

                foreach (double height in new[] { 50.0, 200.0, 1000.0 })
                {
                    double closed = PropellantBudget.DescentBurnSeconds(height, A, G);
                    double numeric = Integrate(height);
                    AreClose(numeric, closed, 0.02 + 0.01 * numeric,
                        $"burn time from {height} m");
                }
            });

            Test("hover seconds are zero when thrust cannot hold the vehicle up", () =>
            {
                AreEqual(0.0, PropellantBudget.HoverSeconds(100.0, 20.0, G, G), "a == g");
                AreEqual(0.0, PropellantBudget.HoverSeconds(100.0, 20.0, G * 0.5, G), "a < g");
                IsTrue(double.IsPositiveInfinity(PropellantBudget.DescentBurnSeconds(20.0, G, G)),
                    "and no reserve would be enough");
            });

            Test("hover is cheaper than full throttle, by exactly a/g", () =>
            {
                // No height, no capture allowance: the whole budget is hover.
                double hover = PropellantBudget.HoverSeconds(10.0, 0.0, A, G, 1.5, 0.0);
                AreClose(10.0 * (A / G), hover, 1e-9, "scaled by a/g");
                AreClose(20.0, hover, 1e-9, "twice the thrust it needs, so twice the hover");
            });

            Test("hover seconds fall to zero as the reserve grows with height", () =>
            {
                double last = double.MaxValue;
                double zeroedAt = -1.0;

                for (double height = 0.0; height <= 4000.0; height += 50.0)
                {
                    double hover = PropellantBudget.HoverSeconds(30.0, height, A, G);
                    IsTrue(hover <= last + 1e-9, $"never rises with height (at {height} m)");
                    if (hover <= 0.0 && zeroedAt < 0.0) zeroedAt = height;
                    last = hover;
                }

                IsTrue(zeroedAt > 0.0, "reaches zero at some height");
                AreEqual(0.0, PropellantBudget.HoverSeconds(30.0, 4000.0, A, G),
                    "and stays there");
            });

            Test("the capture allowance is subtracted on top of the descent reserve", () =>
            {
                double without = PropellantBudget.HoverSeconds(30.0, 100.0, A, G, 1.5, 0.0);
                double with = PropellantBudget.HoverSeconds(30.0, 100.0, A, G, 1.5, 4.0);

                AreClose(4.0 * (A / G), without - with, 1e-9,
                    "four full-throttle seconds less, in hover seconds");
            });

            Test("the reserve factor scales only the descent part", () =>
            {
                double one = PropellantBudget.LandingReserveSeconds(100.0, A, G, 1.0, 4.0);
                double two = PropellantBudget.LandingReserveSeconds(100.0, A, G, 2.0, 4.0);
                double descent = PropellantBudget.DescentBurnSeconds(100.0, A, G);

                AreClose(descent, two - one, 1e-9, "one extra descent's worth");
            });

            Test("an empty tank buys no hover", () =>
            {
                AreEqual(0.0, PropellantBudget.HoverSeconds(0.0, 100.0, A, G), "nothing left");
                AreEqual(0.0, PropellantBudget.HoverSeconds(-5.0, 100.0, A, G), "nor less than nothing");
            });

            Test("an unmetered vehicle hovers indefinitely", () =>
            {
                IsTrue(double.IsPositiveInfinity(
                        PropellantBudget.HoverSeconds(double.PositiveInfinity, 100.0, A, G)),
                    "infinite propellant, infinite hover");
            });

            Test("the hold is refused when minimum throttle exceeds g/a", () =>
            {
                // Hovering here needs 50% throttle.
                AreClose(0.5, G / A, 1e-9, "hover throttle");

                IsTrue(PropellantBudget.CanHoldHover(A, G, 0.0), "deep throttling is fine");
                IsTrue(PropellantBudget.CanHoldHover(A, G, 0.5), "exactly at the limit is fine");
                IsFalse(PropellantBudget.CanHoldHover(A, G, 0.6),
                    "an engine that cannot go below 60% would climb away");
                IsFalse(PropellantBudget.CanHoldHover(G, G, 0.0),
                    "and one that cannot lift the vehicle cannot hover either");
            });
        }
    }
}

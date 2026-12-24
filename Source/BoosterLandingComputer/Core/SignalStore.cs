using System;
using System.Collections.Generic;

namespace BoosterLandingComputer.Core
{
    // Named flags that markers, triggers and boosters can set, clear or wait on.
    //
    // Deliberately free of Unity and KSP types: the whole point of this class is that its
    // timing rules can be tested at a keyboard rather than inferred from a flight. The
    // PartModules are thin adapters over it.
    //
    // A signal latches. Once set it stays set until something clears it, which is what lets a
    // booster that starts waiting *after* PAD_CLEAR was sent still see it. An edge-triggered
    // signal would make the handshake depend on who happened to be listening at the instant it
    // fired, which is the bug this exists to avoid.
    public sealed class SignalStore
    {
        // Reserved prefix. The mod publishes slot state under these names and players cannot
        // write them, so a rule reading sys.Left.occupied is reading the allocator's own
        // answer rather than something a player might have set by hand.
        public const string SystemPrefix = "sys.";

        // The scope every global signal lives in. Not a legal site name: site ids are trimmed
        // player text, and this one is bracketed so no typo can collide with it.
        public const string GlobalScope = "<global>";

        private enum Op { Set, Clear, Pulse }

        private readonly struct Pending
        {
            public readonly SignalKey Key;
            public readonly Op Operation;

            public Pending(SignalKey key, Op operation)
            {
                Key = key;
                Operation = operation;
            }
        }

        private readonly struct ConsumeRequest
        {
            public readonly SignalKey Key;
            public readonly uint WaiterId;

            public ConsumeRequest(SignalKey key, uint waiterId)
            {
                Key = key;
                WaiterId = waiterId;
            }
        }

        private readonly HashSet<SignalKey> on = new HashSet<SignalKey>();
        private readonly List<Pending> pending = new List<Pending>();
        private readonly List<ConsumeRequest> consumeRequests = new List<ConsumeRequest>();

        // Pulses issued by the last Advance, due to expire at the next one. A pulse is "on for
        // exactly one tick", and one tick means one span between visible states -- not one
        // FixedUpdate of whichever part happened to raise it.
        private readonly List<SignalKey> expiring = new List<SignalKey>();
        private readonly List<SignalKey> expiringNext = new List<SignalKey>();

        // Who won each contested consume at the last Advance. Read by waiters on the tick
        // after they asked, which is the same tick the clear becomes visible to everyone else.
        private readonly Dictionary<SignalKey, uint> consumedBy = new Dictionary<SignalKey, uint>();

        // Keys with a Clear queued this tick. Gathered before consumes are resolved, because a
        // Clear has to beat a Consume and the two are otherwise decided in the wrong order.
        private readonly HashSet<SignalKey> clearedThisTick = new HashSet<SignalKey>();

        public static bool IsSystemName(string name)
        {
            return name != null
                && name.StartsWith(SystemPrefix, StringComparison.OrdinalIgnoreCase);
        }

        // What a player is allowed to name. Rejecting these at the point of entry is kinder
        // than letting a rule be built around a name that silently never fires.
        public static bool IsWritableByPlayer(string name)
        {
            return !string.IsNullOrEmpty(name) && !IsSystemName(name);
        }

        public bool IsOn(SignalKey key)
        {
            return on.Contains(key);
        }

        public bool IsOn(string scope, string name)
        {
            return IsOn(new SignalKey(scope, name));
        }

        // All three writes are queued rather than applied, so that what a rule sees during a
        // tick does not depend on whether the part that wrote it updates before or after the
        // part that reads it. KSP gives no ordering guarantee between parts, and a handshake
        // built on one would work on one craft and fail on the next.
        public void Set(SignalKey key) { pending.Add(new Pending(key, Op.Set)); }
        public void Clear(SignalKey key) { pending.Add(new Pending(key, Op.Clear)); }
        public void Pulse(SignalKey key) { pending.Add(new Pending(key, Op.Pulse)); }

        public void Set(string scope, string name) { Set(new SignalKey(scope, name)); }
        public void Clear(string scope, string name) { Clear(new SignalKey(scope, name)); }
        public void Pulse(string scope, string name) { Pulse(new SignalKey(scope, name)); }

        // Ask to take a signal exclusively. Resolved at the next Advance; the winner learns by
        // calling WasConsumedBy after it.
        public void RequestConsume(SignalKey key, uint waiterId)
        {
            consumeRequests.Add(new ConsumeRequest(key, waiterId));
        }

        public bool WasConsumedBy(SignalKey key, uint waiterId)
        {
            uint winner;
            return consumedBy.TryGetValue(key, out winner) && winner == waiterId;
        }

        // Applies one tick's worth of changes.
        //
        // The order here settles every conflict the spec cares about, and it is the whole
        // contract of this class:
        //
        //   1. Consumes resolve against the state as it was during the tick just ending --
        //      the state the waiter actually saw when it decided to ask.
        //   2. Pulses raised last tick expire.
        //   3. Sets apply.
        //   4. Pulses apply, and are booked to expire next tick.
        //   5. Clears apply, and therefore beat both Set and Consume.
        //
        // Clear winning is a choice, not an accident: a rule that says "stop" and a rule that
        // says "go" in the same instant should stop.
        public void Advance()
        {
            consumedBy.Clear();

            // 0. A Clear is an abort, and an abort outranks a claim: if one rule revokes a
            //    signal on the same tick another rule tries to take it, the taker gets
            //    nothing. Collected first because consumes are resolved before clears apply,
            //    and without this the claim would quietly win the race.
            clearedThisTick.Clear();
            for (int i = 0; i < pending.Count; i++)
            {
                if (pending[i].Operation == Op.Clear) clearedThisTick.Add(pending[i].Key);
            }

            // 1. Lowest waiter id wins, so the outcome does not depend on the order the
            //    requests arrived in. Only a signal that is actually on can be taken.
            if (consumeRequests.Count > 0)
            {
                consumeRequests.Sort(CompareConsume);
                for (int i = 0; i < consumeRequests.Count; i++)
                {
                    ConsumeRequest request = consumeRequests[i];
                    if (consumedBy.ContainsKey(request.Key)) continue;
                    if (clearedThisTick.Contains(request.Key)) continue;
                    if (!on.Contains(request.Key)) continue;

                    consumedBy[request.Key] = request.WaiterId;
                    on.Remove(request.Key);
                }
                consumeRequests.Clear();
            }

            // 2.
            for (int i = 0; i < expiring.Count; i++) on.Remove(expiring[i]);
            expiring.Clear();

            // 3 and 4.
            for (int i = 0; i < pending.Count; i++)
            {
                Pending change = pending[i];
                if (change.Operation == Op.Set)
                {
                    on.Add(change.Key);
                }
                else if (change.Operation == Op.Pulse)
                {
                    on.Add(change.Key);
                    expiringNext.Add(change.Key);
                }
            }

            // 5.
            for (int i = 0; i < pending.Count; i++)
            {
                Pending change = pending[i];
                if (change.Operation != Op.Clear) continue;

                on.Remove(change.Key);
                expiringNext.Remove(change.Key);
            }

            pending.Clear();
            clearedThisTick.Clear();

            expiring.AddRange(expiringNext);
            expiringNext.Clear();
        }

        private static int CompareConsume(ConsumeRequest a, ConsumeRequest b)
        {
            return a.WaiterId.CompareTo(b.WaiterId);
        }

        // Everything, for the status window and for warning about a signal nothing can set.
        public void CopyActiveTo(List<SignalKey> into)
        {
            if (into == null) return;
            into.Clear();
            foreach (SignalKey key in on) into.Add(key);
            into.Sort(SignalKey.Compare);
        }

        // Scene changes, reverts and quickloads: every scrap of this is rebuilt from the
        // ScenarioModule, and a leftover flag would be a handshake answered by the last flight.
        public void Reset()
        {
            on.Clear();
            pending.Clear();
            consumeRequests.Clear();
            expiring.Clear();
            expiringNext.Clear();
            consumedBy.Clear();
            clearedThisTick.Clear();
        }
    }

    // A signal's identity: which scope, and which name within it.
    //
    // Scoped by default so that PAD_CLEAR at one site cannot answer a booster inbound to
    // another. Two towers in one save is the normal case, not an exotic one, and a flat
    // namespace would make the second tower built silently break the first.
    public readonly struct SignalKey : IEquatable<SignalKey>
    {
        public readonly string Scope;
        public readonly string Name;

        public SignalKey(string scope, string name)
        {
            Scope = Normalize(scope);
            Name = Normalize(name);
        }

        public static SignalKey Global(string name)
        {
            return new SignalKey(SignalStore.GlobalScope, name);
        }

        private static string Normalize(string value)
        {
            return string.IsNullOrEmpty(value) ? "" : value.Trim();
        }

        // Names are player-typed, so they compare case-insensitively: PAD_CLEAR and pad_clear
        // are one signal. Nobody will remember which case they used in the editor an hour ago.
        public bool Equals(SignalKey other)
        {
            return string.Equals(Scope, other.Scope, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj)
        {
            return obj is SignalKey && Equals((SignalKey)obj);
        }

        public override int GetHashCode()
        {
            int scopeHash = StringComparer.OrdinalIgnoreCase.GetHashCode(Scope ?? "");
            int nameHash = StringComparer.OrdinalIgnoreCase.GetHashCode(Name ?? "");
            return unchecked((scopeHash * 397) ^ nameHash);
        }

        public static int Compare(SignalKey a, SignalKey b)
        {
            int byScope = string.Compare(a.Scope, b.Scope, StringComparison.OrdinalIgnoreCase);
            return byScope != 0
                ? byScope
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }

        public override string ToString()
        {
            return Scope == SignalStore.GlobalScope ? Name : Scope + "/" + Name;
        }
    }
}

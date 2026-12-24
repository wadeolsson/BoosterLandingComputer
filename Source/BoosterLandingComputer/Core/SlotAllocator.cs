using System;
using System.Collections.Generic;

namespace BoosterLandingComputer.Core
{
    public enum SlotState
    {
        Free,
        Reserved,
        Occupied
    }

    // One catch point, as the allocator sees it. A plain record: the PartModule on the marker
    // owns the real one and mirrors it here, so that assignment can be tested without a game.
    public sealed class Slot
    {
        public string SiteId = "";
        public string SlotName = "";
        public int Priority;
        public bool Open = true;

        // The marker part. Used as the final tie-break so that two slots which are otherwise
        // indistinguishable still sort in a fixed order rather than whatever order the parts
        // happened to load in.
        public uint MarkerFlightId;

        // Which interface group this catch pairs with, or zero for "pairs with anything".
        public int InterfaceGroup;

        public SlotState State = SlotState.Free;

        // The guidance part's flightID, not a vessel id: milestone 0 confirmed flightID
        // survives both coupling and decoupling, and vessel identity survives neither.
        public uint HolderFlightId;

        public bool IsAssignable
        {
            get { return Open && State == SlotState.Free; }
        }

        public string Describe()
        {
            string name = string.IsNullOrEmpty(SlotName) ? "(unnamed)" : SlotName;
            if (!Open) return name + " closed";
            switch (State)
            {
                case SlotState.Reserved: return name + " reserved";
                case SlotState.Occupied: return name + " occupied";
                default: return name + " free";
            }
        }
    }

    public readonly struct SlotRequest
    {
        public readonly uint BoosterFlightId;
        public readonly string SiteId;

        // Blank means "any free slot at this site". Set means only that one will do.
        public readonly string RequestedSlotName;

        // Zero means the booster states no interface pairing, so pairing is not checked.
        public readonly int InterfaceGroup;

        public SlotRequest(uint boosterFlightId, string siteId, string requestedSlotName,
            int interfaceGroup)
        {
            BoosterFlightId = boosterFlightId;
            SiteId = siteId ?? "";
            RequestedSlotName = requestedSlotName ?? "";
            InterfaceGroup = interfaceGroup;
        }
    }

    public readonly struct SlotAssignment
    {
        public readonly uint BoosterFlightId;
        public readonly bool Granted;
        public readonly string SlotName;
        public readonly uint MarkerFlightId;

        // Always populated on refusal, and always readable: a booster that cannot get a slot
        // is a thing the player has to diagnose from the part menu mid-flight.
        public readonly string Reason;

        private SlotAssignment(uint boosterFlightId, bool granted, string slotName,
            uint markerFlightId, string reason)
        {
            BoosterFlightId = boosterFlightId;
            Granted = granted;
            SlotName = slotName ?? "";
            MarkerFlightId = markerFlightId;
            Reason = reason ?? "";
        }

        public static SlotAssignment Grant(uint boosterFlightId, Slot slot)
        {
            return new SlotAssignment(boosterFlightId, true, slot.SlotName, slot.MarkerFlightId, "");
        }

        public static SlotAssignment Refuse(uint boosterFlightId, string reason)
        {
            return new SlotAssignment(boosterFlightId, false, "", 0u, reason);
        }
    }

    // Hands out catch slots, and remembers who holds what.
    //
    // Requests are queued and resolved together rather than answered on the spot. Two side
    // boosters separate on the same tick and ask on the same tick, and if the answer depended
    // on which part KSP updated first then the same flight would assign differently on a
    // reload. Resolving in flightID order makes the outcome a property of the craft instead.
    public sealed class SlotAllocator
    {
        private readonly List<Slot> slots = new List<Slot>();
        private readonly List<SlotRequest> queued = new List<SlotRequest>();
        private readonly List<SlotAssignment> lastResults = new List<SlotAssignment>();
        private readonly List<Slot> candidates = new List<Slot>();

        public IReadOnlyList<Slot> Slots { get { return slots; } }
        public IReadOnlyList<SlotAssignment> LastResults { get { return lastResults; } }

        public void Clear()
        {
            slots.Clear();
            queued.Clear();
            lastResults.Clear();
        }

        public void AddSlot(Slot slot)
        {
            if (slot != null && !slots.Contains(slot)) slots.Add(slot);
        }

        public void RemoveSlot(Slot slot)
        {
            slots.Remove(slot);
        }

        public Slot FindSlot(string siteId, string slotName)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                if (!SameName(slots[i].SiteId, siteId)) continue;
                if (!SameName(slots[i].SlotName, slotName)) continue;
                return slots[i];
            }
            return null;
        }

        public Slot FindHolderSlot(uint boosterFlightId)
        {
            if (boosterFlightId == 0u) return null;

            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i].State == SlotState.Free) continue;
                if (slots[i].HolderFlightId == boosterFlightId) return slots[i];
            }
            return null;
        }

        public void Request(SlotRequest request)
        {
            queued.Add(request);
        }

        // Resolves everything asked for during the tick just ending.
        public IReadOnlyList<SlotAssignment> Advance()
        {
            lastResults.Clear();
            if (queued.Count == 0) return lastResults;

            queued.Sort(CompareRequests);

            for (int i = 0; i < queued.Count; i++)
            {
                lastResults.Add(Resolve(queued[i]));
            }

            queued.Clear();
            return lastResults;
        }

        private SlotAssignment Resolve(SlotRequest request)
        {
            // Asking twice is not an error and must not cost the booster its slot: the
            // assignment is sticky, so a repeat request returns what it already holds.
            Slot held = FindHolderSlot(request.BoosterFlightId);
            if (held != null) return SlotAssignment.Grant(request.BoosterFlightId, held);

            candidates.Clear();
            bool siteExists = false;

            for (int i = 0; i < slots.Count; i++)
            {
                Slot slot = slots[i];
                if (!SameName(slot.SiteId, request.SiteId)) continue;
                siteExists = true;

                if (!string.IsNullOrEmpty(request.RequestedSlotName)
                    && !SameName(slot.SlotName, request.RequestedSlotName))
                {
                    continue;
                }

                if (!slot.IsAssignable) continue;
                if (!PairingMatches(slot, request)) continue;

                candidates.Add(slot);
            }

            if (!siteExists)
            {
                string site = string.IsNullOrEmpty(request.SiteId) ? "(blank)" : request.SiteId;
                return SlotAssignment.Refuse(request.BoosterFlightId,
                    "No site named " + site);
            }

            if (candidates.Count == 0)
            {
                return SlotAssignment.Refuse(request.BoosterFlightId, DescribeFailure(request));
            }

            candidates.Sort(CompareSlots);

            Slot chosen = candidates[0];
            chosen.State = SlotState.Reserved;
            chosen.HolderFlightId = request.BoosterFlightId;
            return SlotAssignment.Grant(request.BoosterFlightId, chosen);
        }

        // Interface pairing, when both sides state one. A booster with no stated group pairs
        // with anything, which is what every craft built before groups existed does.
        private static bool PairingMatches(Slot slot, SlotRequest request)
        {
            if (request.InterfaceGroup == 0 || slot.InterfaceGroup == 0) return true;
            return slot.InterfaceGroup == request.InterfaceGroup;
        }

        // "No free slot at KSC-A: Left occupied, Right reserved" -- the state of every slot
        // that was considered, because the useful question after a refusal is always which one
        // was taken and by what.
        private string DescribeFailure(SlotRequest request)
        {
            var parts = new List<string>();
            for (int i = 0; i < slots.Count; i++)
            {
                Slot slot = slots[i];
                if (!SameName(slot.SiteId, request.SiteId)) continue;
                if (!string.IsNullOrEmpty(request.RequestedSlotName)
                    && !SameName(slot.SlotName, request.RequestedSlotName))
                {
                    continue;
                }
                parts.Add(slot.Describe());
            }

            string site = string.IsNullOrEmpty(request.SiteId) ? "(blank)" : request.SiteId;

            if (parts.Count == 0)
            {
                return !string.IsNullOrEmpty(request.RequestedSlotName)
                    ? "No slot named " + request.RequestedSlotName + " at " + site
                    : "No catch slots at " + site;
            }

            return "No free slot at " + site + ": " + string.Join(", ", parts.ToArray());
        }

        // Reserved or Occupied -> Free. Closing a slot blocks new assignments but does not
        // cancel the holder, so release is the only thing that empties one.
        public void Release(Slot slot)
        {
            if (slot == null) return;
            slot.State = SlotState.Free;
            slot.HolderFlightId = 0u;
        }

        public void ReleaseHolder(uint boosterFlightId)
        {
            Release(FindHolderSlot(boosterFlightId));
        }

        // Reserved -> Occupied. Only the holder can fill its own slot, and only from Reserved:
        // a catch validated against some other slot is not this one being filled.
        public bool MarkOccupied(Slot slot, uint boosterFlightId)
        {
            if (slot == null) return false;
            if (slot.State != SlotState.Reserved) return false;
            if (slot.HolderFlightId != boosterFlightId) return false;

            slot.State = SlotState.Occupied;
            return true;
        }

        private static int CompareRequests(SlotRequest a, SlotRequest b)
        {
            return a.BoosterFlightId.CompareTo(b.BoosterFlightId);
        }

        // Priority, then name, then the marker part. Every term is a fact about the craft, so
        // two identical launches assign identically.
        private static int CompareSlots(Slot a, Slot b)
        {
            int byPriority = a.Priority.CompareTo(b.Priority);
            if (byPriority != 0) return byPriority;

            int byName = string.Compare(a.SlotName, b.SlotName, StringComparison.OrdinalIgnoreCase);
            if (byName != 0) return byName;

            return a.MarkerFlightId.CompareTo(b.MarkerFlightId);
        }

        private static bool SameName(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(),
                StringComparison.OrdinalIgnoreCase);
        }
    }
}

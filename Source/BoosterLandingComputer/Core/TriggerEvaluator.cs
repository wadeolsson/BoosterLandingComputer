using System;

namespace BoosterLandingComputer.Core
{
    public enum ConditionType
    {
        // An unset row. Rows are flat fields on the PartModule and most will be blank, so this
        // is the common case rather than an error.
        None,

        Holding,
        TimeToContact,
        Range,
        Height,
        Speed,
        Inbound,
        Signal,
        SlotState
    }

    public enum ConditionCombine
    {
        All,
        Any
    }

    // One row of a trigger's condition. Four of these, flat, no nesting: KSP loses custom
    // nested objects when parts are cloned or mirrored in the editor, and anything more
    // complicated than four rows is better built as two triggers and a signal.
    public readonly struct ConditionRow
    {
        public readonly ConditionType Type;

        // The signal name, or the slot name, depending on Type. Unused by the measured ones.
        public readonly string Value;

        public readonly double Threshold;

        // Compared against for SlotState rows.
        public readonly SlotState ExpectedState;

        public readonly bool Negate;

        public ConditionRow(ConditionType type, string value, double threshold,
            SlotState expectedState, bool negate)
        {
            Type = type;
            Value = value ?? "";
            Threshold = threshold;
            ExpectedState = expectedState;
            Negate = negate;
        }

        public static ConditionRow Measured(ConditionType type, double threshold, bool negate = false)
        {
            return new ConditionRow(type, "", threshold, SlotState.Free, negate);
        }

        public static ConditionRow Flag(ConditionType type, bool negate = false)
        {
            return new ConditionRow(type, "", 0.0, SlotState.Free, negate);
        }

        public static ConditionRow ForSignal(string name, bool negate = false)
        {
            return new ConditionRow(ConditionType.Signal, name, 0.0, SlotState.Free, negate);
        }

        public static ConditionRow ForSlotState(string slotName, SlotState expected, bool negate = false)
        {
            return new ConditionRow(ConditionType.SlotState, slotName, 0.0, expected, negate);
        }

        public bool IsActive { get { return Type != ConditionType.None; } }
    }

    // What the trigger can see. The adapter fills this from the vessel and the stores; the
    // evaluator never touches KSP.
    //
    // HasInbound false means there is nothing to measure: every measured row reads as unmet
    // rather than as zero, because zero range to a booster that does not exist would fire an
    // arm at nothing.
    public interface ITriggerContext
    {
        bool HasInbound { get; }
        bool IsHolding { get; }
        double TimeToContactSeconds { get; }
        double RangeMetres { get; }
        double HeightAboveTargetMetres { get; }
        double SpeedMetresPerSecond { get; }

        bool IsSignalOn(string name);
        bool TryGetSlotState(string slotName, out SlotState state);
    }

    public static class TriggerEvaluator
    {
        public static bool Evaluate(ConditionRow[] rows, ConditionCombine combine,
            ITriggerContext context)
        {
            if (rows == null || context == null) return false;

            int active = 0;
            bool anyMet = false;
            bool allMet = true;

            for (int i = 0; i < rows.Length; i++)
            {
                if (!rows[i].IsActive) continue;

                active++;
                bool met = EvaluateRow(rows[i], context);
                if (rows[i].Negate) met = !met;

                if (met) anyMet = true;
                else allMet = false;
            }

            // A trigger with nothing configured never fires. The alternative -- All over an
            // empty set being vacuously true -- would have every freshly placed trigger fire on
            // load, which is the worst possible default for a part that swings arms.
            if (active == 0) return false;

            return combine == ConditionCombine.Any ? anyMet : allMet;
        }

        private static bool EvaluateRow(ConditionRow row, ITriggerContext context)
        {
            // Signal and slot rows are about the site, not about a vehicle, so they are
            // answerable with nothing inbound at all. That is the point of them: a trigger can
            // wait on PAD_CLEAR before anything has launched.
            if (row.Type == ConditionType.Signal)
            {
                return context.IsSignalOn(row.Value);
            }

            if (row.Type == ConditionType.SlotState)
            {
                SlotState state;
                if (!context.TryGetSlotState(row.Value, out state)) return false;
                return state == row.ExpectedState;
            }

            if (!context.HasInbound) return false;

            switch (row.Type)
            {
                case ConditionType.Inbound:
                    return true;

                case ConditionType.Holding:
                    return context.IsHolding;

                case ConditionType.TimeToContact:
                    return AtOrBelow(context.TimeToContactSeconds, row.Threshold);

                case ConditionType.Range:
                    return AtOrBelow(context.RangeMetres, row.Threshold);

                case ConditionType.Height:
                    return AtOrBelow(context.HeightAboveTargetMetres, row.Threshold);

                case ConditionType.Speed:
                    return AtOrBelow(context.SpeedMetresPerSecond, row.Threshold);
            }

            return false;
        }

        // Infinity is the honest answer for a time to contact that will never arrive, and it
        // must never read as "below the threshold".
        private static bool AtOrBelow(double measured, double threshold)
        {
            if (double.IsNaN(measured)) return false;
            if (double.IsPositiveInfinity(measured)) return false;
            return measured <= threshold;
        }
    }

    // Turns a condition that is true into a thing that fires once.
    //
    // Separate from the evaluator because the rule it enforces is about time rather than about
    // logic: a repeating trigger has to go false before it may fire again. Level-triggering an
    // action group means toggling it fifty times a second for as long as the booster sits
    // inside the threshold.
    public sealed class TriggerLatch
    {
        private bool conditionWasTrue;
        private bool hasFired;

        public bool HasFired { get { return hasFired; } }
        public bool ConditionWasTrue { get { return conditionWasTrue; } }

        public void Restore(bool fired)
        {
            hasFired = fired;
        }

        public void Reset()
        {
            hasFired = false;
            conditionWasTrue = false;
        }

        // Call once a tick with the evaluated condition. True means fire now.
        public bool Update(bool satisfied, bool canRefire)
        {
            bool rising = satisfied && !conditionWasTrue;
            conditionWasTrue = satisfied;

            if (!rising) return false;
            if (hasFired && !canRefire) return false;

            hasFired = true;
            return true;
        }
    }
}
